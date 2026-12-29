# ADR-320 — Graticula runs ArcGIS Dashboards items: Studio's own runtime and designer, whose format is the item's JSON

| | |
|---|---|
| **Status** | `ACCEPTED` — every condition discharged by 2026-12-09; `ACCEPTED WITH CONDITIONS` until then |
| **Confidence** | `MEDIUM` — the format was read from 21 real items of two families and, on 2026-12-09, from one the Dashboards app wrote at 4.33.0 with every widget the designer makes (§4); the runtime is tested headless against fixtures of both families and of the 4.33.0 shapes, ArcGIS opened a dashboard Studio's designer saved and Studio opened one the app authored (conditions 2 and 3). What keeps it at `MEDIUM` is §7: a gauge's thresholds are drawn differently by ArcGIS (D-535), and a data expression runs in the page over at most 5,000 records a layer (D-536) |
| **Decided** | 2026-11-24, **by owner decision** for Enterprise 12.2 band 2, group 3. The owner answered *"devam"* to a report naming groups 3–4 as waiting, and on Dashboards chose *"Kendi çalıştırıcımız, ArcGIS JSON'unu okur"* — "our own runtime, which reads ArcGIS's JSON": a dashboard runtime and designer in Studio whose format **is** the ArcGIS Dashboards item JSON, derived by observing real items as [ADR-288](ADR-288-offline-sync-is-in.md) derived the sync format, so that a dashboard built in ArcGIS and moved here opens here. Every point neither the owner's answer, Esri's public pages nor an earlier ADR settles is marked `INFERRED` in §5 and listed in §7 |
| **Supersedes** | — (amends [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) §3.3 for the `Dashboard` type only) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

> **Amended 2026-12-29 by [ADR-384](ADR-384-studio-runs-and-builds-stories-and-instant-apps.md) §5.4.** An embedded page, picture or video of a site the administrator
> allows is shown in its place; any other site's is still a link. This origin may frame the dashboard page. The designer tells the author
> before it writes over a change made in another tab or by somebody else (§5.6 there). *Added rather than rewritten.*

---

## 1. Context

[ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) made a Dashboard an item this server
keeps, and §3.3 said **kept, not run**: the JSON is stored for ArcGIS Dashboards to read, and nothing here draws it. An
organisation moving off ArcGIS Enterprise brings its dashboards as items it can no longer open, and the Enterprise 12.2
comparison ([enterprise-12-2-gap.md](../research/enterprise-12-2-gap.md), band 2) listed Dashboards among the apps a
portal user expects to run.

The ArcGIS Dashboards app is Esri's and is not redistributable; its JSON format is not published. What is public is what
the app does — widgets, selectors, actions, data sources — on doc.arcgis.com, and what is observable is the JSON every
`Dashboard` item carries. That is the same position ADR-288 was in with the mobile geodatabase, and it was answered the
same way: read real data, write a specification in our own words, build from it, and test against the real client.

## 2. Alternatives considered

### Alternative A — Keep ADR-264 §3.3: store, do not run

**For.** No work, no format to track. **Against.** The owner chose otherwise; a migrated dashboard is a dead item.
Not chosen.

### Alternative B — Serve Esri's Dashboards app against this portal

**For.** Pixel-identical. **Against.** Dashboards is not distributed for self-hosting (unlike Experience Builder's
Developer Edition, ADR-321), so there is nothing to run. Not available.

### Alternative C — A dashboard format of our own, with an importer

**For.** Free to design. **Against.** Two formats, an importer that drifts, and a dashboard saved here that ArcGIS cannot
open. The owner's answer names the ArcGIS JSON as the format. Not chosen.

### Alternative D — Studio's own runtime and designer over the ArcGIS JSON (chosen, by owner decision)

## 3. Counterarguments to the preferred option

- **An undocumented format moves.** Two families were seen in four years (§4); a third will come. The reader keys on the
  structure, not on a version number, and an unknown widget is a named placeholder rather than a failure (§5.3), so a
  new version degrades instead of breaking. That limits the damage; it does not remove the tracking.
- **"Opens here" is a promise about fidelity we cannot fully keep.** Arcade data expressions need FeatureSets, which
  Studio's interpreter refuses (ADR-313, D-476), and conditional formatting is drawn only in part. Each gap is a named
  placeholder or a debt (D-499…D-503), not a silent difference.
- **The designer writes a format it does not own.** Whether ArcGIS opens what it writes is measured, not assumed
  (condition 2).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Two JSON families: a numeric `version` (27…47) with top-level widgets and layout, and a string `version` (`4.30.0`) under `desktopView` | 21 items of a test portal, ArcGIS Enterprise 2025.2, read 2026-11-24 | [dashboards-item-format.md](../research/dashboards-item-format.md) §1 |
