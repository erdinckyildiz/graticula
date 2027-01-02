# Deployment

**Status:** STUB — not written, apart from §0, §1 and §2. §1 exists because
[ADR-029](adr/ADR-029-affinity-routing-is-not-the-default.md) condition 3
required it before anybody is told to run more than one node. **§0 exists
because on 2026-08-15 CI installed this product against an empty database for
the first time and the first command failed** (D-36) — the sequence below was
nowhere in the repository, and the only place it existed in full was a workflow
file. A workflow is not a manual.
**Required by:** §53

---

Deployment profiles in priority order: developer laptop, single enterprise
server, enterprise cluster, Kubernetes.

Also: installation, configuration, upgrade and rollback, backup and disaster
recovery, monitoring and troubleshooting, Linux and Windows, containers, and the
concrete requirements of air-gapped operation (Q-15).

Kubernetes is addressed only after the platform works correctly without it
(§53, §79).

---

## 0. Installing against an empty database

Four steps, in this order. Every one of them is exercised on every push by
[the conformance job](../.github/workflows/ci.yml), which builds a server from
nothing — so if this drifts, that job goes red rather than this page going
quietly wrong.

**1. A database with PostGIS.**

```sql
CREATE DATABASE gis;
\c gis
CREATE EXTENSION postgis;
```

**2. The schema the platform store lives in.**

```sql
CREATE SCHEMA gisserver;
```

**This is a separate step on purpose and the migrator will not do it for you.**
Creating a schema is a privileged act, and doing it silently would mean a typo
in `SearchPath` produces a second, empty installation rather than an error. If
you skip it, `migrate` says so and exits 1; before 2026-08-15 it threw
`3F000: no schema has been selected to create in`, which is Postgres's way of
saying the same thing and nobody's idea of a first impression.

**3. Configuration.** Two settings are required and the server refuses to serve
without either (since [ADR-318](adr/ADR-318-a-refusing-server-stays-up-and-says-why.md) it stays up
and answers every request 503 with the setting it is missing, rather than exiting):

| | |
|---|---|
| `Graticula__PlatformStore` | The connection string, including `SearchPath=gisserver` |
| `Graticula__SecretKey` | Base64 of **exactly 32 bytes** — the AES-256 key that seals data source credentials (ADR-002 §4.7). Generate one with `head -c 32 /dev/urandom \| base64`, keep it, and understand that losing it means every stored data source credential is unreadable |

Optional: `Graticula__Port` (8443), `Graticula__Listen` (0.0.0.0),
`Graticula__HostName`, `Graticula__CertificatePath` and
`Graticula__CertificatePassword`, `Graticula__StatePath`,
`Graticula__TileCachePath`.

**Addresses that people name.** A stream may read a feed from an address
([ADR-381](adr/ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md)), and a webhook posts to one
([ADR-266](adr/ADR-266-a-webhook-tells-another-system-what-changed.md)). Both go only to public addresses over HTTPS or WSS, so allow
outbound port 443 where they are used. `Graticula__FeedsAllowPrivate=true` lets feeds be read from this deployment's own network,
over plain HTTP too, and `Graticula__WebhooksAllowPrivate=true` does the same for webhooks. A feed shows what the address answers to the person who
set it: turn the first on only where everybody who may make a stream may also see that network.

**No map library is fetched from outside the deployment.** Studio draws 2D maps with OpenLayers and scenes with
CesiumJS, both served by this server, and makes no request to Esri or to Cesium's own service
([ADR-366](adr/ADR-366-graticula-js-replaces-the-arcgis-maps-sdk.md)), so an air-gapped deployment
([Q-15](open-questions.md)) needs nothing extra. `Graticula__MapSdkUrl`, which pointed the console at the ArcGIS Maps
SDK until v2.0.21, is no longer read; a deployment that still sets it starts as before.

`Graticula:EmbedOrigins` lists the sites that may frame a scene's embed address, `/studio/scene-embed.html?id=…`
([ADR-275](adr/ADR-275-a-scene-may-be-embedded-by-the-sites-the-operator-lists.md)): origins only, such as
`https://maps.example.org`, separated by commas. The same list may frame a form's page, `/forms/{id}`, and use the
forms embed API, `/forms/api.js`, on a form shared with everyone
([ADR-362](adr/ADR-362-graticula-forms-takes-survey123s-shape.md) §5.3 and §5.29). It is empty by default, and then
no other site may frame anything of this server's. `Graticula:ScenePackageMaxMB` (4096) bounds a scene layer package above `Graticula:DocumentMaxMB`, which is
kept as a file in the server directories ([ADR-274](adr/ADR-274-scene-packages-above-the-document-limit-are-files.md)).

**`Graticula__CorsOrigins`** decides which web pages on other addresses may read the service
responses — [ADR-072](adr/ADR-072-cross-origin-reads-without-credentials.md). The default is `*`,
which is ArcGIS Server's default too, and it never allows credentials: a page on another origin
reads what an anonymous caller reads, or what a token it holds reads. `/admin` and the console
never answer across origins. Set it to `none` to turn it off, or to a comma-separated list of
origins (`https://maps.example.org,https://intranet.example.org:8443`, no path and no trailing
slash) to allow only those. **A server reachable only inside an organisation should consider a
list**: with `*`, a public page can read its anonymous layers through a visitor's browser.

**The former `GisServer__*` names still work**, and a server started on them warns once
at startup naming the keys to move — ADR-032 §5. This is not politeness: `SecretKey`
decrypts every stored data-source credential, so a rename that silently stopped reading
it would take a working server and leave it unable to open its own catalogue, reporting a
*missing* setting rather than a *renamed* one.

**The schema is still called `gisserver`, and that is deliberate.** A schema name is a
deployment's choice rather than the product's identity; renaming it would mean a data
migration on every existing installation in exchange for nothing an operator can see.
Name yours whatever you like — the connection string is the only place it appears.

**4. Migrate, explicitly.**

```
Graticula.Host migrate            # prints the plan and changes nothing
Graticula.Host migrate --apply    # applies it
```

**The server does not migrate on startup and will refuse to serve against a
store it does not match** ([ADR-016](adr/ADR-016-packaging-deployment-upgrade.md)
§4b). That is not caution for its own sake: auto-migration is how an old
container started by accident — a stale tag, a rollback, a stray `docker run` —
silently rewrites a newer schema, and the result presents as corruption rather
than as a mistake.

### 0.1 The first administrator

Start the server. It has no accounts, so it refuses everything and prints a
**one-time setup token** to its log, valid for sixty minutes:

```
crit: startup[1009]
      SETUP REQUIRED. This server has no administrator. One-time setup token,
      valid for 60 minutes:

    <token>
```

POST it with a name and a password of at least eight characters:

```
POST /rest/setup
{"token": "<token>", "name": "admin", "password": "..."}
```

**It is printed once and is not reprinted.** A restart does not issue a second
one — that would mean two live credentials for a one-time act — so if it is lost,
delete the row from `setup_token` and restart. Everything else is refused until
this is done, which is the whole point:
[ADR-015](adr/ADR-015-authentication.md) has no default account and no default
password.

### 0.2 Checking it worked

`GET /healthz/live` answers 200 once the process is up; `GET /healthz/ready`
answers 200 once it can reach the platform store.

`GET /admin/health` says more. **It answers anonymous callers as well, with the
detail redacted** — that is [D-18](architecture-debt.md), recorded there as the
wrong trade and the only one available, because a readiness endpoint a load
balancer can reach is a readiness endpoint a stranger can reach.

### 0.3 The role the server connects as

**A role that is neither a superuser nor `BYPASSRLS`, and owns the database.** That is what the server should
be given, and since 2026-10-19 it says at startup when it is not (event 1094). The reason is
[ADR-204](adr/ADR-204-one-deployment-holds-several-organisations.md): several organisations in one deployment are
kept apart by PostgreSQL's row-level security, and **a superuser is never bound by it** — measured, a superuser
read all 1,000 services as an organisation that owns 50. Until a deployment holds a second organisation nothing
depends on it, and the warning is all that happens.

**Nothing in the product needs more.** Built from nothing as such a role, the conformance suite answers exactly as
it does under a superuser — 853 passed, the same 10 failed —
([benchmarks/tenant-floor/ROLES.md](../benchmarks/tenant-floor/ROLES.md)). PostGIS is the one thing it cannot
create, so step 1's `CREATE EXTENSION` is a superuser's, once:

```sql
CREATE ROLE graticula LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '…';
CREATE DATABASE gis OWNER graticula;
\c gis
CREATE EXTENSION postgis;
CREATE SCHEMA gisserver AUTHORIZATION graticula;
```

**Restore is the exception, and it has its own connection.** It creates a database and puts PostGIS in it, which
that role may not. Give `Graticula__MaintenanceStore` a connection string to the same server as a role that may —
the superuser, for most — and `graticula restore` uses it for those steps only; the dump is still restored by the
serving role, so what it creates is that role's. Without it, restore runs as the serving role and, under one like
the above, refuses: the check finds the geometry tables missing and changes nothing
([ADR-193](adr/ADR-193-backup-and-restore-are-the-server-s-own-commands.md), amended). `graticula backup` —
and the backup `migrate --apply` takes first — dumps the whole database, and goes through the maintenance
connection when there is one. Without it the serving role dumps, which works only while the database holds
nothing that role may not read: a schema left by another product or a test run stops the dump, and the
migration with it, with a message that names this setting. The roles file is only written when the
maintenance connection can read them.

**An existing deployment** was almost certainly built by a superuser, and everything the server made is that
role's. [`tools/serving-role.sql`](../tools/serving-role.sql) hands the server's own schemas — `gisserver`,
`hosted`, `hosted_*`, `graticula_recycle` — to the new role, in one transaction, and touches nothing else:

```bash
graticula backup                       # first
psql -d gis -c "CREATE ROLE graticula LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '…'"
PGOPTIONS="-c graticula.serving_role=graticula" psql -d gis -v ON_ERROR_STOP=1 -f tools/serving-role.sql
# then Graticula__PlatformStore's Username and Password become the new role's, and the server is restarted
```

**Not `REASSIGN OWNED`**, which also hands over every database the old role owns in the cluster. Tables in other
schemas — a registered source's, the organisation's own — keep their owners; grant the new role what it reads.
Measured on a deployment built entirely as a superuser and then handed over: the same 853 and the same 10.

