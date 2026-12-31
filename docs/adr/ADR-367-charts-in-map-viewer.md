# ADR-367 — Map Viewer draws charts of a layer, kept in the web map as the public specification writes them

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` on the stored format (a published schema) · `MEDIUM` on the choices of §5.6, which are ours |
| **Decided** | 2026-12-27, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.6 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Map Viewer has a Charts tool: a person picks a layer, adds a bar chart or a histogram, and the chart is saved
with the map. Graticula's Map Viewer had none
([enterprise-12-2-gap.md](../research/enterprise-12-2-gap.md)). A map that arrived with charts kept them unread and
unseen. Dashboards draw charts already (ADR-320), but a dashboard is another item with another owner; the question
*how are these features distributed* is asked while looking at the map.

## 2. Alternatives considered

### Alternative A — reuse the dashboard's chart element

**Argument for.** It exists, it is tested, and it draws bars, lines and pies.

**Argument against.** Its configuration is the dashboard specification's, not the web map's. A map saved with it would
hold a member no ArcGIS client reads, and an ArcGIS map's charts would still be unseen. It has no histogram,
scatterplot or box plot.

### Alternative B — Esri's charts components

**Argument for.** Exactly the charts ArcGIS draws.

**Argument against.** They need the ArcGIS Maps SDK, whose terms ADR-366 found do not allow it here.

### Alternative C — a charting library

**Argument for.** Less drawing code.

**Argument against.** The drawing is the small part. Reading the specification, asking the server for the figures and
joining a mark to its features are most of the work, and no library does them. A dependency that solves the easy third
fails §6 of the project rules.

### Alternative D — our own, on the web map's `charts` (chosen)

## 3. Counterarguments to the preferred option

- Nine kinds of chart are nine sets of details a library's authors have already argued about. Ours will be
  rediscovered one report at a time.
- The specification describes far more appearance (fonts, guides, per-series symbols) than the editor offers. Somebody
  who styled a chart in ArcGIS sees it here in our colours.
- Writing a format from its published schema does not prove that ArcGIS accepts what we write.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A web map keeps a layer's charts in the operational layer's `charts`, beside `popupInfo` | Published schema | Web Map Specification, *chart* objects |
| Every kind draws at 1440 and 390, in light and dark, in en, tr, de and ar, with no page error and no text under 4.5:1 | Lowest contrast measured 5.4:1 | browser run, 2026-12-27 |
| A chart survives save and reopen, and members we do not know survive an edit | 16 tests in [chart-core.test.js](../../tests/studio-js/chart-core.test.js) | `node --test` |
| The figures are of the whole layer, not of a page of it | Counts, sums, means, percentiles and standard deviations are asked of the server | `webmap-charts.js` |

## 5. Decision

1. Map Viewer has a **Charts** tool for a feature layer. It draws nine kinds: bar, line, pie, histogram, scatterplot,
   box plot, gauge, heat chart and radar chart. A combo chart is drawn when it arrives and is not offered to add.
2. A chart is written as the public web map specification writes it (`charts` on the operational layer). A member this
   viewer does not know is kept. A kind it does not draw is listed, said to be so, and kept as it came.
3. The pure half (reading, writing, arithmetic, drawing to SVG) is `chart-core.js`, without a page. The page half is
   `webmap-charts.js`.
4. The server computes the statistics, so a chart of a million features is not a chart of the first two thousand. Where
   rows must be read (scatterplot, a date axis grouped finer than the server groups) a limit applies and the chart
   says when it was reached.
5. A chart follows the layer's filter and the time window. *Only features in view* narrows it to the map's extent.
   A mark picked by mouse or keyboard marks its features on the map.
6. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) a split-by field is written as one series for each value, each with its own `where`, at most twelve;
   (b) dates are grouped in UTC, as the layer stores them;
   (c) the chart and the attribute table share one place under the map, so one is open at a time;
   (d) one chart is open at a time;
   (e) someone who cannot edit the map sees its charts and cannot add or change them.

## 6. Consequences

**Positive.** An ArcGIS map's charts are seen here, and a chart made here is written where ArcGIS looks for it.

**Negative.** A chart is an additional set of queries each time the filter, the time window or, when asked, the extent
changes. The format's appearance members beyond titles, axes, legend, labels and sort are kept and not drawn.

**State.** None new. The charts are part of the web map's own document, which the catalogue already stores with the item. Nothing is
held at runtime.