| Layout is a tree of stack, tabs and item elements with fractional sizes | same | §2 |
| Data reaches widgets as feature-service queries with statistics; sources are item layers, map layers or Arcade expressions | same | §4; <https://doc.arcgis.com/en/dashboards/latest/get-started/understand-data-sources.htm> |
| Selection changes drive filter, zoom, pan and flash actions on targets addressed as `widget#dataset` or `map#layer`, by attribute or geometry; *render only when filtered* | same, and the public actions page | §6; <https://doc.arcgis.com/en/dashboards/latest/create-and-share/actions.htm> |
| The current family as the Dashboards app writes it at `4.33.0` (`authoringAppVersion` `4.33.0+…`): the number selector is `numericSelectorWidget` (`selectionType`, `operator`, `displayType`, `constraint` `{type: "fixed", lowerLimit, upperLimit}`, `firstDefault`/`secondDefault`, `increment`, no dataset) and filters a range `BETWEEN` its two values whatever its `operator`, at once with its defaults; a table keeps its fields in `dataSettings` (`features` with `valueFields`, or `groupByValues` with `fieldName`) and its columns in `columnSettings`; a details widget has `showTitle`/`showContents`/`showMedia`/`showAttachments` and no template; placeholders are named by kind (`{field/x}`, `{calculated/value}`, `{item/title}`, `{app/locale}`); a statistic's output name is `COUNT_OBJECTID` and its kin; a gauge's colours are `chartConfig.axes[0].guides` named `background` and `value`; data expressions are `arcadeDataSourceItems` read through `arcadeDataSource` datasets, and ArcGIS pushes their `GroupBy` down to a statistics query | A dashboard authored on the test portal (Enterprise 2025.2) with the Dashboards app, driven headless, over a 24-feature synthetic layer of this server, its `/data` read and kept outside the repository (2026-12-09) | [dashboards-item-format.md](../research/dashboards-item-format.md) §11 |
| A geometry filter sends the selected feature's own geometry: one point selected in a list gave the target's statistics query `geometry {x, y}`, `geometryType: esriGeometryPoint`, `inSR: 4326`, `spatialRel: esriSpatialRelIntersects` | the same portal, the app's requests read in the browser (2026-12-09) | §11 |
| ArcGIS Dashboards 4.33 offers an indicator no colour thresholds and ignores `colorThresholds` on one; it draws a gauge's | the same portal: thresholds written into a Studio-saved item, drawn by the app (2026-12-09) | §11 |
| The server already answers every query a widget needs — `outStatistics`, `groupByFieldsForStatistics`, `orderByFields`, `returnDistinctValues`, date literals and `CURRENT_TIMESTAMP` arithmetic | `FeatureServerQueryParameters.cs`, `WhereClause.cs` | this repository |

## 5. Decision

1. **Where it runs.** A page of its own, `/studio/dashboard.html?id={itemId}`, beside `webmap.html` and `scene.html`,
   which is how Studio opens a web map and a scene. The designer is the same page with `#mode=edit` (or `?mode=edit`),
   as ArcGIS's own designer is addressed. A Dashboard item's page in Studio offers **Open dashboard** and, to whoever may
   change it, **Edit**; **New item › Dashboard** creates one. `GET /apps/dashboards/{id}` — the address ArcGIS gives a
   dashboard — answers 302 to the page, so a link written in ArcGIS keeps working (`INFERRED`: no other client is known
   to depend on it). ADR-264 §3.3 is reopened for this type and no other.
2. **Which JSON.** Both observed families, normalised by one reader (`dashboard-core.js`) into one model. The reader
   keys on structure (`desktopView` present or not), not on the number. Anything it does not know is kept, untouched,
   and written back on save, so a round trip through the designer loses nothing it did not change.
3. **Which widgets are drawn.** Map, legend, indicator, gauge, list, table, serial chart, pie chart, details, rich text,
   embedded content, header, and the category, number and date selectors. **Any other type** — a histogram, a
   widget a later version adds — is drawn as a placeholder that **names the type** and says this runtime does not draw
   it. Never a blank. Rich text, captions, descriptions and list templates are HTML, and are **sanitised**: an allow-list
   of formatting elements and attributes, no script, no event handler, no `style` beyond colour, alignment, size and
   weight, and links only `http`, `https` or `mailto`. Embedded content is drawn as an image when it is one and the
   page's policy allows its address, and otherwise as a link that opens in a new tab: no frame of another site
   (`INFERRED`).
4. **How data reaches a widget.** Through the **layer's own `query`**, the REST any ArcGIS client uses — never a new
   endpoint. A statistic widget (indicator, gauge, charts, category selector) asks with `outStatistics`,
   `groupByFieldsForStatistics` and `orderByFields`; a feature widget (list, table, details, map) asks for features with
   `resultRecordCount` from `maxFeatures`. An item layer is found by the item's `url`; a map layer by the web map's
   operational layer of that id, with its `definitionExpression` kept. `clientSideStatistics: true` computes the same
   statistics in the page from the features.
5. **Selectors and actions.** A selection-changed event applies each action to its targets. **Filter by
   `whereClause`**: the selected categories become a predicate on the source's category field — through `fieldMap` when
   the target names it differently — added with `AND` to the target dataset's own filter and to every other source's
   filter on it. **Filter by `geometry`**: the target's query takes the selected features' extent as its geometry
   (`INFERRED` in its use of the extent for features as well as groups; D-503). **Zoom, pan, flash** act on the target
   map. `requiresSelection` leaves the target showing its *no filter* state until something is selected. A number
   selector writes `field >= / <= / BETWEEN`; a date selector writes `TIMESTAMP` literals, a period (`thisMonth`, …)
   computed in the viewer's time zone (`INFERRED`).
6. **Arcade.** The formatting expressions a widget carries (`$datapoint`, `$reference`, `$rows`) run in Studio's
   existing interpreter (ADR-313, `arcade.js`) — **no second interpreter**. A **data expression** (`arcadeDataSource`)
   needs FeatureSet functions, which that interpreter refuses with no network (ADR-313, D-476); a widget fed by one is
   the named placeholder *"reads an Arcade data expression, which Studio cannot run yet"*. D-499.