**With `compose.yaml`, the switch is two variables** — and it is not made for you. Unset, the server connects as
the datastore image's superuser, as every compose deployment did before 2026-10-31: a volume made before then has no
serving role, so a default that named one would stop every existing deployment that pulled a new image. The owner's
decision of 2026-10-19 is that the switch comes **with a deployment's first second organisation, not before**
(ADR-204 condition 9), and the server holds the line itself: it will not make a second organisation over a superuser
connection, and it will not *start* over a store that already holds several (event 1095, critical) — so a serving
role lost in an upgrade keeps the server from serving (it stays up and answers 503, ADR-318) instead of letting every organisation read every other's rows.

```bash
docker compose run --rm server backup                          # first
docker compose stop server
docker compose exec datastore psql -U gis -d gis   -c "CREATE ROLE graticula LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '…'"
docker compose exec -T -e PGOPTIONS="-c graticula.serving_role=graticula" datastore   psql -U gis -d gis -v ON_ERROR_STOP=1 -f - < tools/serving-role.sql
# then, in .env beside compose.yaml:
#   GIS_SERVING_ROLE=graticula
#   GIS_SERVING_PASSWORD=…
docker compose up -d server                                    # no warning 1094 in its log now
```

`compose.yaml` also sets `Graticula__MaintenanceStore` to the superuser, always — while the server is itself the
superuser that changes nothing, and after the switch it is what lets `backup`, `restore` and the backup `migrate
--apply` takes do what the serving role may not. **A schema the server did not make** — a registered source's, a
customer's — needs `GRANT USAGE` and `SELECT` to the serving role, or that source's layers answer *permission denied*;
the showcase's own `showcase` schema was the one its handover found (ADR-204 condition 9).

---

## 1. Running more than one node

The baseline is one server against one PostgreSQL/PostGIS (`CLAUDE.md` §6), and
that is the shape everything has been tested in. More than one node works — the
server holds no session or catalogue state of its own — but **three things are
per node, and one of them will surprise somebody.**

### 1.1 What is shared, and what is not

| | Where it lives | Multi-node |
|---|---|---|
| Catalogue, sharing, service status | PostgreSQL | **Shared.** Read on every request, so a change on one node is seen by the others on their next request |
| Sessions and identity | PostgreSQL | **Shared.** Signing out on one node signs out everywhere |
| Audit records | PostgreSQL | **Shared** |
| Style documents | PostgreSQL | **Shared** |
| Glyph ranges | The container image | Identical on every node; they are files that ship with the build |
| **Tile cache** | **Local disk** | **Per node** — see below |
| Table-shape cache (30 s) | Memory | Per node. Harmless: it expires quickly and every node describes independently |
| Last-known catalogue, for a store outage ([ADR-026](adr/ADR-026-serving-through-a-platform-store-outage.md)) | Memory | Per node. A node that has never served a service has no memory of it and answers 503 rather than guessing |

### 1.2 The tile cache is per node, and that is the cost to plan for

`FileSystemTileCache` writes to local disk. **Two nodes mean two caches**, so a
cold pyramid is built twice — once per node — and the datastore sees double the
cold-miss load. Four nodes, four times.

This is a deliberate refusal rather than an oversight.
[ADR-029](adr/ADR-029-affinity-routing-is-not-the-default.md) §2 declined Redis
for it: tiles are large and mostly cold, which is the workload you keep on disk
rather than in memory, and a shared cache would have bought the smaller half of
the problem for a permanent dependency.

**Put a caching reverse proxy in front.** Every deployment already needs one for
TLS termination unless the server terminates it itself
([ADR-014](adr/ADR-014-tls-and-certificates.md)), and tile responses are already
shaped for it:

- `Cache-Control: public, max-age=<the layer's own lifetime>` — per layer, set by
  whoever knows how volatile the data is (D-25). **`public` only when the caller is
  anonymous and every layer in the tile is shared with everyone**; any other tile goes
  out `private`, which a shared proxy cache does not keep. Until 2026-09-15 every tile
  said `public`, private layers included — if your proxy ignores `private`, it was
  holding those tiles for other callers.
- `ETag`, strong, computed from the bytes. After expiry a revalidation costs a
  header rather than a tile.
- `X-Tile-Cache: HIT | MISS | COALESCED` — what the *origin* did, for diagnosis.

With a proxy cache in front, the fan-out across nodes stops mattering for
anything the proxy holds. Enable request collapsing if the proxy supports it
(`proxy_cache_lock` in nginx, request coalescing in Varnish): the server does
this within a node already, and the proxy is the only place it can be done
across them.

**If you cannot put a proxy in front**, the options are to accept the
duplication — bounded, and each node warms independently — or to point every
node's `Graticula:TileCachePath` at shared storage. Shared storage has not been
tested and the cache was not written for concurrent writers from several hosts;
treat it as unsupported until somebody measures it.

### 1.3 What has never been run

~~**No deployment of this server has ever had two nodes.** Everything in §1.1 is
derived from where the state is written, not from having watched it.~~ **Two nodes have now run, on one machine
over one store (ADR-012 condition 2, 2026-10-31)**: a sharing change on one was refused by the other at once, a
session signed out on one was anonymous on the other, and each node built its own tiles — and an edit on one emptied
only that node's tiles, so the other kept serving the shape from before the edit. No production deployment has had
two nodes. The
multi-node reasoning in ADR-026 — two servers over one store, where a stale value
is present and wrong rather than missing — is likewise reasoned and untested.

Before relying on any of it, run two and check at least: a sharing change on one
node taking effect on the other, a session revoked on one being refused by the
other, and the tile cache fan-out actually costing what §1.2 says it does.

**The plan for doing it properly is [ADR-012](adr/ADR-012-clustering.md)** (2026-10-22; ~~nothing of it built~~ its
phases 0–4 built and tested by 2026-11-01 — §1.4 and §1.5): an
inventory of every piece of state a second node would get wrong today — uploaded imagery, exports and the recycle
bin's files on the node's disk, Pro's publishing staging in memory, sweeps that would run once per node — and the
phases that fix it, one PostgreSQL remaining the only coordinator. Its purpose is the owner's: a second node
shares the work to raise throughput, which it does only where the node rather than PostgreSQL is the limit — measured
first (its condition 1).

---

### 1.4 A site of two nodes behind Caddy (ADR-012)

Every node is the same image with the same `Graticula:SecretKey` and the same settings — a node that differs is
refused at start and says which setting — over one platform store, and mounts one shared path as its **server
directories**; Caddy in front ends TLS and checks each node's readiness. Nodes never forward to each other.

```text
# Every node:
Graticula__ServerDirectories=/srv/graticula-shared   # one path, the same files on every node (NFS, SMB, a shared volume)
Graticula__TrustedProxies=172.18.0.0/16               # where Caddy connects from: its scheme and host are believed
Graticula__Nodes=2                                     # the connection budget's site size; the startup line says if it fits
Graticula__NodeName=node-a                             # optional; the host name and port otherwise
```

```text
gis.example.com {
    # Every node by name: with compose, each node is a service of its own (graticula-a, graticula-b).
    reverse_proxy graticula-a:8443 graticula-b:8443 {
        lb_policy round_robin
        lb_try_duration 5s                 # a request that finds a node gone is tried on the other
        health_uri /healthz/ready          # or /rest/info/healthcheck, ArcGIS's
        health_interval 5s
        transport http {
            tls_insecure_skip_verify       # the nodes' own self-signed certificates, inside the network
        }
    }
}
```

**The nodes are listed, not discovered.** `dynamic a graticula 8443` — one compose service scaled to two, found by its
name — finds both nodes and alternates between them, but **Caddy does not run the health check on upstreams found
that way** (Caddy 2.9.1 and 2.10.2, measured 2026-11-01): a node put in *Maintenance* keeps being sent requests, so
nothing drains. Adding a node therefore means adding it to this line and reloading Caddy (`caddy reload`, which drops
no connection).

**Or end TLS at Caddy alone.** With `Graticula__RequireHttps=false` on every node and no `transport` block, the hop from
Caddy to a node is plain HTTP inside the network, and the node's own certificate is never used. The nodes then learn
that the client used `https` only from `X-Forwarded-Proto`, which is why `TrustedProxies` must name Caddy's address:
a node that does not writes `http://` addresses. Each node warns at start that it serves plain HTTP — true, and
expected here, since its port must be reachable from Caddy only.

Caddy keeps `Host` and sends `X-Forwarded-Proto` and `X-Forwarded-Host`, which the nodes honour from
`Graticula:TrustedProxies` only, so every address they write is `https://gis.example.com`. **System › Machines**
lists the nodes; *Stop* or *Maintenance* makes a node answer 503 on both health paths so Caddy sends it nothing new
before it is restarted or upgraded. One node needs none of this: unset, `ServerDirectories` leaves every directory
under the state path.

**What has run.** Two nodes over one store, sharing their server directories, against tests that start real processes
(`Needs=TwoNodes`, 22 tests); and the Caddyfile above, both forms, in front of two such nodes —
[`tools/caddy-site-probe.py`](../tools/caddy-site-probe.py), run 2026-11-01 against the official `caddy:2.9-alpine`
image: requests alternate; a node in *Maintenance*, and a node killed outright, is taken out within one health interval
and put back once it answers ready, with no request failing in between; a token issued through one node is honoured by
the other; Pro's staging and an ArcGIS append upload complete with each step on a different node; `Host` reaches the
nodes unchanged, forwarded headers a client sends are replaced by Caddy's, and the same headers sent to a node from
anywhere but Caddy are ignored. Not run: Caddy reloading a changed node list under load, and a real compose network
(the probe joined Caddy to the nodes through SSH tunnels).

**Stream services hold WebSockets** ([ADR-324](adr/ADR-324-a-stream-service-is-fed-over-http.md)). A subscriber
connects to `/ws/services/hosted/{id}/StreamServer/subscribe` and stays connected; the server pings every 30 seconds.
Caddy's `reverse_proxy` passes a WebSocket upgrade through without configuration. nginx needs it said:
`proxy_http_version 1.1;`, `proxy_set_header Upgrade $http_upgrade;`, `proxy_set_header Connection "upgrade";` and a
`proxy_read_timeout` longer than 30 seconds. A subscriber may land on any node: an observation POSTed to one node
reaches subscribers on every node through the site's `NOTIFY` channel, so no sticky routing is needed. Not run: a
stream behind Caddy or nginx — the two-node relay was measured with the nodes reached directly.

### 1.5 Upgrading a site without stopping it (ADR-012 phase 4)

