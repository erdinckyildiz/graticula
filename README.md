<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/banner-dark.png">
  <img alt="Graticula — a GIS server and its portal, from one container and one Postgres. v1, PostGIS, Graticula Community License 1.1." src="docs/banner-light.png">
</picture>

<p align="center"><a href="https://graticula.com"><b>graticula.com</b></a></p>

**A GIS server and its portal, in one process.** `Server` does what a GIS Server site
does — services at `/rest/services`, published out of PostGIS, opened by the clients you
already have. `Studio` does what the portal does for content and people — items, members,
roles, groups, sharing. `System`, where the server holds several organisations, is the system
administrator's: the organisations, the machine's status, log and settings
([ADR-221](docs/adr/ADR-221-the-system-administrator-has-a-surface-of-their-own.md)). ArcGIS Pro connects, browses,
adds the layer and edits it, and publishes and overwrites hosted feature layers with *Share As Web Layer*.

The three tiers are fused rather than federated
([ADR-019](docs/adr/ADR-019-portal-server-split.md)), so there is no site to create, no
data store tier to install and no portal to federate. Studio authors what ArcGIS clients open:
**web maps** saved as an ArcGIS Web Map that Pro and the Maps SDK open
([ADR-079](docs/adr/ADR-079-a-web-map-is-a-saved-document.md)), web scenes, forms, and **dashboards**
saved as ArcGIS Dashboards JSON ([ADR-320](docs/adr/ADR-320-graticula-runs-arcgis-dashboards-items.md)), and
**web experiences** in Experience Builder's own format
([ADR-361](docs/adr/ADR-361-studio-runs-and-builds-web-experiences.md)). Esri's Experience Builder Developer Edition
can still be pointed at this portal
([ADR-321](docs/adr/ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md)). No Living Atlas —
the services are the product.

