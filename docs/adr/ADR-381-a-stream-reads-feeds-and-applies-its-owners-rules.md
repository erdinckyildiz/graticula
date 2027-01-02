# ADR-381 — A stream reads feeds and applies its owner's rules to what it receives

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on what is computed and kept (tested and measured) · `MEDIUM` on the figures and choices of §5.9, which are ours |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | [ADR-324](ADR-324-a-stream-service-is-fed-over-http.md) §5.10 in part: processing is offered. It also widens §5.5's `where` |
| **Superseded by** | — |

---

## 1. Context

A stream service (ADR-324) shows what somebody sends to it. ArcGIS has two products that do more with live data. GeoEvent Server is an extension
of ArcGIS Enterprise whose last release is 12.3, and Velocity is ArcGIS Online's. Both read a feed, compute on it, filter it, watch areas, tell
another system, and keep a history. Most agencies that use them have a vehicle or a sensor feed that some other company publishes at an address,
and want to know when something enters, leaves, stops or goes quiet. With ADR-324 alone they have to write and run a program for that.

## 2. Alternatives considered

### Alternative A — a graph of nodes, as GeoEvent and Velocity draw it

It can do more: branch, join streams, and send each branch elsewhere. It needs a designer, a language for the graph and a runtime for it, and its
user has to learn all three to be told that a bus left its zone.

### Alternative B — a broker and a stream processor beside the server (Kafka with Flink or similar)

It handles far more data and keeps state in windows. It is a second and a third process to run, against CLAUDE.md §6, for deployments of 100 to
1,000 services.

### Alternative C (chosen) — one ordered set of rules for each stream, applied by this server where an observation arrives

## 3. Counterarguments to the preferred option

- **The order is fixed.** A user who wants to filter first and compute on what is left cannot say so. The condition may use what was computed, and an
  observation that it leaves out does not change the track, so the result is the same for all rules here.
- **State costs a write.** Each batch of a stream that remembers its tracks takes one transaction in the platform store. §4 has the price.
- **A server that fetches addresses is a way into its network.** §5.2 has the rule, which is the one that webhooks keep, with a switch of its own.

## 4. Evidence

One `POST` to `broadcast` on this machine, Debug build, PostgreSQL on the same disk, 37 POSTs of each size, 1,000 moving tracks, 2026-12-29.
*All rules* is speed, heading, a value from a polygon layer, a computed field, a condition and three alerts:

| Observations in the POST | No rules, p50 / p95 | All rules, p50 / p95 |
|---|---|---|
| 1 | 6.6 / 8.8 ms | 8.0 / 9.8 ms |
| 100 | 9.9 / 11.9 ms | 17.4 / 21.2 ms |
| 1,000 | 37.4 / 42.2 ms | 86.3 / 101.6 ms |

The rules cost about 50 microseconds for each observation in a full batch, and 1.4 ms for one that comes alone.

## 5. Decision

### 5.1 The rules are the owner's, and are not in the service's document

A stream may have a feed, a condition, motion fields, values from places, computed fields, alerts and a history. They are kept in the table
`stream_rules`, not in the item's content, because the content is what a subscriber can read. `GET`, `PUT` and `DELETE
/content/streams/{id}/rules` are for the person who manages the item. A `PUT` names the version it was made from, and gets a 409 when somebody saved
after that. With `check` it only answers with the fields the stream would have. A field that a rule writes to and the stream does not have is
added to the stream. No rule writes to the track's name or to the observation's time.

### 5.2 A feed

- **An `https://` address is read every 10 seconds to 24 hours; a `wss://` address stays open.** The answer is JSON, GeoJSON, Esri features,
  comma-separated values, or RSS and Atom with GeoRSS or W3C positions. The format is found from the answer unless it is given. The list in a JSON
  answer is found, or named as a path. Positions come from geometries, from names such as `lon` and `lat`, or from two named values in a named
  reference.