A site of two or more nodes is upgraded one node at a time, and serves throughout. It works because migrations are
expand and contract ([ADR-016](adr/ADR-016-packaging-deployment-upgrade.md) §4a–§5): an **expand** adds and leaves the
store's *minimum reader* alone, so the old build keeps running against the new schema; a **contract** removes, raises
the minimum reader, and is refused while any machine older than it is up.

1. In **System › Machines**, put one machine under **Maintenance**. It answers 503 on `/healthz/ready`, so Caddy stops
   sending it requests within one health interval; the requests it already has are answered.
2. Stop its server, and run the **new** build's migration against the store:

   ```text
   graticula migrate            # what it will do; says if a contract would be refused, and why
   graticula migrate --apply    # takes a backup first, then migrates, under a lock: run twice at once, it runs once
   ```

   The other machines, on the old build, keep serving: an expand does not refuse them. If the plan contains a
   **contract** and an older machine is up, `--apply` changes nothing, exits 1, and names each machine it waits for.
3. Start the new build on that machine. It comes back **still under maintenance** — the state is the site's, kept in
   the store — and warms up. Press **Start** on its row; Caddy sends it requests once it answers ready.
4. Repeat for the next machine. While builds differ, Machines says a rolling upgrade is in progress, which machines run
   which build, and which is next; `/admin/site/machines` has the same as `rollingUpgrade`.

A node never migrates on its own start (ADR-016 §4b), and a node older than the store's minimum reader refuses to serve
and says both numbers — staying up and answering 503 `store-newer` since ADR-318. A node started before the store is
migrated answers 503 `store-not-migrated` and starts serving by itself within ten seconds of `migrate --apply`. **What has run:** two nodes on the previous release's build upgraded to the next behind a
health-checking balancer under steady load, with no failed request, and the same with one build (`ARollingUpgradeTests`,
2026-11-01). Not run: an upgrade behind a real Caddy, and a contract migration in a live site.

### 1.6 A standby database, promoted when the primary is lost (ADR-319)

Every node of a site shares one PostgreSQL, and when it stops every node answers 503 together. A **standby** is a
second PostgreSQL that streams every change from the first and is **promoted automatically** when the first is lost —
ArcGIS Data Store's primary/standby pair ([ADR-319](adr/ADR-319-the-platform-store-fails-over-to-a-standby.md)). It is
off by default; nothing below applies to a server that names one database host.

**With compose:** `docker compose -f compose.yaml -f compose.standby.yaml up -d` adds `datastore-standby`, cloned from
`datastore` on first start, and points the server at both. Set `COMPOSE_FILE=compose.yaml:compose.standby.yaml` in
`.env` (`;` between the two on Windows) so every later `docker compose` command — `run --rm server migrate --apply`,
`logs`, `ps`, and an `up -d` after an upgrade — sees both files; one run with `compose.yaml` alone recreates the server
with only the first host in its connection string. Run
on Docker (ADR-319 condition 7): when the primary's container dies the standby is promoted and written to about 11 s
later, and when the old container is started again it finds the new primary, rewinds itself with `pg_rewind` and starts
as its standby — the last block of commands below, done for you. If the rewind cannot find a common point (its log says
*pg_rewind failed*), remove that container's volume and start it again: it clones the primary instead. The steps below
are what the containers automate, and they are what the tests run.

**By hand:**

```text
# On the primary: replication, and what pg_rewind needs later. Then restart it.
wal_level = replica
wal_log_hints = on            # or initdb --data-checksums
max_wal_senders = 10
hot_standby = on
# pg_hba.conf: host replication all <standby's address>/32 scram-sha-256

# On the standby's machine: clone and start. -R makes it follow the primary.
pg_basebackup -h <primary> -U <superuser> -D <data> -R -X stream -c fast
pg_ctl -D <data> start
```

Then name both hosts, the primary first, and give the server a superuser connection to promote with:

```text
Graticula__PlatformStore=Host=db-a:5432,db-b:5432;Database=gis;Username=…;Password=…;Search Path=gisserver,public
Graticula__MaintenanceStore=Host=db-a:5432,db-b:5432;Database=gis;Username=<superuser>;Password=…
Graticula__StoreFailover=automatic     # the default with two hosts; `manual` to promote only with `graticula store promote`
```

**What happens when the primary is lost.** Every node probes both hosts each second. The standby is promoted when this
node has missed the primary three times in a row, the standby's own link to the primary is down too, and **every other
node of the site** says it cannot reach the primary either. Measured on one machine with a node and a standby: **about
12 s** from killing the primary to the first write accepted on the promoted standby (condition 1). While it waits,
`/healthz/ready` answers 503 with `"state": "store-failover"` and the reason. **System › Database** shows each host's
role, the replication lag, the last failover, and whether a failover is held and why.

**When it is held.** A node that does not answer the others, a standby that still streams from the primary, or a role
that may not promote: nothing is promoted, because each of those may mean the primary is alive and somebody is still
writing to it. If you know the primary is gone, run **`graticula store promote`** on a machine of the site, with its
settings (in compose: `docker compose run --rm --no-deps server store promote`). It refuses while it can still reach
a primary — stop the primary first, as for a planned switchover. It is a command rather than a button because it is
needed when the primary is gone, and then the server cannot check anybody's session. `Graticula:StoreFailover=manual`
makes this the only way.

**When the old primary comes back** it starts read-write on its old timeline. Every node that knows the newer timeline
refuses it, and the first node to see it sets it read-only (`default_transaction_read_only`, *fenced*). Nothing is
written to it. Make it the new standby:

```text
pg_ctl -D <old> stop -m fast
pg_rewind -D <old> --source-server="host=<new primary> user=<superuser> dbname=postgres" --write-recovery-conf
pg_ctl -D <old> start          # it now streams from the new primary; the fence went with the rewind
```

There is no automatic failback: the rejoined host stays the standby until the next failover.

**What this does not protect.** Replication is asynchronous: a transaction the primary committed and had not yet sent
when it died is lost — the lag on System › Database is how much that can be. Set `synchronous_standby_names` if none
may be, and accept that the primary then stops committing while the standby is down. And it protects against the
server's own writes only: someone writing to the old primary with `psql` while it was cut off loses those writes when
it is rewound. A node set up from scratch while the old primary is back and the new one unreachable, with no other
node running, reads the newest timeline from the site's shared server directories (`Graticula:ServerDirectories`) and
fences the old primary rather than writing to it; on a site without shared directories it has nothing to read it from,
so it writes to no primary until it has reached every host the store names (D-496). **That has a price**: a node
started for the first time while the standby is down waits, refusing as `store-unreachable`, until the standby is back
— its log says so. Start the standby, or name only the primary in `Graticula:PlatformStore` until there is one. A node
that remembers an older timeline — it was stopped through a failover — and finds the primary it last wrote to
*restarted* while a host the store names does not answer waits the same way (D-564): the primary may be an old one
that crashed, was replaced, and came back. **Its price** is the same wait after a restart of the primary while the node
was down and the standby is out of reach; a restart of the node alone, or of the primary while the node ran, costs
nothing. An old primary that was cut off rather than stopped has not restarted, and that one case is still left to the
fence of a node that is running (D-564). A node stopped on purpose (`docker stop`, SIGTERM) tells the site so as it
stops, and the others take it off their witnesses as they hear it, so it no longer holds an automatic failover that
follows it (D-497); one that is running and does not answer still does.

### 1.7 Notebooks on a machine of their own (ADR-396, ADR-397)

A server on its own runs notebooks beside its maps. To keep a heavy notebook away from them, start a second machine for notebooks alone:

```text
docker compose -f compose.yaml -f compose.notebooks.yaml up -d
```

Set `COMPOSE_FILE=compose.yaml:compose.notebooks.yaml` in `.env` (`;` between the two on Windows) so that later commands see both files. It is the
server's own image with `Graticula__Role=notebooks`. It has no port, and members go on using the server's address. **System › Machines** lists both.

| In `.env` | Default | |
|---|---|---|
| `GIS_NOTEBOOKS_SESSIONS` | 3 | notebooks it runs at once |
| `GIS_NOTEBOOKS_MEMORY_EACH` | 2048 | megabytes for each |
| `GIS_NOTEBOOKS_MEMORY` | 8g | the container's ceiling: the number at once times the memory of each, and 2 GB for the server |
| `GIS_NOTEBOOKS_DIR` | `./notebooks` | where your requirements file is |

**Packages.** Notebooks have the server's packages. To add others, write them in `notebooks/requirements.txt`, one to a line, and run:

```text
docker compose run --rm --no-deps notebooks notebook-packages install /notebooks/requirements.txt
docker compose run --rm --no-deps notebooks notebook-packages list
```

Notebooks started after that have them, and nothing has to be restarted. A package that needs another version of one the server has is refused, and nothing
changes. Only wheels are installed. On a server with no internet, put the wheel files in the same folder and begin the requirements file with
`--no-index` and `--find-links /notebooks`. After an upgrade, Machines says when to run the command again.

A server on its own can have added packages too: set `Graticula__Notebooks__Packages` on it and mount a folder there that the user 64198 may write.

**On another computer.** It needs Docker and has to reach the address people open Studio at. Nothing else of the site's is given to it: no database, no secret key, no shared folder.

1. Open **System › Machines › Add a machine for notebooks**, and name it.
2. Run the command you are shown on the other computer. The code in it is good once, for an hour.

The machine appears in the list when it has joined. It opens no port; it connects to the server and stays connected. From then on notebooks run only on machines like it, and not on
the map server, also while it is down. Remove the last one and they run on the server again. A proxy in front of the server must pass WebSocket connections to
`/notebook-machines/link`; Caddy does (§1.4).

Settings go into that command as `-e` options, before the image's name:

| | Default | |
|---|---|---|
| `Graticula__Notebooks__Sessions` | 3 | notebooks it runs at once |
| `Graticula__Notebooks__MemoryMegabytes` | 2048 | megabytes for each |
| `Graticula__ServerCertificate` | from the code | the SHA-256 fingerprint of the server's certificate, where nobody signed it and it was replaced |

To add packages there, run on that computer:

```text
docker cp requirements.txt graticula-notebooks:/tmp/requirements.txt
docker exec graticula-notebooks dotnet Graticula.Host.dll notebook-packages install /tmp/requirements.txt
```

The machine keeps its key and its packages in the volume `graticula-notebooks`. To upgrade it after the server, remove the container and run the command again with the new version; the volume is kept, so it needs no new code.
`docker logs graticula-notebooks` says why one that does not appear in the list has not joined.

