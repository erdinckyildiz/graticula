# ADR-352 — A server tells graticula.com that it is running

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-14, by owner decision |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

On 2026-12-14 the owner asked to know how many Graticula servers are installed and running, and where in the world:
*"docker'ın çalıştırıldığı ilk seferde benim server'da bir yere bilgi gönderebilir mi? sadece kurulum yapıldığı yerin ip
adresi olabilir. gelen ip adresi de onun dünya üzerinde nerede kurulduğunu göstersin sadece o kadar."*

Graticula is given away as a container image and a source tree. Until now nothing told the project whether anybody ran
it. A server sends nothing anywhere by itself: no update check, no crash report, no usage counter.

Two things make this a decision rather than a feature. The people who install a GIS server are mostly organizations,
and an organization's administrator who finds a server reporting home without saying so stops trusting the rest of it.
And an IP address is personal data under the GDPR, so what reaches graticula.com, and what is kept there, has to be
the least that answers the owner's question.

## 2. Alternatives considered

1. **Count image pulls on the registry.** No code, nothing sent by the server. Rejected: a pull is not an install (CI
   pulls on every run, a server pulls on every upgrade) and the registry does not say where.
2. **Off by default, an administrator turns it on.** Rejected by the owner (offered with the trade-off): almost nobody
   turns it on, so the count would be close to nothing.
3. **On by default, said where an administrator looks, and turned off with one setting (chosen).** Offered as the
   recommendation and chosen, with a weekly report as well as the first one.

## 3. Counterarguments to the preferred option

- **Opt-out is still sending without being asked.** It is answered by saying it in the three places an administrator
  reads before and while running the server (README, docs/deployment.md, the server's own log at every start), and by
  sending nothing that identifies the organization: no host name, no organization name, no counts, no configuration.
  The receiving side is in this repository (`deploy/telemetry/`), so anyone can read what is kept.
- **A firewalled or air-gapped server is never counted.** True, and accepted: the count is a lower bound, and the
  page that shows it says so.
- **It reverses Q-15's air-gap item "telemetry is none"**, which `tools/registers-check.py` had held since 2026-08-24:
  until now every outbound connection in `src/` was to something an operator configured. This is the first that is
  not. An air-gapped server still works — the report fails and nothing else changes — but a network that alarms on
  blocked egress would see one attempt a day until a report succeeds. So Q-15's checklist now says an air-gapped
  deployment sets `GRATICULA_TELEMETRY=off`, the check names this file as its one unconfigured exception, and the
  owner is told of the reversal rather than finding it.

## 4. Evidence

None yet beyond the tests named in §5; the condition below asks for the first week's numbers to be looked at.

## 5. Decision

1. **What is sent.** `POST https://graticula.com/telemetry/v1/ping` with JSON `{"id", "version", "event"}`:
   - `id` is a random identifier the server makes once and keeps in the platform store (`install_id`, a server-wide
     setting shared by every node of a site), so that a restart is not a new install and a site of several nodes is one;
   - `version` is the server's version;
   - `event` is `install` the first time and `running` after that.

   Nothing else goes. The address the request comes from is what tells the receiver where the server is.
2. **When.** Ten minutes after the server starts, and then once every seven days, by whichever node leads the site's
   singletons (ADR-012). The ten minutes keep a server that is started and stopped at once out of the count: the test
   suites, a `docker run` to try a flag. The last report's time is kept in the store (`install_reported`), so a server
   restarted daily still reports weekly. A failed report is tried at the next start or the next day, never in a loop,
   and is logged only at debug level: it must never be the thing an administrator sees go wrong.
3. **Turned off** by `GRATICULA_TELEMETRY=off` (also `false`, `0`, `no`), read from the environment or configuration.
   It is also off when `CI` is set (GitHub Actions and most CI systems set it), so a pipeline that runs the server is
   not counted. Off means no request at all, and the id is not made.
4. **Said.** Every start logs one line at information level: either *"Installation report: on. Once a week this server
   sends a random id and its version to graticula.com; GRATICULA_TELEMETRY=off turns it off (ADR-352)."* or
   *"Installation report: off."* README's run section and docs/deployment.md say the same.
5. **Received** by a small service in `deploy/telemetry/`, run beside the site on the project's VPS behind
   graticula.com's own web server. It looks the address up in a geolocation database on the same machine (DB-IP's
   free city database, so the address is not sent on to anybody), keeps **the country, the city and its coordinates**
   with the id, the version and the first and last time seen, and **does not store the address**, not even in its log.
   A page for the owner only shows the installs on a map, how many reported in the last two weeks, and the versions.
