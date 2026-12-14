# What dashboards made in ArcGIS ask of the runtime — a corpus, measured

**Date:** 2026-12-14. **Decision it informs:** [ADR-320](../adr/ADR-320-graticula-runs-arcgis-dashboards-items.md)
§12. **Status:** measured; the corpus itself is not in this repository.

## 1. Why

ADR-320's runtime and designer were built from the ArcGIS Dashboards documentation, from items made by hand on a test
portal, and from the [item format note](dashboards-item-format.md). Nobody had counted what real dashboards use. A
runtime that opens the items its author made, and fails without a word on the items other people made, looks finished
when it is not. The owner's question on 2026-12-14 was whether ArcGIS Dashboards is far more capable than Graticula's.
The honest answer needed a count, not an impression.

## 2. Method

- **521 dashboard items, read as JSON** (`/sharing/rest/content/items/{id}/data`):
  - 300 of the most viewed public dashboards on ArcGIS Online;
  - 200 public dashboards most recently modified there;
  - 21 from the test portal (Enterprise 2025.2).
  - By family: 238 classic (top-level `widgets`, a numeric `version`) and 283 current (`desktopView`, 4.x and 5.x;
    5.2 is the most common).
- The items were downloaded to a folder outside the repository and read only by scripts. No item, and no value from
  one, is copied here or into a test: the tests in `tests/studio-js/dashboard-fidelity.test.js` and
  `dashboard-filters.test.js` use shapes written by hand after the counts.
- The counts below are of documents, unless a row says widgets, datasets or filters.
- **Before and after** use the same scripts on the same corpus: the runtime's `dashboard-core.js` at the commit before
  this work, and at the commit after it. *Fails* means the reader or the query builder threw, which leaves the widget
  empty and shows an error.

## 3. What the corpus uses that the runtime did not read

| What | How many | Before 2026-12-14 | After |
|---|---|---|---|
| Filter rules the SQL builder refused (`is_within_last`, `is_on_after`, `is_before_last`, `is_within_next`, `is_after_next`, `begins_with`, `is_not_empty`, before or after a *period*) | 222 of 1,723 filters, in 61 items | the widget failed | 1 fails, a data error (a field name written where a number belongs) |
| A date constraint written as `date: "2020-03-01"` or as parts (`year`, `month` from 0, `date`) | filters whose SQL compared a field with NULL: 32 | the value was not read | none (the last 6 were ranges written `startValue`/`endValue`, read since) |
| Field names in other scripts (`año`, `確定日`, `Região`) | 26 filters | refused as not a field name | queried; the server's where-clause reader already accepts them |
| The classic 27 form's `dataSource: { id: "{mapWidget}#{layer}" }` | 204 datasets in 24 items | failed: no item id | read as that map's layer |
| A current dashboard's `sidebar` of selectors | 44 items | dropped without a word | drawn at the side; on a phone, behind *Filters* |
| A map's `extentChanged` filter | 40 items (13 more `setExtent`) | ignored | the map's visible area filters its targets |
| A map layer's own selection events | 31 items | ignored | a source of its own |
| Every series of a serial chart, with its kind | 76 several-series, 34 + 34 line charts | the first series, as bars | every series; bars, lines, smoothed lines, areas; side by side or stacked |
| A chart of fields; split charts; guides; a date axis binned by period | 35; 41; 11; 81 | first field only; wrong column; none; raw timestamps | read |
| `sublayerDataSource` | 17 items | *the item has no service address* | resolved through the web map |
| `mobileView` (its own widgets and layout) | 60 items | ignored; the desktop stacked | drawn on a phone |
| Header links, logo, colours; splash; `themeOverrides` | 34–39; 68; 9; 67 | not drawn | drawn; links only `https`, `http`, `mailto` |
| Map tools: legend, bookmarks, search, basemap gallery, layers, measure, locate | 191, 142, 113, 103, 101, 46, 44 | legend only | all seven |
| Selection actions `identify`, `showPopup`, `panTo` | 39 items | ignored | followed |
| URL parameters (category, numeric, date, geometry, feature) | 17 in 13 items | ignored | read from the fragment or the query string |
| A date selector's named periods (`definedOptions`) | 17 selectors | a date picker drawn instead | the named periods |
| A category selector as a button bar | 44 (and 2 date selectors) | a list drawn | a row of toggle buttons |
| A search box (`showFilter`) | 181 category selectors, 29 lists | none | drawn |
| Downloads (`allowSourceDownload`, `allowSummaryDownload`) | 57 and 65 datasets | none | *Download data* and *Download summary*, CSV |

**Every item reads without an exception** (521 of 521, desktop and phone views). That was checked after each change.
It says nothing about whether each item draws as ArcGIS draws it.

## 4. What is still not read

The things below were counted and left alone tonight. Each has a row in
[architecture-debt.md](../architecture-debt.md).

- `calendarHeatChartWidget` (1 item) and `histogramWidget` (1 item) are drawn as named placeholders.
- A table's `groupByValues` mode and summary row (14 items) are drawn as a plain table.
- Arcade advanced formatting runs for indicators, lists and tables. It is not checked against what ArcGIS draws, item by
  item.
- Search on a map searches the layers' display fields. It does not use a geocoder (INFERRED, §12 of ADR-320).

## 5. Reproducing it

The scripts are kept with the downloaded items, outside the repository: `analyze.js`, `keys.js`, `probe2.js`–`probe4.js`,
`measure_filters.js` and `sweep.js`. Anyone can rebuild such a corpus from ArcGIS Online's public search
(`type:"Dashboard" AND access:public`). The counts move with whatever is public on the day.

## 6. Series, stacking, tabs and groups (2026-12-15)

Measured for ADR-320 §13 with `measure_series_tabs.py` over the same 521 items.

| What | Count |
|---|---|
| Serial charts | 403 |
| Split by a second field (`splitBy`), all `groupByValues` | 74 |
| Two or more series without a split, all `categoryType: "features"` | 25 (11 mix bars and a line) |
| Stacked (`stacked` or `stacked100`) | 40, of which 38 bars |
| Series that write their own `stackedType` | 27 of 779 |
| Items with tabs / tab sets / children with a `tabName` | 105 / 175 / 645 of 658 |
| Items with `groupLayoutElement` / groups | 71 / 423 |
| Layout cells missing before groups were read / after | 735 / 13 (one item) |

Every `lineSeries` writes `showArea` (127 of 127), so the corpus does not say what a line without it looks like;
ArcGIS was asked (ADR-320 §13), and fills it.