A machine on another computer may also be a full machine of the site (§1.4). It then needs the same store and `Graticula__SecretKey`, the same settings, `Graticula__Nodes=2`
on both, and `Graticula__ServerDirectories` naming one shared path. Give the first `Graticula__Role=server` and the second `Graticula__Role=notebooks`. Do not list the second
in Caddy's `reverse_proxy`, and keep its port closed to everybody but the site's own machines.

While no machine for notebooks is up, notebooks are refused with that reason, and scheduled ones wait.

---

## 2. Backup and restore

**Written 2026-09-09 answering [Q-48](open-questions.md), and it is owed rather
than new.** `SchemaCompatibility` and `SchemaMigrator` both tell an operator, in
their own refusal text, that *recovery is restore-from-backup* — and this manual
had never said how to take one. That is independent review 3's finding **O2**,
and it is the half of it that a document can close.

### 2.1 There is one database, and that is the whole reason this is short

The catalogue and the hosted tables are **not two stores**. The datastore's
connection is the platform store's own connection string with the search path
cleared (`Program.DatastoreConnection`), it is upserted from
`Graticula:PlatformStore` on every start, and the admin API **refuses** to change
it — a change there would work, report success and be undone by the next restart.

So a single `pg_dump` of that database is an atomic snapshot of the catalogue and
of every hosted table **at the same instant**. There is no ordering rule to get
right and no version stamp to keep in step, because there is nothing to keep in
step with. [ADR-033](adr/ADR-033-symbology.md) already reasons from this — *one
dump restores the catalogue and its cartography at the same instant* — so the
property is being relied on and is worth stating where an operator reads.

```bash
# Back up. One database, one file, one instant.
pg_dump --format=custom --file=graticula-$(date +%F).dump "$GRATICULA_DB"

# The cluster's roles, which a database dump does not carry (§2.5).
pg_dumpall --roles-only --file=graticula-roles-$(date +%F).sql

# The three things that are not in any dump (§2.5): the key that seals every
# registered credential, the serving identity, and files read in place.
cp .env graticula-env-$(date +%F)                      # holds Graticula__SecretKey
docker compose cp server:/var/lib/graticula/serving-certificate.pfx .
tar -czf graticula-geoparquet-$(date +%F).tgz geoparquet/

# Restore, into an empty database in a cluster that has the roles. Or `graticula restore`, which
# does all of this and, served as a role that is not a superuser, needs §0.3's maintenance connection.
psql --file=graticula-roles-2026-09-16.sql
pg_restore --dbname="$GRATICULA_DB" --jobs=4 --section=pre-data --section=data graticula-2026-09-16.dump
pg_restore --dbname="$GRATICULA_DB" --section=post-data graticula-2026-09-16.dump
```

**The constraints go in one pass, after the rows.** Restored with `--jobs` all at once, as a role row-level
security binds, a foreign key can be checked after its table's policy exists and is refused — *query would be
affected by row-level security policy* — and `pg_restore` reports it and goes on: measured, 54 of 70 foreign
keys missing from a restore that otherwise looked complete (D-317). `graticula restore` does the same two passes
and then counts the foreign keys, policies and triggers against the dump, refusing a restore short of any.

*(Measured on 7 GB: six minutes to dump, three to restore — §2.6.)*

### 2.2 The one rule: back up the database, never a schema

**Do not use `pg_dump -n` or `pg_restore -n` to take or restore a backup.** The
catalogue lives in one schema (`gisserver` by default) and hosted tables live in
another (`hosted`), so a schema-selective dump splits the two halves that have to
move together. Restoring one without the other produces a catalogue describing
tables that are not there, or tables no catalogue knows about.

*(`tools/rollback-rehearsal.sh` does use `pg_dump -n`, correctly: it copies the
platform schema to a second schema to rehearse a migration rollback. That is a
schema-copy tool, not a backup, and it is named here so nobody reads it as the
house pattern for one.)*

### 2.3 What a mismatch looks like, so it is recognised

**This is the part worth reading before it happens**, because the server does not
announce it. With a catalogue row whose table is missing:

| Surface | What it answers |
|---|---|
| `/healthz/ready` | **200 `ready`** — it lists layers and pings the datastore; neither touches a layer's own table |
| `/admin/health` | **`ok`**, and the layer count includes the ghost |
| `/rest/services` | lists the service normally |
| `FeatureServer/0?f=json` | **200**, with `fields` empty and no extent — a missing relation returns *no rows* from `pg_class` rather than an error, and the extent probe catches and returns null |
| `FeatureServer/0/query` | **503**, and this is the only place the truth appears |

And for a GeoParquet or DuckDB layer whose file is not where the catalogue says
it is — the restore-to-another-host case, measured 2026-09-16:

| Surface | What it answers |
|---|---|
| `/healthz/ready` | **200 `ready`** |
| `/rest/services` | lists the service normally |
| `FeatureServer/0?f=json` | **500**, with a body that says the reason is in the log because the endpoint is anonymous |
| `FeatureServer/0/query` | **500**, the same |
| The server log | The exception, at startup as well, because the thumbnail warmer draws every layer |

The 503 says it well — *the table behind this layer no longer exists. The
registration and the database have diverged; this is a catalogue problem, not a
transient one, and retrying will not help.* **But the first person to read it is a
client, not the operator who did the restore**, and every surface an operator
would check first says the server is healthy. If a layer document comes back with
an empty `fields` array after a restore, that is this.

### 2.4 What this does not cover

**Divergence is reachable without any restore**, so §2.3 is not only a
restore-gone-wrong story: a crashed import can leave a hosted table the catalogue
never learned about, an unpublish whose `DROP` fails leaves the table behind
(measured, with the datastore quiesced), and a DBA's own `DROP TABLE` reaches the
same state trivially. Nothing sweeps for either direction.

~~**No backup mechanism ships**, and that is a decision rather than an omission:
what a backup verb would do is run `pg_dump`, which the operator's own tooling,
schedule and retention policy already do better.~~ **Reversed 2026-10-17 by owner
decision — [ADR-193](adr/ADR-193-backup-and-restore-are-the-server-s-own-commands.md).**
`graticula backup` writes the whole database (`pg_dump -Fc`), the imagery and the
serving certificate, and a manifest with each part's checksum and the secret key's
fingerprint, into `Graticula:BackupPath` (default `backups` under the state
directory); `graticula restore <backup>`, with the server stopped, restores into a
new database, checks it, renames it into place and keeps the one it replaced. It
refuses a backup taken with another key and one of a newer schema before it writes
anything. `migrate --apply` takes one first unless `--no-backup`. The console's
System › Backups — `/admin/backups` underneath — takes, lists, downloads and deletes
them, and a daily schedule, off until set, keeps the number it is told to. The
server runs `pg_dump` itself, so the PostgreSQL client tools must be on its path or
named by `Graticula:PostgresTools`; the page says so before a backup is tried. **The key is not in a backup** — keep it apart,
as §2.5 says — and a backup on the server's own disk is not a disaster recovery
until it is copied elsewhere. The steps above still describe what the commands do,
and still work by hand.

**Validate and restore through the API, since 2026-11-23 —
[ADR-317](adr/ADR-317-validate-and-restore-through-the-admin-api.md).** *Validate* on a
backup's row (`POST /admin/backups/{name}/validate`) checks its manifest and every
checksum, restores it into a scratch database `<db>_validate_<time>` beside the live
one, checks the schema and the catalogue there, counts its services, layers and items,
and drops it. *Restore* (`POST /admin/backups/{name}/restore` with `{"confirm": name}`)
puts every machine of the site into maintenance — each answers 503 `restoring` to
everything but `/healthz/live` and the operation's status — restores into a new
database, migrates it when the backup is older, puts the state files in place, then
swaps the databases **by name**: the current one becomes `<db>_before_restore_<time>`
and the restored one takes its name, so the connection string never changes. A
failure at any step leaves the old database serving. Each is an operation at
`/admin/backups/operations/{id}`, recorded under `.operations/` in the backup location.
The same privileges as the command line: creating and renaming databases, through
`Graticula:MaintenanceStore` when the serving role may not.

### 2.5 A dump is not a deployment: what else has to be kept

**The database is the data and it is not the whole of what a deployment needs to
come back.** Four things live outside it, and losing any one of them turns a
restore that reported success into a server that is missing something an operator
then has to find out about from a client.

| What | Where it lives | What its loss costs |
|---|---|---|
| **The secret key** (`Graticula__SecretKey`) | Configuration — `.env`, a secret store, nowhere in the database | Every registered data source's credential is sealed with it (ADR-002 §4.7). Restored without it, the catalogue still lists each source and every one fails to open. The refusal says so in `SecretProtector.Unprotect`: *"a backup taken before a key rotation has been restored, or the wrong key was supplied at startup… every registered credential will fail the same way."* The hosted datastore is unaffected — its connection is the platform store's own — so a deployment that registers nothing loses nothing here |
| **The serving certificate** | `server-state` volume, `/var/lib/graticula/serving-certificate.pfx` (2.4 KB) | ADR-016 §3 condition 4 calls it state rather than configuration: a replacement that generates a new identity breaks every client that trusted the old one, at the moment of the restore |
| **Files read in place** | The GeoParquet folder (`Graticula__GeoParquetRoot`, mounted read-only) and any DuckDB database file | ADR-066 and ADR-067 layers hold no rows in the database. Their catalogue entries restore perfectly and answer nothing. On the showcase, two of six data sources are of this kind |
| **PostgreSQL roles** | The cluster, not the database | `pg_dump` of one database carries neither roles nor their passwords. `pg_dumpall --roles-only` is the other half, and a restore into a cluster that has no `gis` role fails on ownership before it reaches any data |

Everything else in the `server-state` volume is derivable and need not be kept:
thumbnails are redrawn (ADR-071) and the DuckDB extension cache is re-downloaded
or re-copied.

### 2.6 What was measured, and what is still owed

**This section used to say nobody had ever restored this product from a backup.
That was true until 2026-09-16, when it was done** — against the showcase, a
7,046 MB database holding 26 services, 28 layers and 102 hosted tables.

| Step | Result |
|---|---|
| `pg_dump --format=custom` | 2.7 GB in **5 m 44 s**, no errors |
| `createdb` + `pg_restore -j 4` into an empty database | **2 m 50 s**, no errors and no warnings |
| Catalogue | Identical on both sides: 26 services, 28 layers, 6 data sources, 4 principals, 3 local credentials, `platform_schema.applied_version` 50 |
| Hosted data | 102 tables and 203 indexes both sides; row counts identical for the three largest, including the attachment chunk table — so attachments survive a plain dump, and ADR-013 §4e's worry about them is size rather than fidelity |
| Fidelity | An `md5` over every row of a 25,280-row spatial table (geometry included) is the same string in both databases |