6. **Confirmed by the owner 2026-12-14 (*"İkisi de doğru"*; recorded first as INFERRED):** the owner's own servers (the showcase, dev, local fixtures) are not
   counted: each runs with `GRATICULA_TELEMETRY=off`. The map page is private to the owner (basic authentication), not
   published on the site.
7. **Amended 2026-12-14 by owner decision — a network and a provider, not only a place.** The owner read the first
   page and said a map was not what they had pictured: *"kaç client, hangi ipler vs gibi bir sayfa hayal etmiştim ben"*.
   Asked whether to keep whole addresses, the network with its last part cut off and the provider, or the provider
   alone, they chose the second; asked whether "client" meant installs or counts sent from each server (members,
   services), they chose installs, so **what a server sends is unchanged** and no release is needed for it. The
   receiver now also keeps, per install:
   - **the network** the address is in with its last part cut off — a /24 for IPv4 (`85.105.12.0/24`), a /48 for
     IPv6 — which says whose network it came from without pointing at one machine. The whole address is still not
     stored and still not logged; item 5's *"does not store the address"* holds for the address and no longer for
     everything derived from it, which is why this item exists rather than an edit to that one;
   - **the provider** that holds the network and its AS number, from DB-IP's free ASN database on the same machine, so
     a university, a municipality and a cloud host can be told apart;
   - and the page lists **every install as a row** (place, network, provider, version, first and last seen, reports,
     whether it reported in the last two weeks) under the map, with tallies by version, provider and country.

   A cut-off network is still personal data in some readings of the GDPR, so it now has a limit: **an install not seen
   for a year is deleted** with everything kept about it. Servers that reported before this change keep their place
   and gain a network at their next weekly report.

## Conditions

1. A week after the first release that carries it, the owner reads the page and the count is checked against what is
   known (the project's own servers are absent, a known outside install is present).
2. The receiver's database is backed up with the site, or its loss is accepted in writing.
   **DISCHARGED 2026-12-31.** The receiver copies its own database at the first report of each day, by SQLite's online
   copy, to `backups/` beside it, and keeps fourteen (`deploy/telemetry/app.py`). It runs on the VPS, and its first copy
   held the same installs as the database. The same step now deletes the installs a year silent; until then that happened
   only when somebody opened the map. **What this does not cover:** the copies are on the same disk. A lost machine loses
   the first-seen dates and the installs that had stopped; every server still running is back within a week of its next
   report.

## 6. Consequences

- **State.** Two server-wide settings in the platform store, `install_id` and `install_reported`, shared by every node;
  nothing at runtime. On graticula.com, one SQLite file of installs (networks cut to a /24 or /48, never a whole address; §5.7).
- *(Added 2026-12-29: under the same switch it also reads one public file there once a day, and sends nothing with it —
  [ADR-382](ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md) §5.3.)*
- A server now makes one outbound HTTPS request a week to graticula.com unless told not to. An egress-filtering network
  sees it; a blocked request changes nothing else.
- The image's documentation has to keep saying so for as long as it is true.

## 7. Assumptions this decision rests on

- That a city-level location from the address is what the owner wants; a server behind a cloud provider shows the
  provider's data centre, which is where it runs.

## 8. Dependencies

- ADR-012 (site singletons), the platform store's settings.

## 9. Revisit triggers

- An organization asking for it to be off in the image by default, or a regulator's view that opt-out is not enough.
- graticula.com changing hands or address: the receiver's address is a setting (`GRATICULA_TELEMETRY_URL`), but the
  default is compiled in.

## 10. Dissent

The trade-off between counting accurately and sending without being asked was put to the owner and the owner chose
counting; recorded here so that it is visible as a choice.
