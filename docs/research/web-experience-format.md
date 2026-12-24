# The Web Experience item format, as observed

The configuration an ArcGIS Experience Builder app is kept in, written in our own words from what real items and
templates contain. It is the specification [ADR-361](../adr/ADR-361-studio-runs-and-builds-web-experiences.md) builds
from. Nothing here is taken from Esri's code; the builder's and widgets' JavaScript is not read (ADR-361 §5.8).

**Sources.**

- Nine `Web Experience` items on an ArcGIS Enterprise 2025.2 portal (the QA portal the owner opened for testing), read
  2026-12-16. Their `exbVersion` runs from 1.3.0 to 1.15.0. One is published. The largest, from the *monitor* template,
  has 41 widgets, 32 layouts and a web map.
- The seventy app templates Experience Builder Developer Edition 1.17 ships under `client/dist/templates/app/`, read as
  data. They contain no data sources, so they say nothing about how widgets bind to data.

Counts below are across the seventy templates unless an item is named.

## 1. Where it is kept

| | Draft | Published |
|---|---|---|
| The configuration | item resource `config/config.json` | the item's data, and the same resource |
| The item's data | `{"__not_publish": true}` | the full configuration |
| `typeKeywords` | `status: Draft`, `version:<exbVersion>` | `status: Published`, `publishVersion:<v>`, `version:<v>` |

Every item also carries `EXB Experience`, `JavaScript`, `Ready To Use`, `Web Application`, `Web Experience`,
`Web Mapping Application`, `Web Page` and `Web Site`. Images the builder uploads are item resources under `images/`,
with `images/icon-resources-list.json` and `images/image-resources-list.json` listing them; a configuration refers to one
as `${appResourceUrl}/images/<widget>/<file>`.

## 2. The configuration's top level

Always present: `pages`, `layouts`, `widgets`, `views`, `sections`, `dialogs`, `messageConfigs`, `widgetsManifest` (all
objects keyed by id), `exbVersion`, `mainSizeMode`, `theme`, `forBuilderAttributes`, `template`.

Sometimes present: `pageStructure` (68), `originExbVersion` (59), `header` (32), `footer` (31), `publishTimestamp` (25),
`customTheme` (15), `dataSources` (both items with data), `screenGroups` and `screens` (6), `attributes` (the published
item).

- `mainSizeMode` is the screen size the author designed for: `LARGE`, `MEDIUM` or `SMALL`.
- `theme` is a path such as `themes/default/` or `themes/ink/`. Colours throughout the configuration are written as
  theme variables — `var(--primary)`, `var(--light-400)`, `var(--dark-800)` — and a renderer has to resolve them.
  The templates use forty-one names: `primary`, `secondary`, `dark` and `light`, each also with a weight from `-100` to
  `-900`; `black` and `white`; and `ref-palette-white`, `ref-palette-neutral-200`, `sys-color-primary-main` and
  `sys-color-primary-dark`. Studio defines each name with a colour of its own of the same weight.

## 3. Pages

```json
"page_0": { "id": "page_0", "mode": "FIT_WINDOW", "type": "NORMAL", "label": "Page", "isDefault": true,
            "isVisible": true, "header": true, "bodyBackgroundColor": "var(--light)",
            "layout": { "LARGE": "layout_0", "MEDIUM": "layout_51", "SMALL": "layout_73" } }
```

A page holds **one layout per screen size**. A size with no entry uses another's (which one is still to be measured).
`mode` is `FIT_WINDOW` or a scrolling mode; `header` turns the app's header on for the page.

`header` and `footer` at the top level have the same per-size `layout`, a per-size `height` and a `backgroundColor`.
In the widened survey (3,000 items) a header is in 2,119 and a footer in 1,324. Their layouts are `FIXED` in all but 56;
`height` is a number of pixels (`75` the most common, in 714 headers and 518 footers) or a string such as `"50px"`.
`backgroundColor` is in 1,314 headers and 709 footers, `textColor` in 114 and 41, and a header's `sticky` in 200. A page
says `header: true` in 3,970, `false` in 2,865 and nothing in 1,687; `footer: true` in 1,758, `false` in 3,690 and
nothing in 3,074. Studio shows the header unless a page says `false`, and the footer only when it says `true`; one
header and one footer serve every page (ADR-361 §5.35 step 4).

`pageStructure` orders the pages, a list of one-key objects whose value lists the pages under it
(`[{ "page_2": [] }, { "page_1": [] }]`); the page with `isDefault` is the one the experience opens on. A link to a page
is `linkParam: { linkType: "PAGE", value: "<page id>" }`; Studio's address for one is `#page=<page id>`.

A page's `type` is `NORMAL` (a page with a layout), `FOLDER` (a heading for the pages under it, with nothing of its
own to show; 122 in the corpus) or `LINK` (657). A `LINK` page is an address in the menu: `linkUrl` holds it, and
`openTarget` says where it opens — `_self` or `_top` in the same tab, anything else, or nothing, in a new one (`_blank`
in 362 of the 601 that say). Studio follows only `http`, `https` and `mailto` addresses; `#`, which 57 carry as a
placeholder, is no link. A link to a folder shows its first drawn page.

### 3.1 Windows (`dialogs`)

A window is a layout of its own that a link opens over the page. Of the 40 in the templates, 32 were `FIXED` (in the
middle of the page, `blockPage` covering it), 8 `ANCHORED` (beside what opened them), and 2 opened with the experience
(`isSplash`). Every one carried `id`, `mode`, `sizeMode`, `dialogBackground`, `overlayColor`, `layout`, `index` and
`isSplash`; most `blockPage`, `confirmBeforeClose`, `alwaysShowConfirmation`, `interactionType`, `interactionStyles`,
`border`, and 21 `closeWhenClickOverlay`:

```json
"dialog_2": { "id": "dialog_2", "mode": "FIXED", "blockPage": true,
  "sizeMode": { "LARGE": { "position": "MIDDLE_CENTER", "width": "480px", "height": "360px", "offsetX": 0, "offsetY": 0,
                           "widthMode": "CUSTOM", "heightMode": "CUSTOM" } },
  "dialogBackground": { "color": "var(--light)", "fillType": "fill", "image": { "url": "" } }, "overlayColor": "var(--dark-900)",
  "layout": { "LARGE": "layout_30" }, "index": 0, "isSplash": false, "border": { "color": "var(--light-300)", "type": "solid", "width": "2px" } }
```

A window's layouts were all `FIXED`. A button opens one with `linkParam: { linkType: "DIALOG", value: "<dialog id>" }`
(43 links in the templates). **No window had a name** (`label`): where Portal's builder keeps it was not seen, and
Studio writes `label` (ADR-361 (q)).

What else Studio reads of a window: `interactionStyles.text` and `interactionStyles.buttonText`, the message and the
button's word of a window that asks before it closes (`interactionType` `BUTTON_INLINE`, `BUTTON_BLOCK` or
`NO_BUTTON`); `dialogBackground.image.url`, or `originalUrl` where `url` is empty, the picture, laid out as `fillType`
says (`fit`, `center`, `tile`, `stretch`, else it covers the window); and `effect.type`, how the window arrives —
`FADE_IN`, `FLOAT_IN`, `FLY_IN`, `ZOOM_IN`, `WIPE_IN` or `SPIN_IN` — which a reader who asks for less motion does not get.

### 3.2 Sections and views (`sections`, `views`)

A section is a place on a layout that shows one of several **views**, each a layout of its own. 33 of the seventy
templates have sections — 47 in all, holding 177 views. A section is not a widget: a layout places it with an element
of its own type, `{ "type": "SECTION", "sectionId": "section_1", "bbox": …, "setting": … }` (110 such elements), and
it is kept at the top level:

```json
"sections": { "section_1": { "id": "section_1", "views": ["view_1", "view_2", "view_3"],
                             "arrowsNav": { "visible": true, "size": 32, "offset": 10 },
                             "dotsNav": { "visible": false, "offset": 8, "size": 10 } } },
"views": { "view_1": { "id": "view_1", "layout": { "LARGE": "layout_7", "MEDIUM": "layout_18", "SMALL": "layout_28" } } }
```

A section's keys: `id` and `views` always; `arrowsNav` and `dotsNav` (13 each), `transition` (12), `autoPlay` (4),
`interval` (3). A view's: `id` and `layout` always; `backgroundColor`, `backgroundIMage` (sic) and `backgroundPosition`
(46), `icon` (6); a view's picture is `backgroundIMage.url`, or its `originalUrl` where `url` is empty. A section with
`autoPlay` moves to its next view every `interval` seconds (5 where it names none, or less than one), and goes back to
the first after the last only where `loop` is true. **No view and no section had a name**: Studio writes `label` on both and names one without it by its
place, *View 2* (ADR-361 (s)). The first view is the one shown when the page opens.

A link to a view is `linkParam: { linkType: "VIEW", value: "<page id>,<view id>", openType: "_self" }` (42 in the
templates): that page, showing that view. Studio's address for one is `#page=<page id>&view=<view id>`.

## 4. Layouts

A layout is `{ "type", "content": { "<n>": element }, "order": ["<n>", …], "label"?, "setting"? }`. An element is
`{ "type": "WIDGET", "widgetId", "bbox", "setting"?, "parent"?, "isPending"? }`; `isPending: true` marks a slot whose widget
the builder has not been given yet. `order` is the drawing order; content keys are short numbers, local to the layout.

| Type | Count | Placement |
|---|---|---|
| `FIXED` | 2,328 | `bbox` gives `left`, `right`, `top`, `bottom`, `width`, `height`, each a percentage string (`"22.4%"`) or pixels. `setting.autoProps` says which of the four edges are held when the frame changes size; `hCenter` / `vCenter` centre it |
| `ROW` | 1,047 | 12 columns. `bbox.left` is the starting column and `bbox.width` the span (`{"left":0,"width":9}`); `bbox.height` in px; `setting.heightMode: "fit"` fills the row |
| `COLUMN` | 688 | Stacked. `bbox.width` and `bbox.height` in px or %; the layout's `setting.padding` is `{ "number": [t, r, b, l], "unit": "px" }` |
| `FLOW` | 107 | A scrolling page — §4.4 |
| `GRID` | 57 | A tree of splits and tabs — §4.1 |
| `FLEX_ROW` | 12 | A wrapping row — §4.2 |
| `ACCORDION` | 6 | Headings that open their widget — §4.3 |

The three below were read on 2026-12-17 from the 600 public Web Experience items of the survey (554 readable), where
they are commoner than in the templates: `layout/grid` in 49 items (348 widgets), `layout/flowrow` in 39 (181) and
`layout/accordion` in 24 (146). A grid widget is not the only holder of a `GRID`: 84 of the 432 `GRID` layouts
seen are a page's own.

### 4.1 `GRID`

```jsonc
{ "type": "GRID",
  "content": { "<key>": { "gridType": 0, "bbox": { "width": 61.5 }, "children": ["<key>", …], "parent"?: "<key>", "activeTab"?: 1 },
               "<key>": { "gridType": 3, "type": "WIDGET" | "SECTION", "widgetId" | "sectionId", "isPending"?: true,
                        "bbox": { "width": 38.5 }, "parent": "<key>", "expandable"?: false } },
  "setting": { "rootItem": "<key>", "splitSize": 1, "splitColor": "rgba(0,0,0,0)", "resizable": false,
               "style"?, "expandable"?, "paddingColor"? } }
```