**[The overview page](https://erdinckyildiz.github.io/graticula/)** says the same thing
with room to breathe. A *graticule* is the net of meridians and parallels drawn on a map;
`Graticula` is the Medieval Latin word English borrowed it from.

> **v2, and every commit is a release.** Owner decision, 2026-09-10: the patch advances on every
> commit; from 2026-12-11 the version is `2.0.x`, marking the MCP surface rather than any break, so `latest` is never behind the page you are
> reading. What that buys is the thing it was bought for — before it, `latest` was 247 commits
> and four schema migrations behind this README, and the publish endpoint documented below
> answered **404** to anybody who followed it.
>
> **It runs and it is tested; it has not yet been operated in production by anybody but its
> author.** That sentence outlived the version number it used to sit beside, and it is the
> half of it that was ever load-bearing.

---

## What runs

Eight ArcGIS service types, plus the portal surface Pro, the Maps SDK and the API for Python connect through.

| | | |
|---|---|---|
| **Feature services** | complete | `query`, `applyEdits`, attachments, related records, `generateRenderer` — over a registered PostGIS table, a registered Oracle table ([ADR-205](docs/adr/ADR-205-a-registered-oracle-database-is-served-like-postgis.md): `SDO_GEOMETRY` with Z and M, no geodatabase, without versioning), a registered MySQL 8.0 or later table ([ADR-208](docs/adr/ADR-208-a-registered-mysql-database-is-served-like-postgis.md): spatial columns with an `SRID` and a spatial index, x and y only) or a hosted layer, and read-only over a GeoParquet file read in place, from a folder on the server or over `https://` and `s3://` ([ADR-066](docs/adr/ADR-066-geoparquet-layers-read-by-duckdb.md), [ADR-067](docs/adr/ADR-067-duckdb-sources-beyond-a-local-folder.md)). A query answers as JSON, GeoJSON or PBF, filters by time where a layer has a time field, and keeps Z and M where the data has them. On PostGIS, Oracle and MySQL layers it also takes a parsed `havingClause`, `queryTopFeatures`, `returnCentroid` and a statistic over an SQL expression ([ADR-197](docs/adr/ADR-197-the-arcgis-gap-review-s-second-half.md), [ADR-205](docs/adr/ADR-205-a-registered-oracle-database-is-served-like-postgis.md)); a hosted service's `updateDefinition` changes its capabilities, description, credits and page size, and its `addToDefinition` adds designed layers or view layers — so the ArcGIS API for Python's `create_service` and `create_view` work as they are ([ADR-257](docs/adr/ADR-257-portal-content-adds-are-doors-onto-import.md) §11) |
| **Map services** | dynamic only | `export`, `identify`, `find`, `legend` and a sublayer `query`, drawn by time where a layer has one. A layer published without a style gets a generated appearance that reports itself as generated. An `f=json` export answers an output address that carries no token. **Not served:** a cached raster tile layer (`tile`, `singleFusedMapCache: false`) — a cached basemap is served as a vector tile service instead |
| **Vector tile services** | complete | Tiles from hosted data only ~~and from registered PostGIS tables ([ADR-095](docs/adr/ADR-095-registered-postgis-layers-serve-vector-tiles.md)), GeoParquet or DuckDB sources~~ (since 2026-10-20 a registered or file-based layer is drawn through its feature service, by owner decision: [ADR-206](docs/adr/ADR-206-vector-tiles-are-served-from-the-datastore-only.md)), a style document and a checked-in glyph set that labels in Latin, Greek, Cyrillic, Arabic, Hebrew, Armenian, Georgian and Thai, serves Devanagari, Bengali and Tamil that MapLibre draws unshaped, and leaves Chinese, Japanese and Korean to an image built with `GLYPHS_CJK=1` ([ADR-100](docs/adr/ADR-100-labels-in-more-scripts.md)). An edit made through this server empties the layer's tiles at once; **a registered table edited in another tool can be answered up to its cache lifetime late**, five minutes by default, ~~in its tiles~~ now in its query answers ([ADR-206](docs/adr/ADR-206-vector-tiles-are-served-from-the-datastore-only.md)). A service may carry several named styles, and a style may use sources on hosts an administrator allowed ([ADR-094](docs/adr/ADR-094-several-styles-and-allowed-origins.md)). **A sprite sheet is uploaded per service**, and a style's icons are checked against it ([ADR-092](docs/adr/ADR-092-sprites-are-uploaded-per-service.md)); **a layer's own picture markers are drawn on every face**, the tile style's from a sheet the server generates beside the uploaded one ([ADR-099](docs/adr/ADR-099-picture-markers-are-drawn-on-every-face.md)). There is no shared icon library. The cache can be seeded ahead of the first request as a resumable job ([ADR-093](docs/adr/ADR-093-seeding-the-tile-cache.md)), a service may have a cache quota, and an expired tile stands in while its source refuses. A service may be cut on a TUREF grid instead of Web Mercator ([ADR-096](docs/adr/ADR-096-a-vector-tile-service-may-be-tiled-in-another-reference.md)). The same tiles are served through OGC API Tiles, TileJSON and WMTS ([ADR-097](docs/adr/ADR-097-vector-tiles-through-ogc-api-tiles-tilejson-and-wmts.md)), and can be exported as a VTPK through ArcGIS's `exportTiles` or as a PMTiles archive, once the service's owner allows it ([ADR-098](docs/adr/ADR-098-vector-tiles-can-be-exported-as-a-package.md)); a PMTiles archive passes `pmtiles verify` and MapLibre draws it, and ArcGIS Pro opens and draws an exported VTPK on Web Mercator and on TUREF, and Esri's own export client (the Maps SDK Field Maps is built on) completes `exportTiles` against it; the Field Maps app itself has not been watched |
| **Image services** | complete | GeoTIFF, JPEG 2000, NetCDF, HDF, ERDAS Imagine and ASCII grids uploaded from Studio (the others converted to GeoTIFF; a NetCDF of variables over time and depth becomes a multidimensional service of slices, chosen by `multidimensionalDefinition`), or GeoTIFFs registered where they lie. A service is a mosaic dataset's catalog: `query`, `mosaicRule` with every mosaic method including seamlines ([ADR-161](docs/adr/ADR-161-a-seamline-is-the-halfway-line.md)) and every compositing operator (MT_MIN, MT_MAX, MT_MEAN, MT_BLEND, MT_SUM), `time`, and `add`, `update` and `delete`; Studio reorders its images. `exportImage` (PNG, JPEG, TIFF values, LERC), `identify`, `tile`, `getSamples`, `computeStatisticsHistograms`, `measure`, `computePixelLocation`, a raster attribute table, a Download capability and pyramids. Raster functions: Hillshade, Slope, Aspect, NDVI, BandArithmetic, ExtractBand, Clip, Remap, Mask, Statistics and Arithmetic, and the stretch, colormap and remap chains ArcGIS clients send. MrSID and ECW are refused by name: they are read only with their makers' SDKs, whose licences keep them out of this build |
| **Scene services** | complete | A scene layer package (`.slpk`) added to content is served as a `SceneServer`: 3D objects, points, integrated meshes, point clouds, buildings and voxels, drawn by the ArcGIS Maps SDK and Pro. Studio's scene viewer draws them on CesiumJS, voxels excepted ([ADR-366](docs/adr/ADR-366-graticula-js-replaces-the-arcgis-maps-sdk.md)), and opens, draws and saves web scenes, and writes a 3D object or point scene layer from a polygon or point layer, rebuilt when the layer changes. glb, OBJ, COLLADA, FBX, IFC and USD models are placed in a 3D object layer. 3D Tiles archives and Gaussian splats are served and drawn. ArcGIS Pro shares its own packages here and draws them, draws the layers the server writes, and a web scene Pro saves opens in Studio ([ADR-269](docs/adr/ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md)). |
| **Stream services** | partial | A `StreamServer` made in Studio (*New item › Stream service*, fields from a template or a hosted layer) and fed over HTTP: a POST of Esri JSON or GeoJSON features to `…/StreamServer/broadcast`, checked whole against the stream's fields, is pushed over a WebSocket to every subscriber on every node, filtered by `where`, envelope and `outFields` as Esri's *Subscribe* reference says. The Maps SDK's `StreamLayer` and the ArcGIS API for Python's `StreamLayer` draw and receive it; a hosted layer can keep each track's latest observation. Listed in the services directory to whoever may read it; the ingest limit holds for the whole site, and a node whose connection came back is sent what it missed. ~~No GeoEvent processing~~ Since v2.0.24 a stream may also read an `https://` or `wss://` feed itself and compute fields, filter, raise alerts and keep a history by its owner's rules ([ADR-381](docs/adr/ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md)); no message brokers, no joins between streams and no replay for a client ([ADR-324](docs/adr/ADR-324-a-stream-service-is-fed-over-http.md)) |
| **Versions, networks, parcels and routes** | partial | A hosted feature service may keep **branch versions** behind a `VersionManagementServer`, with reconcile, post and conflicts ([ADR-369](docs/adr/ADR-369-a-hosted-service-keeps-branch-versions.md)); be a **utility or trace network**, set up, validated and traced in Studio and Map Viewer ([ADR-370](docs/adr/ADR-370-a-hosted-service-may-be-a-utility-network.md)); hold a **parcel fabric** behind a `ParcelFabricServer` ([ADR-371](docs/adr/ADR-371-a-hosted-service-may-be-a-parcel-fabric.md)); or be a **linear referencing system** behind an `LRServer` ([ADR-378](docs/adr/ADR-378-a-hosted-service-may-be-a-linear-referencing-system.md)). ArcGIS Pro works in a service's versions. Pro's own network validation and tracing, its parcel record tools and its Location Referencing tools need Esri extensions that this server does not give, so there they are reached through REST or Studio. A registered table keeps no versions |
| **Stories, Instant Apps, sites, notebooks, workflows and knowledge graphs** | partial | Studio opens and builds `StoryMap` items and Instant Apps ([ADR-384](docs/adr/ADR-384-studio-runs-and-builds-stories-and-instant-apps.md)) and ArcGIS Enterprise Sites and Hub sites ([ADR-386](docs/adr/ADR-386-studio-runs-and-builds-sites.md)), in the items' own JSON. A **notebook** runs on the server in the tools' sandbox, by cell, whole or on a schedule, with no packages installed from it ([ADR-385](docs/adr/ADR-385-a-notebook-runs-on-the-server.md)); an administrator may add packages, and give notebooks a machine of their own ([ADR-396](docs/adr/ADR-396-notebooks-may-run-on-a-machine-of-their-own.md), [ADR-397](docs/adr/ADR-397-a-machine-for-notebooks-joins-by-the-servers-address.md)). **Workflows** ([ADR-387](docs/adr/ADR-387-a-workflow-moves-jobs-through-steps.md)) and **knowledge graphs** ([ADR-388](docs/adr/ADR-388-a-knowledge-graph-is-kept-in-postgresql.md)) are items of Graticula's own: ArcGIS Workflow Manager's and ArcGIS Knowledge's items and clients do not open them, nor the other way round |
| **Geometry service** | complete | All 22 operations, in the plane of the request's reference, and `lengths`, `areasAndLengths`, `distance`, `buffer` and `densify` on the ellipsoid as well when asked — `geodesic=true`, `calculationType=geodesic` or `preserveShape`, or metres in degrees ([ADR-198](docs/adr/ADR-198-the-geometry-service-measures-on-the-ellipsoid.md)); a geodesic buffer is PostGIS's, made in a projection it picks for each shape — including `buffer`, `intersect`, `union`, `difference`, `cut`, `project`, `autoComplete`, `reshape`, `trimExtend` and `findTransformations`, whose datum transformations come from a register generated from PROJ's and are applied by `project` as named ([ADR-160](docs/adr/ADR-160-datum-transformations-come-from-the-register.md)) |
| **Print service** | partial | `Utilities/PrintingTools` with *Export Web Map Task* and *Get Layout Templates Info Task*, named in the portal's `helperServices.printTask` ([ADR-265](docs/adr/ADR-265-the-server-prints-a-web-map.md)): a web map printed as PDF, PNG or JPEG, the map alone or on an A3, A4, Letter or Tabloid page with a title, legend, scale bar, north arrow and credits. Only this server's own layers are drawn, as the caller may read them; a layer at another address, an ArcGIS Online basemap among them, is left out and the result says so. A raster PDF; no rotation, GIF, EPS or SVG. |
| **ArcGIS Pro** | complete | Add a **portal** connection, sign in, browse My Content, add a layer, edit it. Measured against Pro over seven rounds, each read out of the request log ([ADR-040](docs/adr/ADR-040-the-portal-surface-is-how-arcgis-pro-connects.md)). Vector tile services draw in Pro 3.x, classified styles included. **Share As Web Layer with *Copy all data → Feature*** publishes a hosted feature layer into this server's datastore, with the layer's drawing, sharing level and groups, and **Overwrite Web Layer** replaces its data and keeps the item, its address and its sharing; a changed set of layers is refused ([ADR-191](docs/adr/ADR-191-arcgis-pro-publishes-hosted-feature-layers.md)). Add the portal as `https://<host>/studio` — Pro greys publishing for a portal at a root address. **Share As Web Layer → Map Image with *Reference registered data*** publishes a map whose tables are in a registered PostgreSQL database, connected as the same database user, and the service reads them there in place, drawn as Pro drew them ([ADR-299](docs/adr/ADR-299-pro-publishes-by-reference-to-a-registered-database.md)). Tile and vector tile layers, and a map image layer with copied data, are not published from Pro. *Download Map* and *Sync* take a Graticula map offline; *Include basemap & tile layers* stops in Pro 3.7 with any server, Esri's own included ([ADR-288](docs/adr/ADR-288-offline-sync-is-in.md), D-425). |

| **ArcGIS Field Maps** | partial | Signs in at the portal's root address, lists the member's maps, draws their layers and collects into an editable hosted layer, Z included, measured on Android ([ADR-077](docs/adr/ADR-077-z-and-m-ride-beside-x-and-y.md) condition 5). As in ArcGIS, Field Maps offers *Collect* only when the web map item carries the `Collector` and `Data Editing` keywords and the layer has a pop-up, from which it builds the form; a map saved once in Studio gives its layers one. **Tasks** work as in ArcGIS: a map's owner enables them in Studio, on the map's *Settings* tab, which adds the task fields to a hosted layer and writes the map's task settings; mobile workers see their to-do list, and *Pick up*, *Start* and *Finish* write back, when the layer is shared with a shared update group they belong to ([ADR-286](docs/adr/ADR-286-field-maps-tasks-are-turned-on-in-studio.md)). Field Maps Designer cannot configure a Graticula map, because it looks the layer up in its own portal; **Studio's map viewer writes the form instead**, and Field Maps draws it with its Arcade expressions ([ADR-313](docs/adr/ADR-313-a-map-layer-has-a-form-studio-designs-and-runs-it.md)). **Contingent values** written in Studio narrow Field Maps' lists to the values that go together ([ADR-312](docs/adr/ADR-312-a-hosted-layer-keeps-and-serves-contingent-values.md), [ADR-314](docs/adr/ADR-314-contingent-values-are-served-as-observed.md)). A layer at the root is not served to a sign-in made at `/studio` ([Q-228](docs/open-questions.md)). **Offline:** on-demand and preplanned map areas, with a basemap, collect without a network and sync both ways ([ADR-288](docs/adr/ADR-288-offline-sync-is-in.md)) |
| **Graticula Field** | partial | An Android app for people in the field. It opens a **web map** and **collects on it** ([ADR-399](docs/adr/ADR-399-graticula-field-opens-maps-and-collects-on-them.md)): adds, changes, moves and deletes features with the layer's own form and its Arcade, or with a Graticula Form, with photos and the phone's position. What is done without a connection is kept on the phone, drawn on the map as waiting, and sent by itself. A map opens without a connection where an **area** of it was taken to the phone before, with its features, its forms and one of your organization's own vector basemaps ([ADR-402](docs/adr/ADR-402-an-area-of-a-map-is-kept-on-the-phone.md)). **Tasks** lists the workflow steps and map tasks that wait for the person; each is done on the phone, with photos, and sent when there is a connection ([ADR-401](docs/adr/ADR-401-graticula-field-shows-a-persons-tasks.md)). It also shows **where people are** ([ADR-398](docs/adr/ADR-398-graticula-field-starts-with-location-sharing.md)). A person starts and stops sharing themselves; the phone goes on with its screen off and sends later what it took without a connection. An administrator's **view** says whose location is shown and to whom, administrators themselves included, and the app names everyone who sees the person. Studio's **Graticula Field** shows them on a map, and a day as a track. Off until an administrator turns it on; positions are deleted after 30 days unless changed. Measured on the Android emulator, not yet on a phone in a pocket for a day. Built by CI, not signed or distributed. |
| **Data quality** | partial | A check holds **rules** for your layers ([ADR-403](docs/adr/ADR-403-layers-are-checked-against-rules.md)): a field is filled in, no two alike, no overlaps, lines meet at their ends, inside another layer, and thirteen more. A run, by hand or by the clock, makes each fault a point on a map that can be given to somebody, in Studio or in the field app, and the next run closes what was corrected. Not there: gaps between areas, refusing an edit as it is made, correcting by itself |
| **Scheduled reports** | partial | Numbers, charts, tables and maps of your layers on the pages of a **PDF** ([ADR-404](docs/adr/ADR-404-a-report-is-made-by-the-clock-and-sent.md)), made by hand or every day, week or month, kept in Studio and sent by mail to members, groups and, where an administrator allows it, other addresses. A dashboard can be its beginning. Not there: a logo or layout of your own, Excel, a PDF tagged for screen readers |
| **Notifications and mail** | partial | Members are told of workflow steps that wait for them, comments on their items, and new records and stream alerts they follow ([ADR-400](docs/adr/ADR-400-members-are-told-and-the-server-sends-mail.md)): a bell in Studio, a notification in the Android apps, and one mail for all that is unread where the organization names an SMTP server. With mail, invitations and *Forgot your password?* work by a link. Not there: push, SMS, signing in to the mail server with OAuth |
| **Forms** | partial | The work Survey123 does, in Graticula's own browser client rather than Esri's apps ([ADR-287](docs/adr/ADR-287-a-form-is-an-xlsform-filled-online-or-off.md)). A form is an **XLSForm**, uploaded as the `.xlsx` Survey123 Connect writes or built in Studio's designer, and publishing it makes a hosted layer and an add-only view in front of it. People fill it at `/forms/{id}` on a phone or a desktop, **online or with no signal**, with drafts, repeats inside repeats, photos, signatures, a location on a map, calculations, relevance and constraints in Survey123's XPath dialect, and `pulldata` from a CSV. A form may also write to a layer that already exists (`submission_url`). Studio's **Forms** app, one click away in the app launcher, lists a member's forms and those shared with them, and a form's page has Survey123's tabs — Overview, Design, Analyze, Data and Collaborate ([ADR-353](docs/adr/ADR-353-studio-has-apps-forms-and-dashboards.md)); it shows the answers as a table and a map, summarises them per question, filters them and exports them, and shares a form with groups or the public. **The Inbox** gives each member their own submitted records to change, offline too, and a record changed on the server meanwhile is shown in both versions rather than overwritten ([ADR-300](docs/adr/ADR-300-a-forms-inbox-is-a-view-each-reader-sees-their-own-rows-of.md)). A `barcode` is typed or scanned with the camera, by the browser's own reader or the vendored ZXing; `annotate` draws over a photo; `search()` lists and `pulldata("@layer")` read a CSV sent with the form or a layer of this server, the layer only online. Answers can be recorded (`audio`), rated on a `distress` scale, warned about without being refused (`bind::esri:warning`) and laid out in a grid, and a form's own `pulldata("@javascript")` functions run in a sandboxed frame with no network, no sign-in and no page to reach. **Feature reports** fill a Word template per record or for the selection, as Survey123's do — labels, formats, repeats as table rows, conditions, photos, maps drawn on this server's print renderer and summary statistics — for whoever may read the records, as Word or as a PDF the server lays out from the Word document ([ADR-301](docs/adr/ADR-301-a-feature-report-is-a-word-template-filled-per-record.md), [ADR-302](docs/adr/ADR-302-a-feature-report-is-also-a-pdf-laid-out-by-officeimo.md)). A form takes Survey123's link parameters, one of seven themes or another form's colours, a page picture and answer-box colours, and a thank-you that links the sender to their answer when they may open it; a member whose role is Viewer fills a public form, as on Survey123's website ([ADR-362](docs/adr/ADR-362-graticula-forms-takes-survey123s-shape.md)). Another site embeds a form with `/forms/api.js`, whose `GraticulaForm` follows Esri's documented embed API; that site may read and set answers only on a public form, for a new answer, with nobody signed in (§5.29). **Graticula Forms for Android**, a native app in `clients/android-forms`, signs in, lists a member's forms, fills a form opened once again with no connection and keeps unsent answers in an Outbox ([ADR-363](docs/adr/ADR-363-graticula-forms-has-a-native-android-app.md)); it is built by CI but not signed or distributed. **Of 61 real forms written for Survey123, 57 import unedited**; the rest are refused by name, with the row. Survey123's own field app and Connect do not connect to Graticula, and offline on an iPhone has not been measured |
| **Dashboards** | partial | Studio's **Dashboards** app lists a member's dashboards and those shared with them ([ADR-353](docs/adr/ADR-353-studio-has-apps-forms-and-dashboards.md)). Studio opens an ArcGIS Dashboards item, classic or current JSON, and draws its map, legend, indicator, gauge, list, table, serial and pie charts, details, rich text, embedded content and its category, number and date selectors, with filter, zoom, pan and flash between them; each widget reads its layer with the viewer's own rights ([ADR-320](docs/adr/ADR-320-graticula-runs-arcgis-dashboards-items.md)). Measured against 521 real dashboards, it reads every filter operator they use, every series of a chart (bars, lines and areas), the side panel, the phone layout, header links and theme, a splash screen, seven map tools, URL parameters, named date periods, button bars, search boxes and CSV downloads; the ones it does not read yet are listed in D-647 ([dashboards-corpus.md](docs/research/dashboards-corpus.md)). Its layout groups and tabs are read. A dashboard is drawn in its author's look: the theme an item keeps as a resource, an indicator's colours, icon and threshold settings, and a widget's own colours ([ADR-355](docs/adr/ADR-355-a-dashboard-is-drawn-in-its-authors-look.md)). Studio's designer takes ArcGIS Dashboards' shape and controls: a chart's second series (a split by a field, or several fields per feature), its stacking, tabs, its category and value axes, guides and accessible name, and a filter on any widget's data, written in the keys ArcGIS writes ([ADR-356](docs/adr/ADR-356-the-dashboard-builder-takes-arcgis-dashboards-controls.md)). **A dashboard reads layers only from this server**: one whose layers are on ArcGIS Online draws no data until they are loaded here ([Q-242](docs/open-questions.md)). A dashboard made in ArcGIS Dashboards 4.33 opens here, and one designed in Studio opens in ArcGIS Dashboards with its indicators, gauges, lists, tables, number selectors and coloured pies drawing (both measured on a test portal). Arcade data expressions run in the page over at most 5,000 records a layer, and the widget says when it hit that limit (D-536); a `ROW__ID` from `GroupBy` is a position, not ArcGIS's id. |
| **Web Experiences** | partial | Studio's **Experiences** app, beside Forms and Dashboards, builds and runs a `Web Experience` item in the JSON Experience Builder writes: a draft kept apart from what is published, pages (with folders, link pages and a menu of two levels), windows, sections and views, a layout for large screens, medium screens and phones, and messages between widgets ([ADR-361](docs/adr/ADR-361-studio-runs-and-builds-web-experiences.md)). Its widgets include the map, text, table, list, chart, filter, select, query, feature info, pop-up, card, share, widget controller, the layout widgets, login, language and theme switchers, timeline, date filter, analysis over this server's geoprocessing tools, feature report, basemap gallery, coordinates, near me, swipe, my location, coordinate conversion, add data, directions, edit, draw, measurement, print, elevation profile, image collection explorer, processing templates and a Survey123 widget that frames a form of this server; a map may be a web scene, with the 3D toolbox, fly controller and building explorer. What one widget makes — a chart's statistics, a search's result, a route, a profile, a track — is read by others as data. A widget not built yet is drawn as a box that names it, and its configuration is kept as it came. An experience made here was drawn by Portal's viewer on an Enterprise 2025.2 portal; that its data and Portal's builder work there has not been measured |
| **ArcGIS API for Python** | partial | `GIS(url, username, password)` signs in through the portal's OAuth page as it does against Portal ([ADR-076](docs/adr/ADR-076-oauth-for-registered-apps.md)); content search, `FeatureLayer.append` to a hosted layer ([ADR-105](docs/adr/ADR-105-arcgis-clients-append-through-uploads.md)), and an item's `update`, `delete` and `unshare` for a service or a web map ([ADR-214](docs/adr/ADR-214-the-portals-item-writes-do-what-they-answer.md)). **Not served:** `content.add` of a file, and user and group administration (`portals/self/users`, `community/createGroup`) |
| **ArcGIS Experience Builder Developer Edition** | partial | Esri's builder, downloaded by the customer from Esri, signs in to this portal with an app registered under *Security › Apps*, builds on web maps and hosted layers here, and publishes experiences that sign their viewers in here — from its own server or downloaded onto any web server ([ADR-321](docs/adr/ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md), [deployment section 9](docs/deployment.md)). Needs `Graticula__AdvertiseOAuth=true`. Measured on 1.17. Esri's hosted Experience Builder is not part of it. |
| **ArcGIS Maps SDK for JavaScript** | complete | An app whose portal is this server, on this origin or another ([ADR-072](docs/adr/ADR-072-cross-origin-reads-without-credentials.md) §5a), signs people in, opens saved web maps, and offers the basemap gallery and its default ([ADR-184](docs/adr/ADR-184-the-basemap-gallery-is-a-group.md)) |
| **AI clients (MCP)** | partial | Claude Code, Claude Desktop and other MCP clients connect at `/mcp` over HTTP, or through the `graticula-mcp` stdio program, and act as the member whose token they send: 14 read tools, 4 edit tools and 13 administration tools (they draw a map, find an address, solve a route and run a geoprocessing task, as well as search, query and edit), each a REST call the server checks and audits as usual. An administrator chooses the tiers in Studio ([ADR-341](docs/adr/ADR-341-an-ai-client-reaches-graticula-over-mcp.md), [docs/mcp.md](docs/mcp.md)). MCP 2026-07-28 and 2025-11-25 on one endpoint; a remote connector (claude.ai, Claude Code) can sign a member in through OAuth once an administrator allows it ([ADR-342](docs/adr/ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md), [docs/mcp.md](docs/mcp.md)), but not administer; an administrator can offer a chosen set of tools at an address of its own (an MCP catalog), and a Python toolbox tagged `mcp` becomes a tool ([ADR-344](docs/adr/ADR-344-mcp-catalogs-and-the-gis-tools-behind-them.md)); the stdio program is a self-contained download for Windows, Linux and macOS with each release from v2.0.1 |
| **Assistant in Studio** | partial | Members describe what they need in Studio's or Map Viewer's Assistant panel and it is done with their own rights, through the same tools as MCP: forms, web maps and dashboards made or changed, layers queried into a table or a chart, a marked point buffered and the result added to the map, a CSV or GeoJSON file attached and published; each change asked first unless the member chooses otherwise, and undone from the conversation. Small helpers beside the form designer, Arcade expressions, filters and item details write a first draft. An administrator adds connections — an Anthropic or OpenAI key, or an OpenAI-compatible server such as Ollama — chooses which one each place uses, and may set a monthly token budget for the organization and each member ([ADR-346](docs/adr/ADR-346-an-assistant-inside-studio.md), [ADR-348](docs/adr/ADR-348-the-assistant-in-every-place.md), [docs/assistant.md](docs/assistant.md)). Not yet tried with a real provider's key |

**Studio opens on Home**, in ArcGIS Portal's shape: the organization's banner and search, what to make, recent and
shared content, and the member's groups, with Content and Groups as cards
([ADR-360](docs/adr/ADR-360-studio-takes-portals-shape-in-its-own-look.md)). It is set in IBM Plex, served by this
server ([ADR-359](docs/adr/ADR-359-studio-is-set-in-ibm-plex.md)).

**Studio in six languages:** English, Turkish, German, Spanish, Hindi and Arabic, right to left in Arabic. The
organization's language applies to everyone unless the organization leaves it to each browser, and a member then
chooses their own, with their own number format, in settings
([ADR-351](docs/adr/ADR-351-an-organizations-default-language-and-number-format.md)); the server's REST and ArcGIS answers stay English
([ADR-349](docs/adr/ADR-349-the-interface-in-the-reader-s-language.md), [docs/localization.md](docs/localization.md)).
The translations were made and reviewed by AI models; no native speaker has read them yet.

**An organization's own colours:** the colour of Studio's bar and buttons, from four presets or chosen freely, and
a logo on the bar, set under *Organization › Settings › Theme* and kept per organization; Graticula's blue stays
the default. The theme reaches Map Viewer, Scene and Dashboards; the Server pages keep the product's look
([ADR-350](docs/adr/ADR-350-an-organizations-theme-and-a-denser-console.md)).

**Since v2.0.24, in Map Viewer and Scene Viewer:** charts of a layer, in the web map's own form ([ADR-367](docs/adr/ADR-367-charts-in-map-viewer.md)); symbols of
several layers, with marks that move along a line ([ADR-373](docs/adr/ADR-373-symbols-may-have-layers-and-move.md)); oriented imagery ([ADR-374](docs/adr/ADR-374-a-point-layer-may-hold-oriented-imagery.md)); and glow, a Location tool and
a welcome in scenes ([ADR-375](docs/adr/ADR-375-scene-viewer-light-place-and-welcome.md)). A hosted view may join two layers ([ADR-368](docs/adr/ADR-368-a-hosted-view-may-join-two-layers.md)). An organization shows a banner and access notices
([ADR-382](docs/adr/ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md)), and a group's items go in one file into a group of another Graticula server ([ADR-383](docs/adr/ADR-383-a-groups-content-goes-in-one-file.md)).

Around them: members, roles with editable privileges, groups and item sharing, with every
mutation audited and the log queryable; **webhooks**, an organisation's and a feature service's, posted signed to an
HTTPS address ([ADR-266](docs/adr/ADR-266-a-webhook-tells-another-system-what-changed.md)), carrying ArcGIS's `changesUrl` on a hosted service that tracks changes, whose `extractChanges` answers what changed between two generations ([ADR-311](docs/adr/ADR-311-extract-changes-on-hosted-layers-that-keep-history.md)); an item's **metadata and
comments** ([ADR-267](docs/adr/ADR-267-an-item-carries-metadata-and-comments.md)); a PDF's **first page as its picture**
([ADR-268](docs/adr/ADR-268-a-pdfs-first-page-is-its-picture.md)); import from GeoJSON, a zipped shapefile or a File
Geodatabase, or define an empty schema and fill it through `applyEdits`. **A basemap gallery** is a group whose
vector tile services and web maps every map offers as basemaps, one of them the default
([ADR-184](docs/adr/ADR-184-the-basemap-gallery-is-a-group.md)). **`graticula tools manifest`** writes a server's
data sources, services, groups, styles and sharing to one JSON file, by name and without credentials, and applies it
to another server ([ADR-183](docs/adr/ADR-183-the-catalogue-manifest.md), [docs/catalogue-manifest.md](docs/catalogue-manifest.md)).

OGC API Features (with Part 3's `filter` in Basic CQL2 text, [ADR-165](docs/adr/ADR-165-ogc-api-features-filters-in-basic-cql2.md)), WFS 2.0 and 1.1 ([ADR-168](docs/adr/ADR-168-wfs-1-1-0-is-spoken-too.md)), editable through WFS-T ([ADR-169](docs/adr/ADR-169-wfs-t-through-the-one-write-path.md)), and WMS 1.3.0 (taking an SLD with a request and answering GetStyles, [ADR-171](docs/adr/ADR-171-sld-at-the-wms-boundary.md)) are served as well — at `/wfs` and `/wms`, and at each service's own
address as ArcGIS gives it (`…/MapServer/WMSServer`, `…/ImageServer/WMSServer`, `…/FeatureServer/WFSServer`), with
image services as WMS layers ([ADR-162](docs/adr/ADR-162-ogc-at-a-service-s-own-address.md)), an image service's tiles
through WMTS at `…/ImageServer/WMTS` ([ADR-163](docs/adr/ADR-163-an-image-service-is-a-wmts.md)) and a map or image
service in Google Earth through `generateKml` ([ADR-164](docs/adr/ADR-164-generatekml-links-to-the-map.md)), an image
service's values as a WCS 2.0.1 coverage in GeoTIFF at `/wcs` and `…/ImageServer/WCSServer`
([ADR-170](docs/adr/ADR-170-image-services-are-wcs-coverages.md)), each of which its owner may turn off in Studio as ArcGIS Manager turns capabilities off ([ADR-166](docs/adr/ADR-166-ogc-faces-are-turned-off-one-by-one.md)) and whose documents carry the service's own description, keywords, fees and access constraints ([ADR-167](docs/adr/ADR-167-a-service-s-ogc-documents-describe-it.md)) and, for a European public body, its INSPIRE View and Download service settings ([ADR-172](docs/adr/ADR-172-inspire-view-and-download-services.md)) — and the vector tiles
through OGC API Tiles, TileJSON and WMTS 1.0.0 ([ADR-097](docs/adr/ADR-097-vector-tiles-through-ogc-api-tiles-tilejson-and-wmts.md));
[docs/](docs/) has the detail,
and [docs/reviews/](docs/reviews/) has the OGC CITE runs behind them.

## What is missing

On the front page on purpose. Each is a limit today, not a smaller version of something
that works.

- **PostGIS, Oracle, SQL Server, MySQL and MariaDB, for databases.** ~~No Oracle,~~ ~~No SQL Server,~~ ~~no MySQL,~~ No file geodatabase
  served in place. **Oracle since v1.0.441**
  ([ADR-205](docs/adr/ADR-205-a-registered-oracle-database-is-served-like-postgis.md)): a registered
  database's `SDO_GEOMETRY` tables are queried and edited in place, with Z and M, GlobalIDs, row versions and
  related records, and with attachments and a history where an administrator switches them on
  ([ADR-207](docs/adr/ADR-207-attachments-and-history-on-registered-layers.md), as for a registered PostGIS table) —
  no SDE, no versioning, a new row's key made by the database — and ~~an enterprise geodatabase on
  Oracle has to move first~~ ~~an Esri enterprise geodatabase's own `ST_GEOMETRY` tables are not read~~ since v2.0.24 a
  class of an Esri enterprise geodatabase on PostgreSQL, SQL Server or Oracle is read as it stands now, its `ST_GEOMETRY`
  included, and never edited ([ADR-389](docs/adr/ADR-389-a-geodatabase-class-is-read-as-it-stands-now.md)) — not yet tried against a geodatabase
  that ArcGIS itself made. **MySQL
  8.0 or later since v1.0.446** ([ADR-208](docs/adr/ADR-208-a-registered-mysql-database-is-served-like-postgis.md)), to the same scope:
  query, edit, related records, attachments beside the table or in the datastore, and a history kept by triggers —
  x and y only, since MySQL stores no Z or M, and a row version computed from the row. A history needs the server to
  let the connected user create triggers (`log_bin_trust_function_creators` where a binary log is written), and a
  refusal says so. ArcGIS Pro has no MySQL database connection, so it reaches these layers through the FeatureServer.
  The console's *Add a source* dialog registers both, beside PostGIS ([D-310](docs/architecture-debt.md), repaired in
  v1.0.447). **MariaDB 10.6 or later since v1.0.447**, as a dialect of the same provider
  ([ADR-209](docs/adr/ADR-209-mariadb-is-a-dialect-of-the-mysql-provider.md)): registered as a MySQL source, told apart when connected,
  to MySQL's scope. MariaDB cannot say whether a shape is valid, and does not enforce a column's reference, so a publish
  says validity was not measured and counts any rows held in another reference. **SQL Server 2016 or later since
  v1.0.449** ([ADR-210](docs/adr/ADR-210-a-registered-sql-server-database-is-served-to-read.md)): `geometry` and
  `geography` tables queried and edited in place, x and y, a `geography` box drawn as the client drew it and a clockwise
  polygon turned the way SQL Server reads it — with attachments since v1.0.450, and a history and related records as MySQL and Oracle have them, registered through
  the admin API (`kind: "sqlserver"`). The host loads ICU for its driver and pins the invariant culture. SQL Server does
  not run on arm64, so the demo does not carry it. **On every registered database but DuckDB** an administrator
  switches on, from the console, attachments and the recording of who created and last edited each feature and when —
  the four columns added to the table in one step since v1.0.450 ([ADR-212](docs/adr/ADR-212-editor-tracking-on-a-registered-layer.md)). No
  registered source serves vector tiles ([ADR-206](docs/adr/ADR-206-vector-tiles-are-served-from-the-datastore-only.md)).
  The other engines are deferred, not cancelled — [v1-scope.md](docs/v1-scope.md) §3a. **GeoParquet files are the one
  thing served where they lie** — in a folder on the server, or over `https://` and `s3://` — and
  only for reading (a DuckDB database file or a MotherDuck database is **edited since v1.0.449**,
  [ADR-211](docs/adr/ADR-211-attached-duckdb-and-motherduck-tables-are-edited.md), where it can be opened for writing): no edits, no attachments, no related records, and a distance filter only
  in a projected reference — every other spatial relation is decided by the geometry engine the
  Geometry service runs ([ADR-066](docs/adr/ADR-066-geoparquet-layers-read-by-duckdb.md) §3a,
  [ADR-067](docs/adr/ADR-067-duckdb-sources-beyond-a-local-folder.md)). A remote file is read over
  the network on every query, at the bucket's latency. **A DuckDB database file and a MotherDuck
  database are served the same way**, their tables read-only; a file's geometry reference has to be
  declared, because DuckDB does not keep one in a database file.
- **Single sign-on is new, and not yet proven against a real provider.** OpenID Connect (Entra ID,
  Keycloak, Okta, Google), LDAP and Active Directory, and SAML 2.0 (AD FS, Entra ID) sign people in,
  and their groups there can decide their role and groups here
  ([ADR-088](docs/adr/ADR-088-sign-in-through-an-openid-connect-provider.md),
  [ADR-089](docs/adr/ADR-089-directories-and-group-mapping.md),
  [ADR-090](docs/adr/ADR-090-sign-in-through-a-saml-provider.md)). Each is tested against a
  provider the test suite runs, OpenID Connect and SAML against a real Keycloak too, and the directory
  against Samba's Active Directory domain controller — **not yet against a real Entra ID, AD FS or a
  Windows domain controller**. With Keycloak as the SAML provider, turn off
  its client's *Client signature required*: this server does not sign its requests.
  There is no SCIM: an account is made at its first sign-in or by hand, and a change of groups
  reaches this server at the person's next sign-in. Nested Active Directory groups are not
  followed, a SAML assertion must not be encrypted, and signing out ends this server's session only.
  **A certificate or a smart card (PKI)** signs people in through the server's own TLS or a trusted proxy such as
  Caddy, and `generateToken` and the ArcGIS API for Python's `cert_file` take it
  ([ADR-315](docs/adr/ADR-315-a-member-signs-in-with-a-client-certificate.md)); **Windows sign-in (IWA)** is
  Kerberos, tried against Samba's Active Directory domain and not yet from a browser on a domain computer or from
  ArcGIS Pro ([ADR-316](docs/adr/ADR-316-a-member-signs-in-with-windows.md)).
- **Several organisations in one deployment are new.** Each — a joint venture, say — has its own members,
  groups, content and administrator at its own host name, and PostgreSQL's row-level security keeps their rows apart;
  a group may admit another organisation's members, which is the only route between them, and one system
  administrator runs the machine above them all
  ([ADR-204](docs/adr/ADR-204-one-deployment-holds-several-organisations.md), [deployment §4](docs/deployment.md)).
  The server must connect as a role the security binds. Names are each organisation's own — services, folders,
  groups, data sources, usernames and the rest; only the managed datastore's is the server's — and so are custom
  roles; the built-in roles are shared, and fixed while there are several organisations. A member sees the groups
  of other organisations they are in on their own Groups page, and opens each at its organisation's host. Two
  organisations may partner, as in ArcGIS Online's partnered collaboration, and a group may admit only partners'
  members ([ADR-219](docs/adr/ADR-219-two-organisations-partner-before-their-groups-mix.md)); collaboration
  coordinators are not built. **Two servers collaborate too since v2.0.24**: groups linked across them keep their items the same, with
  ArcGIS's own collaboration operations — between Graticula servers, not with an ArcGIS portal, whose exchange is not published
  ([ADR-372](docs/adr/ADR-372-deployments-may-collaborate.md)). An item may also be shared with **all organizations on this server** — read by every
  organisation's signed-in members and by nobody anonymous — with its own privilege, held by administrators; ArcGIS
  clients see it as the organisation, and Studio's search finds it from another organisation
  ([ADR-220](docs/adr/ADR-220-an-item-may-be-shared-with-every-organisation.md)).
- **A second factor and API keys are new.** A member with a password here turns on
  a code from an authenticator app in the console or at `/rest/auth/second-factor`, and every sign-in page asks for
  it; a token request cannot carry one and says so ([ADR-201](docs/adr/ADR-201-a-member-may-have-a-second-factor.md)).
  Scripts sign in as a service account with an API key, sent as an ArcGIS token, which reaches the ArcGIS
  faces and never administers or owns anything
  ([ADR-200](docs/adr/ADR-200-service-accounts-sign-in-with-api-keys.md)); service accounts and their keys are
  made in Studio › Organization › Security, a key shown once. **A group may be public again**, found by
  anybody in the portal's group search ([ADR-199](docs/adr/ADR-199-a-group-may-be-public.md)).
- **Terms of use, content categories and favourites are new.** An item states its licence and sits in the
  organisation's categories, both in the portal's item document and `categorySchema`, and both are set on the item's
  page in Studio; the categories themselves are kept under Organization; a member keeps favourites, listed in
  Content ([ADR-202](docs/adr/ADR-202-an-item-has-terms-categories-and-favorites.md)). **A document — a PDF, Word or
  PowerPoint file, or a picture — is an item of its own**, uploaded from New item and downloaded, shared, replaced
  and deleted from its page ([ADR-188](docs/adr/ADR-188-a-document-is-an-item.md)).
  **A deleted service, image service, web map or document waits in the recycle bin for 14 days**, its hosted data with it, and
  comes back with its id ([ADR-203](docs/adr/ADR-203-a-deleted-item-waits-in-the-recycle-bin.md)); an image
  service waits with the image uploaded for it.
- **Offline editing works for hosted layers.** `createReplica` and `synchronizeReplica` write and read the mobile
  geodatabase ArcGIS clients use, derived by observing files Esri servers produce and disclosed
  ([ADR-288](docs/adr/ADR-288-offline-sync-is-in.md)). ArcGIS Field Maps takes an on-demand or a **preplanned map area**
  of a Graticula map, basemap included, collects with the network off and syncs both ways — rows, Z, attachments, and
  conflicts resolved last-to-arrive — measured on Android. An attachment keeps the GlobalID a device gave it, and
  attachment changes reach devices from a record the database writes
  ([ADR-290](docs/adr/ADR-290-attachments-keep-their-globalid-and-their-changes-are-recorded.md)). Areas are made in
  Studio or through `Utilities/OfflinePackaging`, and refreshed on a schedule. ArcGIS Pro's *Download Map* and *Sync*
  work; with *Include basemap & tile layers* ticked, Pro 3.7's own vector tile export stops, and it stops the same way against Esri's sample server and Esri's basemap (D-425). Sync is for
  hosted PostGIS layers only. An upload is read in a separate, bounded process.
- **Analysis is built in.** The portal names a Spatial Analysis Service, as ArcGIS Enterprise's does, whose `AggregatePoints`, `JoinFeatures`, `SummarizeWithin`, `FindCentroids`, `CreateBuffers`, `DissolveBoundaries`, `MergeLayers` and `OverlayLayers` run as jobs, with the options ArcGIS documents for them — square and hexagon bins, a summary by a field's values, one- and many-to-one joins, one-sided and flat-ended buffers, snapping ([ADR-222](docs/adr/ADR-222-geoprocessing-is-built-in-analysis-tools.md)). They read this server's hosted layers or a feature collection sent with the request, and write a new hosted layer, overwrite one of yours, or return the result unsaved. Studio runs them from a hosted layer's page (*More › Analyze…*) and from the map's *Analysis* panel, which adds the result to the map; the ArcGIS API for Python runs them with its own functions. ~~`ExtractData` is not built.~~ Since v2.0.24 there are 23 more tasks here and 89 more at the raster service, among them `ExtractData`, hot spots, travel areas, watersheds, zonal statistics, classification and solar radiation; `EnrichLayer` and `CreateThresholdAreas` need Esri's demographic data and are not built ([ADR-376](docs/adr/ADR-376-the-analysis-tasks-arcgis-has-run-here.md)). **Raster analysis** ([ADR-325](docs/adr/ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md)): the portal also names a Raster Analysis Service, whose `GenerateRaster` runs a raster function chain — slope, aspect, hillshade, remap, clip, map algebra over one or more image services — as a job, in blocks, and writes the result as a new hosted image service in the caller's content; Studio offers it on an image service's page as *Save as new layer*, and the ArcGIS API for Python's `generate_raster` and an imagery layer's `save()` make it too. ~~Its other tasks are not built.~~ An organization registers a **raster function of its own** in Python, and image services answer it by name beside the built-in ones; on Linux only, as the tools ([ADR-395](docs/adr/ADR-395-a-registered-python-function-is-a-raster-function.md)). **Python toolboxes** ([ADR-223](docs/adr/ADR-223-user-tools-run-sandboxed-on-grapy.md)): a member holding `content:publishTools` publishes a `.pyt` written against grapy (`import grapy as arcpy`, arcpy's documented names over GeoPackage, shapely and pyproj), and each of its tools is a GPServer task. A run is a process of its own that fences itself before the toolbox is imported — Landlock, seccomp, no network, limits on memory, CPU, files and time — reads hosted layers handed to it as files, and its feature class outputs are published as the caller's layers. On Linux only: elsewhere tools are refused unless an operator opts into an unsafe development setting. grapy aims at every name arcpy has whose answer this server's own data can give ([ADR-224](docs/adr/ADR-224-grapy-aims-at-arcpys-whole-buildable-surface.md)): vector and raster tools, Z and M, image services handed to a tool as rasters, topology and relationship classes, network datasets with route solving, branch versioning — each held in the tool's GeoPackage — TINs and LAS datasets, read from LAS files ([ADR-229](docs/adr/ADR-229-grapy-holds-las-datasets-and-tins.md)), and mosaic datasets, read as one raster by their mosaic method as this server's image services draw them ([ADR-230](docs/adr/ADR-230-grapy-holds-mosaic-datasets.md)). Where Esri's documentation leaves the method open, the tool is built as the literature's standard method, marked as an *equivalent* and saying so when it runs. Every other name refuses with its reason, and the status page counts all three.
- **Geocoding from your own addresses, or through a Photon you run.** A point layer of addresses becomes a locator (*New item › Locator*) that answers `GeocodeServer` with suggestions, candidates scored out of 100, reverse and batch geocoding, matching Turkish and English addresses misspelled or abbreviated; the portal names it to ArcGIS clients beside Photon. Organization › Settings › Geocoding sets the order clients try locators in, a locator's layer and field mapping can be changed after it is made, and Studio warns when a locator is shared more widely than the layer it reads, because it answers from its own index. ~~It finds address points only: no street-range interpolation~~ Since v2.0.24 it also reads street lines with house-number ranges, alone or beside the points, and finds intersections ([ADR-380](docs/adr/ADR-380-a-locator-finds-numbers-along-streets.md), [ADR-326](docs/adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md)). Separately, when an operator points the server at a [Photon](https://github.com/komoot/photon) instance, `Utilities/Geocode/GeocodeServer` answers with suggestions, address and place search and reverse geocoding, which the Maps SDK Search widget and the ArcGIS API for Python have read. Without that setting the service is not there at all. Photon searches OpenStreetMap, so house numbers are only as good as OpenStreetMap's. Pro has not used either service yet. The showcase does not run one ([ADR-258](docs/adr/ADR-258-an-optional-photon-adapter-behind-geocodeserver.md)).
- **Routing over your own streets.** A line layer of streets publishes as a network analysis service that answers ArcGIS's routes, service areas and closest facility, with one-way streets, speeds or travel times, point barriers and directions in English or Turkish; the Maps SDK and the ArcGIS API for Python have solved all three through the portal's utility services. It is our own solver, without turn restrictions, a road hierarchy, time windows or traffic. An operator can instead point the server at a [Valhalla](https://github.com/valhalla/valhalla) router they run, behind the same operations ([ADR-322](docs/adr/ADR-322-a-network-analysis-service-over-a-line-layer.md), [ADR-323](docs/adr/ADR-323-an-optional-valhalla-adapter-behind-naserver.md)).
- **ArcGIS Pro is licensed by Esri, not by this server.** Pro adds Graticula as a portal for content and
  services and takes its licence from ArcGIS Online, an ArcGIS Enterprise portal, a single-use authorization or
  ArcGIS License Manager. Graticula does not issue Pro licences, in a release or in a test build
  ([ADR-285](docs/adr/ADR-285-graticula-does-not-license-arcgis-pro.md)).
- **No *New ArcGIS Server* connection.** That handshake is SOAP; it is not built and not
  planned. A portal connection reaches the same content.
- **Backup is the server's own command, and so is restore.** `graticula backup` and
  `graticula restore` take the database, the imagery and the certificate, and refuse a
  backup of another key or a newer schema; the secret key is never in a backup
  ([ADR-193](docs/adr/ADR-193-backup-and-restore-are-the-server-s-own-commands.md)). System › Backups takes,
  downloads and deletes one from the console, keeps the newest few on a daily schedule, **validates** one into a
  scratch database, and **restores** one through the admin API: the site answers nothing until it ends, everyone is
  signed out, and the database it replaces is kept
  ([ADR-317](docs/adr/ADR-317-validate-and-restore-through-the-admin-api.md)).
- **Publishing from Pro is hosted feature layers, and map image layers by reference.** *Share As
  Web Layer* with *Copy all data → Feature* and *Overwrite Web Layer* work
  ([ADR-191](docs/adr/ADR-191-arcgis-pro-publishes-hosted-feature-layers.md)). A map image layer
  publishes only with *Reference registered data*: its tables must be in a registered PostgreSQL
  database Pro connects to as the registered database user, and a query layer only as a plain
  `select` of one table's columns — a filter, a join or an expression is refused with the reason
  ([ADR-299](docs/adr/ADR-299-pro-publishes-by-reference-to-a-registered-database.md)). Tile and
  vector tile layers do not publish. A map image layer keeps the symbology Pro drew it with; its
  labels, and pop-ups set in Pro, are not carried.
- **Migration reads ArcGIS Server only, and moves definitions, not data.**
  `graticula tools inventory` reports what would come across and what would not;
  `graticula tools migrate plan|apply` publishes the layers' definitions — their drawing and
  field aliases — over tables already registered here
  ([ADR-081](docs/adr/ADR-081-migration-publishes-definitions-over-registered-tables.md)).
  Sharing, editing settings, domains and subtypes are not carried, and GeoServer is not read.
- **Labels, script by script.** Latin, Greek, Cyrillic, Armenian, Georgian and Thai label on
  every face. **Arabic and Hebrew** label on every face, and MapLibre needs its RTL text plugin
  to draw them right to left and joined. **Devanagari, Bengali and Tamil** are drawn correctly
  on map images and **unshaped by MapLibre**, which does not form conjuncts. **Chinese, Japanese
  and Korean are not in the published image**: build it with `--build-arg GLYPHS_CJK=1`, which
  adds about 53 MB. Scripts outside these — Gurmukhi, Telugu, Sinhala, Ethiopic and others — are
  not carried ([ADR-100](docs/adr/ADR-100-labels-in-more-scripts.md)).
- **Several machines and a database standby are built, not yet run in production.** A site of two or more machines
  behind Caddy, with a rolling upgrade ([ADR-012](docs/adr/ADR-012-clustering.md)), and a PostgreSQL standby the
  server promotes by itself when the primary is lost and every machine agrees — about 12 s on one computer — with a
  returned old primary fenced and never written to
  ([ADR-319](docs/adr/ADR-319-the-platform-store-fails-over-to-a-standby.md)). All of it is tested on one computer, and
  `compose.standby.yaml` has been run on Docker: the primary's container killed, the standby promoted and written to
  about 11 s later, the old container started again and turned into the new standby by itself. A server that refuses to
  serve — an un-migrated store, say — stays up and answers 503 with the reason, so a host reboot brings it back
  ([ADR-318](docs/adr/ADR-318-a-refusing-server-stays-up-and-says-why.md)), measured on Docker by restarting its daemon.

## Quickstart

Docker and Docker Compose. Nothing else — no .NET SDK, no PostgreSQL, no `openssl`.
These four commands are rehearsed on every push from an empty machine, so this section
is checked rather than remembered.

```bash
# Optional: pin a release rather than following `latest`. Both images are on GHCR and
# compose.yaml pulls them; with no network it builds from this repository instead.
export GIS_TAG=2.0.25

# 1. A key to seal registered data source credentials. There is no default, deliberately:
#    a published default key would make every credential in every deployment that forgot
#    to change it readable from a backup.
docker compose run --rm --no-deps server keygen
echo "GIS_SECRET_KEY=<the value it printed>" > .env

# 2. Create the schema. Explicit, never automatic — an old image started by accident must
#    not silently rewrite a newer schema.
docker compose run --rm server migrate --apply

# 3. Start.
docker compose up -d

# 4. The server has no administrator, so it refuses everything except setup and writes a
#    one-time token to its log.
docker compose logs server | grep -A2 "SETUP REQUIRED"

curl -k -X POST https://localhost:8443/rest/setup \
  -H "Content-Type: application/json" \
  -d '{"token":"<the token>","name":"root","password":"a properly long password"}'
```

`-k` because the server generates a self-signed certificate on first run and keeps it in a
volume. It survives a container replacement; install a real one when you have one.

`docker compose down` and `up` keeps the platform database, your registrations, accounts,
sessions and the serving certificate. Only `down -v` destroys it.

**The server tells graticula.com that it is running.** Ten minutes after it first starts, and then once a week, it
sends a random id (made once, kept in its database) and its version, and nothing else; graticula.com keeps the city
the request came from, the network with its last part cut off (a /24) and who holds that network — never the whole
address — and forgets an install it has not heard from for a year. `GIS_TELEMETRY=off` in `.env` (`GRATICULA_TELEMETRY=off` outside compose) turns
it off, and the log says at every start which it is. The same switch governs the daily read of a public announcements file
(security releases, for its administrators), which sends nothing
([ADR-352](docs/adr/ADR-352-a-server-tells-graticula-com-it-is-running.md), [deploy/telemetry](deploy/telemetry/README.md)).

### Something to look at, with no database of your own

The four commands leave a server with nothing in it. If you have a PostGIS full of tables,
skip to the next section. If you are here to look at the thing, this is the shortest path from
*it started* to *a client can open it* — the compose file already registers its own datastore,
and an import puts a layer in it.

```bash
TOKEN=$(curl -sk -X POST https://localhost:8443/rest/auth/login \
  -H "Content-Type: application/json" \
  -d '{"name":"root","password":"a properly long password"}' | jq -r .token)

cat > places.geojson <<'EOF'
{"type":"FeatureCollection","features":[
 {"type":"Feature","properties":{"name":"Kadikoy"},
  "geometry":{"type":"Point","coordinates":[29.0257,40.9903]}},
 {"type":"Feature","properties":{"name":"Besiktas"},
  "geometry":{"type":"Point","coordinates":[29.0060,41.0430]}},
 {"type":"Feature","properties":{"name":"Uskudar"},
  "geometry":{"type":"Point","coordinates":[29.0150,41.0226]}}]}
EOF

curl -sk -X POST https://localhost:8443/admin/hosted/import \
  -H "Authorization: Bearer $TOKEN" \
  -F "name=places" -F "file=@places.geojson" -F "sharing=public"
```

It is a FeatureServer at
`https://localhost:8443/rest/services/hosted/places/FeatureServer/0` that any client can open
without signing in — `sharing=public` is what makes that true. An import is private to whoever
made it unless it says otherwise, so leave the line out for anything that is not a demonstration.
The console at
`https://localhost:8443/server/` will now show you a server with something in it. A zipped
shapefile or a File Geodatabase goes in through the same address.

### Publishing something

Sign in, test a database before registering it, register it, then publish a table.

```bash
TOKEN=$(curl -sk -X POST https://localhost:8443/rest/auth/login \
  -H "Content-Type: application/json" \
  -d '{"name":"root","password":"a properly long password"}' | jq -r .token)

# Creates nothing, and tells you which of the three failure classes you have: unreachable,
# connected but unprivileged, or connected but with nothing publishable.
curl -sk -X POST https://localhost:8443/admin/datasources/test \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"connectionString":"Host=your-db;Port=5432;Database=gis;Username=...;Password=..."}'

curl -sk -X POST https://localhost:8443/admin/datasources \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"my-postgis","connectionString":"..."}'

# Layers are private to their owner until shared.
curl -sk -X POST https://localhost:8443/admin/layers \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"places","dataSourceId":"<id>","schemaName":"public",
       "tableName":"places","geometryColumn":"geom","identityColumn":"objectid",
       "objectIdColumn":"objectid","srid":4326,"geometryType":"Point",
       "sharing":"public"}'
```

It is then a FeatureServer at
`https://localhost:8443/rest/services/places/FeatureServer/0`, discoverable from
`/rest/info` the way any ArcGIS client expects.

**A folder of GeoParquet files instead of a database.** Put the folder under `./geoparquet`
(compose mounts it read-only at `/data/geoparquet`, the only directory the server reads files
from — mount it writable if a DuckDB database file in it is to be edited, and know that while it is registered no
other program can open that file), register it by name, and publish a file the same way — its schema is `main` and its table
is the file name. The reference, the geometry column and the identity are read from the file, and
a publication that disagrees with them is refused.

```bash
curl -sk -X POST https://localhost:8443/admin/datasources \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"reference","kind":"geoparquet","path":"istanbul"}'
```

**GeoParquet in S3 or on the web.** An `s3://bucket/prefix/` — every `.parquet` file directly under
it is a table — or one `https://…/name.parquet`. A public bucket needs only its region; a private
one takes an access key, and an S3-compatible store an `endpoint`. The secret is sealed and never
read back. A location that resolves to a private or loopback address is refused unless the
deployment sets `Graticula__RemoteDataAllowPrivate=true`. **The same check runs at every connection**,
redirects included: DuckDB reaches remote locations through a proxy inside the server that resolves
each destination and refuses a private one at the moment of connecting
([ADR-067](docs/adr/ADR-067-duckdb-sources-beyond-a-local-folder.md) condition 2). A deployment that
allows private addresses runs without it.

```bash
curl -sk -X POST https://localhost:8443/admin/datasources \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"boundaries","kind":"geoparquet-remote",
       "url":"s3://overturemaps-us-west-2/release/2026-07-22.0/theme=divisions/type=division_area/",
       "region":"us-west-2"}'
```

**A DuckDB database, on this server or in MotherDuck.** Every table in the `main` schema with a
`GEOMETRY` column is a table to publish. A `.duckdb` file lives under `./geoparquet` like a folder does,
and is registered with the EPSG code its geometry is in: DuckDB 1.5.5 does not keep a reference in a
database file, so the registration says it, and a table whose coordinates cannot be in that reference
is refused when it is published. A MotherDuck database is registered by name with an access token from
MotherDuck's *Settings → Access Tokens*; its tables usually say their own reference. MotherDuck is off
unless the deployment sets `Graticula__MotherDuck=true` (`GIS_MOTHERDUCK=true` in `.env`), and the server
then downloads MotherDuck's extension from DuckDB's repository into its state volume the first time it is
used — the image does not carry it, because MotherDuck's terms do not say anybody else may redistribute it.

```bash
curl -sk -X POST https://localhost:8443/admin/datasources \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"cadastre","kind":"duckdb","path":"istanbul/cadastre.duckdb","srid":4326}'

curl -sk -X POST https://localhost:8443/admin/datasources \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"demo","kind":"motherduck","database":"graticula_demo","token":"'"$MOTHERDUCK_TOKEN"'"}'
```

### A service of several layers, in one act

One table is one layer. A service of several — with group layers, in a chosen order — is a
single request, written in one transaction or not at all. There is no empty container to make
first and fill afterwards here: a service is composed with its layers
([ADR-057](docs/adr/ADR-057-composing-and-publishing-a-service.md)). An ArcGIS client that works the
other way — the ArcGIS API for Python's `create_service` and `create_view` — is answered by the portal's
`createService` and the service's `addToDefinition`
([ADR-257](docs/adr/ADR-257-portal-content-adds-are-doors-onto-import.md) §11).

```bash
curl -sk -X POST https://localhost:8443/admin/publish \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"cadastre","folder":"hosted","sharing":"private",
       "srid":3857,
       "capabilities":["Query"],
       "nodes":[
         {"layer":{"name":"parcels","dataSourceId":"<id>","schemaName":"public",
                   "tableName":"parcels","geometryColumn":"geom","identityColumn":"objectid",
                   "objectIdColumn":"objectid","srid":4326,"geometryType":"Polygon"}},
         {"group":"Planning","layers":[
           {"name":"zoning","dataSourceId":"<id>","schemaName":"public",
            "tableName":"zoning","geometryColumn":"geom","identityColumn":"objectid",
            "objectIdColumn":"objectid","srid":4326,"geometryType":"Polygon"}]}]}'
```

`srid` is the reference the whole service answers in, whatever its tables are stored in —
reprojection happens on the way out. Where a grid has no EPSG code, send `sridWkt` with the
definition instead; the two are exclusive and the server refuses a reference it cannot project
to before it writes anything.

`capabilities` is a ceiling and never a grant: what a caller may do is that set intersected with
their privileges and with what the data supports. `servesFeatures` and `servesTiles` turn the
two faces on and off.

The same act has a screen — **Server › Publish** — which composes the tree by dragging tables
out of the registered databases, draws the result out of those databases *before* any of it is
published, and sends this request when you press Publish.

### If nobody can administer it any more

A store with accounts and no administrator cannot be recovered from the API, because every
route that would fix it needs the privilege that is missing. Setup does not re-arm itself:
a server that printed a fresh credential whenever the last administrator disappeared would
be printing one for whoever arranged that.

```bash
GRATICULA_ADMIN_PASSWORD='a properly long password' \
  docker compose run --rm -e GRATICULA_ADMIN_PASSWORD server \
  tools admincreator --name root
```

It refuses on a store that already has an administrator. `docker compose run --rm --no-deps
server --help` lists this and the other commands.

## Building

```bash
dotnet build
dotnet test --filter "Category!=Integration"
```

Integration tests need a PostgreSQL and are excluded by default. They **fail rather than
skip** when asked for without one — a test that goes green with its subject absent is worse
than no test, and this project has caught three instruments lying already.

```bash
export GRATICULA_TEST_PG="Host=localhost;Port=55432;Database=gis;Username=gis;Password=gis"
dotnet test --filter "Category=Integration"
```

One architecture test needs PROJ's own register rather than a database. `AxisOrder`'s table
is baked into the assembly ([ADR-060](docs/adr/ADR-060-the-axis-order-comes-from-the-register.md)),
and the whole cost of baking it is that it can fall behind EPSG — so the check regenerates
the file with `tools/axis-order.py` and compares bytes. PostGIS ships the register:

```bash
docker cp gis-experiment-postgis:/usr/share/proj/proj.db /tmp/proj.db
export GRATICULA_TEST_PROJ_DB=/tmp/proj.db
```

The conformance suite needs a **running server** and a fixture name for each shape it
checks. It also fails rather than skips, and each failure names the variable it wanted, so
a first run reads as a checklist. The fixtures cannot be discovered from the catalogue: a
published layer may legitimately have no tiles, and a server that had silently gone back to
one layer per service would pass every suite that looked for "a service".

```bash
export GRATICULA_TEST_URL="https://127.0.0.1:8443"
export GRATICULA_TEST_USER="root"
export GRATICULA_TEST_PASSWORD="…"
export GRATICULA_TEST_QUERYABLE="buildings"                     # a feature service
export GRATICULA_TEST_MULTILAYER="hosted/EarlyAlert_Reports_HD" # more than one layer
export GRATICULA_TEST_GROUPED="hosted/EarlyAlert"               # contains a group layer
export GRATICULA_TEST_TILE_SERVICE="hosted/parcels"             # has a VectorTileServer
export GRATICULA_TEST_EDITABLE="editable"                       # layer 0 accepts edits
export GRATICULA_TEST_LARGE="hosted/many"                       # enough features to queue
export GRATICULA_TEST_LOG="/var/log/graticula/server.log"       # the file the server writes
```

The last two are not fixtures in the same sense and are listed here because a first run
asks for them and this file did not. `GRATICULA_TEST_LARGE` needs a layer with enough
features that admission control has something to queue
([ADR-046](docs/adr/ADR-046-admission-control-bounds-the-queue-not-the-wait.md)).
`GRATICULA_TEST_LOG` is the path the server is writing to, because
[ADR-015](docs/adr/ADR-015-authentication.md) condition 2 requires redaction to be asserted
against real log output rather than against the call that produced it.

The console suite drives a real browser and finds one on the path by itself; set
`GRATICULA_TEST_CHROME` to a Chrome or Chromium executable when it cannot. It fails rather
than skips for the same reason as everything above: a console test that passes with no
browser has asserted that the console behaves.

## The record

Every decision here has an ADR with the alternatives it beat, every assumption has the
status of its evidence, and every temporary compromise has the condition that forces it to
be repaid. If you disagree with a choice, the argument it lost is written down.

```bash
python tools/status-page.py    # writes docs/status.html
```

Nothing on that page is typed by hand — the two versions that were went stale within a day,
and a status page that is wrong is most confidently wrong about whatever changed last.

- [docs/v1-scope.md](docs/v1-scope.md) — what is being built, and what was cut
- [docs/open-questions.md](docs/open-questions.md) — uncertainty is recorded, not hidden
- [docs/architecture-debt.md](docs/architecture-debt.md) — compromises, with repayment triggers
- [docs/reviews/](docs/reviews/) — three independent adversarial reviews and the OGC CITE runs
- [docs/build-vs-adopt-policy.md](docs/build-vs-adopt-policy.md) — what we write and what we
  adopt. No library type may appear in a core signature, and that is a build failure rather
  than a convention
- [benchmarks/mvt-generation/RESULTS.md](benchmarks/mvt-generation/RESULTS.md) — three
  measured rounds against 6.5 million OpenStreetMap polygons. Benchmark code is disposable
  and never promoted; the findings are what carried into the production types
- [CONTRIBUTING.md](CONTRIBUTING.md) · [SECURITY.md](SECURITY.md)

## Licence

**Graticula Community License 1.1** — source-available. Use it, run it commercially,
deploy it for clients, host it for third parties as a paid service, and pass on unmodified
copies. What needs the copyright holder's written permission is changing it: modifying it,
building on it, or distributing or running a modified version. Configuration through its
documented settings, environment variables and APIs is not a change
([ADR-180](docs/adr/ADR-180-the-outbound-licence-is-the-community-licence.md)).

Contributions are not accepted for now.

Releases up to and including v1.0.352 were published under the Elastic License 2.0
([ADR-047](docs/adr/ADR-047-the-outbound-licence-is-elastic-2.md)) and stay under it.

See [LICENSE](LICENSE), [NOTICE](NOTICE) and
[DEPENDENCY-LICENSES.md](DEPENDENCY-LICENSES.md).
