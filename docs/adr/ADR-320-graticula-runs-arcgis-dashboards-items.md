# ADR-320 — Graticula runs ArcGIS Dashboards items: Studio's own runtime and designer, whose format is the item's JSON

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the format was read from 21 real items of two families and the runtime is tested headless against fixtures of both; four widget types the runtime draws were not present in any observed item (§7), and whether ArcGIS opens a dashboard Studio saved is condition 2 |
| **Decided** | 2026-11-24, **by owner decision** for Enterprise 12.2 band 2, group 3. The owner answered *"devam"* to a report naming groups 3–4 as waiting, and on Dashboards chose *"Kendi çalıştırıcımız, ArcGIS JSON'unu okur"* — "our own runtime, which reads ArcGIS's JSON": a dashboard runtime and designer in Studio whose format **is** the ArcGIS Dashboards item JSON, derived by observing real items as [ADR-288](ADR-288-offline-sync-is-in.md) derived the sync format, so that a dashboard built in ArcGIS and moved here opens here. Every point neither the owner's answer, Esri's public pages nor an earlier ADR settles is marked `INFERRED` in §5 and listed in §7 |
| **Supersedes** | — (amends [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) §3.3 for the `Dashboard` type only) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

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
11. **The designer's scope.** Create a dashboard; add, remove, move and resize widgets; for each supported widget pick a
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
smaller copy of what `webmap.js` draws (D-502).

**Ports created.** None. No dependency: the charts are SVG drawn by the page, and the map is the vendored OpenLayers
the other map pages use.

**State.** None new. The dashboard is the document ADR-264 already stores; no migration.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | `INFERRED`, listed for confirmation: (a) `/apps/dashboards/{id}` redirects to the page (§5.1); (b) embedded content of another site is a link, not a frame (§5.3); (c) a geometry filter uses the selection's extent (§5.5); (d) date periods are computed in the viewer's time zone (§5.5); (e) `refreshInterval` is read on a dataset (§5.9); (f) a phone stacks the desktop widgets and ignores a `mobileView` (§5.10); (g) the designer names itself as `authoringApp` (§5.12); (h) the shapes of `tableWidget`, `detailsWidget`, `richTextWidget` and `numberSelectorWidget` — not present in any observed item — are read as the format note §8 infers (D-500) | `INFERRED` |

## 8. Dependencies

**Depends on**: [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) (the item is kept),
[ADR-313](ADR-313-a-map-layer-has-a-form-studio-designs-and-runs-it.md) (the Arcade interpreter),
[ADR-079](ADR-079-a-web-map-is-a-saved-document.md) (the web map a map widget draws),
[ADR-288](ADR-288-offline-sync-is-in.md) (the method: format by observation).

**Depended on by**: —

## 9. Revisit triggers

- Esri publishes the Dashboards JSON format, or a third family appears.
- ArcGIS refuses or misdraws a dashboard Studio saved (condition 2).
- Studio's Arcade gains FeatureSets (D-499).

## 10. Dissent

None recorded.

## 11. Conditions

1. **The reader, the query builder, the selector wiring and the number formatting are tested headless** with this
   project's own fixtures of both families, covering every widget type of §5.3 and an unknown type.
2. **ArcGIS opens a dashboard Studio saved**: one saved by the designer is added to the test portal by `addItem`, opened
   in the ArcGIS Dashboards app headless, drawn without an error, screenshotted, and deleted.
3. **A dashboard authored in ArcGIS opens here**: an item of the current family made by the Dashboards app (not by hand)
   draws every widget or names it, against layers of this server.
4. **Data expressions run** (D-499), or this ADR records that they will not.
5. **The page and the designer pass the design review** at 390 px and on a desktop — focus kept across a redraw, live
   regions for every asynchronous status — as every Studio screen does.
6. **A viewer who may read the dashboard but not one of its layers** sees that widget refuse in its frame and the
   others draw, measured against a running server.