7. **Number formatting** is the format object's own arguments to `Intl.NumberFormat`, in the viewer's language, with the
   SI prefixes `numberPrefixOverrides` enables when `prefix` is true, and `valuePrefix`/`valueSuffix` around it.
8. **Sharing.** A dashboard opens for whoever may read its item, through `/sharing/rest/content/items/{id}` with the
   viewer's own token. **Its layers are read with the viewer's own rights**: nothing is proxied, cached for another
   reader, or elevated. A widget whose layer refuses this viewer says so in its own frame, and the rest draw.
9. **Live data.** A `refreshInterval` (minutes) on a dataset, on an Arcade item or on the referenced web map's operational
   layer re-asks that widget's queries on that interval while the page is visible (`INFERRED` for the dataset
   placement, which was not observed).
10. **Layout.** On a desktop the stack and tab tree is drawn with its fractions. **Below 760 px the widgets stack** in
    the tree's reading order, each at a height its type needs, and tabs stay tabs (`INFERRED`: a `mobileView` was not
    observed; when one is present it is kept and not drawn, D-501).
11. **The designer's scope.** Create a dashboard; add, remove, move and resize widgets — every type of §5.3 but a table
    and a number selector, whose shapes are not known well enough to write (D-500); for each supported widget pick a
    layer (a hosted or registered layer the author can read, or a layer of the map widget's web map) and its fields,
    statistic and grouping; set a selector's targets; title and theme; **save as the current family's JSON** (the
    `4.x` shape) through the item's `update`. A dashboard saved here re-opens here. Conditional formatting, Arcade,
    tabs, the header's menu, URL-parameter actions and a mobile view are not edited here (D-501); a widget the designer
    does not edit is kept as it was.
12. **What the designer writes** has the observed shape: `version` and `authoringApp` set to the designer's own
    (`"Graticula Studio"`, `INFERRED`), `desktopView` with `dockingLayout`, statistic datasets named `main` with
    `outStatisticFieldName` `value`, filter actions by `whereClause` with `requiresSelection: false`.

## 6. Consequences

**Positive.** A migrated dashboard opens; a new one can be made here and, if condition 2 holds, opened by ArcGIS. No
server endpoint is added beyond one redirect; every request a widget makes is one any ArcGIS client could make.

**Negative.** An undocumented format to track (§3). Data expressions are not run (D-499). Four widget shapes are
inferred, not observed (D-500). The map widget draws simple, unique-value and class-break renderers itself — a second,
smaller copy of what `webmap.js` draws (D-502). *(Repaid 2026-12-10: both now draw through one file,
`esri-symbols.js`, and the dashboard's copy — which had drifted — is gone.)* Its pop-up drew a feature's every
attribute, whatever the web map said, while the map viewer drew the web map's pop-up. *(Repaid 2026-12-22, ADR-361
§5.35 step 6: both draw through `popup-card.js` — the pop-up's title, fields, formats, text, elements and Arcade; a
layer whose pop-up is off opens none; several features under a click are one card with Previous and Next. The details
widget still lists the fields: ArcGIS's draws the layer's pop-up, and that is the next copy to retire.)*

**Ports created.** None. No dependency: the charts are SVG drawn by the page, and the map is the vendored OpenLayers
the other map pages use.

**State.** None new. The dashboard is the document ADR-264 already stores; no migration.

## 7. Assumptions this decision rests on

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named the frame-free embed, the dashboard's own theme winning, the Arcade-expression placeholder and the requests left unanswered: *"Onaylıyorum"*. The items below stand as decided; the text that marks them `INFERRED` is kept as the record of how each was reached.

| ID | Assumption | Status |
|---|---|---|
| — | `INFERRED`, listed for confirmation: (a) `/apps/dashboards/{id}` redirects to the page (§5.1); (b) embedded content of another site is a link, not a frame (§5.3); (c) a geometry filter uses the selection's extent (§5.5); (d) date periods are computed in the viewer's time zone (§5.5); (e) `refreshInterval` is read on a dataset (§5.9); (f) a phone stacks the desktop widgets and ignores a `mobileView` (§5.10); (g) the designer names itself as `authoringApp` (§5.12); (h) the shapes of `tableWidget`, `detailsWidget`, `richTextWidget` and `numberSelectorWidget` — not present in any observed item — are read as the format note §8 infers (D-500); ArcGIS Dashboards drew the inferred details and rich text and refused the table and the number selector (condition 2); (i) a formatting expression is `expression` beside `arcadeEnabled: true` (§5.6); (j) a value takes the colour of the highest `colorThresholds` entry it reaches; (k) a week begins on Sunday for `thisWeek`/`lastWeek`; (l) the dashboard's own theme wins over the viewer's Studio theme, as ArcGIS Dashboards draws an item in the theme it names, and an authored text colour below 3:1 on the surface falls back to the theme's ink (UX review R6, 2026-11-24) | `INFERRED` |
| — | **Settled 2026-12-09 by observation** (ADR-320 condition 3): (c) is replaced — a geometry filter sends the selected feature's own shape, as the app did (§4; D-503 repaid); (h) is settled for all four shapes, which the app wrote at 4.33.0 and which the runtime and the designer now read and write (D-500 repaid); (i) is confirmed — the app wrote `arcadeEnabled: true` beside `expression`. **(j) does not hold for a gauge in ArcGIS:** with thresholds at 10 and 20 and a value of 24, ArcGIS drew the 10 colour, and with 5 and 10 the 5 colour — the lowest threshold reached, where Studio drew the highest (D-535). **Owner decision 2026-12-09:** a gauge takes ArcGIS's rule, the lowest threshold its value reaches; an indicator keeps the highest, because ArcGIS ignores an indicator's `colorThresholds` and runs the script the designer writes as written (D-535 repaid). | Settled; (j) decided for the gauge |
| — | `INFERRED` on 2026-12-09, listed for confirmation: (m) a data expression's `FeatureSetByPortalItem` reads at most 5,000 records of a layer, through the layer's own query with the viewer's rights, and a widget built from a capped layer says so under its numbers (D-536); (n) a `GroupBy` or `Distinct` row's `ROW__ID` is its position from 1 in the order of its group values, and groups come in that order before any `OrderBy` — ArcGIS answered other ids (8, 3, 5 for three groups), so a script that reads `ROW__ID` as an identity differs (D-536); (o) the standard deviation and variance of `GroupBy` and of `Stdev`/`Variance` are the sample ones; (p) `Filter`'s SQL is the subset `arcade-featureset.js` reads, and anything outside it is refused by name; (q) a statistic other than a count is named as the app names counts, `SUM_CAPACITY` (only counts were observed); (r) several selected lines or polygons keep their extent for a geometry filter, several points become one multipoint (only one point was observed); ~~(s) a date selector's `fieldMap` source name stays `value` (the number selector's is `filterField`, observed);~~ **(s) refuted 2026-12-26 by observation:** ArcGIS Dashboards 5.0.0 ignored `value` and wrote `filterField` for a date selector too (ADR-358 §5.4); the designer and the MCP tools now write `filterField`; (t) the designer still writes `itemDataSource` for a layer of a feature service item, where the app wrote `layerDataSource` with that item's id — ArcGIS read Studio's (condition 2); (u) an indicator's colour thresholds are written as a formatting script that returns every line, marked by its first line as Studio's own, and an author's own script is never rewritten (D-501). **Confirmed by the owner 2026-12-09, all as written** (*"Hepsi yazıldığı gibi"*). | Confirmed 2026-12-09 |
| — | `INFERRED` on 2026-12-10, listed for confirmation (D-536): (v) a data expression's layer is not read when FeatureSetByPortalItem names it: `Filter` with SQL that names no `@variable` becomes the layer query's `where` (two filters joined with AND), `GroupBy` whose fields and statistics are plain field names becomes one statistics query (`groupByFieldsForStatistics`, `outStatistics`) and `Count` a `returnCountOnly` query, all three over the whole layer, so their numbers are not capped and the widget does not say they are; a COUNT of `1` or `*` counts the object id; a field or statistic written as SQL, a Filter with a variable, `Distinct` and everything else run in the page over the first 5,000 records as (m) says; the server's standard deviation and variance stand for (o)'s where the statistic is pushed down; a pushed-down group's `ROW__ID` is still its position (n). | Unconfirmed |

## 8. Dependencies

**Depends on**: [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) (the item is kept),
[ADR-313](ADR-313-a-map-layer-has-a-form-studio-designs-and-runs-it.md) (the Arcade interpreter),
[ADR-079](ADR-079-a-web-map-is-a-saved-document.md) (the web map a map widget draws),
[ADR-288](ADR-288-offline-sync-is-in.md) (the method: format by observation).

**Depended on by**: [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md) (the designer's layout:
a rail, + targets and a configure dialog, over the same JSON),
[ADR-355](ADR-355-a-dashboard-is-drawn-in-its-authors-look.md) (how an item is drawn: its theme resource, an
indicator's conditional settings and icon, a widget's colours, and the session sent only to this server).

## 9. Revisit triggers

- Esri publishes the Dashboards JSON format, or a third family appears.
- ArcGIS refuses or misdraws a dashboard Studio saved (condition 2).
- Studio's Arcade gains FeatureSets (D-499).

## 10. Dissent

None recorded.

## 11. Conditions

1. **The reader, the query builder, the selector wiring and the number formatting are tested headless** with this
   project's own fixtures of both families, covering every widget type of §5.3 and an unknown type. **DISCHARGED
   2026-11-24**: `tests/studio-js/dashboard-core.test.js`, 35 tests (Node 24, `node --test tests/studio-js/*.test.js`),
   on `tests/studio-js/fixtures/dashboard-current.json` (version `4.30.0`) and `dashboard-classic.json` (version 27);
   *every widget type the runtime draws is in a fixture* checks all fourteen, and a `sparkleWidget` is read as not drawn
   and named. They cover the reader, filters and periods, statistic and feature queries, client-side statistics, the
   selector and action wiring (both action shapes, `fieldMap`, *render only when filtered*, a geometry filter, map
   layers), chart, gauge, indicator and table specs, number formats with prefixes and locales, the HTML sanitiser and
   templates, an Arcade formatting expression in `arcade.js`, and the designer's layout edits.
2. **ArcGIS opens a dashboard Studio saved**: one saved by the designer is added to the test portal by `addItem`, opened
   in the ArcGIS Dashboards app headless, drawn without an error, screenshotted, and deleted. **PARTLY DISCHARGED
   2026-11-24**, on the test portal (Enterprise 2025.2), headless Chrome, items tagged `graticula-test` and deleted after
   each run, against Esri's public `SF311` sample layer added there by URL. A dashboard saved through Studio's designer
   (header, indicator, serial chart, category selector with filter actions) opened with no error and drew its title,
   the selector and the chart from the layer. A second, built from the designer's own templates (pie, gauge, list, map,
   legend, embedded image, date selector), **first stopped with a fatal error** — a gauge without `chartConfig`, then a
   pie without `chartConfig.chartRenderer` — and both are now written (format note §10); after that it drew the pie, the
   map with its layer, the legend, the image and the date selector. **Not yet:** the indicator draws its caption and no
   value and the gauge says *Error* — an indicator copied from an ArcGIS-authored item does exactly the same against
   that layer, so it is not attributed to the writer, but it is not shown either; a designer-written list draws empty
   rows; a table and a number selector in the inferred shapes were answered *No data* and *Unsupported visualization*,
   so the designer no longer makes them (D-500). The screenshots are kept outside the repository (they show Esri's
   application): `D:\temp\g3-dash-work\interop-arcgis.png`, `interop-widgets.png`, `interop-inferred2.png`.
   **DISCHARGED 2026-12-09**, on the same test portal and headless Chrome, against a synthetic layer of this server (the local fixture, port 18682) registered there by URL. A dashboard designed in Studio's designer through its own controls — header, indicator, gauge, serial chart, pie, list, table, details, rich text, map, a category selector filtering six widgets and the map, a number selector filtering the table on `capacity`, and a list zooming the map — was added by `addItem` with its sources repointed at the portal's items and opened in the Dashboards app: **every widget drew**, with no error in the console. The indicator and the gauge drew 24; choosing *Clinic* in the selector redrew them as 6 and sent `kind='Clinic'` and `(kind='Clinic') AND (capacity BETWEEN 0 AND 150)` to this server; choosing a list row zoomed the map. **Why they had not drawn:** the 2026-11-24 run read Esri's `SF311` sample, against which an indicator copied from an ArcGIS-authored item failed the same way, and the designer wrote three things the app does not: a statistic named `value` with an indicator text `{value}` (the app names it `COUNT_OBJECTID` and writes `{calculated/value}`), a gauge with no `guides` (the app's arc draws its value with the guide named `value`), and a list text `{OBJECTID}` (the app reads `{field/OBJECTID}`, so the rows were empty). The designer now writes the app's shapes, and makes the table and the number selector again in the shapes the app wrote (D-500 repaid); a pie's renderer lists the group's values, each its own colour, where an empty one drew in grey. The item was deleted after the run; the screenshots are kept outside the repository (`D:\temp\n1209-dash-work\qa-studio5.png`, `qa-studio6.png`) because they show Esri's application.