**And then a server was started against it**, on the same host, on a spare port,
with the same secret key and no state volume:

| Check | Result |
|---|---|
| Start | Came up against schema 50 with no migration and no refusal; `/healthz/ready` **200** |
| Service list | Every folder and service, as on the original |
| A hosted layer | `hosted/tr_il` answers `{"count":5433}` and returns features with geometry |
| A **registered** layer | `turkiye/tr_ref` — whose source is a registered PostGIS server, not the datastore — answers `{"count":60}`, so the sealed credential was unsealed with the key that was supplied |
| Signing in | A deliberately wrong password answers **401** *the name or password is incorrect*, from the restored credential store, rather than a 500 |
| A GeoParquet layer | **500 on the layer document and on the query**, because the files were not mounted (§2.5) — and a 500 whose body says *the reason is in the server log* |
| The log | 69 lines about the file-backed sources, thrown by the thumbnail warmer at startup |

**So a restore is not all-or-nothing, and the part that fails is the part whose
data is not in the database.** Everything the dump carried came back and served;
the layers that read a file came back as catalogue entries with nothing behind
them. That is the §2.3 story again with a different cause, and one surface worse:
a missing hosted table leaves a layer document answering 200 with no fields,
while a missing file answers 500 to the document itself.

**A new certificate was generated**, because the probe had no state volume —
§2.5's second row, seen rather than reasoned about.

**And the dump is where the cost lands.** Six minutes to take and three to
restore is a figure for 7 GB with one attachment table in it; §2.4's revisit
trigger is attachments precisely because that number grows with binaries rather
than with features.

## 3. A map ground of your own

Every map this server draws has OpenStreetMap's public tiles under it until an operator chooses otherwise.
Those tiles are run by volunteers, their usage policy says they are not for an application's default
basemap, and a server with no route to the internet cannot reach them at all
([ADR-020](adr/ADR-020-admin-console-and-service-status.md) §4c). The alternative is your own copy of the
data, served as this server's own tiles ([ADR-086](adr/ADR-086-the-operator-chooses-the-map-ground.md)).

### 3.1 From an extract to a ground

1. **Get the data.** OpenStreetMap data is ODbL: free to use, with attribution, and the obligations are yours
   as whoever imported it. A country extract from a mirror such as Geofabrik is an `.osm.pbf`; GDAL turns the
   parts you want into GeoJSON — one file per layer, since each becomes a layer:

   ```sh
   ogr2ogr -f GeoJSON roads.geojson turkey-latest.osm.pbf lines \
     -where "highway in ('motorway','trunk','primary','secondary')" -t_srs EPSG:4326
   ogr2ogr -f GeoJSON places.geojson turkey-latest.osm.pbf points \
     -where "place in ('city','town')" -t_srs EPSG:4326
   ogr2ogr -f GeoJSON boundaries.geojson turkey-latest.osm.pbf multipolygons \
     -where "boundary = 'administrative' and admin_level in ('4','6')" -t_srs EPSG:4326
   ```

   Take what a ground needs and nothing else. A whole country's buildings is a data layer, not a ground.
2. **Import and publish each file** — Studio's *New item* → *Upload a file*, which takes GeoJSON or a zipped
   shapefile; `POST /admin/hosted/import` takes a GeoPackage and a File Geodatabase too. Leave tiles on, and
   share it with everybody unless the ground is meant for one group only.
3. **Choose them** on Server → *Settings* → *Map ground*, ticking the one to draw at the bottom first — land or
   areas, then boundaries, then roads, then places — and Save.

Maps opened after that draw them; a browser whose user chose a ground in the viewer keeps theirs. ArcGIS
clients that read the portal's default basemap get the same ground.

### 3.2 What was measured

Turkey's provinces, districts, major roads, country polygon and place names — 44 MB of OSM geometry fetched
from Overpass — were imported and served as this server's tiles on 2026-08-16, 118 KB for a z6 tile of
provinces (ADR-020 §4d). That run predates the Settings card; choosing them as the ground on the showcase is
[ADR-086](adr/ADR-086-the-operator-chooses-the-map-ground.md) condition 1.

## 4. More than one organisation

One deployment can hold several organisations — a joint venture kept out of the main organisation, with
its own members, groups, content and administrator — each reached at its own host name
([ADR-204](adr/ADR-204-one-deployment-holds-several-organisations.md)). Until a second one is made nothing
about the deployment changes; the existing organisation is called `default` and keeps everything it had.

### 4.1 Before the second organisation

- **The server must connect as a role that row-level security binds** — §0.3. A superuser or a `BYPASSRLS`
  role reads every organisation's rows whatever the policies say, so the server refuses to make a second
  organisation over one, and says so.
- **Each organisation needs its host name**: a DNS record pointing at the server, and a certificate that
  covers it — or a wildcard of both. `jv1.example.com` reaches the organisation that lists it.
  **Or a wildcard DNS record and certificates issued on demand**, so a new organisation needs nothing done outside
  the console: the proxy asks `GET /healthz/certificate?domain=<host>` before it requests one, and this server answers
  `200` only for a name an organisation lists — never for any name at all, which would spend the certificate
  authority's weekly limit for the domain on whatever a stranger types. With Caddy:

  ```text
  {
      on_demand_tls {
          ask http://127.0.0.1:5601/healthz/certificate
      }
  }

  # The question, asked over plain HTTP inside the proxy: Caddy's `ask` does not skip certificate checks.
  http://127.0.0.1:5601 {
      bind 127.0.0.1
      reverse_proxy https://graticula:8443 {
          transport http {
              tls_insecure_skip_verify
          }
      }
  }

  # Every name no other site claims.
  https:// {
      tls {
          on_demand
      }
      reverse_proxy https://graticula:8443 {
          transport http {
              tls_insecure_skip_verify
          }
      }
  }
  ```

  `tls_insecure_skip_verify` is for a server with its own self-signed certificate on the same machine; drop it when
  the server presents one the proxy trusts.
- **PostgreSQL must allow more connections than its default hundred.** The server may hold 94 with one
  organisation, and each further one adds its pools' share; the datastore image starts with
  `max_connections=300` (since 2026-10-22). A PostgreSQL of your own needs the same — the server says at startup
  whether its connections fit.
- **Give the default organisation its own host names too**, if a request at an unknown host should be
  refused (`421`). While it lists none, it answers every host no other organisation claims, which keeps
  access by address working.

### 4.2 Making, changing and removing one

The system administrator — the deployment's first account, and every administrator there was before the
upgrade to schema 100 — does it from the console's Server › Organizations, or the API:

```text
POST   /admin/tenants              {"key":"jv1","name":"JV One","hosts":["jv1.example.com"],"administrator":"jv1admin"}
PUT    /admin/tenants/jv1          {"hosts":[...], "name":..., "suspended":true|false}
DELETE /admin/tenants/jv1          refused while it owns members, services, maps or groups
DELETE /admin/tenants/jv1?purge=true   removes it with everything it owns, its hosted data included
```

The answer to `POST` carries the first administrator's password, once; it must be changed at the first
sign-in at the organisation's host. A purge drops the organisation's hosted tables and views from the
datastore, and the tables waiting in its recycle bin; a table another organisation's layer also serves is
kept. It is refused while one of its registered layers keeps a history or attachments this server made in the
customer's database — switch those off first, as for removing the layer itself. Where that database is gone
for good, `&unchecked=true` lets the purge go without asking it.

### 4.3 What crosses between organisations

Only a group whose organisation's administrator marked it as admitting others
(`PUT /admin/groups/{name}/tenants`) — either **any organisation**, or **partner organisations only**.

Two organisations become partners as in ArcGIS Online's partnered collaboration
([ADR-219](adr/ADR-219-two-organisations-partner-before-their-groups-mix.md)): one's administrator invites the other
by its host name or key (`POST /admin/partnerships`), the other's accepts or declines, and either suspends, resumes
or ends it (`PUT /admin/partnerships/{id}`). Each says whether the other may find its members, which lists them when
adding members to a group. A group limited to partners takes a partner's member only while the partnership is
active; ending it removes each organisation's members from the other's groups limited to partners, and makes its
managers plain members in groups open to any organisation. At most 20 at a time.

Two **servers** collaborate too ([ADR-372](adr/ADR-372-deployments-may-collaborate.md)): Organization › Settings ›
Collaborations. The guest opens every connection, to the host's https address, so only the host needs to be reachable.
The two clocks must be within five minutes. A host on a private network address is refused unless the guest sets
`Graticula:CollaborationAllowPrivate` to `true`; `Graticula:CollaborationCertificateAuthority` names a PEM file of the
authorities it trusts beside the machine's own, for a host whose certificate a company authority signed.

An item may also be shared with **all organizations on this server**
([ADR-220](adr/ADR-220-an-item-may-be-shared-with-every-organisation.md)): every organisation's signed-in members read
it, at its own organisation's host, and nobody anonymous does. Sharing at that level takes
`sharing:shareToAllOrganizations`, which the administrator holds and a custom role may be given. So a member of any
organisation is recognised at every host — as an outsider, holding nothing there but what is shared with them — and
Studio's search, set to *All organizations*, lists what they may read elsewhere. A member of another organisation is then added to it by username, signs in
at this organisation's host, and reads what is shared into that group — nothing shared with the organisation,
and no privilege here. The member sees such groups on their own Groups page, at home, each with a link to open it
at its organisation's host (ADR-204 §5e item 17.4).

Names are each organisation's own (ADR-204 §5e items 14–16): two organisations may each have a service `Parcels`,
a group `Field crews` or a member `ayse`. Inside its own organisation a member is named bare; another
organisation's member is named `key\name` — `default\ayse` — wherever this organisation names them, as when adding
them to a group. Only the managed datastore's name is the server's.

### 4.4 What is the system's

While more than one organisation exists, backups, the server's process log, health, usage, the general settings,
the map ground, style origins and the geometry service setting answer only the system administrator. The
built-in roles are every organisation's, so nobody changes their privileges while there is more than one; each
organisation makes custom roles of its own instead (ADR-204 §5e item 18). An organisation's administrator runs its
members, custom roles, groups, content, categories, identity providers,
its own basemap gallery — and, by owner decision on 2026-10-22, its own Server: its services, publishing, data
sources, its own jobs and its own audit and request logs (ADR-204 §5e items 10–11). The managed datastore, the
Geometry service and the other system services are shown to it and are not its to stop or pause.

