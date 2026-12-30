# ADR-394 — What a service reads is said from the catalogue

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` on the answers, which are a reading of what the catalogue holds · `MEDIUM` on §5.6 |
| **Decided** | 2026-12-30, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.6 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A database is to be moved, or its password changed, and somebody asks which services will stop. The other way round, a
service is to be moved and somebody asks what it needs. ArcGIS Enterprise 12.2 answers both: with the task
`GetServiceDatastoreInfo`, a `datastores` resource under every service, a file of every service's data stores, and a `find`
that says whether a described connection is registered already. This server knew all of it, because every layer names its
source and table, and said it in no document. The console showed a number of layers beside each source.

## 2. Alternatives considered

### Alternative A — build and keep a file, as ArcGIS does

**For.** It is what the documentation describes: `buildDatastoreRelationships` for one service, `generate` for all.
**Against.** Here a service's sources are columns of the catalogue. A kept file is a copy that can be behind, and it would need
a job to renew it and a sentence to say how old it is.

### Alternative B (chosen) — read the catalogue when asked

**For.** Never behind; nothing to store, migrate or build. **Against.** Every question reads the listing. That listing is in
memory already (ADR-026), and a site has 100 to 1,000 services.

## 3. Counterarguments to the preferred option

`buildDatastoreRelationships` and `generate` answer *success* and do nothing. A client that watches for a job id gets none.
The alternative is to refuse them, and then a script written against 12.2 stops at the step before the answer it wants.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The task's parameters and the shape of its result | `serviceName`, `serviceType`, `serviceFolder`, `options`; `datastores`, `datasets`, `layers` | [Get Service Datastore Info](https://developers.arcgis.com/rest/services-reference/enterprise/get-service-datastore-info/) |
| The service's resource | `datastores[id, path, type, purpose]`, `datasets[id, datasetName, datasetType, datastoreID, byRef]`, `layers[id, name, type, datasetIDs]` | [Data stores](https://developers.arcgis.com/rest/enterprise-administration/server/data-stores/) |
| `find` answers `matches[itemId, matchType]`, `exact` or `partial` | the portal's and the server's pages | [Search Datastore](https://developers.arcgis.com/rest/users-groups-and-items/find-datastore/), [Find](https://developers.arcgis.com/rest/enterprise-administration/server/find-datastore/) |
| The doors answer whoever manages a service, and refuse a member who does not own it and somebody signed out | asked of a running server as each of them, and as a publisher, 2026-12-30 | `ServiceSourcesTests` holds the matching |

No ArcGIS client has been seen to call them.

## 5. Decision

1. **A service's data stores, datasets and layers are worked out from the catalogue when they are asked for**, and stored
   nowhere. A joined view's layer reads two datasets. An image service reads its file, said by name.
2. **`GetServiceDatastoreInfo` is answered** at `/rest/services/System/PublishingTools/GPServer` for a `MapServer`, and for a
   `FeatureServer` and an `ImageServer` as well. There is no work to keep, so the job is done when it is submitted, its id is
   the service's own, and its result is read, and the reader's right checked, when it is asked for.
3. **The Administrator API's doors are answered** under `/arcgis/admin`: a service's `datastores` and
   `buildDatastoreRelationships`, `services/serviceDatastoreRelationships` with `generate` and `download`, and `data/find`.
4. **`find` compares places.** The same database and user is `exact`; the same database as another user is `partial`. So is a
   folder above or below a registered one. The address Pro uses for a database (ADR-299 §5c) counts as its address.
5. **No connection is said.** A source is named by its path in the data-items listing.
6. ~~`INFERRED`~~ Confirmed by the owner 2026-12-30:
   - (a) What a service reads is said to its owner and to an administrator, and is *no such service* to anybody else.
   - (b) Hosted data is listed too, with `byRef: false` and purpose `managed`: here it lies in a database with a name.
   - (c) `datasetID` and `byRef` of a layer, which 12.2 calls deprecated, are always said, whatever `keepDeprecatedProperties` asks.
   - (d) `itemId` in a match is the source's own id. No *Data Store* item exists here.
   - (e) On the Data sources page the number of layers opens the services that read the source, and an administrator can
     download the file of all of them. A service somebody else owns is counted and not named.

## 6. Consequences

**Positive.** *Which services stop if this database stops* has an answer with names.

**Negative.** §3's.

**State.** None: nothing is stored.

## 7. Assumptions this decision rests on

None beyond §4.

## 8. Dependencies

ADR-026 (the listing in memory), ADR-261 (the Administrator API's doors), ADR-299 (the data-items listing and Pro's address).

## 9. Revisit triggers

- A client is seen to wait for the `jobid` of `generate` or of `buildDatastoreRelationships`.

## 10. Conditions

None.

## 11. Dissent

None recorded.