3. **A dashboard authored in ArcGIS opens here**: an item of the current family made by the Dashboards app (not by hand)
   draws every widget or names it, against layers of this server. **PARTLY DISCHARGED 2026-11-24**: all 21 observed
   items (179 widgets of ten types, both families, made by the Dashboards app between 2022 and 2026) were read by
   `dashboard-core.js` and each widget's queries and specs built with no error — every widget drawn or named, two by
   the data-expression placeholder — after one repair the run found (`Shape.STLength()` is a field name). Not yet drawn
   against layers of this server: those items' layers are a customer's, and no item was moved here.
   **DISCHARGED 2026-12-09**: a dashboard authored with the Dashboards app (not by hand) on the test portal, version `4.33.0`, with an indicator, a gauge, a list, two tables (features and grouped values), a serial chart, a pie, details, rich text, a category selector, a number selector, a map, a filter action and a zoom action, plus a serial chart and an indicator over two Arcade data expressions and an advanced-formatting expression — its JSON copied to the local fixture (not its data) and repointed at a layer and a web map there — **draws every widget in Studio's runtime**: the selector's default (*first*) and the number selector's defaults filter at once, as they did in the app; the data-expression chart draws Library 500, Clinic 416, Park 416, as ArcGIS did over the same rows; the formatted indicator draws 8 in the colour its script chose. Two widgets in the app's own nested layout are drawn too small to read at 1600 px; the chart now says *Too small to draw* there rather than *Loading…*, and draws at 2600 px. The shapes it showed are §11 of the format note; the tests use fixtures written by hand in them (`tests/studio-js/fixtures/dashboard-433.json`). The authored JSON is not in the repository. The repairs it asked for: `numericSelectorWidget` read and drawn (spinner, slider, both), tables from `columnSettings` and `dataSettings`, placeholders by kind, gauge guides, an item layer addressed by `layerDataSource`, the header's category dropdown, a details title, GlobalID left out, and a widget's older draw dropped when a newer one has begun (the unfiltered first draw could land after the selector's default).
4. **Data expressions run** (D-499), or this ADR records that they will not. **DISCHARGED 2026-12-09**: they run in the page. `arcade-featureset.js` adds to Studio's Arcade `Portal`, `FeatureSetByPortalItem`, `FeatureSet`, `Filter` (a SQL subset with `@variables`), `OrderBy`, `Top`, `First`, `Count`, `GroupBy` (count, sum, min, max, average, standard deviation, variance), `Distinct`, and `Sum`/`Average`/`Mean`/`Min`/`Max`/`Stdev`/`Variance` over a FeatureSet — the functions the observed expressions use. `arcade.js` still makes no request (ADR-313): the script asks for a layer, the page fetches it through the layer's own query with the viewer's token, at most 5,000 records, and runs the script again; a widget built from a capped layer says *Computed from the first 5,000 records of its layer*. Two expressions written on the test portal returned the same rows here as there (a grouped sum of three kinds, and eight distinct kind–status pairs) except for `ROW__ID` (§7 (n)). `tests/studio-js/arcade-featureset.test.js`, 11 tests on synthetic rows. Differences are D-536.
5. **The page and the designer pass the design review** at 390 px and on a desktop — focus kept across a redraw, live
   regions for every asynchronous status — as every Studio screen does. **DISCHARGED 2026-11-25**: the third render of
   the ux-designer review gave **SHIP** on both screens, after two rejections whose findings are recorded below and
   repaired on `g3-dash`. Its last small batch was repaired in the same branch and measured on the fixture: no
   horizontal overflow of the page or Studio's bar at 280, 320, 360 and 390 px, signed in and signed out (Sign in moves
   into the menu below 400 px, and the menu is its icon alone below 340 px); Content marked `aria-current="true"`;
   identifier fields left out of the category list; the empty canvas the only empty message. What it left is D-509.
   *(History: the review is the lead's. Checked here first only by rendering at 390 and 1440 px: a redraw gives focus back to the control that had it — `fill()` in the runtime,
   `draw()` in the designer — and the page's and the designer's statuses are live regions drawn once and kept. The first
   review, 2026-11-24, **rejected** both screens (seventeen findings on the runtime, twelve on the designer); every
   critical and major one was repaired the same day on `g3-dash`, the minor ones that were cheap too, and what is left is
   D-509. The second review, the same day, **rejected** both again, on regressions the repair had made: list and
   table click handlers that multiplied with every redraw (one click asked the server 4, 8, 16, 32 times), an open
   drop-down painted under the next selector at 390 px, focus lost after choosing a row with Enter, the designer's head
   not sticking on a phone, 21 px choice rows, and an empty state that never drew. All were repaired on `g3-dash` and
   measured on the fixture: a list click now makes one or two queries every time, a sort click one; the second option of
   the open drop-down is hit at 390 px; focus stays on the chosen option; Save sits at 782 px of an 844 px phone screen;
   choice rows are 32 px. `tests/studio-js/dashboard-core.test.js` counts the click handlers after repeated drawings.
   The third render, 2026-11-25, gave SHIP.)*
   *(2026-12-10, D-509, branch `d-studio`: three of the minor findings left are repaired — a widget filtered by
   another has its own **Clear** beside *Filtered by …*, which clears only the selections that filter it, back to
   their defaults, focus kept on the widget; a table wider than its widget says *scroll sideways for all N columns*
   beside its count while it is; and on a phone the header's selectors open from a **Filters** button that says how
   many are set (`aria-expanded`, `aria-controls`). Measured on the d-studio fixture at 390 and 1440 px. The
   designer's native selects remain D-509. After that branch's UX review the same day: a chart's bar or slice is named
   by the category field and what the value counts — *"floors 2, 1 feature"*, a statistic other than a count by the
   field it is taken of — not *"2: 1"*; the account link is at least 24 by 24 px; and a whole number in a field whose
   name, alias or column label contains *year* is written without thousands grouping (`1970`, not `1,970`) —
   INFERRED, listed for confirmation: a name test rather than a 1000–2999 value test, which would ungroup a
   population of 2,500 too, and a year field named otherwise is still grouped. ~~A range selector's sentence on a year
   field still groups, since its formatter is not told the field.~~ *(Repaired 2026-12-10, branch e-studio: the
   *Filtered by* line's formatter is told the field the selection filters, as the target's `fieldMap` names it, and
   writes 1970 – 2000 on a year field; Node-tested, not driven in a page, since no fixture layer has a year field.)*)*
   *(UX review of e-studio, 2026-12-10, repaired the same day:)* the map widget draws the legend tool the designer writes
   (`mapTools: [{ type: "legendTool" }]`) — a *Legend* button on the map opening the legend over it, closed by the
   button or Escape — and its legend rows and the legend widget's draw each class's own symbol
   (`GraticulaEsriSymbols.swatchHtml`), so a picture class shows its picture; the header's selectors are a `role="group"`;
   a dashboard of one widget gives it the phone's screen below the header; and the map draws the web map's own
   basemap as the map viewer reads it — none when `baseMapLayers` is empty, OpenStreetMap otherwise; a vector-tile
   basemap is still drawn as OpenStreetMap there (D-605).
   *(2026-12-11, D-605 repaid:)* a vector-tile basemap is drawn by its own style, through `wwwroot/vector-tiles.js` — the
   viewer's style reader moved out of webmap.js so that both pages load it — and OpenStreetMap only when the basemap
   names it (or names neither kind, as before).
