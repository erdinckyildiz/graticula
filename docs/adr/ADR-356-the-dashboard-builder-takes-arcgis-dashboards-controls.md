# ADR-356 — The dashboard builder takes ArcGIS Dashboards' controls: axis, guide, accessibility and filter settings, a full-screen editor, segmented buttons and switches, and a data table under the preview

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM`. The keys written here were observed in two ways: by driving ArcGIS Enterprise 2025.2's builder on 2026-12-16 and reading what it saved, and by measuring the public dashboard corpus. What neither source showed is `INFERRED` (§5.6) |
| **Decided** | 2026-12-16, by owner direction (§1). Every detail the owner did not state is `INFERRED` |
| **Supersedes** | — (extends [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md), whose shape it keeps) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

After [ADR-355](ADR-355-a-dashboard-is-drawn-in-its-authors-look.md), the owner said on 2026-12-16: *"bahsettiğim sadece
kartlar değildi. ben builder anlamında da söylemiştim. arcgis'in dashboard builder'ine benziyor muyuz?"* That is: they
had meant the builder as well as the cards, and they asked whether Graticula's builder resembles ArcGIS's.

The answer was *in shape, yes; in detail, no*. [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md)
already gave the designer ArcGIS's structure: a rail, a configure dialog with its sections listed down the left side,
a preview, and Done and Cancel. Four things were still different. The owner chose all four:

1. **Settings sections.** ArcGIS's serial chart has Category axis, Value axis, Guides and Accessibility sections, and
   its Data section has *Filter* and *Sort by*. Graticula's had none of these.
2. **Full-screen editing.** ArcGIS's editor fills the window. Graticula's kept the Studio header above it.
3. **Control forms.** ArcGIS uses segmented buttons for small fixed choices and switches for on/off settings. It shows a
   *Data table* under the preview, and it keeps *Done* disabled until something changes. Graticula used drop-downs and
   checkboxes throughout, and had no data table.
4. **The rail and the header.** ArcGIS's rail is narrow and shows icons only. A dashboard's header is a band.
   Graticula's rail had words under its icons.

## 2. Alternatives considered

### Alternative A — Keep ADR-354's shape and add only the missing settings

**Argument for.** Settings change what a dashboard does. Control forms only change how the builder looks, and every
change to the builder's look costs a review round.

**Argument against.** The owner asked about resemblance, and chose all four items. Settings alone answer half of the
question.

### Alternative B — All four, in ArcGIS's terms (chosen)

**Argument for.** Each change is small. An ArcGIS author finds each setting where they expect it, and each setting is
written in the keys ArcGIS writes, so an item edited here opens unchanged in ArcGIS.

**Argument against.** Segmented buttons and switches have their own keyboard and screen-reader behaviour, and each is
a new way to get focus wrong. §5.4 says how they are built, and condition 2 is the review.

## 3. Counterarguments to the preferred option

- **Writing keys that ArcGIS reads is a compatibility promise.** A key written wrongly is a broken item in ArcGIS, not
  only in Graticula. For that reason every key in §5.1 was either read from an item that ArcGIS's own builder saved, or
  is marked `INFERRED`.
- **A filter builder writes SQL-shaped intent.** The filter is stored as ArcGIS's rule objects, not as SQL. It is
  compiled to SQL by the same `filterSql` that already compiled filters from imported items
  ([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)), so the builder adds no new path to the database.
- **Opening a dialog must not change the item.** A first version created empty axes on any chart whose dialog was
  opened. Found on the fixture before commit; reading a setting now never writes one (§5.5).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A current-family chart keeps its axes as `chartConfig.axes[0]` (category) and `[1]` (value), with `title`, `labels`, `grid`, `minimum`, `maximum`, `integerOnlyValues`, `guides` | A serial chart built and saved in ArcGIS Enterprise 2025.2, its `/data` read back | driven 2026-12-16 (`ad_probe4.py`…`ad_probe6.py`, `axis_keys.py`) |
| A guide is `{type: "chartGuide", start, end?, style: esriSLS, label: esriTS with horizontalAlignment, name (the hover text), above, visible}` | the same item, one guide of each kind saved | the same |
| `accessibleName` is a key of the widget, not of the chart | the same item | the same |
| Most charts in the wild are the classic family (`categoryAxis`, `valueAxis`, `guides` with `value`, `toValue`, `lineColor`) | 281 of 285 corpus charts | D:/temp/dash-corpus, measured 2026-12-16 |
| A dataset filter is always alternatives of condition groups: an OR group of AND groups | 1,659 of 1,659 dataset filters; 1,172 of them one group of one rule | the same corpus, `ops_shape.py` |
| The operators offered are the ones authors use | `equal` 1,248, `not_equal` 210, `is_on` 199, `is_not_null` 195, `is_in` 140, `is_within_last` 72 … `less_or_equal` 8 | the same corpus, `ops_count.py` |
| A relative date is `{type: "relativeDate", unit, value}`; a period is `{type: "period", value: "thisMonth" …}` | 72 and 199 rules | the same corpus, `ops_dates.py` |

## 5. Decision

1. **Axes, guides and accessibility.** A serial chart's configure dialog has *Category axis*, *Value axis*, *Guides* and
   *Accessibility* sections, in ArcGIS's order:
   - An axis has its title, title size and orientation, labels on or off, grid lines on or off, and, for the value
     axis, a minimum, a maximum and *Integers only*.
   - A guide is a single value or a range, with a label, its side, hover text, front or back, and a line colour and
     thickness.
   - Both families are read and written in their own keys: the current family in `chartConfig.axes`, the classic
     family in `categoryAxis`, `valueAxis` and `guides`.
   - The runtime draws what it reads. A bounded value axis gets its own nice steps. A bar past a bound is clipped at
     the plot's edge. A minimum at or above the maximum drops both bounds.
2. **Filter and Sort by.** Every data widget's *Data* section ends with a *Filter*. It has alternatives ("or") of
   condition groups ("all of these"). Each condition is a field, an operator and a value. It is written as ArcGIS
   writes it: `{type: "filterGroup", condition: "OR", rules: [{type: "filterGroup", condition: "AND", rules: […]}]}`.
   - The operators depend on the field's kind:
     - text: is, is not, is one of, contains, does not contain, starts with;
     - numbers: =, ≠, >, ≥, <, ≤;
     - dates: *is in* a named period, or *is within the last* n units.
     - Every kind also has *has a value* and *has no value*.
   - A condition the form cannot show is kept exactly as written, printed as its SQL, and can still be removed. Such a
     condition is an operator outside these lists, a date compared with a fixed date, or a deeper nesting.
   - A list, a table and a details widget also choose ascending or descending order for their *Sort by* field.
3. **Full-screen editing.** In edit mode, Studio's own navigation and the page's actions and links are hidden. The
   dashboard and the rail fill the window.
4. **Control forms.** These follow ArcGIS's control forms:
   - **Segmented buttons.** A choice of two or three fixed values is a row of segmented buttons: a `fieldset` with a
     legend, holding radio inputs. Arrow keys move between them, as with any radio group. This covers *Shown as*,
     *Selection*, *Choose*, *Series are drawn*, *Content*, *Categories from*, *Drawn as*, *Matches*, a guide's type,
     side and depth, and the axis title's orientation.
   - **Switches.** An on/off setting is a switch: a checkbox with `role="switch"`. This covers the search box, the map
     tools, the downloads, axis labels and grid, and *Integers only*.
   - **The layer is one line.** *Layer: name* with a *Change* button, as ArcGIS's *Data options* show it; the two
     pickers open only on *Change*. Added 2026-12-16 after the owner said the serial chart still used drop-downs where
     ArcGIS is simpler (*"serial chartta hala comboboxlar kullanıyor. Bu nokta Arcgis daha basit. Diğerlerinde de öyle
     olmalı"*). ArcGIS's own screenshot of that dialog showed what is simpler and what is not: it keeps drop-downs for a
     field and a statistic, so those stay drop-downs here too.
   - **The filter follows the layer** and is one line, *Filter* and *+ Filter*, until it has a condition.
   - **One setting per band**, divided by a rule, as ArcGIS's configuration is.
   - **Lists stay as checkboxes.** Lists of columns and of targets are not on/off settings, and they stay checkboxes.
   - **Data table.** A collapsible *Data table* under the preview shows the rows the widget draws: its summary, at most
     100 rows. It is queried only while it is open.
   - **Done.** *Done* is `aria-disabled` until the widget differs from what it was when the dialog opened, or the widget
     is new. Pressing it then says that nothing has changed.
5. **Rail and header.** The rail is 48 px wide and shows icons. Each label is a tooltip on hover and keyboard focus,
   and stays in the accessible name. The tooltip is hidden by opacity, never by `visibility`, so screen readers still
   get the name. On a phone the labels are shown. The dashboard's title and description are drawn as a band in the
   element colour.
6. **What is `INFERRED`**, **CONFIRMED 2026-12-31 by the owner, asked for all of them together** (condition 1). Neither the driven builder nor the
   corpus decided these:
   - a. A *range* guide's fill is written as `esriSFS` at alpha 128 of the line's colour. Only line guides were saved
     in the driven builder. *(Settled 2026-12-31 by condition 3: the fill is `esriSFS`, and its opacity is the author's.)*
   - b. A classic-family guide's hover text is written to `balloonText`.
   - c. Full-screen editing hides Studio's own navigation as well. ArcGIS's builder has no Studio around it, so
     nothing there decides this.
   - d. A new filter condition starts as *has a value* (`is_not_null`). It narrows nothing until it is changed, so
     adding one does not empty the widget.
   - e. A filter rule's field type is written as the layer's `esriFieldType…` name. Newer items use that form; older
     items used `string`, `integer` and `date`.
   - f. The data table shows the widget's summary rather than its features, and shows at most 100 rows.
   - g. *Done* stays focusable while disabled, and says why it does nothing, rather than being removed from the tab
     order.

## 6. Consequences

**Positive.** An ArcGIS author finds the chart's axes, its guides and a widget's filter where ArcGIS keeps them, and
their item round-trips. The designer reads as ArcGIS's at a glance.

**Negative.**
- What the form does not edit is [D-649](../architecture-debt.md):
  - a logarithmic axis, label font sizes, and the axis line;
  - a date compared with a fixed date;
  - values containing a comma in *is one of*;
  - a group nested deeper than two levels.
- Two more control kinds must be kept right on every screen that uses them.

**State.** None new. Every setting is a key of the item.

**Ports created.** None.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ArcGIS keeps writing the keys observed on 2026-12-16 | Observed in one release (Enterprise 2025.2) |

## 8. Dependencies

**Depends on**: [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md), [ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md), [ADR-355](ADR-355-a-dashboard-is-drawn-in-its-authors-look.md).

**Depended on by**: —

## 9. Revisit triggers

- An item saved by ArcGIS whose axis or guide keys differ from §4.
- A dataset filter in the corpus that is not an OR group of AND groups.

## 10. Dissent

None recorded.

## 11. Conditions

1. **The owner confirms the `INFERRED` details of §5.6.** **DISCHARGED 2026-12-31**: confirmed as built, (a) to (g).
2. **A ux-designer review of the new sections, the control forms, the data table and the shell**, as every screen gets.
   **PARTLY DISCHARGED 2026-12-16.** Round 1, read-only against the fixture at 1600, 1280 and 390, light and dark:
   verdict *rework*, five major and seven minor findings and one enhancement, each checked against the code before
   it was fixed:
   - **Major.** The preview drew the chart cut short, because it and the canvas made two clip paths with one id.
     Each drawing now numbers its own.
   - **Major.** Arrow keys through the date selector's kinds replaced an author's named periods with the defaults.
     What a kind change replaces is now kept for the dialog and comes back, and the number selector keeps its
     operator the same way.
   - **Major.** A focused checked segment showed no ring. It now shows a white ring inside a blue edge.
   - **Major.** On a phone the form had 410 px. The preview is now behind a *Preview* button there, the section
     tabs fade at the edge and keep the current one in view, and filter rows wrap.
   - **Major.** What *Done* said when nothing had changed went to a status line outside the modal dialog, where it is
     inert. It is now said in the dialog's footer, and *Done* is described by it.
   - **Minor.**
     - The rail tooltips are now hoverable and close with Escape (WCAG 1.4.13).
     - The remove button keeps its column.
     - *in the last* replaces a label that was cut.
     - The disclosure's triangle is no longer part of its name.
     - Same-named controls were given their own names.
     - The switch knob was off centre.
     - The data table now aligns numbers and names a statistic's column.
   - **Enhancement.** The Studio bar is hidden too while editing.

   The kit's axe, target-size and state gates were not run: the reviewer's sandbox refused them. A second round
   is owed.
   **DISCHARGED 2026-12-31.** The second round, read-only against the fixture at 1600, 1280 and 390, light and dark, in
   English, Turkish and Arabic, with axe-core on the open dialog, measured contrast, target sizes and the keyboard: ten of
   the first round's repairs held, and it answered *rework* with nine serious and eleven minor findings. All twenty are
   repaired in the same round and measured again in the three languages:
   - A change of a guide's type gives back what the change before it replaced, and the focus stays on the choice. A guide
     without its value, or a range without its end, is not drawn and says so; it was drawn at zero.
   - A front guide's hover text is read on its edges, on its label and where no mark lies, and the marks under it keep
     their clicks. Labels are drawn over the plot, kept inside it and stepped clear of each other, in the author's colour
     moved only as far as it must to read.
   - Charts are laid out left to right in Arabic. The side panel's selectors keep their height and the panel scrolls.
   - The data table names its statistic and writes its numbers as the chart does; the first round's repair had read a
     property that does not exist.
   - Text that stayed in English is translated, words with a second meaning (*Back*, *Down*) have keys of their own, and
     what an author wrote is left as written.
   - The minor ones: messages heard inside the dialog, Escape for a label opened by the mouse, bounds shown in the opacity
     and width boxes, a minimum above a maximum said, an empty *is one of* narrowing nothing, a mark on focused and picked
     points, the table reachable by keyboard, the section marker mirrored, a darker colour for a new guide, a hover on
     segments, and the Turkish suffix.
3. **A range guide saved by ArcGIS's own builder is read back**, to settle §5.6a.
   **DISCHARGED 2026-12-31.** The builder was not driven again: 8,402 public dashboards were read through ArcGIS Online's open search,
   and only their guides were counted. 111 of them hold 1,517 range guides made in ArcGIS's builder. Their form is ours: `start`,
   `end` and an `esriSFS` fill (1,472 of 1,517; the others keep the line style they had). Three things differed and were corrected.
   - The opacity is the author's, the fourth number of the colour, and most often 255. Ours was always 128, and changing the colour
     of a guide somebody had saved in ArcGIS replaced its opacity. The builder now has *Opacity, per cent* and keeps what is there.
   - `above` puts a band in front of the marks: 149 of the 152 fills with it on a value axis are see-through, and 359 of the 704
     without it are opaque. Every guide was drawn behind. A guide is now drawn where its author put it.
   - `default` is the name ArcGIS gives a guide nobody named, and it was shown as a label. A label is now only the label's own text,
     in its own colour. A classic guide's `fillAlpha` and `lineAlpha` are read as well.
