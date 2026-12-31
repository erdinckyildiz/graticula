# ADR-354 — The dashboard designer takes ArcGIS Dashboards' shape: a rail, + targets on the dashboard, and a configure dialog with a live preview

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM`. The shape comes from ArcGIS Enterprise 2025.2's own designer, driven on a real portal on 2026-12-14 (§4). Where ArcGIS's behaviour was not observed, the choice is marked `INFERRED` in §5 and listed for confirmation |
| **Decided** | 2026-12-14, by owner decision on the direction (§1). Every detail the owner did not state is `INFERRED` |
| **Supersedes** | — (amends how [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) §5.11's designer is laid out, not what it writes) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

The owner, on 2026-12-14: *"arcgis'in çok güzel bir dashboard designer'i var. biz de isteriz"* — ArcGIS has
a very good dashboard designer, and we want one too. They gave it as a night order: decide, record what is inferred,
and do not ask.

Until this change, Studio's designer ([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) §5.11) was a single
panel beside the dashboard:
- a select listed the widgets;
- a form below it edited the chosen one;
- "Add" took a type and a place from two more selects;
- moving was done with buttons that pushed a widget one step through the layout tree.

It could do everything §5.11 lists. But it worked like a form about the dashboard, not on the dashboard. The place for a
new widget was a word in a select, and the result of a setting was only visible after the panel closed. The owner's
standing rule for a screen like this is to take the shape from the reference they name, here ArcGIS Dashboards.

## 2. Alternatives considered

### Alternative A — Keep the panel and polish it

**Argument for.** It works, and it is tested. Every setting the new shape has, the panel already had. A polish costs
less and breaks nothing.

**Argument against.** The owner did not complain that settings were missing. They pointed at a way of working:
- choosing a place on the dashboard itself;
- configuring a widget while seeing it;
- one gesture to move, copy or delete.
No amount of polish to a select gives a + on the edge of a widget.

### Alternative B — ArcGIS's shape, built over the same JSON and the same forms (chosen)

**Argument for.**
- The rail, the + targets, the strip and the configure dialog are layout. They sit on top of the editing code that
  already writes ADR-320's format.
- An author who knows ArcGIS Dashboards finds the same places.
- Nothing about the saved item changes, so the round trip with ArcGIS ([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)
  conditions 2 and 3) is untouched.

**Argument against.** It is a large rewrite of a screen that worked, and it was done in one night.

### Alternative C — A grid canvas where widgets are dragged to any cell

**Argument for.** It is the most direct manipulation.

**Argument against.** ArcGIS's layout is a tree of rows, columns and tab sets, not a grid. A free grid would write
positions that the format has no place for, which is the thing ADR-320 exists to avoid.

## 3. Counterarguments to the preferred option

- **A modal dialog hides the dashboard while configuring.** True. The live preview inside the dialog draws the widget
  being edited, with the dashboard's data and theme, and that is ArcGIS's answer too. What is lost is seeing a
  selector's effect on the other widgets while setting it up.
- **The + targets cover part of each widget.** They sit across the edge, half in the gap between widgets. Inside one
  stack, "below this one" and "above the next one" are the same place, so only one of them is drawn. Right of one
  column and left of the next are different places, so those two are drawn apart. The targets still cover a strip of a
  widget's border area, but only while adding or moving.
- **Cancel on a new element removes it.** An author who picks a kind, then cancels to look at the dashboard, loses the
  element. ArcGIS was not observed doing this (§5, `INFERRED` c).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| ArcGIS's designer has a dark left rail: Add element, View, Theme, Time and Region, Save (a blue dot when unsaved), Expand | Driven on the test portal, Enterprise 2025.2, 2026-12-14 | Screenshots kept outside the repository (they show Esri's UI) |
| The View panel has Body, Header and Sidebar tabs and an outline of rows, columns and tab sets | Same | Same |
| Add element puts a + on each of a widget's four edges and in the header | Same | Same |
| Hovering a widget gives a blue outline and a strip: drag, configure, duplicate, delete | Same | Same |
| Configure is a modal titled with the widget's type, with a section nav, a settings column, a live preview, and Cancel and Done; Done is disabled until something changes | Same, on a serial chart | Same |
| Moving keeps a widget's actions and links; moving out of a tab set of two leaves no tab set of one | `tests/studio-js/dashboard-place.test.js`, 6 tests | This repository |
| Every flow works at 1600 and 390 px, in light and dark themes, with no page error: add (18 targets), pick, configure, cancel, move by keyboard, duplicate, delete, undo, the empty body | Two Playwright drives on the local fixture | Scripts outside the repository |

## 5. Decision

The dashboard designer is rebuilt in the shape of ArcGIS Dashboards' designer, over the same editing code and the same
saved JSON.

1. **A rail on the left.** It has Add element, Layout, Theme and Dashboard, then Save (with a dot when there are
   unsaved changes) and Done at the foot. Each opens or closes a pane of 320 px. On a phone the rail is a bar at the
   bottom of the screen, within reach of a thumb, and the pane is a sheet above it.
2. **Add element** shows a + on each edge of every body widget and tab set, a "Selector in the header" target and a
   "Selector in the side panel" target. Choosing one opens a picker of element kinds. The header and the side panel
   offer selectors only, because that is all ADR-320's format lets them hold.
3. **Layout** has the tabs Body, Header and Side panel. Each shows an outline of its widgets, grouped as Row, Column or
   Tabs and starting from the root. An entry gives the widget's name and type, and also the title the dashboard draws
   when it differs from the name. An entry selects its widget, and its gear opens Configure.
4. **A strip on each widget**, in its top far corner. It shows on hover, on focus or when the widget is selected.
   Otherwise it is transparent and takes no clicks, but Tab still reaches it. It is absent while adding or moving. A
   selector's control fills its frame, so its strip goes outside the control: under a header selector, and above a
   side-panel selector, which is given room for it. It holds Move, Configure, Duplicate and Delete. ~~Move works by
   dragging with a mouse, by dragging with a finger (the page scrolls when the finger is near its top or bottom
   edge), or by Enter and then a + target from the keyboard; Escape cancels.~~ **Changed 2026-12-16 by the owner:**
   *"mantık olarak doğru da böyle olmaz. ben kartları drag drop yapmak, resize etmek istiyorum. o + işi mantıklı değil.
   anlaşılmıyor da"*. A widget is picked up by its body with a mouse or a pen (not on a control or a map), or by Move
   with any pointer; while it is dragged, a shade with a sentence covers the half of the widget under the pointer where
   it will dock, as ArcGIS Dashboards docks a dragged element, and no + is drawn. Move by keyboard opens a dialog —
   Where (above, below, left of, right of) and Next to (a widget). **The line between two widgets of a row or a column
   resizes them** by dragging, or by the arrow keys two hundredths at a time (`role=separator`); it is not drawn on a
   phone, where widgets stack. While adding, a widget's + places show only on the widget under the pointer or holding
   the focus. The last delete can be undone from the status message. A double click also opens Configure.
5. **Configure is a dialog.** It has a section nav (Data, Chart or Appearance, Series, General, Actions, Layout), the
   settings, and a live preview of the widget, with Cancel, Done and Delete widget. Cancel restores the dashboard
   exactly as it was before the dialog opened.
6. **The editing code is unchanged.** `placeWidget` and `duplicateWidget` are new in `dashboard-core.js`. They change
   the layout tree and nothing else: a moved widget keeps its id, actions and links, and a tab set left with one tab
   becomes that widget.

7. **A + is drawn on a physical side.** On a right-to-left page, the layout code's "left" (before) is drawn on the
   right, so the designer gives the layout code the mirrored side. The label and the message keep the side the author
   saw.

`INFERRED`, and **CONFIRMED 2026-12-31 by the owner, asked for all of them together**:

- (a) **The rail's fourth button is "Dashboard"** (title, header links and notes), not ArcGIS's "Time and Region".
  The time zone and region are not settings the runtime reads.
- (b) **The pane is closed when the designer opens**, so the dashboard has the full width. ArcGIS opens on the View
  panel.
- (c) **Cancel on a new element removes it.** ArcGIS was not observed doing this. Keeping a half-configured element
  that the author cancelled seemed the worse surprise.
- (d) **The rail has text labels under its icons**, and is dark in both themes. ArcGIS's labels show only when the rail
  is expanded.
- (e) **A duplicate is named "<name> (copy)"** and goes to the right of its original, or after it in the header or the
  side panel.
- (f) **Only the Light and Dark themes**, the two that ADR-320 §5 draws. ArcGIS offers eight presets.
- (g) **A selector in the header or the side panel cannot be moved into the body**, and a body widget cannot be moved
  into them, because the format keeps them in different places with different kinds.
- (h) **The Layout pane's tabs are Body, Header and Side panel.** ArcGIS calls the last one Sidebar and adds a Settings
  tab; our settings are under Dashboard (a).
- (i) **The + targets sit across the widget's edge** and not on the gap. ArcGIS's gaps are wider than Studio's 8 px,
  which cannot hold a target that meets WCAG 2.2's 24 px minimum.
- (j) **The strip is a row of four buttons in the widget's top far corner.** ArcGIS shows a "•••" there that opens a
  vertical strip. One click fewer was preferred to matching ArcGIS exactly.

## 6. Consequences

**Positive.**
- An author places, configures, moves, copies and deletes a widget where it is.
- The result of a setting is visible before Done.
- An author who knows ArcGIS Dashboards finds the same places.
- No saved byte changed, so what ArcGIS opened before it opens now.

**Negative.**
- `dashboard-designer.js` was largely rewritten in one night. Its tests are the JS unit tests of the placement code and
  two drives on the fixture, not a suite that runs in CI (the console tests are off in CI, D-398).
- The dialog hides the rest of the dashboard while it is open (§3).
- Ten `INFERRED` points wait for the owner (§5).

**State.** None in the catalogue: the designer writes the same item JSON through the same `update`. At runtime the
pane, the selected widget and an open dialog's snapshot live in the page and are lost on reload, as before.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ArcGIS Dashboards' designer, as observed on Enterprise 2025.2, is the shape the owner meant | `INFERRED` from the owner's sentence (§1) |

## 8. Dependencies

**Depends on**: [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md) (the runtime and the format the designer
writes), [ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) (Dashboards as an app).

**Depended on by**: [ADR-356](ADR-356-the-dashboard-builder-takes-arcgis-dashboards-controls.md).

## 9. Revisit triggers

- The owner rejects one of the `INFERRED` points of §5.
- A dashboard that ArcGIS's designer writes has a layout that `placeWidget` cannot express (a widget in more than one
  place, or a tab set inside a tab set).
- An author reports losing a new element to Cancel (§5 c).

## 10. Dissent

None recorded.

## 11. Conditions

1. **A ux-designer review of the new shell**, with its findings verified, fixed or answered, before release.
   **DISCHARGED 2026-12-14.** The review rendered the fixture at 1600, 1280 and 390 px, in light and dark, with axe-core.
   Its verdict was *rework*: one critical finding, six major and five minor. Each one was checked against the page
   before it was fixed:
   - **Critical.** The strip was transparent but still took clicks. A tap on a side-panel selector value could delete
     the selector. It is now absent until shown, and it sits in the top far corner. Measured after the fix: no control
     in the side panel and no widget title lies under the strip.
   - **The picker returned focus to the wrong place.** It now returns focus to the + that opened it.
   - **The rail was at tab stop 67 of 73.** It is now stop 9, the first after Studio's bar.
   - **Configure opened on Name, in General, with the nav marking Data.** It now opens on the first setting of Data, at
     the top, and the nav also follows focus.
   - **Targets under 24 px.** All targets are now 24 px, and a shared gap draws one target, not two.
   - **The status message covered content.** The layout now keeps room for it. On a phone it is docked above the sheet.
   - **A phone could not add a selector.** The Add pane now has "Selector in the header" and "Selector in the side
     panel" buttons at every width.
   - **Minor findings.** The inline target no longer wraps, and the right target stays inside the viewport.
   - **Answered, not changed.**
     - Undo restores the last delete only. ArcGIS's designer has no undo at all, and a stack is not worth its state
       here.
     - Native `<select>` controls stay. They are accessible, and every other Studio form uses them.

   **A second round, the same day,** covered what the first could not: a header selector, a real pointer drag, Arabic,
   and the phone's Filters sheet. Its verdict was also *rework*, for three findings. Each was fixed, and the reviewer's
   own probes were run again against the fixed page:
   - **Arabic: the + on the left put the widget on the right.** It now lands on the side the + is on (measured: new
     x=8, Observations x=321).
   - **Tab did not reach the strip.** This was a regression from the first round's fix. The strip is now transparent and
     click-through instead of hidden. Tab reaches all 25 strip buttons, and still no strip that is not shown takes a
     click.
   - **A header selector's strip covered its own control.** The strip is now under the control. On a phone, the Filters
     sheet's selectors are given room above their control.
   - **Minor findings.**
     - A drag dropped off every target now says "Not moved." and gives focus back to Move.
     - On a phone, a + reached by keyboard scrolls clear of the sheet.
   - **Answered, not changed.** "Dashboard loaded." stays under the title while designing, because that line also
     carries a widget that could not read its data.

   **What neither round tested** was then tested as well:
   - **A finger drag on a phone.** The browser's drag and drop never fires for touch, so Move now follows the pointer
     itself, and the page scrolls when the finger is near the top or bottom edge. Tested with real CDP touch input at
     390 px:
     - a drag to a + that starts off the screen moved the widget, and the status announced it;
     - a drop off every target said "Not moved.";
     - a tap on Move followed by a tap on a + still moves the widget;
     - the page still scrolls under a finger outside the handle.
   - **Right-to-left placement** is now pure code (`treeSide`, `sharedGapSide` in `dashboard-core.js`) with unit
     tests.
   - **What a screen reader is given.** Read from Chrome's accessibility tree:
     - every rail, pane, strip, target, picker and configure control has a role and a name;
     - both dialogs are modal and named;
     - focus returns where it should;
     - the live status said each step in order: move, moved, duplicated, deleted, back.
   - **NVDA**, run on 2026-12-15 once the owner allowed it: NVDA 2026.3.2, portable, silent synthesiser, with a small
     plugin that wrote what it spoke to a file only while the probe's Chrome window was in front. Nothing typed in any
     other window was recorded; a first start that logged keystrokes at the I/O level was stopped within a minute and
     its log deleted. The designer was walked by keyboard: rail, Add, a +, the picker, Configure for a new and an
     existing widget, Escape and Done, Theme, move, duplicate, delete and undo. What NVDA said found four faults the
     accessibility tree had not:
     - every edit redraws the dashboard, and the page's own status said "Loading the dashboard…" and "Dashboard
       loaded." around every move, copy, delete and undo. While designing, a redraw after the first load is now silent
       unless a widget fails;
     - the strip's buttons were read as "Configure “Station” button Configure": the tooltip differed from the name and
       NVDA read it as a description. The tooltip now carries the whole name;
     - the outcome of closing Configure ("was not added", "nothing changed") was never spoken. The status line is
       outside the modal, and a change made in the moment the modal closed was dropped. It is now said after the focus
       is back;
     - the picker focused its Close button before the first kind. It now opens on the first kind.
     Two things NVDA says were left as they are. On closing any modal it first reads a line from the top of the page
     before the focused control; a plain page with nothing but a link and a native `<dialog>` does the same, so it is
     NVDA's browse mode and not this page. And opening Configure from the outline reads its Close button before the
     first field, because the form is drawn after the dialog opens and Chrome 158 does not honour `autofocus` on the
     dialog itself; avoiding it would mean drawing before opening, which moves focus back onto the opener during the
     redraw, and that costs more than it saves.
2. **The owner confirms or rejects the ten `INFERRED` points of §5.** **DISCHARGED 2026-12-31**: confirmed as built, all ten.