6. **A viewer who may read the dashboard but not one of its layers** sees that widget refuse in its frame and the
   others draw, measured against a running server. **DISCHARGED 2026-11-24** on the local fixture (port 18651): a public
   dashboard with an indicator on a public layer and one on a private layer, opened signed out in headless Chrome, drew
   the public count and said *Its layer does not exist, or is not shared with you* in the other's frame; the page's
   status said one widget could not read its data. No request was made with any rights but the viewer's.

## 12. Amendment of 2026-12-14 — what real dashboards ask of the runtime, measured

The owner asked on 2026-12-14 whether ArcGIS Dashboards is far more capable than Graticula's, and then said: *"gece
modunda tamamını hallet. soru sorman gerekirse başa dön ve tekrar başla"* — do all of it overnight, deciding rather than
asking. The work was measured against 521 dashboard items before it was built
([research/dashboards-corpus.md](../research/dashboards-corpus.md)). It changes nothing in §5's decision, which is
still the runtime and designer over the item's own JSON. It changes how much of that JSON is read:

- **Filters.** 222 of 1,723 filters in the corpus were refused by the SQL builder before; 1 is now, and it is a data
  error. The relative and period operators, ranges written `startValue`/`endValue`, date constraints written as text
  or as parts, and field names in any script are read.
