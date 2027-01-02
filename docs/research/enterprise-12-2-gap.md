# Graticula against ArcGIS Enterprise 12.2

**Status:** written 2026-11-21, against v1.0.527 (`2ad90825`). This is a plan input, not a decision.
**Asked by:** the owner, 2026-11-21: *"enterprise 12.2 ile aramızdaki farklar neler. Onları da plana alabilir miyiz?"*
(what separates us from Enterprise 12.2, and can we put it in the plan).
**Answered by owner decision the same day:** band 1 is built now, band 2 goes into the plan, and band 3 is recorded
here and stays out.

ArcGIS Enterprise 12.2 was released in November 2026. ADR-181 makes this server report `currentVersion` 12.1, and
that ADR called 12.1 the current release when it was written. That is no longer true.

## Sources

The list of what is new in 12.2 is taken from Esri's public pages only:

- [What's new in ArcGIS Enterprise 12.2](https://doc.esri.com/en/arcgis-enterprise/latest/introduction/what-s-new-in-arcgis-enterprise.html)
- [Deprecations and retirements](https://doc.esri.com/en/arcgis-enterprise/latest/introduction/deprecations-and-retirements.html)
- [REST services: what's new](https://developers.arcgis.com/rest/services-reference/enterprise/whats-new/)
- [Server administration: what's new](https://developers.arcgis.com/rest/enterprise-administration/server/whatsnew/)
- [Portal administration: what's new](https://developers.arcgis.com/rest/enterprise-administration/portal/portal-admin-whats-new/)
- [Users, groups and items: what's new](https://developers.arcgis.com/rest/users-groups-and-items/whats-new-in-users-groups-and-items/)

Two limits on these sources:

- Esri's 12.2 announcement blog posts refused automated reads (403), so their content is not covered.
- **None of the pages states the `currentVersion` a 12.2 server reports**, so it has to be read from a live 12.2
  server before ADR-181 is amended. No number is assumed here.

The comparison was made by reading code, not by running clients. Each row cites the file or ADR. Where a row says
*not verified*, the cell is a reading of the source rather than a measurement.

## Verdict

Graticula covers this kind of installation: an ArcGIS Server and Portal shop that keeps its own PostGIS and edits
without versioning, and that works with hosted feature layers, Field Maps, publishing from Pro, and web maps and
scenes. Its feature, vector tile, map, image, scene, geometry and print surfaces exist, and so does the portal's item,
group, role and sharing model.

Three kinds of shop are stopped on the first day:

- ~~shops that use a utility network, branch versioning or an enterprise geodatabase (SDE)~~ (a hosted utility network since 2026-12-28, ADR-370; hosted branch versions since 2026-12-27, ADR-369; a geodatabase read as it stands since 2026-12-30, ADR-389);
- shops that license Pro through the portal;
- shops that host Dashboards or Experience Builder apps in the portal.

Graticula has none of these, and two of them are out of scope by decision (ADR-205 and ADR-285).

Of the new 12.2 feature service parameters, almost none are served today. Two answers were worse than absent, and
both were confirmed in code on 2026-11-21:

- **queryAttachments ignored `returnCountOnly`** and returned the full list where a count was asked for
  (`AttachmentEndpoints.cs`, no reference to the parameter).
- **`gdbVersion` sat in the accepted-and-ignored map** (`FeatureServerQueryParameters.cs:165`), while the comment at
  line 80 of the same file said it was refused. A request for a named version got the default version's answer
  without being told so.

Both are band 1.

## A. What is new in 12.2, item by item

| 12.2 item | Graticula | Evidence |
|---|---|---|
| Service-level `FeatureServer/append`, with a `layers` array in the response | ~~Missing~~ **Have since 2026-11-21**; no ArcGIS client has been seen to call it | [ADR-310](../adr/ADR-310-append-on-the-service-registered-layers-and-addresses.md) |
| Hosted `supportedAppendFormats` includes `geojson` | Have | `FeatureServerMetadataWriter.cs:1183` |
| Append points from addresses in CSV or Excel | ~~Missing~~ **Have since 2026-11-21**, where a geocoder is set; tested against a stand-in for one | [ADR-310](../adr/ADR-310-append-on-the-service-registered-layers-and-addresses.md) |
| Append to a reference (registered) layer, including Excel, shapefile and JSONL | ~~Missing~~ **Have since 2026-11-21** | [ADR-310](../adr/ADR-310-append-on-the-service-registered-layers-and-addresses.md) |
| `catalogID` of relationships in a replica's mobile geodatabase | Missing (not verified) | Not found in `Graticula.Offline.Sqlite` |
| Extract Changes with `layerQueries` and `geometry` | ~~Missing~~ **Have, since 2026-11-22 ([ADR-311](../adr/ADR-311-extract-changes-on-hosted-layers-that-keep-history.md))** on a hosted service with `ChangeTracking` on; a point or line `geometry` is refused (D-469) | ~~`extractChanges` is served only for 3D meshes (`AdminEndpoints.Meshes.cs:81`)~~ `OfflineReplicaEndpoints.ExtractChanges.cs` |
| queryAttachments `returnCountOnly` | ~~**Wrong answer**~~ **Have since 2026-11-21** | [ADR-309](../adr/ADR-309-the-12-2-query-gaps-are-closed-where-the-public-reference-says-how.md) |
| `queryBins` and `lodBin` | ~~Missing~~ **`queryBins` since 2026-11-21**; `lodBin` is refused by name, because no public page defines it | [ADR-309](../adr/ADR-309-the-12-2-query-gaps-are-closed-where-the-public-reference-says-how.md), D-460 |
| Layer query `outDistance` | **Refused by name (400)**: no public page defines it | [ADR-309](../adr/ADR-309-the-12-2-query-gaps-are-closed-where-the-public-reference-says-how.md), D-460 |
| Extract on joined hosted views | Built 2026-12-27 | Join views (ADR-368); their data is exported as any layer's is |
| Contingent values and field groups | Have, since 2026-11-22 ([ADR-312](../adr/ADR-312-a-hosted-layer-keeps-and-serves-contingent-values.md)) | Stored on a hosted layer, served by `contingentValues` and `queryContingentValues`, written from Studio and `addToDefinition`; not enforced by `applyEdits`, as in ArcGIS. Since 2026-12-10 also carried by an offline replica (D-472; not yet for a layer with subtypes, D-600) and brought in by a Pro publish or a geodatabase upload (D-473; D-601 open), and changed in place by `updateDefinition` and `deleteFromDefinition` (D-475). grapy has them too (ADR-235). Since 2026-11-23 also `f=pbf`, the format Field Maps asks for, in an encoding observed on ArcGIS Online ([ADR-314](../adr/ADR-314-contingent-values-are-served-as-observed.md)) |
| OGC API Features from a hosted layer | Have | ADR-042, ADR-162 |
| Shared templates kept on publish | Partly (not verified) | `templates` in the layer document (ADR-065). Not tried from Pro |
| `GetServiceDatastoreInfo` | ~~Missing~~ **2026-12-30:** answered from the catalogue | [ADR-394](../adr/ADR-394-what-a-service-reads-is-said-from-the-catalogue.md) |
| Extract By Mask, Solar Radiation (raster analysis) | Built 2026-12-29 | ADR-376, with 87 more tasks of the raster analysis service |
| EightyTwentyAnalysis | Built 2026-12-29 | ADR-376, with 22 more tasks of the spatial analysis service. `EnrichLayer` and `CreateThresholdAreas` need Esri's demographic data |
| Utility and trace network changes | ~~Not applicable~~ see the service in B | [ADR-370](../adr/ADR-370-a-hosted-service-may-be-a-utility-network.md) |
| Linear referencing: Append Calibration Points | ~~Missing on the server~~ **2026-12-29:** with the whole `LRServer` ([ADR-378](../adr/ADR-378-a-hosted-service-may-be-a-linear-referencing-system.md)) | A hosted service may be a linear referencing system |
| Data store Find, service–data store relationships | ~~Missing~~ **2026-12-30:** both `find`s, a service's `datastores`, and the file of all of them | [ADR-394](../adr/ADR-394-what-a-service-reads-is-said-from-the-catalogue.md) |
| Custom raster functions | ~~Missing~~ **2026-12-30:** a Python raster function is registered by zip and named in a `renderingRule`, a chain or `GenerateRaster` ([ADR-395](../adr/ADR-395-a-registered-python-function-is-a-raster-function.md)); numpy only, no multidimensional input | ~~Fixed list of raster functions~~ `src/Graticula.Host/RasterFunctions` |
| MCP endpoints | ~~Out of scope~~ **Have since 2026-12-11** | [ADR-341](../adr/ADR-341-an-ai-client-reaches-graticula-over-mcp.md) |
| Portal Announcements | **Have since 2026-12-29** | [ADR-382](../adr/ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md): the project's announcements at `/portaladmin/system/announcements`, and the organization's banner and access notices at `portals/{id}/settings` |
| Disaster recovery endpoints (backup stores, restore, validate) | ~~Partly~~ **Have since 2026-11-23**: validate and restore too, by this server's own routes and not ArcGIS's `disasterrecovery` ones | [ADR-317](../adr/ADR-317-validate-and-restore-through-the-admin-api.md) |
| Scheduled tasks (`CreateEnterpriseBackup`, filters) | Partly | Scheduled backups and map area refresh. No portal `tasks` API |
| Collaboration workspaces | Built 2026-12-28 | Between Graticula deployments (ADR-372). Not with a portal of ArcGIS, whose exchange is not published. Organisations of one deployment partner (ADR-219) |
| Export Group Content | Built 2026-12-29 | `export`, `import` and `importPreview` with ArcGIS's parameters; the package is Graticula's own form, because Esri does not publish the inside of its own (ADR-383) |
| Map Viewer: forms (basic, choice, attachment elements) | Built 2026-11-22 | The viewer's Forms tool writes `formInfo` and Studio's editor applies it (ADR-313). Graticula's own XLSForm forms are separate (ADR-287) |
| Map Viewer: symbol layer order and lock, move-along-line animation | Built | ADR-373 |
| Map Viewer: oriented imagery | Built | ADR-374 |
| Map Viewer: time series | Partly | Time slider (ADR-132) |
| Scene Viewer: Gaussian splats with profile and line of sight | Have | `scene.js` (ADR-272, ADR-278) |
| Scene Viewer: glow, Location tool, welcome screen, obscured markers, oriented imagery | Built | ADR-375 |
| Workforce retired, in favour of Field Maps Tasks | Have (Tasks) | ADR-286 |
| Location sharing and track views | Have, in Graticula's own app, since 2027-01-01 | ADR-398. ArcGIS's location tracking service, which Field Maps and QuickCapture write to, is not served: those apps do not share a location here |
| Data Reviewer: rules for data, what breaks them, and its correction | Have, since 2027-01-02, in our own form | [ADR-403](../adr/ADR-403-layers-are-checked-against-rules.md): eighteen kinds of rule, run by hand or by the clock, each fault a task of a map. Pro's reviewer rules and the reviewer REST interface are not answered; a geodatabase topology is not there |
| Reports of layers and maps on a schedule (ArcGIS has Pro reports and notebooks for it) | Have, since 2027-01-02, in our own form | [ADR-404](../adr/ADR-404-a-report-is-made-by-the-clock-and-sent.md): a PDF by the clock, sent by mail. Pro's report files (`.rptx`) are not read |
| E-mail settings, invitations and password reset by mail | Have, since 2027-01-02 | [ADR-400](../adr/ADR-400-members-are-told-and-the-server-sends-mail.md). Set in Studio, not through `portals/self/emailSettings`; `community/users/{name}/notifications` is not answered |
| Collecting on a web map in the field | Have, in ArcGIS Field Maps and, since 2027-01-01, in Graticula's own app | ADR-286, ADR-288, ADR-399, ADR-401, ADR-402. Since 2027-01-02 tasks are in Graticula Field too, with the steps of workflows, and so are offline areas that the person frames. Areas prepared at the desk are in Field Maps alone |
| AI settings and privileges, Reality Server, Google Photorealistic 3D, cloud data store, Mission, GeoEvent, Illustrator | Not applicable | Esri products or Esri contracts |

## B. Standing gaps against Enterprise 12.2 as a whole

| Area | Graticula | Where it is recorded |
|---|---|---|
| Utility and trace network service | ~~Missing (grapy has a local model, ADR-231)~~ **2026-12-28:** a hosted service may be one ([ADR-370](../adr/ADR-370-a-hosted-service-may-be-a-utility-network.md)) | ADR-370 §5.9 says what it does not do |
| Branch versioning | ~~Missing. Non-default `gdbVersion` was ignored until band 1~~ **2026-12-27:** hosted services keep branch versions behind a `VersionManagementServer` ([ADR-369](../adr/ADR-369-a-hosted-service-keeps-branch-versions.md)); a registered table does not | Q-41 open for registered tables; ADR-205; ADR-217 refuses versioned classes |
| Parcel fabric service | ~~Missing (grapy, ADR-250)~~ **2026-12-28:** a hosted service may be one ([ADR-371](../adr/ADR-371-a-hosted-service-may-be-a-parcel-fabric.md)) | ADR-371 §5.10 says what it does not do |
| SDE and ST_GEOMETRY | ~~Missing~~ **2026-12-30:** read, not edited; not yet tried against a geodatabase that ArcGIS made | [ADR-389](../adr/ADR-389-a-geodatabase-class-is-read-as-it-stands-now.md) |
| Raster analytics | ~~Missing~~ **2026-12-08:** `GenerateRaster` writes a raster function chain's result as a new hosted image service ([ADR-325](../adr/ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md)); no mosaic inputs, no distributed processing | ~~Out of scope, ADR-281~~ ADR-281 §5.4 reopened by ADR-325 |
| Own locator from customer address data | ~~Missing (Photon/OSM only, ADR-258)~~ **2026-12-08:** a point layer becomes a `GeocodeServer` ([ADR-326](../adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md)). **2026-12-29:** a layer of street lines with number ranges, alone or beside the points, and intersections ([ADR-380](../adr/ADR-380-a-locator-finds-numbers-along-streets.md)) | ~~Out of scope, v1-scope §3d, Q-84~~ Both reopened by ADR-326 |
| Network analysis service | ~~Missing (algorithms in grapy, ADR-239)~~ **2026-12-08:** route, service area and closest facility over a line layer, solved here ([ADR-322](../adr/ADR-322-a-network-analysis-service-over-a-line-layer.md)); optionally from a Valhalla the operator runs ([ADR-323](../adr/ADR-323-an-optional-valhalla-adapter-behind-naserver.md)) | Decided 2026-12-08 |
| Stream services | ~~Missing~~ **2026-12-08:** a `StreamServer` fed over HTTP and pushed over WebSockets, across a site's nodes ([ADR-324](../adr/ADR-324-a-stream-service-is-fed-over-http.md)). **2026-12-29:** feeds, computed fields, filters, alerts and a history for each stream ([ADR-381](../adr/ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md)); no brokers and no joins between streams | Decided 2026-12-08. GeoEvent is deprecated (last release 12.3) |
| Notebooks | ~~Missing~~ **2026-12-29:** a `Notebook` item runs on the server, cell by cell or whole, and on a schedule ([ADR-385](../adr/ADR-385-a-notebook-runs-on-the-server.md)); no packages installed from one, no containers. **2027-01-01:** on a machine of their own, with packages an administrator adds ([ADR-396](../adr/ADR-396-notebooks-may-run-on-a-machine-of-their-own.md)), which may join by the server's address alone ([ADR-397](../adr/ADR-397-a-machine-for-notebooks-joins-by-the-servers-address.md)); no limits for each member, no GPU | ADR-385 §5.9, ADR-396 §5.6 |
| Sites (Enterprise Sites, Hub) | ~~Missing~~ **2026-12-29:** sites and pages run and are made in Studio, with search, item pages, downloads and feeds ([ADR-386](../adr/ADR-386-studio-runs-and-builds-sites.md)); no events, followers, initiatives or host names of a site's own | ADR-386 §5.9 |
| Workflow Manager | ~~Missing~~ **2026-12-29:** a `Workflow` item's jobs go through steps people and the server do ([ADR-387](../adr/ADR-387-a-workflow-moves-jobs-through-steps.md)); the item and the REST interface are ours, not Workflow Manager's; no timers or reports; a member is told when a step waits for them, by mail too, since 2027-01-02 ([ADR-400](../adr/ADR-400-members-are-told-and-the-server-sends-mail.md)) | ADR-387 §5.8 |
| Knowledge graph | ~~Missing~~ **2026-12-30:** a `Knowledge Graph` item's entities and relationships are kept in the platform database and asked in a part of openCypher ([ADR-388](../adr/ADR-388-a-knowledge-graph-is-kept-in-postgresql.md)); the item and the REST interface are ours, not ArcGIS Knowledge's | ADR-388 §5.8 |
| Enterprise geodatabase, `ST_GEOMETRY` | ~~Refused where versioned or archived (ADR-217); `ST_GEOMETRY` not read~~ **2026-12-30:** branch-versioned, archived and traditionally versioned classes answer their rows as they stand now, on PostgreSQL, SQL Server and Oracle, with labels, domains and subtypes ([ADR-389](../adr/ADR-389-a-geodatabase-class-is-read-as-it-stands-now.md)); read only, default version only, not yet measured against a geodatabase ArcGIS made | ADR-389 §5.8 |
| Offline sync | Built: on-demand and preplanned areas in Field Maps, Download Map and Sync in Pro | ADR-288 ~~`REQUIRES PROTOTYPE`~~ `ACCEPTED` 2026-11-22; D-401 repaid |
| Dashboards, Experience Builder, StoryMaps, Instant Apps | ~~Stored, not run~~ **2026-11-24:** Dashboards items run and are designed in Studio (ADR-320); Experience Builder Developer Edition signs in here and builds on this portal's maps and layers (ADR-321); **2026-12-16:** Studio's own Experience Builder runtime and builder decided (ADR-361): the runtime draws an experience's pages and its first widget set; the builder places, moves, resizes and sets them on a fixed page, saves the draft and publishes. ~~StoryMaps and Instant Apps are still stored, not run~~ **2026-12-29:** stories, briefings, collections and Instant Apps are drawn and made in Studio (ADR-384) | ADR-264, ADR-320, ADR-321, ADR-361, ADR-384 |
| Survey123 field app | Not measured (own XLSForm client, ADR-287) | ADR-287 |
| Map Viewer: Arcade, form authoring, charts | Built | Form authoring and a clean-room Arcade core in the browser (ADR-313). Charts, 2026-12-27 (ADR-367) |
| HA and multi-machine | ~~Phases 0–1~~ The server tier is built: ADR-012 phases 0–4 (two nodes, shared directories, Caddy, rolling upgrade), all discharged by 2026-11-01. ~~The store's own availability is missing~~ The store fails over to a standby since 2026-11-23 | ADR-012, D-391; ADR-319 (store failover, group 2) |
| Backup and DR | ~~Partly, restore is CLI-only~~ **Have since 2026-11-23** | ADR-193, [ADR-317](../adr/ADR-317-validate-and-restore-through-the-admin-api.md) |
| Monitoring | Logs, usage and health. No metrics endpoint found (not verified) | ADR-045, ADR-061, ADR-135 |
| Pro licensing through the portal | Refused | ADR-285 |
| IWA (Windows authentication) | ~~Missing~~ **Have since 2026-11-23**; tried with Kerberos against a Samba domain | [ADR-316](../adr/ADR-316-a-member-signs-in-with-windows.md) |
| PKI and client certificates | ~~Missing~~ **Have since 2026-11-23**; ArcGIS Pro 3.7 signed in this way on 2026-12-31 | [ADR-315](../adr/ADR-315-a-member-signs-in-with-a-client-certificate.md) |
| SAML, OIDC, LDAP, 2FA, API keys, multi-tenancy | Have | ADR-088–090, 200, 201, 204 |

## C. The plan

### Band 1: built now (owner decision, 2026-11-21)

These are cheap REST gaps that ArcGIS clients send today. They are built on the branches `gap-query` (ADR-309) and
`gap-append` (ADR-310).

- queryAttachments `returnCountOnly` and its neighbours
- `gdbVersion` refused when a non-default version is named
- `outDistance`
- `queryBins` with `lodBin`
- service-level append
- append to registered layers, and JSONL
- append by address when Photon is configured
- replica `catalogID`
- `GetServiceDatastoreInfo`
- portal Announcements (built 2026-12-29, ADR-382)

The last three are built only if a client is shown to call them. **`currentVersion` moves last**, after band 1 lands
and after a live 12.2 server has been read (ADR-181 is amended then, not before).

### Band 2: in the plan, all four groups chosen by the owner

Asked after band 1 started which group comes first, the owner chose **all four** (2026-11-21):
field work and editing, enterprise operations, apps, and analysis services. They are taken in that order,
which is the order they were offered in, and ~~**the order itself is `INFERRED`**, for confirmation~~ **group 1 was started by the owner on 2026-11-22** (*"Başla"*, in answer to a summary that named field work and editing first); ~~the order of groups 2 to 4 is still `INFERRED`~~ **group 2 was started by the owner on 2026-11-23** (*"Devam et"*, in answer to a report that named groups 2–4 as waiting); ~~the order of groups 3 and 4 is still `INFERRED`~~ **group 3 was started by the owner on 2026-11-24** (*"devam"*, in answer to a report that named groups 3–4 as waiting); the order of group 4 is the only one left, and it is the last.

Group 1's open decisions were answered the same day, each with the recommended option: `extractChanges` on hosted layers that keep history, with the webhook's `changesUrl` made real (ADR-311, amending ADR-266); contingent values and field groups stored, served and authored in Studio, not enforced by `applyEdits`, as in ArcGIS (ADR-312); a form designer in Studio that writes `formInfo`, applied by Studio's own editor through a browser Arcade interpreter (ADR-313); and ADR-288 moved out of prototype, with the emulator used to measure D-401.
Group 2's decisions were answered on 2026-11-23: IWA and PKI both, PKI first (*"İkisi de, önce PKI"*, ADR-315, ADR-316); validate and restore through the admin API, reopening ADR-193 §5.5 (*"Validate + API'den restore"*, ADR-317); the store's availability **with automatic failover** (*"Otomatik devralma da"* — the owner chose this over the recommended standby with manual promotion, ADR-319); and D-391 answered by a server that refuses to serve but stays alive, so the restart policy can be `unless-stopped` (*"Reddederken ayakta kal"*, ADR-318, amending ADR-016 §4b).
Group 3's decisions were answered on 2026-11-24, each with the recommended option: Graticula's own Dashboards runtime and designer, whose format is the ArcGIS Dashboards item JSON derived by observation (*"Kendi çalıştırıcımız, ArcGIS JSON'unu okur"*, ADR-320, reopening ADR-264 §3.3 for Dashboards); and Esri's Experience Builder Developer Edition, installed by the customer, run against this portal (*"Developer Edition'ı portala karşı çalıştır"*, ADR-321). The second found that the Developer Edition keeps an experience in its own folder and writes no portal item, so ADR-264's Web Experience store is not on its path.

Group 4's decisions were answered on 2026-12-08: for network analysis both — Graticula's own solver over a line layer first, then an optional adapter onto a router the operator runs (*"İkisi de"*); a stream service fed over HTTP (*"StreamServer, HTTP ile beslenir"*); a raster analysis whose result is written as a new image service (*"Sonucu yeni görüntü servisi olarak yaz"*); and a point-address locator built from the customer's own layer (*"Nokta adres bulucu, kendi katmanından"*). They are ADR-322 to ADR-326. The choices each ADR makes without the owner are listed as `INFERRED` in it for confirmation.
Each item still names the record it is waiting on. Being chosen does not decide an item. Every item that
reopens an ADR or a scope line gets its own ADR before any code is written.

| Group | Items |
|---|---|
| 1. Field work and editing | offline sync out of prototype, `extractChanges`, contingent values and field groups, Map Viewer forms and Arcade |
| 2. Enterprise operations | IWA and PKI, restore and validate through the API, HA phase 2 |
| 3. Apps | Dashboards and Experience Builder |
| 4. Analysis services | network analysis, stream service, basic raster analysis, own locator |


| Item | Size | Waiting on |
|---|---|---|
| Offline sync out of prototype (ADR-288, D-401, D-394) | L | ~~ADR-288's own conditions~~ **Done 2026-11-22:** all seven discharged, status `ACCEPTED`; D-401's race measured on the emulator and repaid the same day |
| `extractChanges` on hosted and sync-enabled layers | M | ~~A decision. ADR-288 replaced ADR-082 for replicas and said nothing about extractChanges. ADR-266's `changesUrl` depends on it~~ **Decided and built 2026-11-22 — [ADR-311](../adr/ADR-311-extract-changes-on-hosted-layers-that-keep-history.md), owner decision *"Hosted + webhook"*; `changesUrl` is real** |
| Contingent values and field groups on the server | M–L | Decided 2026-11-22 (*"Sakla, sun, Studio'da yaz"*) and built: [ADR-312](../adr/ADR-312-a-hosted-layer-keeps-and-serves-contingent-values.md) |
| Map Viewer form authoring and Arcade | L | A decision. This is the work Field Maps Designer does |
| IWA and PKI sign-in | M | ~~A decision. ADR-015's mTLS is not built~~ Decided 2026-11-23: both, PKI first (ADR-315, ADR-316) |
| Restore and validate through the API, for DR | M | ~~Reopening ADR-193 §5.5, which chose CLI-only on purpose~~ Decided 2026-11-23: reopened (ADR-317) |
| ~~HA phase 2~~ The store's availability, with automatic failover; and D-391 | L | ~~ADR-012, D-391~~ Decided 2026-11-23: ADR-319 (the server tier of ADR-012 was already built, so "phase 2" named the wrong thing); D-391 by ADR-318 |
| Running Dashboards and Experience Builder, or a path that replaces them | L | ~~Reopening ADR-264~~ Decided and built 2026-11-24: ADR-320 (Dashboards), ADR-321 (Experience Builder Developer Edition) |
| Own locator from customer address data | L | ~~Reopening Q-84 and v1-scope §3d~~ Decided and built 2026-12-08: [ADR-326](../adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md) |
| Stream service | L | ~~A decision~~ Decided and built 2026-12-08: [ADR-324](../adr/ADR-324-a-stream-service-is-fed-over-http.md) |
| Network analysis service (routing, service areas) | L | ~~A decision. The algorithms are in grapy (ADR-239)~~ Decided and built 2026-12-08: [ADR-322](../adr/ADR-322-a-network-analysis-service-over-a-line-layer.md), [ADR-323](../adr/ADR-323-an-optional-valhalla-adapter-behind-naserver.md) |
| Basic raster analysis | L | ~~Reopening ADR-281~~ Decided and built 2026-12-08: [ADR-325](../adr/ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md) |

### Band 3: recorded, stays out

- ~~**Branch versioning (XL):** Q-41, ADR-217.~~ Built for hosted services 2026-12-27, ADR-369.
- ~~**Utility and trace network service (XL).**~~ 2026-12-28, ADR-370.
- ~~**Parcel fabric service (XL).**~~ 2026-12-28, ADR-371.
- ~~**SDE and ST_GEOMETRY (XL):** ADR-205.~~ Read only since 2026-12-30, ADR-389.
- **Pro licensing:** ADR-285.
- ~~StoryMaps hosting~~ **2026-12-29:** stories, briefings, collections and Instant Apps run and are made in Studio ([ADR-384](../adr/ADR-384-studio-runs-and-builds-stories-and-instant-apps.md)).
- ~~Notebooks~~ **2026-12-29:** ADR-385.
- ~~Hub and Sites~~ **2026-12-29:** ADR-386.
- ~~Workflow Manager~~ **2026-12-29:** ADR-387.
- ~~Knowledge graph~~ **2026-12-30:** ADR-388.
- **~~Knowledge graph~~, ~~Workflow Manager~~, ~~Hub~~, ~~StoryMaps hosting~~ and ~~Notebooks~~ (XL each):** each is a product of its
  own.
- **MCP (M):** v1-scope §3d keeps it out, although protocol-surface.md calls it cheap. That tension is recorded
  here rather than decided.
- **Not applicable:** Esri's AI, Reality, Google Photorealistic 3D, Mission, GeoEvent and the cloud data store.