- **It is lenient where the POST door is strict.** Nobody at a public address reads our refusals. A value that does not fit its field becomes null.
  An entry with no track or no place is left out and counted, and the stream's page says how many and why.
- **A key is sealed** with the server's secret key, sent in a named header or in the place of `{secret}` in the address or the first message, and never
  shown again. When the address moves to another server, the kept key is not sent there until it is entered again.
- **Where it may go.** HTTPS, public addresses, no redirects, 30 seconds, 10 MB; a socket's message is at most 1 MB. `Graticula:FeedsAllowPrivate`
  lets an address on the deployment's own network be read, over plain HTTP too. It is not the webhooks' switch, because a feed shows its answer
  to the person who set it, and a webhook does not.
- **One node of the site reads**, eight feeds at a time, and another takes over when it stops. What it reads goes the way that a POST goes.
- **`POST /content/streams/try-feed`** reads an address once and answers with its fields, a first entry as the stream would send it, and how many
  entries do not fit. Studio makes a new stream's fields from it.

### 5.3 The way of an observation

The rules run where the observation arrives, once for the site, before it is announced to the other nodes. In this order: motion, places,
computed fields, the condition, alerts. What passes goes to the subscribers, to the latest-per-track layer (ADR-324 §5.7) and to the history.

What is remembered of each track is a row in `stream_track`, which is read and written under a lock of the stream, so two nodes do not both say
that one bus entered. An observation older than its track's last one goes on and changes nothing. A time more than five minutes ahead of the
server's clock is taken as now. A feed without times that repeats an answer does not send it again, but it counts as heard.

### 5.4 Motion, places and computed fields

- **Speed** (km/h, mph, m/s, knots), **heading** (degrees from north) and **distance** (metres) are computed along the great circle from
  the track's last observation. A speed or a heading that the observation already has is kept.
- **A place** writes a field of the polygon that the observation is in. The polygons are held in memory for 60 seconds, from layers of at most
  20,000 polygons.
- **A computed field** is an expression in the grammar that a feature layer's `calculate` has (ADR-083), run in memory with SQL's rules for null and
  whole numbers. What cannot be computed is null.

A subscriber's `where` has the same functions and arithmetic since this decision. ADR-324 §5.5 refused them.

### 5.5 Alerts

An alert is raised when an observation meets a condition; when a track enters or leaves an area; when it has been inside an area, or outside all of them,
for some minutes; when it has stood still; and when it has not been heard from. All but the last may have a condition too. An alert is said once,
when the thing becomes true, and again only after it has been false. A number of quiet minutes keeps a track on a border from saying it over and
over.

Alerts are in the stream's page for 30 days, at most 10,000 of them. Each may also be POSTed as JSON to an address, with the signature, the
retries and the address rules of ADR-266, and be written as a row to a hosted layer.

### 5.6 History

Every observation that passes may be written as a row of its own to a hosted layer, which is then queried, styled and charted as any layer is. Rows older than a
number of days are deleted each hour, by the stream's time field.

### 5.7 Layers are used with the owner's rights

A rule reads and writes a layer as the stream's owner may at that moment, whoever sent the observation. A right that is taken away stops the
rule, and the stream's page says so. A layer or an address that fails does not hold up the observations.

### 5.8 Studio

*New stream service* offers *From an address the server reads*. The stream's page has a *Processing* panel, which says the rules in sentences and when the
feed was last read, and the latest alerts. Its dialog has a section for each part of §5.1, reads the address on demand, and makes the layer
that an alert or the history needs, with the right fields.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) The figures: 10 seconds, eight feeds, 10 MB, 20,000 entries and polygons, 20 of each rule, 30 days and 10,000 alerts. (b) The order of §5.3.
(c) A feed is lenient. (d) A separate switch for private feed addresses. (e) Rules are seen and changed by who manages the item, not by who
may send to it. (f) Quiet minutes are for each track and alert. (g) A track first heard from inside an area has not entered it: it is where it is.
(h) An observation that a rule's failure touches is still sent on.