**The system administrator works at `/system/`** ([ADR-221](adr/ADR-221-the-system-administrator-has-a-surface-of-their-own.md)):
Organizations, the server's status and the whole server's counts, its process log, the general settings, the map
ground, the geometry service and the system services. An organisation's administrator never sees it; Server holds
only the organisation's engine, and Studio › Organization › Settings › General is where an organisation's
administrator names and describes it (`PUT /admin/organization`). On a server of one organisation `/system/` is open
to whoever administers the server.

Each organisation holds a share of the managed datastore — two thirds of its permits with two organisations, less
with more — so one organisation's heavy work queues behind its own. Each registers GeoParquet folders and DuckDB
files from its own folder, `<GeoParquetRoot>/organizations/<key>/`, which the system administrator makes. Every
organisation is a single-tenant portal to its ArcGIS clients (ADR-204 §5e item 12).

## 5. A geocoder, if you want one

**Optional, and off unless you turn it on** ([ADR-258](adr/ADR-258-an-optional-photon-adapter-behind-geocodeserver.md)).
With it, the server offers `/rest/services/Utilities/Geocode/GeocodeServer` answering `findAddressCandidates`,
`suggest`, `reverseGeocode` and `geocodeAddresses` (a table of addresses at once) from OpenStreetMap data, and the
portal names it as the organisation's locator — so Map Viewer, the Maps SDK's Search widget, ArcGIS Pro and the ArcGIS
API for Python find it without being given a URL, wherever the caller may use it. Without it there is no such service
and nothing else changes.