- **Sources.** The classic 27 form's `{ id: "map#layer" }`, `sublayerDataSource`, a map's own layers as selection
  sources, a map's extent as a filter, and URL parameters of every kind the corpus writes.
- **Views.** The `sidebar`, the `mobileView`, header links, logo and colours, a splash screen, and theme overrides.
- **Widgets.** Every series of a serial chart, with its kind, stacking, guides and date axis. Charts of fields and split
  charts. Seven map tools. Named date periods, button bars, search boxes and CSV downloads.
- **The designer** edits a chart's kind (bars or a line), a category selector's display, search boxes, downloads,
  named date periods, map tools, header links, Arcade formatting for lists and tables (with a Check that runs it), and
  places selectors in the side panel. D-501 is narrowed by these.

**INFERRED, listed for the owner's confirmation** (decided overnight without asking, as instructed). *(Confirmed
by the owner on 2026-12-14, all eleven as written: "kararları onaylıyorum". They are decisions now, not inferences.)*

1. **Search on a map** searches the display field of each layer (`LIKE`, five matches a layer). It does not use a
   geocoder, which the ArcGIS widget can.
2. **A date axis's point, when chosen,** selects its period's whole range: a month bar selects that month.
3. **The side panel** is drawn at the side of a wide screen, as the Dashboards app draws it. On a phone it waits with
   the header's selectors behind *Filters* (D-509).
