# ADR-358 — The assistant builds a whole dashboard

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-16, by owner decision |
| **Supersedes** | — (extends [ADR-347](ADR-347-mcp-changes-existing-items.md)'s `update_dashboard`) |
| **Superseded by** | — |

---

## 1. Context

On 2026-12-16 the owner asked Studio's assistant to put every kind of widget in a test dashboard, and showed the
result. The assistant made an empty dashboard with `create_dashboard`, then added widgets with `update_dashboard`'s
`addWidgets`. That tool knew five kinds (indicator, list, chart, map, details), so "every kind" was five. With no
`nextTo`, each widget went at the end of the root, beside the last one. The dashboard was five columns, each the height
of the page.

The data made it worse. The chart grouped 1.66 million buildings by `class`, a field that is null in 1.5 million of
them, so the chart was one bar. The list's bold first line was `name`, which is empty for almost every building.
Nothing in the tool's answer said either of these things.

The owner was asked whether to give the tool a short form and a layout, to give guidance only, or to leave it. They
chose the short form and the layout.

## 2. Alternatives considered

### Alternative A — guidance only

List the kinds and the layout rules in the tool's description, and let the model write ArcGIS JSON itself.

**Argument for.** No code. The model already writes JSON for `document`.

**Argument against.** The result then depends on the model's attention in each call. The shapes ArcGIS Dashboards
needs are long and unforgiving: a gauge without its arc is a fatal error there (ADR-320 condition 2). The server
already writes them correctly for five kinds.

### Alternative B — the server writes every kind, lays them out and checks the data (chosen)

**Argument for.** The model says what it wants in a few words. The server writes what the designer writes, and the
server is the one that can count the features.

**Argument against.** A second copy of the designer's templates, now for thirteen kinds rather than five. §3 covers
this cost.

## 3. Counterarguments to the preferred option

- **Two copies of every template.** `dashboard-designer.js` `template` and this file's `WidgetTemplate` must agree.
  This copy existed before for five kinds; it now covers thirteen. A change to one that is not made to the other is a
  dashboard that the designer and the assistant write differently. This is the duplication that
  [D-130](../architecture-debt.md) records in general. Condition 2 asks for a test that keeps the two copies the same.
- **The emptiness check costs queries.** A chart without `groupBy` asks up to eight grouped counts, as the designer
  does. A list asks two counts. On a 1.66-million-row layer each is a full scan, and the call is slower.
- **50% is a guess.** The threshold at which a field counts as mostly empty was not measured against anybody's
  judgement. It is `INFERRED` (§5.7).
- **A selector is wired to everything that reads its layer.** A person might want it to filter only some widgets. The
  designer lets them change this. The tool does not ask, and says so in its notes.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The assistant's dashboard was five kinds in one row | Its JSON, read from dev on 2026-12-16: five `itemLayoutElement`s in a `col` root, each 0.2 wide | dev item `63d1…7b`, `D:/temp/dash-tools/dev_test_dash.json` |
| `class` is mostly null | The chart's own bars: about 1.5M of 1,658,511 under null | owner's screenshot, 2026-12-16 |
| The new kinds are written as the designer writes them | Each template copied from `dashboard-designer.js` `template` and `setSource`, field by field | this commit |
| Every kind is added, laid out and wired | `Update_dashboard_adds_every_kind_and_wires_each_selector_to_what_reads_its_layer` | `McpUpdateToolsTests` |
| One of each kind on 1.66M New York buildings: 12 widgets drawn, no page error, built in 7 s | `dev_mcp_dash.py` and a screenshot on dev, 2026-12-16 | `D:/temp/dash-shots/adr358-dev.png` |
| A mostly empty group field is reported, and not chosen | `A_chart_grouped_by_a_mostly_empty_field_says_so` | `McpUpdateToolsTests` |

## 5. Decision

1. **Thirteen kinds.** `addWidgets` and the new `widgets` of `create_dashboard` take indicator, gauge, chart (bar or
   pie), list, table, details, map, legend, text, embed, categorySelector, numberSelector and dateSelector. Each is
   written in the shape Studio's designer writes.
2. **`create_dashboard` takes `widgets`.** They are built before the item is made, so a widget that fails leaves no
   half-made dashboard. `widgets` and `document` are not sent together.
3. **A layout in rows when no neighbour is named.** Figures and controls (indicator, text and the three selectors)
   share a short row, four to a row. The other kinds go three to a row, and a map takes two places. A gauge goes with
   the tall kinds, because its arc was cut off in a short row on dev. Each widget goes into the first row of its kind
   that has room, so a selector added after a chart still joins the short row above it. A short row is half the
   height of a tall one. *(Amended 2026-12-26: it was one third, and in ArcGIS Dashboards at 1600 by 1000 that left an
   indicator 58 px high with its caption under its number; at a half the caption read whole — measured on a production
   ArcGIS Enterprise portal under condition 3.)* A dashboard whose root runs across, as the designer writes it, keeps that root as its first
   row. `nextTo` and `side` work as before.
4. **Selectors are wired.** A selector filters every other widget whose dataset reads its layer, and every layer of a
   map in the dashboard that is drawn from that layer. The target keys are the designer's: `{widget id}#{dataset}` and
   `{map id}#{layer id}`. A number selector's field is mapped as `filterField` (observed, 4.33.0), and so is a date
   selector's. *(Amended 2026-12-26: it was mapped as `value`, unobserved, and ArcGIS Dashboards drew the date
   selector but filtered nothing with it; its own editor showed no field for that name and, given the target field,
   wrote `filterField` (ArcGIS Dashboards 5.0.0 on a production ArcGIS Enterprise portal). The designer writes it
   too. A dashboard saved with `value` still filters in Studio, whose runtime takes a target's first mapping when the
   source name is not found.)* A selector with nothing to filter
   says so in the notes.