### 5.10 What it does not do

- **No broker, TCP, UDP or serial input** (Kafka, MQTT, RabbitMQ, NMEA). A small program that reads one can POST to the stream.
- **No e-mail or SMS of its own.** A webhook can start one. Since 2027-01-02 a member who follows the stream is told of its alerts, by mail too
  ([ADR-400](ADR-400-members-are-told-and-the-server-sends-mail.md)).
- **No joins between streams, no windows over many tracks, and no big-data analytics.** Those are what a stream processor is for.
- **Only the first page of an Esri layer's query answer is read.** How long a track has been somewhere is judged when an observation of it comes.
- **Lines and polygons** are filtered, computed on and kept, but have no motion and no area alerts.

## 6. Consequences

**Positive.** A public vehicle or sensor feed is a map, an alert and a history without a program to write or a process to run.

**Negative.** The server opens connections to addresses that users name, which an operator may have to allow in a firewall. A site's streams share one
reading node, so its bandwidth is the limit.

**State.** Rules, tracks and alerts are three tables of the platform store (migration 167), each with the tenant's row-level policy, and are deleted
with the stream. Polygons are node-local and in memory. The open sockets belong to the reading node, and are opened again by the next one.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-324 (the stream, its door and its fan-out), ADR-266 (delivery and its address rules), ADR-083 (the grammar), ADR-002 §4.7 (sealed secrets).

## 9. Revisit triggers

- A stream needs two branches with different rules, or a value from another stream.
- An agency's feed is only on a broker.
- The reading node cannot keep up with a site's feeds.

## 10. Conditions

1. **Tested.** The formats, the rules, the store and two nodes have tests. *(**DISCHARGED 2026-12-29**: `AStreamProcessesWhatItReceivesTests` in
   Graticula.Host.Tests, `AStreamServiceIsFedAndSubscribedTests` in Graticula.Conformance.Tests and `stream-rules-core.test.js`.)*
2. **Measured.** What the rules cost a POST. *(**DISCHARGED 2026-12-29**: §4.)*
3. **Reviewed.** The Processing dialog, its panel and the new stream form pass the interface review (ADR-034).
   **DISCHARGED 2026-12-29.** One round: none critical, 6 major, 9 minor, all fifteen repaired and measured again in
   English at 1440, Turkish at 390 and Arabic at 1440. What changed in behaviour: a refusal names the rule and the field
   it is about (`part`, `row`, `field` beside the message) and the form marks it; a save that somebody else's save came
   before offers both ways on; a kept secret can be removed; a new layer is made by Save and not before it; a delivery
   that fails is said once for its alert.
4. **Real feeds.** A public feed over HTTPS and one over WSS run for a day on a deployed server without a gap that is ours.
   **DISCHARGED 2027-01-01.** On the showcase, v2.0.25, from 2026-12-31 05:37 to 2027-01-01 05:45 UTC (24.1 hours): the
   Boston subway's vehicle positions, polled over HTTPS, and the European seismic centre's WebSocket. A separate process
   read both sources itself and subscribed to both streams.
   *WSS:* 733 distinct messages at the source, 731 on the stream. The other two are old messages that the source sent
   again. The stream had delivered both the day before, and an observation from a feed that is no newer than its track's
   last one is not sent again (`StreamEngine`).
   *HTTPS:* 77,705 positions seen at the source. For each of them the stream delivered that position or a newer one of the
   same vehicle, 95 % within 11.2 seconds of the observer and 99 % within 14.0. Two readers that poll at different moments
   do not see all of the same short-lived positions: 125 that the observer saw were followed by nothing on the stream for
   more than 25 seconds, and 263 that the stream had were followed by nothing at the observer for as long. No vehicle went
   back in time. The longest silence, 25 minutes in the night, is the same at the source.
   The observer itself connected again twice, when its token was renewed.
