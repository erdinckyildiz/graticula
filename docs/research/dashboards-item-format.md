# The ArcGIS Dashboards item format, as observed

*Written 2026-11-24 for [ADR-320](../adr/ADR-320-graticula-runs-arcgis-dashboards-items.md). Esri does not publish this
format.* What follows was derived the way [ADR-288](../adr/ADR-288-offline-sync-is-in.md) derived the mobile
geodatabase: by **reading data**, not code. The data was the `items/{id}/data` answer of the `Dashboard` items on a
test portal (ArcGIS Enterprise 2025.2, `currentVersion` `2025.2`, `enterpriseVersion` 12.0.0) whose owner lets this
project read and write it — 22 items, 21 readable, made between early 2022 and late 2026 by Dashboards app versions
4.19 to 4.30. No Dashboards application script was read (CLAUDE.md §5; the brief's clean-room rule). **Nothing below is
copied from those items**: the names, ids, fields, values and addresses in every example are this note's own, and the
items themselves are not committed anywhere.

The behaviour — what a selector does, what an action is, what *render only when filtered* means — comes from the public
documentation, cited where it is used:

- Actions: <https://doc.arcgis.com/en/dashboards/latest/create-and-share/actions.htm>
- Actions on URL parameters: <https://doc.arcgis.com/en/dashboards/latest/create-and-share/configuring-actions-on-url-parameters.htm>
- URL parameters: <https://doc.arcgis.com/en/dashboards/latest/create-and-share/url-parameters.htm>
- Data sources: <https://doc.arcgis.com/en/dashboards/latest/get-started/understand-data-sources.htm>
- Element settings: <https://doc.arcgis.com/en/dashboards/latest/get-started/configure-an-element.htm>

Where a statement is about a structure that was **not** present in the observed items it says `NOT OBSERVED`, and the
runtime's reading of it is `INFERRED` in ADR-320 §7.

## 1. Two families

Every item's JSON has a `version`. Two families were seen, and they differ in where things are, not in what they mean.

| | **Classic** (a number) | **Current** (a version string) |
|---|---|---|
| `version` seen | 27, 43, 44, 45, 47 (43 was an empty `{version}`) | `"4.30.0"` |
| `authoringApp` | absent at 27; `"ArcGIS Dashboards"` from 44 | `"ArcGIS Dashboards"` |
| widgets | top-level `widgets` | `desktopView.widgets` |
| layout | top-level `layout.rootElement` | `desktopView.layout`, with `type: "dockingLayout"` |
| header | top-level `headerPanel` (27, 45) | `desktopView.header` (`type: "header"`) |
| settings | top-level `settings` | `desktopView.settings` (+ `allowReset`); top-level `maxChartRecords`, `maxPaginationRecords`, `timeZone` |
| theme | a string, `"light"` or `"dark"`, with `themeOverrides` | an object `{ "type": "defined", "id": "dark" }` |
| data expressions | — | top-level `arcadeDataSourceItems` |
| charts | amCharts-style properties on the widget (`graphs`, `category`, `valueAxis`, `rotate`) | a `chartConfig` object (`version`, `series[]` with `x`/`y`, `axes[]`, `legend`) beside the same `category`/`valueFormat` |

Both families carry `numberPrefixOverrides` — a list of `{key, symbol, enabled}` from `yotta` to `nano` — which says
which SI prefixes a value formatted with `prefix: true` may take.

## 2. Layout

A layout is a tree whose leaves name widgets by id.

- `stackLayoutElement` — `orientation` and `elements`. **`"col"` lays its children side by side** (each child is a
  column) and **`"row"` stacks them top to bottom** (each child is a row). Each child's `width` (in a `col`) or
  `height` (in a `row`) is a fraction of its parent, and the fractions of siblings sum to 1; the other dimension is 1.
- `tabsLayoutElement` — its `elements` are item elements that share one place, each with a `tabName`.
- `itemLayoutElement` — `id` (the widget's), `width`, `height`.

```json
{ "rootElement": { "type": "stackLayoutElement", "orientation": "col", "width": 1, "height": 1, "elements": [
    { "type": "itemLayoutElement", "id": "w-list", "width": 0.25, "height": 1 },
    { "type": "stackLayoutElement", "orientation": "row", "width": 0.75, "height": 1, "elements": [
        { "type": "itemLayoutElement", "id": "w-map", "width": 1, "height": 0.6 },
        { "type": "tabsLayoutElement", "width": 1, "height": 0.4, "elements": [
            { "type": "itemLayoutElement", "id": "w-pie", "width": 1, "height": 1, "tabName": "By kind" },
            { "type": "itemLayoutElement", "id": "w-bar", "width": 1, "height": 1, "tabName": "By month" } ] } ] } ] } }
```

The current family adds an `id` to stack elements and `type: "dockingLayout"` on the layout. A **grid layout**
(`gridLayout`) and a `mobileView` were **NOT OBSERVED**.

## 3. Common widget properties

Every widget has `id` (a GUID), `type`, `name` (the designer's label) and usually `caption` and `description`, which are
**HTML** (the observed ones were `<h3>`, `<p>` and `<span style>` with colours and alignment). `showLastUpdate`,
`noDataState` and `noFilterState` (`{text, verticalAlignment, showCaption, showDescription}`) say what is shown when a
query answers nothing, or when the widget waits for a selection (§6). The classic 27 form spells the same as
`noDataVerticalAlignment`, `showCaptionWhenNoData` and `showDescriptionWhenNoData`.

## 4. Datasets and data sources

A widget that reads data has `datasets`, each with a `name` (`"main"`, and for a gauge `"min"`/`"max"`, for an
indicator a reference such as `"reference"`):

- `type: "serviceDataset"` — `dataSource`, an optional `filter` (§5), `outFields`, `groupByFields`, `orderByFields`
  (`"field asc"`, `"value DESC"`), `statisticDefinitions` (`{statisticType, onStatisticField, outStatisticFieldName}` —
  `count` and `sum` seen), `maxFeatures`, `returnDistinctValues`, `clientSideStatistics`, and the classic 27's
  `querySpatialRelationship` and `returnGeometry`.
- `type: "staticDataset"` — `data`, a number (a gauge's fixed minimum or maximum).

`dataSource` is one of:

| `type` | properties | what it names |
|---|---|---|
| `itemDataSource` | `itemId`, `layerId` (number) | a layer of a feature service item |
| `featureServiceDataSource` | `itemId`, `layerId`, `table` | the same, in the classic 27 form |
| `layerDataSource` | `layerId` (string), and `ownerId` (a map widget's id) **or** `itemId` (a web map's id) | an operational layer of a map |
| `arcadeDataSource` | `itemId` (a GUID) | an entry of top-level `arcadeDataSourceItems`: `{type: "arcadeItem", itemId, name, script, refreshInterval}` — an Arcade *data expression* returning a FeatureSet |

The statistic a widget shows is the field `outStatisticFieldName` names — `"value"` throughout the observed items, and
an indicator's text names it as `{value}`.

## 5. Filters

A dataset's own `filter` is a tree:

```json
{ "type": "filterGroup", "condition": "AND", "rules": [
    { "type": "filterRule", "field": { "name": "status", "type": "esriFieldTypeString" },
      "operator": "is_in", "constraint": { "type": "values", "values": ["open", "held"] } },
    { "type": "filterRule", "field": { "name": "reported", "type": "esriFieldTypeDate" },
      "operator": "is_on", "constraint": { "type": "period", "value": "thisMonth" } } ] }
```

`condition` is `AND` or `OR`; groups nest (the observed items always wrapped one `AND` group in one `OR` group). The
field `type` was `"string"` in older items and an `esriFieldType…` name in newer ones. Operators seen: `equal`,
`is_in`, `is_not_in`, `is_not_null`, `is_on`. Constraints seen: `value`, `values`, `nil`, and `period` with
`thisWeek`, `lastWeek`, `thisMonth`, `lastMonth`. Other operators (`not_equal`, `greater_than`, `between`, `is_null`,
`contains`, …) are **NOT OBSERVED**.

## 6. Events and actions

```json
{ "events": [ { "type": "selectionChanged", "actions": [
    { "type": "filter", "targets": [
        { "targetId": "w-table#main", "by": "whereClause", "requiresSelection": false },
        { "targetId": "w-map#incidents-layer", "by": "whereClause", "requiresSelection": false } ] },
    { "type": "zoom", "targets": [ { "targetId": "w-map", "by": "geometry", "requiresSelection": false } ] } ] } ] }
```

- An event's `type` was always `selectionChanged` (the public page also names URL parameter, extent and feature
  changes).
- Action `type`: `filter`, `zoom`, `pan`, `flashGeometry`.
- A **filter target** is `widgetId#datasetName`, or `mapWidgetId#operationalLayerId` for a layer of a map.
  A zoom, pan or flash target is a map widget's bare id.
- `by` is `whereClause` (attribute) or `geometry` (spatial), which the public page calls an attribute and a spatial
  relationship.
- `requiresSelection` is the public page's *render only when filtered*.
- In the classic 27 form an action is flat — `{type, by, targetId, fieldMap}` — with no `targets` list. `fieldMap` is a
  list of `{sourceName, targetName}`: which field of the target the source's field is matched against when the two
  differ.

A widget that is a source has a selection mode: `selectionMode: "single" | "multiple"` (classic) or `actionMode:
"singleSelection" | "multiSelection"` (current).

## 7. Number formats

```json
{ "name": "value", "prefix": true, "style": "decimal", "useGrouping": true,
  "minimumFractionDigits": 0, "maximumFractionDigits": 1, "valuePrefix": "", "valueSuffix": " t" }
```

`style` is `decimal` or `percent` (an indicator also writes `percentageFormat` and `ratioFormat` for its comparison);
`prefix: true` abbreviates with the enabled `numberPrefixOverrides` (12 300 → `12.3k`). These are the arguments of
`Intl.NumberFormat`, plus the prefix and the two affixes.

## 8. Widget by widget

**Indicator** (`indicatorWidget`). `valueType: "statistic"`; `datasets` main (+ a reference dataset when `comparison`
is `statistic`, `none` otherwise); `defaultSettings` with `topSection`, `middleSection`, `bottomSection`, each
`{fontSize, textInfo: {text, fillColor?}}`, where `text` holds `{value}`, `{reference}`, `{difference}`,
`{percentage}`, `{ratio}`; `valueFormat`, `percentageFormat`, `ratioFormat`; `noValueState`. Current-family items
also carry `colorThresholds` (`{threshold, color}`, a condition on the value) and an optional Arcade expression.

**Gauge** (`gaugeWidget`). Datasets main, and min/max as service or static datasets; `style`; `displayAsPercentage`;
`valueFormat`; classic `axes[]` with `startAngle`/`endAngle`, `startValue`/`endValue` and `bands[]` whose `value` band
carries `colorThresholds`; the current family moves the axis to `chartConfig.axes` with a `needle`.

**List** (`listWidget`). A feature dataset (`maxFeatures`, `orderByFields`, no statistics); `text`, the HTML template of
one row with `{field}` placeholders; `iconType` (`symbol` from the layer's renderer, or none); a selection mode and
events.

**Serial chart** (`serialChartWidget`). `categoryType`: `groupByValues` (one bar per distinct value of the dataset's
group-by field, statistic `value`), `features` (one bar per feature) or `fields` (one bar per listed field) — only
`groupByValues` was observed. `category.fieldName`, `nullLabel`, `blankLabel`, `labelOverrides`; `splitBy.fieldName`
for one series per value of a second field; `rotate` (bars horizontal); classic `graphs[]` (`type: column | line |
smoothedLine`, `valueField`, `lineColor`), current `chartConfig.series[]` (`type: "barSeries"`, `x`, `y`,
`fillSymbol`, `stackedType`). Date categories: `parseDates` and `minPeriod`.

**Pie chart** (`pieChartWidget`). The same categories; classic `labelsEnabled`/`innerRadius`, current
`chartConfig.series[0]` `pieSeries` with `x`, `y`, `innerRadius`, `startAngle`, `sliceGrouping.percentageThreshold`,
and `chartConfig.chartRenderer`, a `uniqueValue` renderer whose `uniqueValueInfos` give each slice its colour; and
`dataLabelsFormat`, `valueFormat`, `percentageFormat`.

**Map** (`mapWidget`). `itemId` (a web map); `mapTools[]` (`legendTool`, `basemapGalleryTool`, `searchTool`,
`mapContentsTool`, `bookmarksTool`), `showNavigation`, `showPopup`, `scalebarStyle`, `flashRepeats`, `editingEnabled`,
`selectTool`; classic 27 also lists `layers[]` (`{type: "featureLayerDataSource", layerId}`), the layers it offers as
sources. Its layers are targets as `mapId#layerId`.

**Legend** (`legendWidget`). `mapWidgetId`.

**Embedded content** (`embeddedContentWidget`). `url` (which may hold `{field}` placeholders filled from the dataset's
feature), `contentType` (`document`, `image`, `video`), `imageRefreshInterval`, `videoSettings`.

**Category selector** (`categorySelectorWidget`). `category.type`: `groupByValues` from a dataset (seen), `features`
or `static` (not seen); `selection` `{type: single | multiple, defaultSelection, operator: equal | is_in, allowNone,
noneLabelPlacement}`; `displayType` / `preferredDisplayType`: `list`, `dropdown` (and the public page's `buttons`);
`displayThreshold`; events.

**Date selector** (`dateSelectorWidget`). `optionType: "datePicker"`, `datePickerOption` `{selectionType: "range",
operator: "between", minDefaultValue, maxDefaultValue}` (classic 27 only). Which date field it filters is the
target's, through the event's `fieldMap` — the only observed date selector had no events. **Observed 2026-12-26**
(ArcGIS Dashboards 5.0.0, the app's own editor): the map's source name is `filterField`, as the number selector's
(`[{"sourceName": "filterField", "targetName": "opened"}]`); a `value` there is not read, and the editor shows no field
for it. The same save wrote the 5.0.0 shape: `topCaption` for `caption`, `datasets: []`, `presentationMode:
"dropdown"`, and `datePickerOption` with `displayType: "calendar"`, `unit: "minute"`, `minDefaultType`/`maxDefaultType:
"none"` and `monthFormat: "numeric"`.

**Header** (`headerPanel` / `header`). `title`, `subtitle`, `size`, `logoUrl`/`logoIcon`, `menuLinks`, and
`selectors[]` — selectors placed in the header rather than in the layout.

**Table, details, rich text, number selector — NOT OBSERVED.** None of the 21 items held one. Their names
(`tableWidget`, `detailsWidget`, `richTextWidget`, `numberSelectorWidget`) and the properties ADR-320 reads for them are
inferred by analogy with the observed widgets and from the public element pages, and are listed in ADR-320 §7.

## 9. What an item says about itself

The item is `type: "Dashboard"` with `typeKeywords` `["Dashboard", "Operations Dashboard"]` (older) or
`["ArcGIS Dashboards", "Dashboard", "Operations Dashboard"]` (newer), sometimes with a `source-{itemId}` keyword when it
was copied from another item.

## 10. What ArcGIS Dashboards needs of a dashboard it opens (measured)

Opening dashboards written by Studio in the Dashboards app of the same test portal (ADR-320 condition 2, 2026-11-24)
showed what the app reads without a guard — the difference between a widget it draws and a page that stops with
*Fatal errors*:

- A current-family **gauge** must carry `chartConfig` with `axes` and a `gaugeSeries`; without it the whole dashboard
  stops (*cannot read properties of undefined (reading 'series')*). The angles there are measured from three o'clock:
  `startAngle: -210, endAngle: 30` is the same arc as the classic axis's `-120…120`.
- A current-family **pie chart** must carry `chartConfig.chartRenderer` (a `uniqueValue` renderer, which may have no
  `uniqueValueInfos`); without it the dashboard stops (*reading 'uniqueValueInfos'*).
- A **details** widget with a feature dataset and a **rich text** widget with `text` are drawn as Studio infers them.
- A **table** with `fieldInfos` answers *No data*, and a **number selector** with `selection.{type, min, max, step}`
  is *Unsupported visualization*: their real shapes are still unknown (D-500). *(Known since 2026-12-09: §11.)*
- *(2026-12-09)* An **indicator** whose statistic is named `value` and whose text is `{value}` drew its caption and
  no value; one named `COUNT_OBJECTID` with `{calculated/value}` drew. A **gauge** with no `guides` drew no arc; with
  the two guides below it drew. A **list** text `{OBJECTID}` drew empty rows; `{field/OBJECTID}` drew. A **pie**
  whose renderer lists no values draws every slice grey.

## 11. The current family at 4.33.0, observed (2026-12-09)

One dashboard was authored with the Dashboards app on the test portal (Enterprise 2025.2; the item says `version`
`4.33.0`), over a synthetic layer of this server, with every widget Studio's designer makes. Its JSON was read
and is kept outside the repository; what follows is what it showed, in this project's words.

- **Top level:** `version`, `authoringApp`, `authoringAppVersion` (`4.33.0+` a build hash), `maxPaginationRecords`
  50000, `maxChartRecords` 10000, `timeZone: "system"`, `theme: {id, type: "defined"}`, `numberPrefixOverrides`,
  `arcadeDataSourceItems`, `desktopView` and an empty `elementMappings`. The header's title was `{item/title}`.
- **Sources:** a map layer is `layerDataSource` with the web map's `itemId` and the operational layer's id as a
  string `layerId`; a layer picked through *browse all layers* is also `layerDataSource`, with the feature layer
  item's `itemId` and a numeric `layerId`. No `itemDataSource` was written.
- **Statistics** are named after the statistic and the field, upper case: `COUNT_OBJECTID`, `COUNT_KIND`, and
  `COUNT_ROW__ID` over a data expression.
- **Placeholders** carry their kind: `{field/site}` in a list, `{calculated/value}` in an indicator,
  `{item/title}` in rich text and the header, and `{app/…}` for the page's locale and time zone.
- **Indicator:** `defaultSettings` with the three sections' `textInfo.text`; formatting by Arcade is
  `arcadeEnabled: true` beside `expression`, and the texts the script returns (`topText`, `middleText`,
  `bottomText`, and `middleTextColor` and its siblings) replace the widget's own — a script returning only a colour
  left the indicator blank. There is no colour-threshold setting for an indicator at 4.33, and `colorThresholds`
  written on one was ignored.
- **Gauge:** `chartConfig` with `subType: "statisticGauge"`, `startAngle: -210`, `endAngle: 30`, `innerRadius: 75`,
  one axis whose `guides` are the arc's two bands, named `background` and `value`, and a `gaugeSeries` whose `x`
  names the statistic; `colorThresholds: []`; minimum and maximum as static datasets. Thresholds written on a gauge
  are drawn, by the lowest one the value reaches (D-535).
- **Serial chart and pie:** the series' `x` is the group field and `y` the statistic; `actionMode:
  "monoSelection"`; a pie's `uniqueValue` renderer lists each value found, and grey entries for null and blank.
- **List:** `text` with `{field/…}`, `selectionMode: "single"`, `iconType`, `showFilter`.
- **Table:** `dataSettings` — `{type: "features", valueFields}` or `{type: "groupByValues", fieldName,
  labelOverrides}` — then `columnSettings`, one `{title, fieldName, textAlign, isBold, isItalic, isUnderlined}` per
  column, `tableSettings` (layout, scale, striping, `selectionMode`, grid and header rules), `editingEnabled` and
  `editColumnPlacement`. A grouped table's dataset asks `outFields: [field]` with `returnDistinctValues: true`.
- **Details:** `showTitle`, `showContents`, `showMedia`, `showAttachments`; no template. The app titled the card
  *layer: display-field value* and left the object id and global id out.
- **Rich text:** `text`, HTML, with `{item/…}` placeholders.
- **Category selector:** `category: {type: "groupByValues"}`, `selection: {type: "single", operator: "equal",
  allowNone, noneLabelPlacement, defaultSelection: "first"}`, `displayType: "list"`, `maxSize`, and
  `presentationMode: "dropdown"` — drawn as one line in the header with the list inside.
- **Number selector:** `numericSelectorWidget`, not `numberSelectorWidget`: `selectionType` (`single`/`range`),
  `operator`, `displayType` (`spinner`, `slider`, `combination`), `constraint: {type: "fixed", lowerLimit,
  upperLimit}`, `firstDefault`, `secondDefault`, `increment`, `precision`, `allowNone`, `valueFormat`,
  `presentationMode`, and `datasets: []`. Its filter target's `fieldMap` is `[{sourceName: "filterField",
  targetName: <field>}]`. A range filtered `BETWEEN` its two values although its `operator` said `equal`, and the
  app filtered with the defaults as soon as it opened.
- **Map:** `itemId` of the web map, `mapTools`, the navigation and popup switches, `selectTool`.
- **Data expressions:** `arcadeDataSourceItems: [{type: "arcadeItem", itemId (a GUID), name, script,
  refreshInterval}]`; a dataset reads one through `dataSource: {type: "arcadeDataSource", itemId}`. A serial chart
  over one used `categoryType: "features"` with the script's fields as `x` and `y`. ArcGIS ran `GroupBy` as one
  statistics query to the layer (`groupByFieldsForStatistics`, `outStatistics`) rather than reading every feature.
- **A geometry filter** (written into the item by hand, since the app offers one only between different layers)
  made the app read the selected feature's geometry and send it to the target's query as itself: `geometry
  {x, y}`, `geometryType: esriGeometryPoint`, `inSR: 4326`, `spatialRel: esriSpatialRelIntersects`.
- The app asked this server for `f=pbf` on feature queries and for the layer's statistics with `f=json`; every
  request was answered.