A tree from `rootItem`. A node with `children` splits its place among them; a node without is a leaf holding a widget or
a section, or nothing when `isPending`. `bbox.width` is a child's share of its parent along the split, in per cent —
the shares of one parent's children add to 100. `gridType` says how a parent splits: **2** is tabs, one child shown at
a time and `activeTab` the one shown first; **0** and **1** are the two directions, and which is which was not stated
anywhere read *(INFERRED (y) in ADR-361: 0 side by side, 1 one above the other — small text shares under 20 % sat under
type 1 twenty-three times and under type 0 never, as a title row would, and a map at 69 % sat under type 0 beside tabs at
31 %)*. **3** marks a leaf. `splitSize` is the gap between parts in pixels (1 in 200 layouts, absent in 146) and
`splitColor` its colour; `resizable` (true in 40) lets the reader drag a split.

### 4.2 `FLEX_ROW`

Elements in `order`, left to right, wrapping. The widget's config carries the row's own settings:
`{ space, style: { padding: { number: [n], unit }, justifyContent, alignItems } }` — `justifyContent` `flex-start` 88,
`space-between` 46, `center` 40, `flex-end` 7. An element is
`{ bbox: { width: "200px", height: "80px" }, setting: { autoProps: { width: "AUTO" | "STRETCH", height: "AUTO" | "CUSTOM" | "STRETCH" }, heightMode?: "ratio", aspectRatio?, style?: { alignSelf } } }`:
`STRETCH` fills the row, `AUTO` takes its content's size, and a `ratio` height follows `aspectRatio` (1 is square).

### 4.3 `ACCORDION`

Elements in `order`, each `{ type: "WIDGET", widgetId, bbox: { height: "<n>px" }, setting: { autoProps: { height: "AUTO" } } }`
— a widget under a heading of its label. The widget's config:
`{ gap, padding, header: { showWidgetIcon, textStyle, padding, collapsedColor, expandedColor, expandIcon, collapseIcon,
togglePosition }, panel: { borderRadius, padding, border, backgroundColor }, singleMode, showToggleAll, useQuickStyle,
expandedItems }`. `singleMode` (true in 28 of 146) lets one panel be open at a time; `showToggleAll` (true in 24) adds a
button that opens or closes them all; `expandedItems` (present in 67) lists the widgets open at first. `gap` is 0 in
67 and 4 in 48; `togglePosition` is absent in 121, `left` in 16 and `right` in 9.

What Studio reads of an accordion's `header` besides: `showWidgetIcon` puts the widget's icon before its name (1,001 of
3,204), `widgetIconSize` (10 to 48 pixels) sizes it and `widgetIconColor` colours it; `textStyle.color`, `textStyle.size`
and `textStyle.bold` style the name.

### 4.4 `FLOW`, and screen groups

The layout of a scrolling page (4,493 pages in the corpus). Its elements stand one under another in `order`,
`setting.gutter` pixels apart, with `setting.style.padding` around them. An element's `setting` may add:

- `isFloating: true` (538): the element stays in one area of the screen as the page scrolls. `floatingArea`, 1 to 9,
  names the area, read across and then down from the top left *(INFERRED (nnnnn) in ADR-361)*; `offsetX` and
  `offsetY` move it inward from there.
- `effect.SCROLL_IN.type` (721 elements have one): how the element arrives as it scrolls into sight — `FADE_IN`,
  `FLOAT_IN`, `FLY_IN`, `ZOOM_IN` or `WIPE_IN`. A reader who asks for less motion does not get it.

An element `{ "type": "SCREEN_GROUP", "screenGroupId": "<id>" }` places a **screen group**, kept at the top level in
`screenGroups` with its `screens` (142 groups in 68 of the corpus's experiences). A group is a main stage that stays on
the screen while each screen's panel scrolls past it; the stage changes to the screen whose panel reaches the trigger
line. The group's keys:

- `triggerType` places the line: `TOP` 29, `UPPER` 34, `LOWER` 24, `BOTTOM` 55 — at the top, a quarter, three quarters
  or the bottom of the screen *(INFERRED (hhhhhhh))*; the middle where it names none.
- `transitionType` is how the stage changes: `FADE` 91, `COVER` 45, `PUSH` 6.
- `panelTransitionType` is how a panel arrives: `PUSH` 96 (it scrolls in as it is), `FADE` 46 (it fades in).
- `verticalSpace` is the space between panels: a share of the screen's height where it is a percentage, else pixels.
- `stretchPanel: true` (63 of 142) makes each panel at least a screen tall.

## 5. Widgets

Every widget is `{ "id", "uri", "version", "label"?, "config", "style"?, "layouts"?, "useDataSources"?,
"useMapWidgetIds"?, "outputDataSources"?, "dataActions"? }`. The `uri` names its kind, `widgets/<group>/<name>/`. A
widget that holds others — a layout widget, a map, a list, a sidebar — names its layouts by slot and size:
`"layouts": { "DEFAULT": { "LARGE": "layout_27" } }`; a sidebar has `FIRST` and `SECOND`.

### 5.1 The first set (ADR-361 §5.4)

| Widget (`uri`) | Count | Configuration, as observed |
|---|---|---|
| `layout/fixed` | 346 | none; its `DEFAULT` layout is `FIXED` |
| `layout/row` | 1,047 | `space` (px), `style.padding` |
| `layout/column` | 673 | `space` (a number, or `{distance, unit}`), `style.padding`, `style.justifyContent`, `style.alignItems` |
| `layout/sidebar` | 47 | `direction` (`HORIZONTAL`/`VERTICAL`), `collapseSide` (`FIRST`/`SECOND`), `size`, `overlay`, `resizable`, `defaultState`, `divider`, `toggleBtn` |
| `common/text` | 1,484 | `text` (HTML), `placeholder` (HTML), `style.verticalAlign`, `style.wrap`, `tooltip` |
| `common/image` | 664 | `functionConfig.imageParam.url`, `altText`, `toolTip`, `linkParam`, `scale`, `imageFillMode`; `styleConfig` |
| `common/button` | 343 | `functionConfig.text`, `functionConfig.icon` (inline SVG, `position`), `functionConfig.linkParam`; `styleConfig.useCustom`, `customStyle` per state |
| `common/divider` | 129 | `direction` (`Horizontal`/`Vertical`), `strokeStyle {type, color, size}`, `pointStart`, `pointEnd` |
| `common/embed` | 2 | `embedType` (`url` …); the address's key was not observed — Studio writes `staticUrl` (ADR-361 INFERRED (h)) |
| `arcgis/arcgis-map` | 67 | `toolConfig` (`canZoom`, `canHome`, `canSearch`, `canNavigation`, `canBaseMap` …), `isUseCustomMapState`, `initialMapState {viewPoint, extent, rotation, viewType}`, `initialMapDataSourceID`, `disableScroll`; `useDataSources` names the web map |
| `arcgis/legend` | 13 | `useMapWidgetIds`; `respectLayerDefinitionExp` |
| `arcgis/map-layers` | 12 | `useMapWidgetIds`; `useMapWidget` |
| `arcgis/bookmark` | 40 | `useMapWidgetIds`; `bookmarks[]` with `name`, `title`, `extent`, `viewpoint`, a snapshot image; display settings (`templateType`, `direction`, `itemWidth`, `itemHeight` …) |
| `common/search` | 13 | `sourceType` (`MapCentric` …), `datasourceConfig[]`, `maxSuggestions`, `resultMaxNumber`, `searchResultView`, `hint` |
| `common/table` | 27 | `layersConfig[]`, each with `useDataSource`, `tableFields[]` (`name`, `alias`, `visible`, `editAuthority`), `enableSearch`, `enableEdit`, `selectMode`; `arrangeType` (`TABS` …) |
| `common/list` | 27 | `cardConfigs` (`DEFAULT`/`HOVER`/`SELECTED`, each with a per-size `cardSize`), `layoutType`, `direction`, `itemsPerPage`, `pageStyle`, `sorts`, `filters`, `searchFields`; a card's content is a layout of widgets bound to the record |
| `common/chart` | 57 | `template` (`pie` …) and `webChart`: a `dataSource.query` with `groupByFieldsForStatistics` and `outStatistics`, and `series[]` of `pieSeries` / `barSeries` / `lineSeries` with `x`, `y`, symbols and labels. The same series vocabulary Studio's dashboard runtime already draws (ADR-320). Its `useDataSources[0].fields` lists the fields it reads (`["status", "OBJECTID"]` on QA item `accd12d4…`) |

**The map's pop-up and selection** *(read 2026-12-22 from the 10,138 maps of the widened survey)*. `disablePopUp` is
in 2,472 — `true` in 1,586 — and turns the map's pop-ups off. `showPopupUponSelection` (2,316: `true` 996) opens a
record's pop-up when it is selected in another widget. `popupDockPosition` (2,032: empty 908, `auto` 369, a corner in
the rest) docks the pop-up; `selectionHighlightColor` (1,227) and `selectionHighlightHaloColor` (936) colour what is
selected — `rgba(0,255,255,0)`, transparent, in 326 and 205, `#00FFFF` in 107 and 98. A map's `toolConfig` also
carries `canSelect` and `canSelectState` (true in 340 each), the selection tool, which is §5.12's Select.

**Other keys of the first set that Studio reads.**

- A map's `toolConfig.canLayers` (or `canMapLayers`) adds a layer list to the map, and `canLegend` a legend.
- An image's picture is `functionConfig.imageParam.url`, or its `originalUrl` where `url` is empty. `imageFillMode`
  `FIT` shows the whole picture inside the frame and `FILL` fills the frame; with no `imageFillMode`, a `scale` of
  `fit` shows the whole picture.