5. **A legend shows the dashboard's first map.** A gauge's end is the `max` that was sent, else the statistic over the
   whole layer, so a filtered value is read against all of it. *(Amended 2026-12-26: that holds for a count and a sum.
   An average, least or greatest value ends at the field's greatest value over the whole layer, because its own total
   drew a full arc before any filter and ran past the end after one — an average capacity on dev was 100.5 of 100.5.)* A number selector's limits are the field's minimum and
   maximum.
6. **The data is checked, and the answer says what was found.** A chart or category selector without `groupBy` gets
   the first text field with 2 to 25 values, where no value belongs to one feature only and the field is mostly filled.
   Otherwise it gets the least empty text field whose values repeat, with a note giving how empty it is, and the
   first text field only when no field's values repeat. *(Amended 2026-12-16 after the New York probe on dev: the
   first text field there was `overture_id`, one value per building, and the chart drew 1.6 million bars of one.)*
   A field that was named and is mostly empty is kept,
   with a note. A list whose bold first line is mostly empty gets a note. The tool's description tells the model to
   read `notes` before it reports.
7. **Confirmed by the owner 2026-12-26 (was `INFERRED`):** "mostly empty" means null or blank in at least half of the features, counted with two count
   queries. The grouped answer is not used for this, because a field with hundreds of values is answered in pages and
   its null group need not be on the first: on dev, `class` (null in 77%) passed with no note until this was changed. The owner did not name a
   threshold.
8. **At most 16 widgets in one call** (was 10), so that one of each kind fits.

## 6. Consequences

**State.** None new. The selector's layer is held on the widget under `__filterBy` only while the call runs. It is
removed before the dashboard is saved, and a test checks that it is gone.

**Positive.** "Put every widget in a dashboard" now gives every kind, in rows, with the selectors working. The model
is told when the data it chose will draw badly.

**Negative.** §3: a second copy of thirteen templates, slower calls on large layers, and an inferred threshold.

## 7. Dependencies

[ADR-347](ADR-347-mcp-changes-existing-items.md) (the tool), [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)
(the format), [ADR-356](ADR-356-the-dashboard-builder-takes-arcgis-dashboards-controls.md) (the designer this copies).

## Conditions

1. The owner confirms §5.7. **DISCHARGED 2026-12-26** — confirmed as written, half the features null or blank
   (*"Yarı kalsın"*, asked with the 25% and 75% alternatives).
2. A test reads `dashboard-designer.js` `template` and fails when a kind's keys differ from `WidgetTemplate`'s, so
   the two copies cannot drift apart unnoticed. **DISCHARGED 2026-12-26** —
   [TheDesignersWidgetTemplateAndTheMcpCopyAgreeTests](../../tests/Graticula.Host.Tests/TheDesignersWidgetTemplateAndTheMcpCopyAgreeTests.cs)
   reads each `case` of `template` from the source and compares its top-level keys, `base` included, with what
   `WidgetTemplate` writes for the same type, and checks that the two offer the same fourteen types (`WidgetType` is
   `internal` for it). All fourteen agreed when it was written. As a control, renaming the table's
   `editColumnPlacement` in the designer made it fail with both names, and the rename was reverted. It compares
   top-level keys only: a nested key that differs, such as one inside a gauge's `chartConfig`, is not caught.
3. A dashboard the assistant builds with one of each kind is opened in ArcGIS Dashboards, and every widget draws there
   (the date selector's `value` field map is the unobserved part). **DISCHARGED 2026-12-26.** On dev the owner's key
   with `claude-haiku-5-5` was asked for a dashboard of a 24-point layer with one widget of each kind. It called
   `create_dashboard`, then `update_dashboard` with fourteen widgets. The dashboard, its web map and a link to the dev
   layer were added to a production ArcGIS Enterprise portal as private items, by owner permission (*"Prod ortamında
   test et"*), and deleted after the run, permanently; nothing else was written there. In headless Chrome every widget
   drew in ArcGIS Dashboards from the dev server. Choosing *Clinic* in the category selector redrew the indicator as 6
   and sent `kind='Clinic'`; a date range sent `opened BETWEEN timestamp …`. Studio's runtime and designer drew the
   same dashboard. The run found four faults, all fixed the same night and measured again on a rebuilt dashboard:
   (a) **the date selector filtered nothing in ArcGIS**: its editor showed no field for `value` and, given one, wrote
   `filterField` (§5.4 amended; ADR-320 (s) refuted); (b) every chart and pie put a 400 in the console, because
   ArcGIS Dashboards counts a chart's groups with `returnCountOnly` and `returnIdsOnly` beside `outStatistics`, which
   this server refused — ArcGIS Server drops the statistics there, observed on three production layers, and now so
   does this server (`FeatureServerQueryParameters`); (c) a gauge of an average ended at the average itself, a full
   arc before any filter (§5.5 amended); (d) the short row left the indicator 58 px high in ArcGIS, its caption under
   its number (§5.3 amended). Seen and not changed: ArcGIS drew a bar chart of four equal counts on an axis starting
   at 4 or 5, its own automatic axis; and a widget the model gives no caption has none, except the indicator and gauge.
   The screenshots stay outside the repository because they show Esri's application (`D:\temp\n1226-dash-prod`).