The engine is [Photon](https://github.com/komoot/photon), which you run beside the server: a Java 21 service with an
index built from an OpenStreetMap extract. GraphHopper publishes Photon dumps by country; importing Türkiye's took nine
minutes and 464 MB of disk, and serving it 356 MB of memory, on the showcase's VPS
([the measurement](research/photon-turkiye-2026-11-02.md)). The planet needs a machine of its own — about 95 GB of disk
and 64 GB of memory by Photon's README. Keep it on a private address; the server is its only client.

| Setting | Default | |
|---|---|---|
| `Graticula__Geocoding__PhotonUrl` | unset: no service | Photon's address, such as `http://127.0.0.1:2322/` |
| `Graticula__Geocoding__TimeoutSeconds` | 5 | How long one search may wait for Photon |
| `Graticula__Geocoding__Sharing` | `organization` | `public`, `allorganizations`, `organization` or `private` |
| `Graticula__Geocoding__Languages` | none | The languages the index was imported with, such as `tr,en`; a request's `langCode` is passed on only when it is one of them |
| `Graticula__Geocoding__MaxBatchSize` | 200 | The most addresses one `geocodeAddresses` request geocodes, 1 to 2000; the service advertises it, and clients split their tables by it. Four addresses are asked of Photon at a time |

A value the server cannot use stops it at startup with the key named. When Photon is down or slow, the operations
answer 503 with the reason and the service document keeps answering; in a batch, one address Photon fails on is that
address's unmatched row, and only a Photon that answers none of the first ones fails the batch. The service names its data's source
in `copyrightText` — *© OpenStreetMap contributors*, which OpenStreetMap's licence asks for wherever its data is shown.
House numbers are only as complete as OpenStreetMap's; places, streets and districts are good.

### Routing, if you want it

**Two ways, and the first needs nothing beside the server** ([ADR-322](adr/ADR-322-a-network-analysis-service-over-a-line-layer.md)).
A line layer of your streets — hosted or registered — is published as a network analysis service in **Studio › Content
› New item › Network analysis service**, choosing the fields that hold each street's speed or travel time, its one-way
code and its name. It answers at `/rest/services/Network/{name}/NAServer` with routes, service areas and the closest
facility, solved in the server's memory; the network is rebuilt when the layer is edited through the server, and by
*Rebuild* when its table was changed by something else (D-510). Up to 2,000,000 lines per network; 100,000 build in
about a third of a second and take about 31 MB.

**Or a [Valhalla](https://github.com/valhalla/valhalla) you run** ([ADR-323](adr/ADR-323-an-optional-valhalla-adapter-behind-naserver.md)),
over an OpenStreetMap extract, which answers the same three operations at `Utilities/Routing/NAServer`. The container
`ghcr.io/valhalla/valhalla-scripted` builds its tiles from an extract named by `tile_urls`; Monaco's took a few
minutes on the showcase's arm64 VPS. Keep it on a private address; the server is its only client.

| Setting | Default | |
|---|---|---|
| `Graticula__Routing__ValhallaUrl` | unset: no service | Valhalla's address, such as `http://127.0.0.1:8002/` |
| `Graticula__Routing__Costing` | `auto` | `auto`, `truck`, `bicycle` or `pedestrian` |
| `Graticula__Routing__TimeoutSeconds` | 10 | How long one request may wait for Valhalla |
| `Graticula__Routing__Sharing` | `organization` | `public`, `allorganizations`, `organization` or `private` |

A value the server cannot use stops it at startup with the key named; a Valhalla that is down or slow is answered
503. Either kind of service becomes the portal's route, service-area and closest-facility utility — what ArcGIS
clients read from `helperServices` — when an administrator chooses it in **System › Utility services › Routing
service**.

### Your own address points

**Nothing to turn on, and nothing to run beside it** ([ADR-326](adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md)).
A point layer of addresses — a municipality's address register, hosted or registered — becomes a locator in
**Studio › Content › New item › Locator**: choose the layer, say which field holds the house number, the street, the
unit, the mahalle, the ilçe, the il and the postal code, and name it. It answers at
`/rest/services/locators/<id>/GeocodeServer` with the same four operations, matches Turkish and English addresses
misspelt or abbreviated, scores each candidate out of 100, and is found through the portal — after Photon, in an order
`PUT /admin/settings/locators` sets — by whoever it is shared with. It starts private. House numbers are found where the
layer has a point for them; nothing is interpolated along a street.

Its index is built in memory on each node the first time it is asked, and again when a hosted layer changes: about
60 MB and 4–12 seconds for a million address points (measured). A registered layer's index is rebuilt by age.

| Setting | Default | |
|---|---|---|
| `Graticula__Locators__MaximumPoints` | 2000000 | The most points one locator is built from; a larger layer is refused with its count |
| `Graticula__Locators__RegisteredMaxAgeMinutes` | 60 | How old a registered layer's index may grow before the next request rebuilds it, for a source that has no table version to check (a view, a partitioned table, a provider other than PostGIS); a registered PostGIS table is rebuilt within about ten seconds of an edit made anywhere (D-526). `POST /content/locators/<id>/rebuild` rebuilds at once |
| `Graticula__Locators__MaxBatchSize` | 1000 | The most addresses one `geocodeAddresses` request geocodes |
| `Graticula__Locators__IdleMinutes` | 1440 | How long a locator's index nobody has asked for is kept in a node's memory before it is let go; the next request builds it again (100,000 points in about 1.5 s, measured), and its kept file under StatePath goes with it |
| `Graticula__Locators__PersistIndexes` | true | Whether each locator's built index is also written to `StatePath/locators/<id>.index` and read back after a restart while its layer is unchanged (D-525): 980,000 address points read back in 35–70 ms where building takes 5 s or more. The files hold the layer's addresses, as a backup of StatePath then does; `false` keeps them only in memory |

## 6. Signing in with a certificate (PKI)

**Optional, and off unless you turn it on** ([ADR-315](adr/ADR-315-a-member-signs-in-with-a-client-certificate.md)).
With it, people sign in with a smart card or a certificate installed in their browser, as ArcGIS Enterprise's PKI
does. Two things are set: **the transport**, here, which says how a certificate reaches the server and which
certificate authorities it believes; and **a sign-in provider**, in **Studio › Organization › Settings › Security › Sign-in**, which says which field of the
certificate names the account and what a first sign-in gets.

The settings are named here as a container's environment writes them, `Graticula__ClientCertificates__Mode`; the
server's own messages name the same setting `Graticula:ClientCertificates:Mode`, as appsettings.json nests it.

| Setting | Default | |
|---|---|---|
| `Graticula__ClientCertificates__Mode` | `Off` | `Allow`: the server asks every connection for a certificate, and one without still connects. `Require`: a connection without a certificate the authorities vouch for is refused at the handshake. Needs the server to end TLS itself (`RequireHttps` true) |
| `Graticula__ClientCertificates__Authorities` | unset | A PEM file of the certificate authorities — roots and intermediates — a client certificate must chain to. The machine's own trust store is **not** used. Read at start; authorities can also be added from the admin API without a restart (below, D-486), and with neither nobody is believed |
| `Graticula__ClientCertificates__RefreshSeconds` | `30` | How often each node reads the authorities added from the admin API, 1 to 3600 |
| `Graticula__ClientCertificates__Header` | unset | Behind a proxy that ends TLS: the header the proxy forwards the certificate in. Read **only** from an address in `Graticula__TrustedProxies` |
| `Graticula__ClientCertificates__Revocation` | `SoftFail` | `SoftFail`: a revoked certificate is refused, one whose CRL or OCSP cannot be reached is accepted and logged — the default because an air-gapped site cannot reach either (ADR-014 §7). `HardFail` refuses that one too. `Off` checks nothing |

A setting that cannot work keeps the server from serving, with the key named in every 503 it answers ([ADR-318](adr/ADR-318-a-refusing-server-stays-up-and-says-why.md)): a mode or a header without readable
authorities that could not be read; a header with `TrustedProxies` empty; a mode with `RequireHttps=false`.

**Adding a certificate authority without a restart** (D-486, ADR-014 §7 item 3). The system administrator can add
authorities beside the file's, with no file and no network, for an air-gapped site or a CA rollover:

```sh
GET    /admin/security/client-certificates/authorities                # every authority, each "source": "file" or "admin"
POST   /admin/security/client-certificates/authorities  {"pem": "-----BEGIN CERTIFICATE-----…"}
DELETE /admin/security/client-certificates/authorities/{thumbprint}  # SHA-1 thumbprint, as GET lists it
```

They are kept in the platform store, so every node of a site trusts the same list: the node that took the change at
once, the others within `RefreshSeconds`. Only certificates are taken — a PEM holding a private key is refused, and so is
a certificate whose basic constraints say it is not an authority. An authority from the file is removed by editing the
file and restarting, and the API says so rather than removing it.

Then, in **Studio › Organization › Settings › Security › Sign-in**, *Add a provider*, *Their certificate*. Choose what names the account: the common name
(CN, the default, as ArcGIS's *Subject*), the e-mail address in the certificate, or the user principal name a CAC or PIV
card carries. An account made at a first sign-in is named by its part before an `@`, with spaces as dots. The provider
appears on every sign-in page — the console's and Studio's, `/rest/login`, and the OAuth page ArcGIS Pro and the API for
Python open — only while the server is set up to receive certificates. A script asks `/rest/generateToken` with its
certificate and no name or password, and gets a token. A request that sends the certificate and no token at all is the
member's too, which is how the ArcGIS API for Python signs in: `GIS(url, cert_file="me.pem", key_file="me.key")`. That
does not hold for a request from another site's page, nor for the native administration API.

**Through the server's own TLS.** `Mode=Allow` and `Authorities`. Browsers that hold a certificate show their picker on
the first page they open; that is what asking at the handshake costs, and it keeps TLS 1.3 and HTTP/2. **A headless
browser stalls at that picker**: Chrome driven by a test or a screenshot job on a machine whose user holds client
certificates never finished loading a page from a server in `Allow` mode (measured 2026-11-23, the console suite against
the local fixture; with `Mode=Off` and the header the same suite passed). Point such jobs at a node or an address
without `Mode`, or run them as a user with no certificates.

**Behind Caddy.** Caddy checks the certificate and forwards it; the server checks it again against the same
authorities. Caddy's `header_up` **replaces** a header the client sent, which is what makes this safe: a certificate is
public, and a proxy that passed a client's own `X-Client-Cert` through would let anybody holding a copy of a member's
certificate sign in as them.

```caddyfile
gis.example.com {
	tls {
		client_auth {
			mode verify_if_given          # or require_and_verify, to admit nobody without a card
			trust_pool file /etc/caddy/client-authorities.pem
		}
	}
	reverse_proxy graticula:8080 {
		header_up X-Client-Cert {http.request.tls.client.certificate_der_base64}
	}
}
```

```sh
Graticula__RequireHttps=false                               # Caddy ends TLS
Graticula__TrustedProxies=172.18.0.0/16                     # where Caddy connects from
Graticula__ClientCertificates__Header=X-Client-Cert
Graticula__ClientCertificates__Authorities=/etc/graticula/client-authorities.pem
```

Name the site by its DNS name, as above: with `client_auth` on, Caddy answers `421 Misdirected Request` to a request
whose `Host` is not the TLS server name, and a client that reaches it by IP address sends none. When a client presents
no certificate, Caddy sends the placeholder itself, `{http.request.tls.client.certificate_der_base64}`; the server reads
that as no certificate. The nodes' own port must be reachable from Caddy only, since they believe the header from
Caddy's address.

The header may hold the certificate as base64 DER (Caddy, IIS ARR), PEM, or URL-encoded PEM (nginx's
`$ssl_client_escaped_cert`). A header from any address not in `TrustedProxies` is ignored, and the log says so.

**What was measured.** Both ways in, against real server processes with certificates made in the test
(`ACertificateSignsAMemberInTests`): a member signed in and made through the server's TLS and through a trusted proxy's
header; the same header from an untrusted address refused; another authority's, an expired and a server-only
certificate refused; each of the three fields; a revoked certificate refused, an unreachable CRL accepted under
`SoftFail` and refused under `HardFail`; `Require` refusing a handshake without a vouched certificate; and
`generateToken` with a certificate, and with a password on a server that asks for certificates. The Caddyfile above, in
Caddy 2.10.2 in front of a server, and the ArcGIS API for Python 2.4.3 with `cert_file`, were run on 2026-11-23
(ADR-315 conditions 2 and 4).

## 7. Signing in with Windows (IWA)

**Optional, and off unless you turn it on** ([ADR-316](adr/ADR-316-a-member-signs-in-with-windows.md)). With it,
people on computers signed in to an Active Directory domain open Studio, press *Sign in with Windows*, and are signed in
with no password, as with ArcGIS Enterprise's Integrated Windows Authentication. It is Kerberos: the browser sends a
ticket for this server's name.

The settings are named here as a container's environment writes them, `Graticula__Iwa__Enabled`; the server's own
messages name the same setting `Graticula:Iwa:Enabled`.

| Setting | Default | |
|---|---|---|
| `Graticula__Iwa__Enabled` | `false` | `true` turns Windows sign-in on |
| `Graticula__Iwa__Keytab` | unset | Linux only: the keytab holding the service principal's keys, such as `/run/secrets/http.keytab`. Sets `KRB5_KTNAME` when the process does not already have it |

**On Linux (the image)**, three things come from the domain's administrators:

1. **A service principal for the name people use**, `HTTP/gis.contoso.com`, on a service account — Active Directory:
   `setspn -S HTTP/gis.contoso.com CONTOSO\svc-graticula`; Samba: `samba-tool spn add HTTP/gis.contoso.com svc-graticula`.
2. **A keytab for it** — Active Directory: `ktpass -princ HTTP/gis.contoso.com@CONTOSO.COM -mapuser CONTOSO\svc-graticula
   -crypto AES256-SHA1 -ptype KRB5_NT_PRINCIPAL -pass * -out http.keytab`; Samba: `samba-tool domain exportkeytab
   http.keytab --principal=HTTP/gis.contoso.com`. Mount it read-only, readable by the server's user, and keep it as you
   keep a password.
3. **`/etc/krb5.conf`** naming the realm, mounted into the container:

```ini
[libdefaults]
	default_realm = CONTOSO.COM
	dns_lookup_kdc = true
	rdns = false
```

The image has the GSSAPI library this needs (`libgssapi-krb5-2`). It does not have NTLM for Linux, so a browser that
cannot get a Kerberos ticket — a computer outside the domain, or a name with no service principal — is not signed in.

**On Windows**, the server uses the machine's own Windows sign-in and needs no keytab; register the service principal on
the account the server runs as.

Then, in **Studio › Organization › Settings › Security › Sign-in**, *Add a provider*, *Their Windows sign-in*, named *Windows* so the button reads *Sign in
with Windows*. An account made at a first sign-in is named by the Windows account alone: `CONTOSO\jane` and
`jane@CONTOSO.COM` both become `jane`. The button appears on the sign-in pages only while `Graticula__Iwa__Enabled` is
true.

**Browsers** send a ticket only to a name they consider intranet: Edge and Chrome on Windows to the *Local intranet*
zone (Group Policy *Site to Zone Assignment List*), Firefox to the names in `network.negotiate-auth.trusted-uris`.

**Behind Caddy**, Kerberos passes through as one request and works. NTLM does not, because it authenticates a
connection and Caddy pools them.

**What was measured.** A Samba 4 Active Directory domain, a service principal and its keytab, and this server in the
released image with `Graticula__Iwa__Enabled` and `Graticula__Iwa__Keytab`: `kinit` and `curl --negotiate` signed a
domain user in and made their account (ADR-316 condition 2, [tools/iwa-probe/setup.sh](../tools/iwa-probe/setup.sh)). On
Windows, the signed-in user's own credentials sign in through SSPI (`AMemberSignsInWithWindowsTests`). Not measured: a
browser on a domain computer, and ArcGIS Pro (condition 4).
## 8. Telling ArcGIS clients that the portal signs in with OAuth

**Off unless you turn it on** (`Graticula:AdvertiseOAuth`, or `Graticula__AdvertiseOAuth=true` in a container's
environment; [ADR-076](adr/ADR-076-oauth-for-registered-apps.md) §6 and condition 3).

The OAuth 2.0 sign-in is always served: the authorization page, the code and the token exchange, with ArcGIS Pro's,
Field Maps' and the ArcGIS API for Python's client ids registered as built-in apps. What the setting changes is one
field of the portal's own document, `supportsOAuth` in `/sharing/rest/portals/self`. With it off, the field says
`false` and a client that reads it signs in by name and password through `generateToken`, which works for every
member who is not an enterprise login. With it on, the field says `true`, and a client that reads it may open the
portal's sign-in page in its own window instead.

| | Off (default) | On |
|---|---|---|
| ArcGIS Pro, sign-in through its own window | Not offered by the portal | **Not yet seen to work** (ADR-076 condition 3 is open) |
| arcpy and the ArcGIS API for Python by name and password | Works | Works (measured 2026-11-20 on dev) |
| Field Maps | Works | Works |
| Experience Builder Developer Edition | **Cannot be given a client ID**, so cannot sign in | Works (section 9, ADR-321) |

**Leave it off** until Pro's own sign-in has been tried on a non-production server with it on; dev.graticula.com
carries it on for that trial. Pro is the client this project has lost three times to a capability it advertised
before it was proved.

## 9. Experience Builder Developer Edition against this portal

Esri's Experience Builder has two forms. The one inside ArcGIS Online and ArcGIS Enterprise is part of Esri's portal
and cannot be downloaded; Graticula does not have it. The **Developer Edition** is a zip that you download from Esri
and run on your own computer with Node.js. It asks for a portal URL and a client ID, and Graticula can be that portal
([ADR-321](adr/ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md)). Measured with Developer
Edition 1.17.

Graticula does not include, distribute or change the Developer Edition. You get it from Esri, under Esri's terms.

### 9.1 What you need

- This server on **HTTPS**, at an address the builder's computer can reach. The Developer Edition itself runs on
  `https://localhost:3001/`.
- `Graticula__AdvertiseOAuth=true` in the server's environment (section 8). Without it, the portal document says
  `supportsOAuth: false`, the builder does not show its *Client ID* field, and *Sign in* does nothing. Read section 8
  before you turn it on: the same switch changes what ArcGIS Pro is offered.
- An administrator account, to register the app.
- On the builder's computer: the Node.js version that Esri's release notes give for your Developer Edition.

### 9.2 Get the Developer Edition

Download it from Esri, as Esri's
[install guide](https://developers.arcgis.com/experience-builder/guide/install-guide/) says. Unzip it to a folder of
your choice. Do not put it in a folder that this server serves.

### 9.3 Register the app in Graticula

Esri's guide says *New item › Application* in the portal. In Graticula the same registration is on the Security
settings:

1. Sign in to Studio as an administrator.
2. Open **Organization › Settings › Security**, and go to the **Apps** section (the address is `/studio/#/apps`).
3. Click **Register an app**.
4. **Name**: `Experience Builder`. People see this name on the sign-in page.
5. **Addresses it may be returned to**: `https://localhost:3001/`, with the slash at the end. If you start the
   builder on another port, use that port.
6. **App ID**: leave it empty, and Graticula makes one. Or type your own (letters, digits, `.`, `_` and `-`).
7. Click **Register**. Copy the **App ID** from the list. This is the client ID that the builder asks for.

The builder sends people back to pages below the address you registered, for example
`https://localhost:3001/jimu-core/oauth-callback.html`. Graticula accepts a page below an `https://` address that
ends in `/`, as ArcGIS portals do for the address Esri's guide gives. It does not accept a page on another host,
port or scheme.

### 9.4 Start the builder

In a terminal, in the Developer Edition's `server` folder:

```text
npm ci
npm start
```

For another port: `npm start -- --port 3000 --https_port 3001`. Then open `https://localhost:3001/` in a browser. The
builder uses its own self-signed certificate; accept it or replace it, as Esri's guide says.

### 9.5 Sign in

1. **Portal URL**: this server's address, for example `https://gis.example.org`. Use the address at which people
   reach the portal (with `/studio` only if that is how your portal is published).
2. **Client ID**: the App ID from 9.3.
3. Click **Sign in**. This server's sign-in page opens. Sign in with a Graticula account that may create content.

The builder then lists your experiences. If it says that the account *"requires an ArcGIS organization account with
a user type that includes privileges to create content"*, the server is older than ADR-321.

### 9.6 Build and publish

The builder finds your web maps and hosted layers through this portal's search (*My content*, *My groups*, *My
organization*). The *ArcGIS Online* tab is Esri's and has nothing to do with this server.

**Save** and **Publish** keep the experience on the Developer Edition's own server, in its
`server/public/apps/<number>/` folder. They do not create an item in Graticula. A Web Experience item in Graticula
comes only from Esri's hosted builder (an experience moved from ArcGIS Online or Portal), which Graticula keeps
([ADR-264](adr/ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md)).

### 9.7 Where people open a published experience

Both of these were measured:

- **From the Developer Edition's own server**: `https://localhost:3001/experience/<number>/`. Use this to try an
  experience. It works only while the builder runs, and only for people who can reach that computer.
- **From your own web server.** In the builder, open the experience, click **⋯ › Download**, and click **OK**. You get
  a zip of a static web app. Unzip it to any web server (IIS, nginx, Caddy, or other). In Graticula, register a
  second app as in 9.3, with the address where the app is served, for example `https://apps.example.org/parcels/`.
  Then put that App ID in the app's `cdn/<number>/config.json`, under `attributes`, as `"clientId"`. Esri's
  [deployment page](https://developers.arcgis.com/experience-builder/guide/experience-deployment/) describes the same
  step for an Esri portal.

### 9.8 Who can see it

The experience is not an item here, so Graticula does not share the experience itself. **The sharing of the web maps
and layers that it uses decides who sees what**:

- Web map and layers shared with **everyone**: anyone opens the experience without signing in.
- Shared with a **group** or with the organisation: a person who is not signed in is asked to sign in to this server.
  After sign-in, a member of the group sees the map. A member without access sees *"Creating map failed."*

Measured on 1.17 with a member of a group, a member outside it, and a person who was not signed in.

### 9.9 What does not work

- The builder also asks this server for `oauth2/platformSelf`, `oauth2/exchangeToken` and a user's `resources`.
  Graticula answers these with 404. In 1.17 nothing stopped because of this (ADR-321 §5.6 d, D-504).
- Only Developer Edition 1.17 was measured. A later release can ask for something new.

## 10. The weekly report to graticula.com

A server sends one request by itself: ten minutes after it first starts, and then once a week, it tells graticula.com
that it is running ([ADR-352](adr/ADR-352-a-server-tells-graticula-com-it-is-running.md)).

- **What it sends:** `POST https://graticula.com/telemetry/v1/ping` with a random id made once and kept in the platform
  store (`install_id`, one for a site of several nodes), the server's version, and `install` or `running`. Nothing else:
  no host name, no organisation, no counts, no configuration.
- **What graticula.com keeps:** the id, the version, when it was first and last seen, the country and city the
  request's address is in, the network it is in with its last part cut off (a /24; a /48 for IPv6) and the provider
  that holds that network. Never the whole address. An install not heard from for a year is deleted. The receiving
  code is in [deploy/telemetry](../deploy/telemetry/README.md).
- **Turning it off:** `GIS_TELEMETRY=off` in `.env` with compose, or `GRATICULA_TELEMETRY=off` in the server's
  environment otherwise (`false`, `0` and `no` also work). Off, the server sends nothing and makes no id. It is also off
  wherever `CI` is set, so a pipeline that runs the server is not counted.
- **Seeing which it is:** the server's log at every start says *Installation report: on* or *Installation report: off*.
- **A network that blocks it** loses nothing: a failed report is tried the next day and logged only at debug level.
- **The same switch governs announcements** ([ADR-382](adr/ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md)). Once a day the server reads
  `https://graticula.com/announcements.json`, a public file, and sends nothing about itself. Its administrators see what
  concerns their version. System › General turns off only this; `GRATICULA_ANNOUNCEMENTS_URL` names a copy of the file
  inside a closed network.

## 11. Graticula Field: the app for people in the field

### Maps and collecting

[ADR-399](adr/ADR-399-graticula-field-opens-maps-and-collects-on-them.md). There is nothing to turn on. A member who signs in to the app sees the
web maps they may open, and may add, change or delete on a map whatever the server lets them in Studio.

1. Make the web map in Map Viewer and share it with the people who are to collect on it. The layer must allow editing.
2. Give the layer a form there if its plain fields are not enough. Where a Graticula Form publishes to the layer, the app offers that form.
3. Install the app (step 4 below). The phone needs a current *Android System WebView*, and a connection to open a map. An open map goes on
   without one, and what was collected is sent when the connection is back. To open a map where there is none, the person
   takes an **area** of it first: the download button on the open map, a frame, and *Keep it on this phone*. An area holds only
   basemaps this server makes. Put a vector tile basemap of your own in the organization's basemap gallery, or the area has
   the map's features and nothing under them.

### Tasks

[ADR-401](adr/ADR-401-graticula-field-shows-a-persons-tasks.md). There is nothing to turn on here either. The app's **Tasks** shows a member the workflow steps that
wait for them, and the tasks of every map they may open that has tasks turned on.

1. Share the workflow's item, or the map, with the people who are to do the work.
2. For a map's tasks, also let them edit its layer: share the layer with a group whose members may edit its items. Studio says on the map's
   item page which assignees cannot work their tasks yet.

### Where people are

[ADR-398](adr/ADR-398-graticula-field-starts-with-location-sharing.md). Where somebody is at work is personal data. Find out what the
law requires of your organization, and tell the people concerned, before you turn this on.

1. Sign in to Studio as an administrator and open **Graticula Field** from the app launcher, at `/studio/field.html`.
2. In **Settings**, turn on *People in a view may share their location*. Set how many days positions are kept (30) and how many seconds
   lie between two of them (30). Fewer seconds use more of the phone's battery.
3. In **Views**, make a view: whose location it shows, and who sees it. An administrator who wants to see it is named there as well.
4. Install the app on each person's Android phone (Android 8 or later). There is no store entry. Build the file with a JDK 21 and the
   Android SDK:

   ```
   cd clients/android-forms
   ./gradlew :field:assembleDebug
   ```

   It is written to `field/build/outputs/apk/debug/field-debug.apk`. This build is signed with the debug key of the machine that made it,
   so the next version must be built on the same machine, or the app removed first.
5. The person opens the app, writes the server's address, signs in and presses **Start sharing**. The server needs a certificate the phone
   trusts.

Some makers' phones end an app to save battery although its notification is there. The app then says when sharing ended; except it in the
phone's battery settings. To delete one member's positions, or everyone's, use **Settings**. A database backup still holds them for as long
as the backup is kept.

## 12. Mail

[ADR-400](adr/ADR-400-members-are-told-and-the-server-sends-mail.md). Without mail everything works but for what needs it: members are told of news in
Studio and on the phone only, and an administrator hands over each first password.

1. Sign in to Studio as an administrator and open **Organization › Settings › General › E-mail**.
2. Write the mail server's name and port, and how the connection is secured: STARTTLS on port 587, or TLS on port 465. Add the user name and
   password if the server asks for them.
3. Write the address mail comes from. The mail server must allow that account to send as it, and the domain's SPF and DKIM records must
   name that server, or the mail is taken for spam.
4. Check **This site's address**. Every link in a mail begins with it, so it is the address people open Studio at, such as
   `https://maps.example.com`.
5. Press **Send** beside the test mail, read it, and save.

Members add or prove their own address in their profile. A new member can be invited by mail instead of being given a password.

Where a server holds several organizations, each has its own mail server, and one on the server's own network is refused unless
`Graticula__MailAllowPrivate=true`. The password is sealed with the key of section 2.5: a server restored without that key asks for it again.

## 13. Data quality checks

[ADR-403](adr/ADR-403-layers-are-checked-against-rules.md). There is nothing to turn on. A member who may create items writes a check under **Content ›
Data quality**, and its first run makes a hosted layer and a map for what it finds.

- **A run reads whole layers**, one check at a time on a site. Give the large ones an hour at night. 250,000 parcels were compared for overlaps in
  12 seconds on a development machine.
- **It reads with the rights of whoever saved the check last.** When that person leaves, somebody else has to open the check and save it. Its page says so.
- After a restore into another organization, or when a check arrives by a collaboration, it runs again once somebody has saved it.
- The findings layer stays when a check is deleted. Delete it as any other item.

## 14. Scheduled reports

[ADR-404](adr/ADR-404-a-report-is-made-by-the-clock-and-sent.md). There is nothing to turn on. A member who may create items writes one under **Content ›
Reports**. It is sent by mail where §12's mail server is set up; without one, members who may open it are told in Studio.

- **Outbound access.** The server fetches `https://tile.openstreetmap.org` for the ground of maps in reports and prints. Where that is blocked the maps
  have no ground, and nothing else changes.
- **Addresses outside the organization** are refused until an administrator allows them under **Organization › Settings › General**, *Sending e-mail*.
- **Mail size.** A report goes along with a mail up to 10 MB, which is about 14 MB on the wire. Where your mail server takes less, show fewer maps.
- **It is made with the rights of whoever saved it last**, like a data quality check (§13), and the same holds when that person leaves or after a restore.
- **Database.** The last twelve PDFs of each report are kept in the store and are in its backups: some hundred kilobytes each, at most 20 MB.