4. **Theme overrides are applied as written,** over the item's theme. Only the eight keys the corpus shows are read,
   and only colour values, so an override cannot carry CSS.
5. **An average binned by a date period** is the mean of the values in the bin. The answer's rows are themselves
   statistics, so this is the mean of means unless the layer is grouped by the exact date.
6. **The mobile view is drawn only on a phone** (the page's phone width), and the designer edits the desktop view only.
   It keeps a mobile view as it is.
7. **URL parameters** are read from the fragment, as the app reads them, and also from the query string. A name is
   matched exactly first, then without case. *Clear selections* clears what the address selected too.
8. **A download** is capped at 50,000 rows and says so when it reaches the cap. A text cell that begins with `=`, `+`,
   `-`, `@`, a tab or a carriage return gets a leading apostrophe, so a spreadsheet does not run it as a formula.
9. **The designer writes bars or a line only.** The current family's series types in the corpus are `barSeries` and
   `lineSeries`. Smoothed lines and areas exist only in classic graphs, so writing them could make an item ArcGIS
   does not open.
10. **The named date periods the designer offers** are Today, Yesterday, Last 7 days, This week, This month,
    Last 30 days and This year, with *Any time* last, and the first chosen on opening.
11. **A splash screen's *Do not show this again*** is kept in the browser, per item.

**Checked:** Node tests of every rule above (`dashboard-fidelity.test.js`, `dashboard-filters.test.js`). A sweep of
the 521 items: every one reads, desktop and phone, without an exception. A dashboard on the local fixture using URL
parameters, a button bar, named periods, search boxes, downloads and a side panel, driven in headless Chrome at
1440 px and 390 px.
**ArcGIS opens what the designer now writes.** Checked on the test portal (Enterprise 2025.2), headless Chrome; the items
were tagged `graticula-test` and deleted after. The dashboard was saved in the designer's own shapes: a `lineSeries`
chart, a button-bar category selector with a search box, named date periods (`definedOptions`), both in a `sidebar`, a
list with `showFilter`, download flags and an Arcade formatting expression, and header links in `menuContents`. The
Dashboards app drew it without an error. It applied the first named period, *Today*, on opening, as Graticula does,
and showed the links behind its header menu. Two differences were seen and are left in D-647:

- ArcGIS fills the area under a `lineSeries` that has no `fillSymbol`; Graticula draws the line alone.
- ArcGIS shows the side panel's selectors collapsed, each a line naming its placeholder; Graticula shows them open.

**Reviewed by the UX lead the same night** (verdict *rework*). Fixed and checked again on the fixture:

- *Clear* also removes the URL parameters from the address, so a cleared dashboard stays cleared after reloading.
- The Arcade *Check* runs the expression on a row of the layer, with that layer's fields, and marks a failing
  expression as invalid.
- The named-periods hint lists the periods viewers choose from and says which one is chosen on opening.
- On a phone the selector options use the full height and width, with 44 px targets.
- The download bar's border and the error style use the page tokens, so they hold in the dark theme.

One finding was **not taken**: the review asked that a URL parameter show its value inside the selector it filters.
ArcGIS keeps a URL parameter as a separate source, combined with the selector by *and*. Graticula does the same,
and the *Filtered by* line names it. Showing it in the selector would make it look like a choice the viewer can undo
there, which it is not. Left as minor: an error per line for header links, the meaning of *Columns*, where focus
goes after a widget's *Clear*, and part of the copy notes.

## 13. Amendment of 2026-12-15 — a chart's second series, stacking and tabs in the designer

The owner said on 2026-12-15 *"devam et, ikinci seri ve sekmelerle başla : gece"* — go on, start with the second
series and tabs, overnight. That is the largest part of D-501 still open after §12. Measured against the same 521
items first ([research/dashboards-corpus.md](../research/dashboards-corpus.md) §6):

- **Series.** 403 serial charts. 74 split one statistic by a second field (`splitBy`), and every split chart is
  `groupByValues`. 25 draw two or more series without a split, and every one of those is `categoryType: "features"`:
  no statistic and no grouping, ordered by the category, each series a numeric field. 11 of them mix bars and a line.
  No chart draws two statistics of a grouped dataset side by side, so the designer does not offer it.
- **Stacking.** 40 charts stack; 38 of them are bars.
- **Tabs.** 105 items use 175 tab sets; 645 of their 658 children carry a `tabName`.
- **Groups.** 71 items use 423 `groupLayoutElement`s, which the runtime did not read. A widget inside one had no cell:
  735 cells were missing across the corpus, desktop and phone. A group is now read as a stack, which ArcGIS was
  observed to draw it as, and 13 cells are missing, all in one item whose layout names widgets it does not have.
  This was a runtime fault, found by measuring for the designer, and it is fixed in the runtime.

What the designer edits now:

1. **A chart's mode.** *One statistic per category* (grouped), the same *split by* a second field, or *several fields
   per feature*. A chart of fields keeps its own shape and is not edited here.
2. **A split.** The designer asks the layer for the split field's values, most frequent first, and writes a series
   for each, up to 12. A value beyond them is drawn by the template `splitBy.missingSeriesTemplate`, in grey, which is
   the shape all 74 split charts write.
3. **Several fields.** A category field and a list of series, each a numeric field with its name and its kind (bars or
   a line), added and removed in the form. Two series may read the same field; each keeps an id of its own.
4. **Stacking.** Side by side, stacked or 100 %, offered when two or more series are drawn as bars, or a split is.
5. **Tabs.** *Show as tabs with* another widget, from either widget's *Place* section, or *As a tab beside* when a
   widget is added. In tabs, a widget's *Place* names its tab and moves it left or right, and *Take out of the tabs*
   puts it back after them. The designer opens a hidden tab when the widget in it is chosen.

**Checked:** Node tests (`dashboard-series-tabs.test.js`, 15 tests). On the local fixture, in headless Chrome at 1440
and 390 px: a split, then a features chart of two series, stacked; a date category drawn as dates; tabs made, renamed,
moved and taken apart; a widget added as a tab; saved and opened in the viewer without an error. A corpus item with
groups drew with no widget unplaced, where the runtime before this drew 22 widgets as unplaced.

**ArcGIS opens what the designer now writes.** Checked on the test portal (Enterprise 2025.2), headless Chrome, items
tagged `graticula-test` and deleted after. The dashboard was built by `dashboard-core.js` itself: a split chart,
stacked; a features chart of two bar series, stacked; a line series written with `showArea: false`; the second and third
in a `tabsLayoutElement` with tab names. The Dashboards app drew it without an error, showed both tabs and switched
between them. Three things were learned there and are acted on:

- **ArcGIS stacked the split chart only when `stackedType` was on its series and its template**, not on the chart
  alone; with the chart alone its bars stayed side by side, and `stacked100` too. The features chart stacked either
  way. The designer now writes it on all three. 25 split charts of the corpus write it on the chart alone, so ArcGIS
  may draw them side by side; Graticula's viewer stacks them as written, and that is left as it is, because this was
  seen on one version and the corpus's charts carry a newer `chartConfig` version than the portal writes.
- **A `lineSeries` without `showArea` is filled to the axis and drawn with point markers**, and one with
  `showArea: false` is a line alone. This replaces §12's reading, which had put the fill down to a missing
  `fillSymbol`. The viewer now fills such a line; the markers are not drawn, and are left in D-647.
- The designer writes `showArea: false`, `lineSmoothed: false` and `markerVisible: false` on a line, which is what an
  author who chose *line* expects.

**INFERRED, for confirmation:**

1. Stacking is offered only for bars (38 of 40 stacked charts are bars; the other two are in one item).
2. A split writes at most 12 series; the rest are drawn grey by the template.
3. A new tab is named after its widget.
4. *Take out of the tabs* places the widget after the tab set, at the tab set's size.
5. A features chart starts on the layer's first date field as its category, or its first text field if it has none, with
   its first number field as the one series.
6. Where an author's header text or title colour would be unreadable on the colour Graticula actually draws behind it
   (a white title meant for a background image this page does not draw), the theme's ink is used instead, at 4.5:1 for
   text and 3:1 for a title.

**Reviewed by the UX lead the same night** (verdict *rework*; keyboard only, 1440 and 390 px, light and dark; focus and
the live region held through every redraw). Fixed and checked again on the fixture:

- **A stacking choice outlived its control.** Stacked to 100 %, then drawn as a line, a split chart kept a 0–100 % axis
  with its readings plotted as per cent, and the control that would undo it was gone. Any change that leaves fewer
  than two series drawn as bars now puts the chart back to side by side, and the designer says so.
- Under an author's header colours, the header's buttons took the author's white text on their white ground; they
  keep the theme's ink.
- *Add a series* repeated a field once every number field was drawn; it is now off, with a hint saying why.
- *Remove* is not offered on the only series; an error about one widget is cleared when another is chosen; a long
  series name wraps in the legend; a tab's focus ring is no longer cut by the tab strip; an empty tab name shows the
  widget's name as its placeholder; the first and last tab's move buttons say they cannot move; the size buttons of a
  tab set say they size the tabs; the tab strip has a name; identifier fields are not offered as a category.

Two findings were **not taken**:

- That the viewer draw a chart stacked with fewer than two bar series as side by side, since saved items may carry
  it. The viewer draws what an item says, and what ArcGIS draws for one series stacked to 100 % was not measured;
  making that guess here would make the viewer disagree with the item it reads. The designer can no longer write it.
- That *Split into series by* leave out whole-number fields. The designer cannot tell a measure from a code — a year,
  a class, a count of floors are whole numbers that are good to split by — and the preview shows a poor split at once.