- A list's `maxItems` limits the records it reads (100 where it names none).
- A chart's `webChart.dataSource.query.outStatistics[]` is `{ statisticType, onStatisticField, outStatisticFieldName }`
  — the statistic (`count`, `sum`, `avg` in Studio's builder) and the field it is worked out on — and `orderByFields`
  orders the categories (`"<field> ASC"`).
- **A Text's dynamic content.** A Text's `text` may hold `<exp>` elements (35,698 in the corpus), each naming a data
  source in `data-dsid` and an expression in `data-expression`: URL-encoded JSON of a `name`, `parts` and a
  `numberFormat`. A part has a `type` — `FIELD`, `FUNCTION`, `OPERATOR`, `NUMBER` or `STRING` — and its text in `exp`; a
  `FIELD` part also names `jimuFieldName`. An `OPERATOR` is `+`, `-`, `*`, `/` or a bracket, and one that is only a space
  means nothing. A `FUNCTION` is a statistic (`COUNT`, `SUM`, `MAX`, `MIN`, `AVERAGE`, `STANDARD_DEVIATION`,
  `PERCENTILE_CONTINUOUS`, `PERCENTILE_DISCRETE`) followed by its field in brackets, a percentile with a `NUMBER`
  after a comma. `numberFormat` holds `useGrouping`, `minimumFractionDigits`, `maximumFractionDigits`,
  `maximumSignificantDigits` and `notation` (`standard`, `compact`, `scientific` or `engineering`).

### 5.2 Data sources

```json
"dataSources": { "dataSource_1": { "id": "dataSource_1", "type": "WEB_MAP", "itemId": "2b48…",
                                   "portalUrl": "https://…/portal", "sourceLabel": "…" } }
```

A widget names what it reads in `useDataSources[]`: `{ dataSourceId, mainDataSourceId, rootDataSourceId, fields? }`. A
layer inside a web map is `<root id>-<layer id>` (`dataSource_1-1954901eadb-layer-3`). A widget that makes data — a
chart's statistics — declares it in `outputDataSources` and at the top level as `type: FEATURE_LAYER` with
`isOutputFromWidget: true` and `originDataSources`.

A web map's layers may be kept under its data source in `childDataSourceJsons`, an object keyed by the layer's part of
the id, each entry a data source of its own (and holding children of its own in turn). **Data views.** A data source
or a child may carry `dataViews`, keyed by view id: a narrower view of its records, which a widget names as
`<data source id>-<view id>`. A view holds a condition, `where.sql`, an order, `orderBy` — a list of
`{ jimuFieldName, order: "ASC" | "DESC" }` — and a `label`. Studio reads a view's records with that condition and in that
order. The id `<data source id>-selection` is not a view of `dataViews` but the records selected in that data source.

### 5.3 Filter (`common/filter`)

*Rewritten 2026-12-22.* Until then every Filter widget read — in the templates and in the nine QA items — had no filter
in it, and the item shape below was INFERRED (ADR-361 (n)). The public survey widened on 2026-12-21 to 10,002 items has
**7,976 Filter widgets, 7,782 of them with filters, 21,723 filters in all**, and the shape is now observed. Counts are of
widgets, or of filters where a line says so.

```json
{ "logicalOperator": "AND", "filterItems": [ … ], "arrangeType": "BLOCK", "triggerType": "TOGGLE",
  "omitInternalStyle": false, "resetAll": false, "turnOffAll": false, "groupByLayer": false, "custom": false, "wrap": false }
```

- `logicalOperator`: `AND` 6,481, `OR` 1,495. It joins the filters that are on, on one layer.
- `triggerType`: `TOGGLE` 6,530, `BUTTON` 1,444. `arrangeType`: `BLOCK` 5,336, `INLINE` 1,896, `POPPER` 742.
- `resetAll` is true in 1,580, `turnOffAll` in 334, `wrap` in 940, `omitInternalStyle` in 2,611.

A filter (`filterItems[]`), written by hand in the survey's shape — no value is copied from an item:

```jsonc
{ "type": "SINGLE",                                   // or "GROUP" (2,740 filters)
  "name": "Parks", "icon": { … },
  "useDataSources": [{ "dataSourceId": "dataSource_1-op1", "mainDataSourceId": "dataSource_1-op1", "rootDataSourceId": "dataSource_1", "fields": ["kind"] }],
  "sqlExprObj": { "logicalOperator": "AND",
                  "parts": [{ "type": "SINGLE", "jimuFieldName": "kind", "operator": "STRING_OPERATOR_IS",
                              "valueOptions": { "isValid": true, "sourceType": "USER_INPUT", "inputEditor": "SIMPLE_SELECT", "value": [{ "value": "park", "label": "park" }] },
                              "displayType": "NONE", "askForValueOptions": null, "displayLabel": null, "caseSensitive": false }],
                  "sql": "((LOWER(kind) = 'park'))", "displaySQL": "(kind = 'park')" },
  "autoApplyWhenWidgetOpen": false, "collapseFilterExprs": false }
```

- The layer: `useDataSources` in 20,787 filters, `useDataSource` (one object) in 934. A `SINGLE` filter names one
  layer; a group names each of its layers.
- `parts`: none in 3,105 filters, one in 16,506, two in 1,179, three or more in 933. A part of `type: "SET"` holds
  parts of its own and its own `logicalOperator`, as in a Query (§5.14).
- **Asking.** 10,254 clauses in 6,855 filters ask the reader (`displayType: USE_ASK_FOR_VALUE`), with
  `askForValueOptions` (`label`, `hint`, `display`, `cascade`) as in a Query. The asking clauses' operators, by count:
  text *is* 5,517, *is any of* 2,443, *contains* 987; number *is* 603, *is between* 451, *is any of* 343, *is at least*
  333; date *is between* 267.
- **`sql`.** Empty or missing in 9,019 filters: the groups, which have no `sqlExprObj`, most of those that ask, and those
  with no clause. Where a filter both asks and has clauses that do not,
  `sql` holds the clauses that do not (1,078), as in a Query. Text compared without case is written `LOWER(field) =
  'value'` (1,772). **A day relative to today is frozen in `sql`**: *is on Today* is written as the day the item was
  saved, so the stored SQL of such a filter is stale and Studio makes its SQL from the parts instead.
- **Stored values** (`valueOptions.value`), by operator: a list of `{ value, label }`; two for *between*; for *in the
  last* or *next*, one whose `value` is the amount and `label` the unit (`DAY` 42, `YEAR` 15, `WEEK` 13, `HOUR` 7,
  `MONTH` 3, `MINUTE` 1); a picked day as milliseconds (the author's midnight) or as `TODAY` (299), `YESTERDAY` (22),
  `TOMORROW` (4); *is in* takes `THIS_YEAR`. None for *is blank* and *is not blank*.
- **Operators** in the filters, the commonest: `STRING_OPERATOR_IS` 10,814, `STRING_OPERATOR_CONTAINS` 2,592,
  `NUMBER_OPERATOR_IS` 2,585, `STRING_OPERATOR_IS_ANY_OF` 2,416, `NUMBER_OPERATOR_IS_BETWEEN` 752, then
  `NUMBER_OPERATOR_IS_AT_LEAST`, `_IS_GREATER_THAN`, `DATE_OPERATOR_IS_BETWEEN`, `NUMBER_OPERATOR_IS_ANY_OF`,
  `STRING_OPERATOR_IS_NOT`, `STRING_OPERATOR_IS_NOT_BLANK` and some forty more, including `DATE_ONLY_*` and
  `TIME_ONLY_*` for date-only and time-only fields.
- **A group** (`type: "GROUP"`) has no `sqlExprObj` but `sqlExprObjForGroup`, one entry a layer —
  `{ dataSourceId, fieldList, logicalOperator, clause }` — and the clause is on the first entry only (2,732 of 2,740);
  each other entry names the field the same clause is asked of on its layer. 1,212 group clauses ask.

Studio's runtime reads `name`, the layers, `autoApplyWhenWidgetOpen`, a group's clause and fields, and the clauses: a
stored SQL that asks nothing and names no relative day is used as it is; otherwise the SQL is made from the parts as of
the reader's now, and an asking clause from the reader's answer (ADR-361 §5.35 step 11). It draws `TOGGLE` as switches,
`BUTTON` as buttons that stay pressed, `INLINE` side by side and `POPPER` as a button for each filter that opens it (step 23), and adds Reset and Turn all off
where the widget asks for them. Studio's builder writes `type: "SINGLE"`, `useDataSources` and one clause.

### 5.4 Select (`common/select`)

Observed in the templates (`useMapWidgetIds` names the map it selects on; `useDataSources` is `null`):

```json
{ "useMap": true, "dataAttributeInfo": { "allowGenerated": false, "dataSourceItems": [] }, "mapInfo": {},
  "interactiveTools": { "tools": ["rectangle"], "partiallyWithin": true },
  "spatialSelection": { "enable": false, "useDataSources": [], "relationships": ["Intersects"],
                        "buffer": { "enable": false, "distance": 0, "unit": "Meters" } } }
```

~~`mapInfo` was empty in every one read, so what it holds when an author limits the selectable layers is not known;~~
`mapInfo` was empty in every template read. **Read again 2026-12-22 from the public survey's 530 Select widgets:** it is
filled in 410, keyed by the map's data source id, with `dataSourceItems` naming each selectable layer by its
`useDataSource` and, in 25, `syncWithMap: true`, which makes every layer of the map selectable. `interactiveTools.tools`
names all five tools — `rectangle`, `polygon`, `circle`, `polyline`, `point` — in 269 and the rectangle alone in 141;
`partiallyWithin` is true in 525. `dataAttributeInfo` carries an expression in 8, and `spatialSelection.enable` is
true in 119 (75 different). Those 75 name the layers whose selection is the shapes in `useDataSources` (their
`selection` view; none in 7), offer `relationships` — `Intersects` 70, `Contains` 30, `Within` 24, `Touches` 22,
`Overlaps` 19, `EnvelopeIntersects` 18, `Crosses` 17, `IndexIntersects` 13 — and turn `buffer` on in 59, in `Feet` 41,
`Meters` 30 and `Miles` 4.
**Selection by attributes.** An entry of `mapInfo` with `enableAttributeSelection: true` (37) lets the reader select
by attributes on its layers; each item of its `dataSourceItems` that does so carries `sqlExpression` (a `logicalOperator`,
`parts`, `sql` and `displaySQL`, as a Filter's `sqlExprObj`) and `sqlHint`, the author's hint shown with it. A widget
with `useMap: false` reads the same items from `dataAttributeInfo.dataSourceItems`. A layer with no expression cannot be
selected by attributes.
Studio takes an empty `mapInfo` as *every layer of the map* (ADR-361 (o)). Studio reads `useMapWidgetIds`,
`interactiveTools` and `mapInfo` (ADR-361 §5.35 step 8) and `spatialSelection` (step 24), and keeps the rest as it came.

### 5.5 Menu (`common/menu`)

The only one in the templates was `{ "type": "drawer", "standard": { "icon": { "properties": { "size": 24 } } } }`. It
lists the pages whose `isVisible` is not false, in `pageStructure`'s order. Studio writes `{ "type": "horizontal" }` and
draws every type as a row of links, `vertical` as a column (ADR-361 (p)).

What Studio reads of a menu besides: `menuStyle` marks the page shown — `pills` with a fill, `underline` with a line,
anything else plainly. In a menu that runs down the page, `standard.submenuMode` `static` keeps the pages under a
heading always shown, and anything else lets the reader fold them. A `drawer` opens from the side `standard.anchor`
names, `left` or `right`. Where `advanced` is true, `variant` restyles the items, in the shape §5.6 gives, and `paper`
the menu's own box: `bg`, `color`, `paddingX` and `paddingY` (pixels), and a `border` of `width` and `color`.

### 5.6 Navigator (`common/navigator`)

Forty in the templates, each `{ "data": { "type", "section", "views" }, "display": { … } }`. `data.section` names the
section it changes and `data.views` its views; every one observed is `type: "AUTO"`, with `views` the section's own
— so whether a navigator can list fewer views, and under which `type`, is not seen (ADR-361 (t)). `display.type` is
`nav` (28: a button for each view) or `navButtonGroup` (12: previous and next); `navStyle` is `default`, `pills`,
`underline` or `tertiary`; `vertical` turns it down the page; `standard` carries `scrollable`, `textAlign`, `gap`,
`showText`, `showIcon` and `iconPosition`; `variant` (35) and `advanced` restyle it.

`standard` also carries icons. A `navButtonGroup` draws `previousIcon` and `nextIcon` (678 of 703 step navigators) on
its two buttons, keeping their words for a screen reader. A `nav` that shows icons gives a view with no icon of its own
`alternateIcon`, and the view shown `activedIcon` (71 of 6,539; *INFERRED (eeeeeee)*).

Where `advanced` is true, `variant` is read as follows; a menu's (§5.5) is the same.

- `item` has a style for each state — `default`, `hover`, `active` (the page or view shown) and `disabled`. Each may
  have `color`, `bg`, `bold`, `italic`, `underline`, `strike`, `size` (the text's), `borderRadius`, a `border` of
  `width`, `type` and `color`, `shadow: "none"`, and an `icon` of `size` and `color`.
- `size` adds to the default state the items' `paddingY` and `paddingX`, `fontSize`, `lineHeight` and `borderRadius`.
- `gutter` is the space between the items, and `root.borderRadius` rounds the whole.

### 5.7 Card (`common/card`)

189 in 28 templates. A card holds a layout of its own in `layouts.DEFAULT`, and 124 hold a second in `layouts.HOVER`;
every one of those layouts is `FIXED`, and between them they hold texts (476), images (234), buttons (144), dividers,
four maps and three fixed layouts. The configuration describes the frame in two states, `DEFAULT` and `HOVER`, each
`{ enable, backgroundStyle: { border: { type, color, width }, background: { color, fillType, image: { url } },
boxShadow? } }`; `HOVER.enable` (95 of 189) turns the second state on. `boxShadow` is `{ offsetX, offsetY, blur,
spread, color }`, each length in pixels, and is drawn only where it has a colour; a state's `borderRadius`
(`{ number: [..], unit }`) rounds the frame and its `textColor` colours the text. The rest is the builder's: `itemStyle` (`STYLE0`
… `STYLE8`, the preset it started from), `direction` (`Horizontal` 181, `Vertical` 8), `isItemStyleConfirm`,
`isOpenAdvabceSetting` (sic), `isInitialed`, `transitionInfo`, `cardLayout` (`Auto`, 65), and 40 carry `widgetWidth` /
`widgetHeight`. A card may link (`linkParam`, 51): to a view (23), a page (16), or nowhere (`NONE`, 12).

### 5.8 Share (`common/share`)

Forty in 32 templates: `{ uiMode, popup: { icon, items, tooltip }, inline: { items, design } }`. `uiMode` is `INLINE`
(the tools in a row) or `POPUP` (one button that opens them); each mode keeps its own list of
`{ id, enable }` — `sharelink`, `qrcode`, `email`, `embed`, `facebook`, `twitter`, `pinterest`, `linkedin`. `inline.design`
carries `direction`, `hideLabel`, `btnRad`, `btnColor`, `iconColor`, `size` and `labelColor`; 4 widgets carry
`offPanel` at the widget's level. The social items are the sites' public share addresses, with the experience's
address as their parameter.

### 5.9 Widget Controller (`common/controller`)

Eighteen in 16 templates (six more `arcgis/fly-controller` widgets are a different widget). The widgets it opens are
not in its configuration: the controller has a layout of its own, `layouts.controller`, a layout per size
(`FIXED` where a type is given; six carry none) whose elements are those widgets, in the order its buttons show them. Across the templates they are a legend (7), a layer list
(7), a basemap gallery (6), a Filter (4), a search (3), Draw (2), Edit (1) and the linear-referencing widgets (10 in all). The configuration is
`{ behavior, appearance }`:

- `behavior`: `onlyOpenOne` (true in 15, false in 3), `openStarts` (the ids of the widgets open when the page
  loads, 15), `displayType` (`STACK`, every one), `vertical` (a column of buttons rather than a row), `size` (an object
  keyed by widget id of `{width, height}` in pixels — empty in 16; `424 × 448` and `527 × 278` in the other two),
  `alignment` (10), `arrangement` (5), `overflownStyle` (4).
- `appearance`: `space` (between the buttons), `advanced` (custom colours), and `card.showLabel` (the widget's name
  under its icon).

Studio reads more of `appearance.card`. `avatar.size` sizes the buttons — `sm`, `default`, `lg`, or `custom` with
`buttonSize` (24 to 96 pixels) and `iconSize` — and `avatar.shape` shapes them: `circle`, `rectangle` or `square`.
`showIndicator: true` puts a dot on an open widget's button, and `showTooltip` (on unless `false`) names a button when it
is pointed at. Where `advanced` is true, `card.variant` holds a style for each state, `default`, `hover`, `active` and
`disabled`: `color`, `bg`, `bold`, a `border`, an `iconColor` and a `boxShadow` (`offsetX`, `offsetY`, `blur`, `spread`,
`color`).

### 5.10 Basemap Gallery (`arcgis/basemap-gallery`)

Seven in the templates, six of them inside a Widget Controller. It follows a map by `useMapWidgetIds`. Five carry an
empty configuration; two carry `{ basemapsType: "ORGANIZATION", customBasemaps: [] }` — the organisation's gallery,
with the list an author would fill under `CUSTOM` left empty. No template carries a `CUSTOM` list, so its entries'
shape was not observed.

### 5.11 Coordinates (`arcgis/coordinates`)

Two in the templates, each following a map by `useMapWidgetIds`. The configuration is `coordinateSystem[]`, each
`{ id, name, wkid, displayUnit, elevationUnit, crs: { name, wkid, wkt } }` — the system's well-known text carried
whole. Both list one system, Web Mercator (`3857`), with `displayUnit` empty and `elevationUnit` `METRIC`.

How the numbers are written is set for the widget and may be set again for one system: `coordinateDecimal` (0 to 10
places), `showSeparators` (thousands separators, on unless `false`) and `displayOrder` (`XY`, longitude first, or `YX`).
A system uses its own three where it has `overrideGeneralSettings: true`, else the widget's. A system the page cannot
project by itself is projected by the server, with the datum transformation `datumWkid` names, run forward unless
`transformForward` is `false`.

### 5.12 Feature Info (`arcgis/feature-info`)

Seven in the templates; with no data in a template, none names a layer, and two follow a map by `useMapWidgetIds`.
Five carry `{ limitGraphics, maxGraphics, title, fields, media, attachments, lastEditInfo, noDataMessage, styleType,
style }` — the booleans all `true`, `limitGraphics` `false`, `maxGraphics` 0, `noDataMessage` empty, `styleType`
`usePopupDefined` (the web map's pop-up decides what is shown) and `style` a text colour, a font size and a
background; the other two are empty. Bound to data, it names its layer by `useDataSources` as a list does.

### 5.13 Measurement (`arcgis/measurement`)

Not in the templates; in the public survey, 91 items and 196 widgets. Each follows a map by `useMapWidgetIds` and
carries `{ enableDistance, defaultDistanceUnit, enableArea, defaultAreaUnit, arrangement }`, with `disableSnapping`
in 14. Both measurements are on in 195 of the 196. Distance units seen: `metric` 73, `feet` 73, `miles` 20,
`us-feet` 18, `imperial` 8, `meters` 4; area units: `metric` 73, `acres` 68, `square-feet` 21, `imperial` 12,
`square-us-feet` 9, `square-miles` 8, `square-meters` 3, `hectares` 1, `square-kilometers` 1. `arrangement` is
`CLASSIC` 123 or `TOOLBAR` 73.

### 5.14 Query (`arcgis/query`)

Empty in all seventy templates and in the QA samples; in the public survey, 58 items and 104 widgets holding 267
queries (one in 45 widgets, up to 13). The widget's config is
`{ queryItems: [], arrangeType: "BLOCK" | "INLINE", arrangeWrap, resultPagingStyle: "MultiPage" | "LazyLoad",
resultListDirection, sizeMap, defaultPageSize? }` — `MultiPage` 70, `LazyLoad` 34; `defaultPageSize` in 23. A query:

```jsonc
{ "configId": "6404833764939037", "name": "Owner Name",
  "useDataSource": { "dataSourceId", "mainDataSourceId", "rootDataSourceId", "fields"? },
  "outputDataSourceId": "widget_212_output_6404833764939037", "spatialRelationUseDataSources": [],
  "attributeFilterLabel"?: "Enter an owner name…", "attributeFilterDesc"?: "…",
  "sqlExprObj": { "logicalOperator": "AND", "parts": [ … ], "sql": "((Searchable = 'Yes'))", "displaySQL": "(NAME contains ?) and (Searchable = 'Yes')" },
  "resultTitleExpression"?: "{Address}", "resultDisplayFields"?: ["…"], "resultFieldsType"?, "sortOptions"?, "resultExpandByDefault"?,
  "useSpatialFilter"?, "spatialFilterTypes"?, "spatialMapWidgetIds"?, "spatialRelations"?, … }
```

A part is `{ type: "SINGLE", jimuFieldName, operator, valueOptions: { sourceType, inputEditor, value }, displayType,
askForValueOptions?: { label, hint, display, cascade }, caseSensitive }`, or `{ type: "SET", parts }` (18 of 468).
`displayType: "USE_ASK_FOR_VALUE"` marks a clause that asks the reader, its `value` null; `NONE` one that does not.
**`sql` holds only the clauses that ask nothing** — in 233 of 245 expressions it is empty, and where it is not, it is
those clauses alone (`displaySQL` shows the asking ones as `?`). Operators seen: `STRING_OPERATOR_IS` 222,
`_CONTAINS` 133, `_IS_ANY_OF` 40, `_STARTS_WITH` 8, `NUMBER_OPERATOR_IS` 26, `_IS_BETWEEN` 12, `_IS_ANY_OF` 2,
`_IS_AT_LEAST` 2, `DATE_OPERATOR_IS_BETWEEN` 5. Editors: `TEXT_BOX` 210, `SIMPLE_SELECT` 178 (with `sourceType`
`UNIQUE`, the layer's own values), `MULTIPLE_SELECT` 42 (`MULTIPLE`), `DOUBLE_NUMBER_SELECTOR` 12,
`DOUBLE_DATE_PICKER` 4 and `DOUBLE_DATE_TIME_PICKER` 1, and the author's own lists `UNIQUE_PREDEFINED_SELECTOR` 2 and
`MULTIPLE_PREDEFINED_SELECTOR` 1 (their `value` the list, `{ value, label }`). `resultTitleExpression` names fields
in braces (`{Survey_Township}`), and is absent in 214.

**Read again 2026-12-22 from the 10,002 items: 1,203 Query widgets, 2,879 queries.** `sortOptions` is filled in 790, each
`{ jimuFieldName, order: "ASC" | "DESC" }` (one field in 635, up to six). `useSpatialFilter` is written in 955 and true in
79. `spatialFilterTypes` holds `InteractiveDrawMode` (372 alone, 70 with `CurrentMapExtent`), `CurrentMapExtent` alone
(42) and `ReturnAllFeatures` (1). `spatialInteractiveCreateToolTypes` names `Point`, `Polyline`, `Polygon`, `Rectangle`
and `Circle`, and is absent in 48 of the 79. `spatialInteractiveEnableBuffer` is true in 397, with
`spatialInteractiveBufferDistance` and `spatialInteractiveBufferUnit` (`Miles`, `Kilometers`, `Meters`, `Feet`).
`spatialRelations` is rare: `intersects`, `Intersect` or `within`. Where a query searches by the shapes of other
layers (`spatialRelationUseDataSources`), `spatialRelationEnableBuffer: true` widens those shapes by
`spatialRelationBufferDistance` in `spatialRelationBufferUnit` (Meters where it names none Studio knows).
`resultSelectMode: Multiple` (116) lets the reader choose several results at once rather than one. `arrangeType` is `BLOCK` in 1,152, `POPPER` in 26 and
`INLINE` in 25. `outputDataSourceId` is in every query, and another widget reads it in 23 items, a text, button, chart,
table or list.

Read again on 2026-12-21 over 3,002 public items, for the editors of a date clause that asks: `IS_BETWEEN` with
`DOUBLE_DATE_PICKER` 239 (`DOUBLE_DATE_TIME_PICKER` 5); `IS_ON` with `DATE_PICKER` 43 (`SIMPLE_SELECT`/`UNIQUE` 6,
`DATE_TIME_PICKER` 4); `IS_ON_OR_AFTER` 31 and `IS_ON_OR_BEFORE` 22 with `DATE_PICKER`; `IS_AFTER` 15 and `IS_BEFORE` 8
with `DATE_PICKER`; `IS_IN_THE_LAST` 29 with `NUMBER_LIST_SELECTOR`. A query's result is written as a data source of its
own, as Portal's builder wrote it for an item made on the QA portal: the widget's `outputDataSources` lists
`<widgetId>_output_<configId>` for each query, and `dataSources` holds each as
`{ id, label: "<layer> result", type: "FEATURE_LAYER", url, originDataSources: [the queried use], isOutputFromWidget: true, sourceLabel }`;
the widget's `useDataSources` are the layers it queries. Studio's builder (ADR-361 §5.35) writes one asking clause a
query, with the editors above.

### 5.15 Print (`common/print`)

Five in the templates and samples, three distinct configurations; it follows a map by `useMapWidgetIds` (two) and
names a print service by `useUtility: { utilityId }` (two). The config is
`{ modeType: "CLASSIC" | "COMPACT", printServiceType, printTemplateType, formatList?, defaultFormat?, commonSetting,
printCustomTemplate?, layoutChoiceList?, enablePreview?, previewBackgroundColor?, previewOutLine?, hasInitBorder? }`
— `printServiceType` and `printTemplateType` were `CUSTOMIZE` in all three. `commonSetting` holds what every template
shares: `layoutOptions.titleText`, `exportOptions.dpi` (96 in all), `printExtentType` (`CURRENT MAP EXTENT`),
`wkid`, `outScale`, `scalePreserved`, and the `enable…` switches for what the reader may change (title, quality,
map print extents, feature attribution, output spatial reference). `printCustomTemplate` is a list of templates,
each `{ label, layout, layoutTemplate, format, exportOptions, layoutOptions: { titleText, scalebarUnit, legend,
elementOverrides }, enable… }`; the layouts named were the eight paper sizes `A3`/`A4`/`Letter ANSI A`/`Tabloid ANSI B`
in `Landscape` and `Portrait`, and `MAP_ONLY`. `formatList` (one widget) listed `pdf`, `png32`, `png8`, `jpg`, `gif`,
`eps`, `svg`, `svgz`, `aix` and `tiff`; `defaultFormat` was `pdf`.

*Added 2026-12-22, from the survey of 10,002 items:* 3,791 Print widgets with 25,728 templates. A template's
`overrideCommonSetting` is false in 24,443, and then `commonSetting`'s values stand for it; it is true in 1,268. What the
`enable…` switches offer the reader, counted over the templates: custom text elements 25,666, map size 25,635, title
25,620, quality 25,550, map print extents 25,546, feature attribution 25,275, output spatial reference 24,279, legend
24,222, author 23,226, copyright 21,199, north arrow 19,893, scale bar unit 18,215. The values they start with:
`legendEnabled` (true in 25,666 — the public API's `TemplateOptions` name), `layoutOptions.authorText` and
`copyrightText` (filled in 1,529 and 1,756), `layoutOptions.scalebarUnit` (`Miles` 16,844, `Kilometers` 703, `Meters`
518, `Feet` 440), `exportOptions.dpi` (96 in 25,257, then 150, 300, 250, 200, 100) with `width` and `height` for the map
alone (3,164), `printExtentType` (`CURRENT MAP EXTENT` 25,093, `SET MAP SCALE` 389, `CURRENT MAP SCALE` 206) with
`outScale`, and `wkid` (102100 in 13,520, missing in 11,993, then local references such as 2193 and 2177).

**What Studio reads of a template**, with `commonSetting`'s keys standing in for the template's own unless
`overrideCommonSetting` is true:

- `enableTitle` offers the title unless it is `false`; `enableAuthor` and `enableCopyright` offer the author and
  copyright texts; `enableLegend` offers the legend, on at first unless `legendEnabled` is `false`.
- `enableNorthArrow` offers the north arrow, on at first unless the template's `layoutOptions.elementOverrides` turns a
  `CIMMarkerNorthArrow` off.
- `enableCustomTextElements` (on unless `false`) offers the layout's own text elements, `layoutOptions.customTextElements`
  — a list of one-key objects, each the element's name and the text it starts with (in about 70 templates).
- `enableScalebarUnit` offers the scale bar's unit, `enableQuality` the DPI, `enableMapSize` the map's `width` and
  `height` when the map alone is printed, `enableOutputSpatialReference` the `wkid`, and `enableMapPrintExtents` the
  extent type and scale.
- `commonSetting` also carries `enableFeatureAttribution`, `forceFeatureAttributes` and `wkidLabel`. Studio passes them
  to each template with the rest and does nothing more with them.

### 5.16 Draw (`arcgis/draw`)

Twelve in the templates and samples, three distinct configurations, each following a map. The config is
`{ arrangement: "Panel" | "Toolbar", drawMode: "continuous", drawingTools: [], drawingElevationMode3D,
measurementsInfo, measurementsUnitsInfos, drawOptions?, isDisplayCanvasLayer?, layerListMode? }`. `drawingTools`
listed `point`, `polyline`, `polygon`, `rectangle` and `circle` in all three and `text` in one.
`measurementsInfo` is `{ enableMeasurements, decimalPlaces: { point, line, area }, fontsColor, fontsSize, haloColor,
haloSize }`; `drawOptions` (one) carries the sketch's tooltip, snapping, grid, guide and import/export switches.

*Survey of 2026-12-22* (the 10,002 public items): 2,156 Draw widgets, every one `drawMode: continuous`.
`drawingTools` lists six tools in 978 (the five shapes and `text`), five in 800 and eight in 273; `text` is in 1,323,
`freehandPolyline` in 293 and `freehandPolygon` in 303. `arrangement` is `Panel` in 1,594 and `Toolbar` in 562.
`measurementsInfo.enableMeasurements` is true in 1,138. `decimalPlaces` is `{ point: 5, line: 3, area: 3 }` in 1,806,
`{ 2, 2, 2 }` in 118 and other values in the rest; the label is black, 12 px, with a 2 px white halo in 1,964.
`measurementsUnitsInfos` is a list of `{ type: Point | Polyline | Polygon, value, label, note, activated }` — the
switch spelled `actived` in 4,452 entries, `activated` in 2,769 and both in 468. The values are `dd` and `dms` for a
point; `meters`, `kilometers`, `feet`, `yards`, `miles` and `nautical-miles` for a line; `square-meters`,
`square-kilometers`, `hectares`, `acres`, `square-feet`, `square-yards` and `square-miles` for an area. 1,562
widgets switch none on. `drawOptions` (995) holds `snappingMode` (`Flexible` 915, `Prescriptive` 80), the sketch's
`tooltipEnabled`, `gridEnabled`, `geometryGuidesEnabled`, `featureToFeatureEnabled` and `segmentLabelEnabled` with a
`default…` twin of each, `defaultSnappingLayers`, and `enableExport` (130 true) and `enableImport` (82 true). The
twins are `defaultTooltipEnabled`, `defaultGridEnabled`, `defaultGeometryGuidesEnabled`,
`defaultFeatureToFeatureEnabled` and `defaultSegmentLabelEnabled`: the first offers the reader a switch, the twin says
whether it is on at first. `Prescriptive` snapping fixes the switches at their twins.
`drawingElevationMode3D` is `on-the-ground` in 2,117; `layerListMode` is `hide` in 1,444 and `show` in 352.

### 5.17 Near Me (`arcgis/near-me`)

134 in the public survey, 121 distinct configurations; it follows a map (118) and names its layers' data sources
(110). The config is `{ configInfo: { <map data source id>: { searchSettings, analysisSettings } }, generalSettings }` —
**keyed by the map's data source**, so one widget can search differently on each map it follows.
`searchSettings`: `headingLabel`, `bufferDistance` (1 in 33, 25 in 18, 0 in 15, 500 in 13), `distanceUnits` (`""` in
80, `feet` 33, `meters` 9, `miles` 4), `searchByActiveMapArea` (13 true), `includeFeaturesOutsideMapArea`,
`showDistanceSettings`, `showInputAddress`, `sketchTools: { showPoint, showPolyline, showPolygon }`,
`activeToolWhenWidgetOpens` and `headingLabelStyle`. `analysisSettings.layersInfo` is a list of
`{ label, useDataSource, analysisInfo }` (468 in all), `analysisInfo.analysisType` `proximity` (403) or `closest`
(65), with `displayField`, `displayFeatureCount`, `includeApproxDistance`, `expandOnOpen`, `sortFeaturesByDistance`,
`sortFeatures`, `groupFeatures`, `subGroupFeatures`, `highlightResultsOnMap`, `highlightColorOnMap` (a colour or a
theme variable), `fieldsToExport` and `returnIntersectedPolygons`; beside it `displayAllLayersResult`,
`onlyShowLayersResult`, `showDistFromInputLocation` and `saveFeatures` (enabled in none). `generalSettings`:
`noResultsFoundText`, `promptTextMessage`, `highlightColor`, `keepResultsWhenClosed` and `noResultMsgStyleSettings`.

*Survey of 2026-12-22* (the 10,002 public items): 1,626 Near Me widgets. `sketchTools.showPolyline` is true in 906 and
`showPolygon` in 975; `showInputAddress` is true in 1,468; `activeToolWhenWidgetOpens` is `point` in 322. In the
analyses, `sortFeaturesByDistance` is false in 624, each naming `sortFeatures: { sortFeaturesByField,
sortFeaturesOrder }` (`ASC` or `DESC`). `groupFeaturesEnabled` is true in 320, with `groupFeatures:
{ groupFeaturesByField, groupFeaturesOrder, sortGroupsByCount, noValueGroupLabel }`; 31 add `subGroupFeaturesEnabled`
and `subGroupFeatures` of the same shape (`subGroupFeaturesByField`, `subGroupFeaturesOrder`,
`sortSubGroupsByCount`). `analysisType` is `summary` in 245, beside `proximity` and `closest`. A summary's `summaryFields` are each a `fieldLabel`, a
`fieldColor` and a `summaryFieldInfo` of `parts` — in all 36 of the survey's (26 distinct analyses, 10 with none)
`FUNCTION`, `(`, `FIELD`, `)`, the function `SUM` (22) or `COUNT` (14), and in one a `+` and a `STRING` after it —
with an optional `numberFormat` (`useGrouping`, `notation`, `minimumFractionDigits`, `maximumFractionDigits`, in
one). `displayFeatureCount` is beside them in 13. Read 2026-12-22 for ADR-361 §5.35 step 22.

More that Studio reads (ADR-361 §5.35 steps 33, 64 and 76):

- `subGroupFeatures.noValueSubGroupLabel` names the sub-group of records with no value, as `noValueGroupLabel` does for
  a group.
- `fieldsToExport` may name `esriCTApproxDistance` (1,536 times), which is not a field of the layer but the distance
  from the location, exported as a column of its own.
- In `generalSettings`: `searchAreaSymbol` (1,060 of 1,212), a simple fill symbol (`esriSFS`) with its `outline`,
  draws the search area; `promptTextMsgStyleSettings` and
  `noResultMsgStyleSettings` style the prompt and the no-results text, each with `fontBold`, `fontItalic`,
  `fontUnderline`, `fontStrike`, `fontSize` (Studio keeps 12 px as the page's own) and `fontColor`; and
  `urlParametersEnabled: true` (911 of 1,626; off in 337, absent in 378 and then off, *INFERRED (kkkkkkk)*) runs the
  search from the records the page's address selects.

### 5.18 Swipe (`arcgis/swipe`)

31 in the public survey, 30 distinct. It follows a map (28). `swipeMode` is `SWIPE_BETWEEN_LAYERS_OF_ONE_MAP` (28)
or `SWIPE_BETWEEN_WEBMAPS_OR_WEBSCENES` (1); `swipeStyle` is `SIMPLE_HORIZONTAL` in all 29 that name one — a
divider that moves across, from left to right. `swipeMapViewList` is keyed by the map widget and its data source
joined by a dash (`widget_0-dataSource_1`), and each holds `leadingLayersId` and `trailingLayersId`: the layers
drawn left and right of the divider, each named by the map widget, the data source and the web map's layer id, joined
by dashes. `styleConfig` holds `defaultActivation` (true in 15 of 20), `sliderPosition: { distance, unit: "%" }`
(50 in 7 of 13, then 80, 65 and 40), `dividerColor` and `handleColor` (a colour or a theme variable),
`toggleLayerVisibility`, `isAllowDeactivateLayers` and `detailsVisibility`. `scrollMapViewList` (6) and
`mapUseDataSourcesOrderList` (5) belong to the two-map and scroll modes. `leadingLayersAlias` and
`trailingLayersAlias`, in the widget's `config`, are the names Studio shows for the two sides.

### 5.19 My Location (`arcgis/my-location`)

19 in the public survey, 9 distinct. It follows a map (9). `watchLocation` (true in 4 of 5) follows the reader as
they move; `watchLocationSettings` says how often its track is kept (`streaming: { type: DISTANCE | TIME, interval,
unit }`, `manualPathTracing`). `zoomScale` is the scale it goes to (10000 in 2 of 4), `zoomToLocation` whether it goes
there at all, `defaultActivation` whether it asks on opening (true in 2 of 3), `highlightInfo` holds
`showCompassOrientation`, `showLocationAccuracy` and `symbolColor` (`#007AC2` in all four), and `highlightLocation`,
`showRuntimeLayers`, `selectedFields`, `timeOut` and `arrangement` (`PANEL` or `TOOLBAR`) complete it.

### 5.20 Coordinate Conversion (`arcgis/coordinate-conversion`)

52 in the public survey, 29 distinct. It follows a map (28). `outputSettings` lists the notations it writes a place
in, each `{ name, label, defaultPattern, currentPattern, enabled, isCustom }` — `dd`, `ddm`, `dms`, `utm`, `mgrs`,
`usng`, `xy` and `address`, in the widget's order, with `enabled` false for those it hides (51 of 180).
`inputSettings` holds `defaultCoordinate` (`dd` in 23, `xy` 5, `address` 1) and the input `format` pattern
(`Y°N, X°E` in 22: latitude first). `generalSettings` holds `zoomScale` (50000 in 26 of 29) and the point symbol
(`defaultPointSymbol`, a picture marker). `addressSettings` names a geocoding service for `address` — Esri's world
geocoder in 21 — with `maxSuggestions`, `minCandidateScore` and `displayFullAddress`.

### 5.21 Add Data (`common/add-data`)

222 in the public survey, 31 distinct. It names no map: no instance has `useMapWidgetIds`, and none is the target of
another widget's action. `itemCategoriesInfo` lists the search's scopes in order, each `{ id, type, enabled,
customLabel, curatedFilter }`; `type` is `MY_CONTENT`, `MY_GROUP`, `MY_ORGANIZATION`, `PUBLIC`, `LIVING_ATLAS` (each in
all 29 that have the list) or `CURATED` (28, `id` `CURATED_1`…), with `enabled` false in 59 of 176 and a
`curatedFilter` that is a portal search (`group:<id>` in 6; `owner:` with `tags:` in most others). `customLabel` is
the scope's name where it is not empty (28 of 176). `disableAddBySearch` (1), `disableAddByUrl` (7) and
`disableAddByFile` (3) switch a way off; `disableRenaming` (2), `disableExport` (1), `notAllowedExportFormat` and
`displayedItemTypeCategories` (2) shape what an added layer offers; `placeholderText` (4) is shown before anything
is added.

### 5.22 Directions (`arcgis/directions`)

70 in the public survey, 8 distinct. It follows a map (8). `routeConfig.useUtility.utilityId` names an entry of the
experience's `utilities`, `{ id, type: "ROUTING", name: "route", label, url, source }` — Esri's world route with
`source: "org"` in every one read, the organisation's helper as it stood when the experience was made.
`routeConfig.presetStart` and `presetEnd` are stops it opens with (null in all three that have them). In the wider
survey a preset stop is `{ name, geometry: { x, y, spatialReference } }`, in Web Mercator in all 11; Studio takes the
reference's `latestWkid`, else its `wkid`, and degrees where there is neither. `searchConfig`
lists where a stop is looked up: `dataConfig[]` entries, each a geocoder (`searchServiceType: "GeocodeService"`,
`useUtility`, `singleLineFieldName`, `countryCode`) or a feature layer (`"FeatureService"`, `useDataSource`,
`searchFields`, `displayFields`, `searchExact`, `searchInCurrentMapExtent`). `unit` is `imperial` in 2;
`enableRouteSaving` (false in 3) and `showRuntimeLayers` complete it.

*Survey of 2026-12-22* (the 10,002 public items): 274 Directions widgets. `searchConfig.dataConfig` names one source
in 159 and two or more in 58; of 356 sources, 243 are `GeocodeService` (`useUtility`, `singleLineFieldName`,
`isSupportSuggest`, often `spatialReference` and `zoomScale`, and `countryCode` with `enableCountryCode` in 16) and
113 `FeatureService` (`useDataSource`, `searchFields` and `displayFields` as `{ jimuName, name, type, esriType,
alias }`, `searchExact`, `searchInCurrentMapExtent`, `label`, `displayLabel`, `hint`). `suggestionConfig` holds
`maxSuggestions` (6 in 86 of 105) and `isUseCurrentLoation` — spelled so — true in 88 of 96; `generalConfig.hint`
is set in 55. `routeConfig.barrierLayers`, keyed by the map's data source, appears in 8; `enableRouteSaving` is true
in 4; `unit` is `imperial` in 6.

### 5.23 Edit (`common/edit`)

35 in the public survey, 6 distinct. All six have `editMode: "GEOMETRY"` and follow a map (`useMapWidgetIds`, 5;
the sixth names none). `layersConfig[]` lists the layers edited, each `{ id, layerId, name, useDataSource,
addRecords, deleteRecords, updateRecords, updateAttributes, updateGeometries, featureSnapping, layerHonorMode,
showFields[], groupedFields[] }` — 28 layers, `layerHonorMode: "WEBMAP"` in all. 26 allow all five; 2 allow none and
leave out `updateGeometries`. `groupedFields` holds the fields in the order shown, each `{ name, jimuName, alias,
editable, editAuthority, esriType, type, format, subDescription }` — `editable` and `editAuthority` left out in 28 of
219; no entry is a group. `showFields` is the same list. The rest of `config`: `description` and `noDataMessage`
(text), `selfSnapping`, `featureSnapping`, `defaultSnapLayers`, `snapSettingMode` (`FLEXIBLE`), `relatedRecords`,
`templateFilter`, `tooltip`, `liveDataEditing`, `initialReshapeMode`, and `mapViewsConfig.<view>.customizeLayers`.

**Read again 2026-12-22 from the 7,000 newest public items together with the 3,002 above:** 762 Edit widgets and 696
layer entries. `layerHonorMode` is `WEBMAP` in 593 entries and `CUSTOM` in 103. `relatedRecords` is true in 549
widgets, `templateFilter` in 524 and `tooltip` in 528. Snapping: `featureSnapping` is true in 111, `selfSnapping` in
67, `gridSnapping` in 24, and `defaultSnapLayers` is filled in 54. `liveDataEditing` is true in 37. Some keys are
written by fewer widgets: `batchEditing` in 184, `advancedEditingTools` in 137, `segmentLabel` in 110, `copyPaste`
in 62, `splitButton` in 58 and `mergeButton` in 11. Studio reads `layerHonorMode` (ADR-361 §5.35 step 9).

`editMode: "ATTRIBUTE"` edits the attributes of the records other widgets select, rather than features picked on the
map. Each snapping switch, the grid and the segment labels have a twin that says whether they are on at first:
`selfSnapping` with `defaultSelfEnabled`, `featureSnapping` with `defaultFeatureEnabled`, `gridSnapping` with
`defaultGridEnabled`, `segmentLabel` with `defaultSegmentLabelEnabled`, and `tooltip` (the measurement while drawing)
with `defaultTooltipEnabled`. `snapSettingMode: "PRESCRIPTIVE"` fixes all of them but the measurement at their twins.

### 5.24 Elevation Profile (`arcgis/elevation-profile`)

40 in the public survey, 38 distinct. All follow a map (`useMapWidgetIds`, with `useMapWidget: true`). `config` is
`{ useMapWidget, activeDataSource, generalSettings, configInfo }`. `configInfo` is keyed by the map's data sources —
one in 29, two in 6, four in 3 — and `activeDataSource` names the one in use. An entry has `profileSettings`
(`isProfileSettingsEnabled`, `isCustomizeOptionEnabled`, `selectionModeOptions`, `supportAddedLayers`, `layers[]`:
the lines a reader may choose), `elevationLayersSettings` and `assetSettings`; 21 older entries keep
`profileChartSettings` instead (`elevationLayerURL`, `linearUnit`, `groundColor`, `displayStatistics`,
`selectedStatistics`), and one `advanceOptions`. `elevationLayersSettings` is `{ addedElevationLayers[],
groundLayerId, linearUnit, elevationUnit, showVolumetricObjLineInGraph, volumetricObjSettingsOptions }`: each layer
`{ id, label, useDataSource, elevationLayerUrl, style, displayStatistics, selectedStatistics }`, its URL Esri's
`Terrain3D` image service in 49 of 51; `selectedStatistics` lists all ten statistics, by name with an `enabled`
flag, in every one. The names are `maxDistance` (the length), `minElevation`, `maxElevation`, `avgElevation`,
`elevationGain`, `elevationLoss`, `maxPositiveSlope`, `maxNegativeSlope`, `avgPositiveSlope` and `avgNegativeSlope`;
Studio shows those not `enabled: false`, in that order. A layer's `style.lineColor` colours its profile line. The units are `""` in 50 and `feet` in 1. `generalSettings` is `{ allowExport (true in 36),
buttonStyle, isDrawToolActive (true in 11), isSelectToolActive (true in 2), showAxisTitles, showGridAxis,
showLegend, keepResultsWhenClosed }`.

### 5.25 Survey123 (`survey123`)

20 in the public survey, in 13 of its 600 experiences, 17 distinct. The `uri` is `widgets/survey123/`, with no
`common/` or `arcgis/` before it. `config` holds `surveyItemId` (the survey's item id, 20), `portalUrl` (`""` in all
20), `embeds` (`["fullScreen", "onSubmitted"]` in all 20) and `hides` (20): the parts of the survey's page hidden, of
`navbar` (16), `footer` (16), `header` (14), `theme` (12) and `description` (11), all five together in 6. `mode` is
`"new"` in 18 and absent in 2; no widget surveyed opens a record to change or read it, so the other values are taken
from the survey's own link parameters (`edit`, `view`). 15 keep `selectedSurvey`, a copy of the survey's item and form
as the builder found it (`id`, `value`, `title`, `label`, `created`, `formItemInfo`, `form`, `report`,
`featureService`; 2 of them `null`) and 8 a `timestamp`. 10 write `fieldQuestionMapping`, `activeLinkData`,
`selectedSurveyQuestionFields` and `dsType`: 7 as `[]`, `false`, `[]`, `null`, and 3 — one experience — with
`activeLinkData: true` and two pairs `{ field, question }`, a field of a map layer filling a question. Those 3 name the
layer in `layerViewInfo` (`{ jimuMapViewId, jimuLayerId, datasourceId, rootDatasourceId }`), follow the map
(`useMapWidgetIds`) and have an empty `useDataSources`. No message's action targets a Survey123 widget.

### 5.26 Login, Language Switcher, and the languages (`common/login`, `common/language-switcher`)

Read on 2026-12-21 from the 3,002 public items: 3 `common/login`, 20 `common/language-switcher`. A Login's config is
`{ functionConfig: { quickStyleMode?: "DEFAULT" | "ICON_ONLY", afterLoginLinkParam?, afterLogoutLinkParam?, loginOptions? },
styleConfig? }`; the two links are a link of §6's shape (`{ linkType: "PAGE", value: "page_3", openType: "_self" }`),
and `loginOptions` (`useAdvanceLogin`, `userProfile`, `userSetting`, `resourceCredentialList`, `logoutAllResources`)
are Esri's sign-in dialog's and are not read. A Language Switcher's is `{ type: "dropdown" | "button", useIcon, icon? }`
— `dropdown` in 19 of 20.

The languages are the experience's, not the widget's: at the top level, `mainLocale` (the one the configuration is
written in: of the 10 items holding a switcher, `"en"` in 5, `"en-us"` in 4 and `"de"` in 1) and `translations`, the list offered,
`[{ value: "en", label: "English / English" }, { value: "es", label: "Español / Spanish" }]` — the main one among them —
and `changedTranslationValues`, the keys whose main text changed after they were translated. **The words are item
resources**, one file a language: `translations/<locale>.json` for what is published and `draft/translations/<locale>.json`
for the draft, read from one public item's resource list. A file maps a path into the configuration to its text in that
language — `"widgets.widget_65.config.text": "<h1>…</h1>"`, `"widgets.widget_71.config.dataSourceConfigWithMapCentric['widget_23-dataSource_1'].dataSourceConfig[0].label"`
— and the main language's file writes every key with `""`. A Text's translation is HTML, as its `config.text` is.

### 5.27 Theme Mode Switcher (`common/theme-mode`)

11 in the public survey. Its config is `{}` in 7, and otherwise `iconColor` (4: a colour or a theme variable) and
`iconSize` (1, in pixels). The items holding it write the light and dark colours in `customThemeOptions.sys.color`
(`mode: "light"`, then a `light` and a `dark` set); Studio's runtime does not read an experience's own theme colours
(§2), and draws dark with Studio's own dark values (ADR-361 §5.35 step 2).

### 5.28 Timeline (`common/timeline`)

107 in the public survey. `dataSourceType` is `WEB_MAP` in 85 and `FEATURE_LAYER` in 16. With `WEB_MAP` the widget
names the map widget in `useMapWidgetIds`; with `FEATURE_LAYER` it names its layers in `useDataSources`. The keys:

```jsonc
{ "dataSourceType": "WEB_MAP", "honorTimeSettings": true,     // true in 57: the web map's own time slider settings
  "timeStyle": "CLASSIC", "enablePlayControl": true, "autoPlay": true,   // autoPlay true in 66
  "LoopContinuously": false,                                    // capital L, as written; false in all 107
  "applyFilteringByDefault": true,                              // absent in 90, true in 13, false in 4
  "enableDisplayAccuracy": true, "displayAccuracy": "day",
  "timeSettings": {                                             // null in 59
    "speed": "MEDIUM",                                          // SLOWEST, SLOW, MEDIUM, FAST, FASTEST
    "startTime": { "value": "MIN" }, "endTime": { "value": "MAX" },   // or a number, NOW, TODAY; each with an optional offset { val, unit }
    "timeDisplayStrategy": "CURRENT",                           // CURRENT, CUMULATIVE, INSTANT
    "accuracy": "day", "stepLength": { "val": 1, "unit": "day" }, "dividedCount": null, "layerList": null } }
```

When it honours the web map, the web map's `widgets.timeSlider.properties` give the span (`startTime`, `endTime`), the
step (`timeStopInterval { interval, units: esriTimeUnits… }` or `numberOfStops`), one thumb or two (`thumbCount`: one is
an instant, two a window) and the speed (`thumbMovingRate`, milliseconds) — the public web map specification's keys.
Where the web map gives `currentTimeExtent`, the timeline opens on the step that holds its first time.
Without them, ten equal steps over the layers' `timeInfo.timeExtent`.

Studio filters each layer with a `timeInfo.startTimeField` by SQL on that field (and `endTimeField` when there is one): a
step's end is open, so a feature at a step boundary is in one step only, except at the last. An absent
`applyFilteringByDefault` filters, as in 90 of 107 items it is absent and the widget would otherwise do nothing visible
(INFERRED (ddd)). Speeds are 4, 2.5, 1.5, 1 and 0.5 seconds a step, Studio's own figures. A span starting at `MIN` starts at
the layers' first time put back to the start of the step's unit in UTC — a day's step runs midnight to midnight.

### 5.29 Date Filter (`common/date-filter`)

11 in the public survey. Its config:

```jsonc
{ "addSourceByData": true,             // true in 8: the widget's own layers; false in 3: the layers of the maps it follows
  "filterStyle": "INPUT",              // INPUT, INLINE
  "selectionMode": "SINGLE",           // SINGLE, RANGE
  "autoApply": true,                   // false in 1
  "defaultDay": "TODAY",               // SINGLE: null or "TODAY"; RANGE: a pair, each "", "TODAY" or "YYYY-MM-DD"
  "layerConfigList": [ { "useDataSource": { … }, "startField": "Fecha", "endField": null } ] }
```

With `addSourceByData: false` the layers are in `mapViewConfigList`, keyed `<map widget>-<web map data source>`, each
`{ customizeLayers, displayRuntimeLayers, customJimuLayerViewIds, layerConfigList }`, and the widget names its maps in
`useMapWidgetIds`. Either way it names every layer in `useDataSources`.

Studio keeps a layer's features whose date field falls on the days chosen, or whose span from the date field to the end
field meets them. A day runs from midnight to midnight in UTC, as the layers' times are kept (INFERRED (eee)); "today" is
the reader's own day. `INPUT` is the browser's date box; `INLINE` is a month on the page, the week starting on the
language's own first day, one day or a range chosen on it (ADR-361 §5.35, since 2026-12-21).

### 5.30 Feature Report (`common/feature-report`)

Read on 2026-12-21 from the public survey widened past its first 3,000 items with the 7,000 newest Web Experiences:
33 widgets in 20 items, 18 naming a survey (`D:/temp/dash-tools/exb_report_stats.py`). The one in the first 3,000 names
none (`{ "surveyItemId": null }`). Its config:

```jsonc
{ "surveyItemId": "12cc…",                       // the Survey123 form item
  "reportTemplateIds": ["9dac…"],                 // its report template items; three name several
  "reportName": "${CODIGO_INTERVENCION}_${COMUNA}", // the file name, a record's values in ${…}
  "inputFeatureTemplate": "Código de camino: {codigo_camino}", // how each chosen record is listed
  "hides": ["saveToAGSAccount", "selectTemplate", "fileOptions", "reportName", "outputFormat", "showCredits"],
  "inputFeaturesLabel": "", "selectTemplateLabel": "", "generateReportLabel": "Generar informe", "recentReportsLabel": "" }
```

Its `useDataSources` names one layer, in 28 of the 33, and 26 of those through its `selection` view (`dataViewId:
"selection"`, the data source id ending `-selection`); one names another view and one none. The widget reports on
the records selected in that layer.

Studio's reader makes the report with this server's engine (ADR-301, ADR-302) from the form `surveyItemId` names, of
the records selected in the layer, which must be the form's own. Templates here are the form's files, named; a widget
whose `reportTemplateIds` name none of them — Survey123's are item ids — offers all of the form's (INFERRED (mmm),
ADR-361). `saveToAGSAccount` and `showCredits` hide parts Studio does not have; the other four hide the template list,
the file name, the format and the choice of one document or several. Studio's builder writes the template names in
`reportTemplateIds`, empty for all, and `hides` with `saveToAGSAccount` and `showCredits`, as Portal's builder writes
them.

### 5.31 Placeholder — an empty place for a widget

Not a widget: a layout element of `type: "WIDGET"` with no `widgetId`. Outside grids (whose empty leaves are §4.1's)
the 3,002 public items hold 873 of them in 258 items: 723 in `FIXED` layouts, 70 in `COLUMN`, 57 in `FLEX_ROW`, 16 in
`ROW`, 7 in a layout with no `type`. They sit in pages, windows, what a widget holds, and often in a medium or phone
layout only. The element has what any element has where it stands — `bbox`, `setting` (`autoProps`, `hCenter`,
`vCenter`, and in 92 a `placeholderStyle` with a border or a background) — and 88 carry `isPending: true`.

Read so: the reader draws nothing there, and the place keeps its box; the builder draws it so that it can be chosen,
and a widget put in it takes the place's element — its key, box and setting — by gaining a `widgetId`. Studio writes
one as `{ "type": "WIDGET", "bbox": …, "setting": … }` in a `FIXED` layout and as `X.placeIn` places any element
elsewhere; `placeholderStyle` is kept as it came and not drawn.

### 5.32 Analysis — geoprocessing tools run from the page

`widgets/arcgis/analysis/`: 41 widgets in 15 of the 3,002 public items, 40 of them with tools. Every one follows a map
through `useMapWidgetIds`. `config.toolList` lists the tools — one each in all 40 — as
`{ id, type, toolName, analysisEngine, config }`; every public one is `type: "custom"` with `analysisEngine:
"standard"`, a geoprocessing task the author added by its address. Its `config` holds:

- `toolUrl` — the task's whole address (`…/GPServer/<task>`); the 40 point at nine hosts, none of them Esri's;
- `toolInfo` — a copy of the task's own description as the GPServer gives it at `?f=json`: `name`, `displayName`,
  `description`, `helpUrl`, `executionType` (33 asynchronous, 7 synchronous) and `parameters`, each with `name`,
  `dataType`, `displayName`, `direction`, `parameterType`, `defaultValue` and `choiceList`. Of the inputs, 64 are
  `GPString`, 46 `GPFeatureRecordSetLayer`, 13 `GPLinearUnit`, 11 `GPDataFile`, 6 `GPDouble`, one `GPLong` and one
  `GPMultiValue:GPString`;
- `output` — `addResultLayersToMapAuto` (an output parameter's name to `true` or `false`; 36 entries, all `true`),
  and `ignored`, `allowExport`, `decimalPlace`, `dateFormat`, `timeFormat` by the same keys;
- `option` — `toolDisplayName` (the name readers see), `showHelpLink` (37) and `link`;
- `utility` — the organization utility the task was chosen from, when it was.

Six widgets carry `displayToolHistoryFromMap`. A tool of ArcGIS's own engine would have another `type` and no
`toolUrl`; none is in the public set.

Read so: each `custom` tool is run at its `toolUrl` with the parameters the reader filled in, by `execute` when
`executionType` is synchronous and `submitJob` otherwise, and its results are read from the job; a layer result goes
on the followed map unless `addResultLayersToMapAuto` says `false` for it. Studio writes a tool the same way, from a
task of this server, with `toolInfo` copied from the task and `toolUrl` kept whole, as Experience Builder keeps it.

## 6. Messages and actions

`messageConfigs` is an object of messages keyed by id. A message is
`{ id, widgetId, messageType, actions: [] }`: the widget that sends it, and what kind of message —
`DATA_RECORDS_SELECTION_CHANGE` (a record is chosen), `DATA_RECORD_SET_CHANGE`, `BUTTON_CLICK`, `VIEW_CHANGE` are the ones
seen. An action is `{ actionId, widgetId, messageWidgetId, actionName, description, config, version, useDataSources? }`:
the widget that acts, the widget that sent the message, and what it does. Names seen: `zoomToFeature`, `panTo`, `flash`,
`filter`, `showOnMap`, `openSidebar`, `toggleSidebar`. The `config` differs by name:

```jsonc
// zoomToFeature (panTo and flash are the same without the extent key)
{ "useDataSource": null, "useDataSources": [], "goToInitialMapExtentWhenSelectionCleared": false, "useAnyTriggerData": true }
// filter: the sender's layer, the layer filtered, and an optional expression of its own
{ "messageUseDataSource": { … }, "actionUseDataSource": { … }, "sqlExprObj": null, "enabledDataRelationShip": true }
```

A filter on a map filters the layer of `actionUseDataSource`, which is the sender's own layer when the map shows it.

A map sends messages too (818 of the 3,002 items): `EXTENT_CHANGE` 2,722, `DATA_RECORDS_SELECTION_CHANGE` 1,128 —
a feature clicked — and `LOCATION_CHANGE` 17. A map's selection has `zoomToFeature` 327, `panTo` 59, `filter` 46 and
`flash` 5 on maps; `displayFeature` 119 on a Feature Info; `openSidebar` 128; `locate` 71 on Near Me; `openWidget` 30
on a controller (`config.widgetIds`); `change view action` 92; and two actions on data sources rather than widgets,
with no `widgetId`: `select data record action` 1,562 and `filter data record action` 471, whose `config` names the
sender's and the receiver's data sources and, with `connectionType: "SET_CUSTOM_FIELDS"`, the fields joining them. A
`zoomToFeature` may carry `isUseCustomZoomToOption` and `zoomToOption: { scale }`. A map's extent has `zoomToFeature`
22,290 and `panTo` 4,800 on other maps — keeping them on the same place — and `filter data record action` 836.
Studio reads `zoomToFeature`, `panTo`, `flash` and `filter` on a table's, list's or chart's selection (ADR-361 §5.10),
and the same four on maps from a map's own selection (§5.35 step 6), a map extent's `zoomToFeature` and `panTo` on
other maps and its `filter data record action` filtering by the area (§5.35 step 7) — unless that action's `config`
says `enableQueryWithCurrentExtent: false` —, and keeps every other message and
action as it came. A Query widget sends messages too (read 2026-12-22 from the 10,002 items): `DATA_RECORD_SET_CHANGE`
589 times, with `showOnMap` 595, `zoomToFeature` 541 and `panTo` 213 on maps, and `DATA_RECORDS_SELECTION_CHANGE` 744
times, with `zoomToFeature` 711, `flash` 442, `panTo` 288, `filter` 145 and `select data record action` 378. Studio reads
the zooms, pans, flashes and `showOnMap` on maps (§5.35 step 10).

### 6.1 Data actions

A data action is what a reader does with a widget's records from the widget's own menu: zoom to them, show them on a
map, export them. It is not a message — nothing in `messageConfigs` names it — and it is read from 9,306 public items
(2026-12-23). Esri's documentation says data actions are enabled by default, and that they act on the selected
records, the loaded records or the current record.

- `enableDataAction`, on the widget rather than in its `config`, turns them off where it is `false`: on 8,446 of
  21,954 maps, 3,735 of 5,592 lists, 2,167 of 3,411 Feature Infos, 455 of 5,425 tables, 3,877 of 11,390 Map Layers
  and 2,674 of 6,075 charts. Where it is absent they are on.
- `dataActions`, also on the widget, holds one entry per action, keyed by name: `showOnMap` (on 3,632 tables, 2,154
  lists and 1,307 Feature Infos), `zoomToFeature`, `panTo`, `setFilter`, `dataStatistics`, `relatedData`,
  `viewInTable`, `addMarker`, `showPopup`, `addToTable` and `locate`. `{ "enabled": false }` turns one off.
  `showOnMap.config` carries `isUseCustomSymbol` and `symbolOption` (`pointSymbol`, `polylineSymbol`,
  `polygonSymbol`, Esri JSON symbols) and `isOperationalLayer`.
- A data source's `disableExport: true` (24 items) takes exporting away; `exportOptions.formats` narrows it to the
  formats listed.
- `dataActions` also names the actions another widget on the page takes records with: `DirectionsFrom` (21),
  `DirectionsTo` (19) and `PlanRoute` (17) for Directions — a start, a destination, or a route through several
  records —, `edit` (22) for Edit, `setAsAnalysisInput` (11) for Analysis, and `view` for Elevation Profile *(INFERRED
  (tttttt))*. Each is offered where a widget of that kind is on the page, unless its entry says `enabled: false`.
- `showAllDataCount: true`, on the widget (330 of 730 that say), shows beside the actions how many records the whole
  data source holds.

Which widget offers which action is Portal's matrix, read from its public pages (the 12.0 *Add actions to widgets*
page and the developer guide's pages of each widget, 2026-12-24). Each widget acts on its records at the levels it
has — the record shown, the records selected, those loaded, and all the data source's:

| Source | Records | Actions |
|---|---|---|
| Table, List | selected, all | Zoom to, Pan to, Show on map, Add marker, Show pop-up, Set location, Related data, View in table, Add to table, Set filter, Statistics, Export |
| Feature Info | current, all | the same but Show pop-up |
| Query | selected, loaded, all | the same, and *Select* |
| Select | selected | Zoom to, Pan to, Show on map, Add marker, Show pop-up, Set location, Related data, View in table, Statistics, Export |
| Near Me | selected, all | Zoom to, Pan to, Show on map, Add marker, Show pop-up, Set location, Export |
| My Location | selected, all | Zoom to, Pan to, Show on map, Add marker, Show pop-up, Set location, View in table, Add to table, Statistics, Export |
| Add Data | all | Zoom to, Pan to, Set location, Add to table, Add to map, Set filter, Statistics, Export |
| Map Layers | all | Set location, Add to table, Set filter, Statistics, Export |
| Chart | selected, all | View in table, Add to table, Statistics, Export |
| Map | current | Zoom to, Pan to, Show on map, Add marker, Set location, Related data, View in table, Export |

*Add marker* places a marker at a point, or at the middle of a line or an area; one is panned to and several framed.
*View in table* sends the records it acts on; *Add to table* sends the whole data source; both open a sheet in a Table,
with *Open in the same sheet* and *Use existing sheet field settings* as their settings. *Set filter* lets the reader
write a SQL condition that filters every widget using the data. *Statistics* leaves out object id fields. Export's
formats are the data source's; an *ArcGIS item* is among them where the reader is signed in. The pages name no
action *Locate*; the `locate` key is read as *Set location* (ADR-361 INFERRED (xxxxx)).

Studio offers every action of this matrix on every widget of it but Analysis (ADR-361 §5.35 steps 49 and 50), with
these differences: records shown on a map are drawn over it, not added as an operational layer, whatever
`isOperationalLayer` says; an item is written as CSV or GeoJSON, not as an Esri feature set; Add Data's *Set filter*
and *Add to map* are not offered, its records being the page's own and already on the map; and shapefile, file
geodatabase and KML exports are not written.

### 6.2 Output data sources

A widget that produces records names them in `outputDataSources`, and each is an entry of `dataSources` with
`isOutputFromWidget: true`. Counted on 2026-12-24 over the corpus' five roots:

| Producer | Outputs | Its id | `originDataSources` |
| --- | --- | --- | --- |
| Near Me | 5,953 | `<widget>_output_<analysisType>_<analysisId>`, one for each layer of `layersInfo` | none |
| Chart | 5,594 | `<widget>_output`, its statistics, `idField` `__outputid__` | the layer charted (5,578) |
| Search | 4,529 | its results | none |
| Query | 2,661 | the query's `outputDataSourceId`; the entry carries the layer's own `url` and `itemId` | the layer queried |
| Directions | 1,032 | the route | none |
| Elevation Profile | 461 | the profile | none |
| My Location | 278 | the track | none |

A widget reads an output as it reads any data source, through a use like
`{ "dataSourceId": "<output>-output", "mainDataSourceId": "<output>", "dataViewId": "output" }`. Readers of
Near Me's outputs: 101 texts, 41 lists, 25 images, 16 tables, 11 buttons, 3 Feature Infos, 2 charts, 1 query.
Readers of a Query's: 28 tables, 23 texts, 14 charts, 8 queries, 4 Filters, 4 lists, 3 Feature Infos, 3 images, 1
Select. A chart's: 10 tables, 3 texts, 2 charts, 1 Feature Info. Search's: 8 queries, 3 buttons.

Studio reads a Query's and a Near Me's output as the layer searched, under the producer's last result (ADR-361
§5.35 step 51). Query's `resultSymbol`, or any symbol or highlight key on a query item, is in none of 462 queries.

The other five are records the running page makes, and Studio holds them in the page since step 103: a chart's
statistic rows, a Search's chosen result, a route's stops, summary and steps (as points and as lines), a profile's
statistics, and a track's points and lines. The ids follow no one pattern (`widget_7_output_stop` beside
`dataSource_16`), so what an output holds is read from its schema: a route's stops carry `CumulativeMeters`, its
steps as points `DisplayText`, its summary `TotalMeters`; a track's points by line carry `LineID`. A Search's output
is named by the source whose `outputDataSourceId` it is — in `datasourceConfig`, or, for a `MapCentric` Search (4,092
of 8,535 in the public survey's two roots), in `dataSourceConfigWithMapCentric['<map widget>-<data source>']
.dataSourceConfig`, which holds that Search's sources as well.

## 7. Not yet read

A screen's own keys (§4.4 reads the group's), `widgetsManifest`, a section's `transition`, a grid's `style`,
`expandable` and `paddingColor`, and an accordion's header colours and expand and collapse icons. Each is added here when the widget that needs it is
built.
