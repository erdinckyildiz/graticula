# ADR-361 — Studio runs and builds Web Experience items: its own runtime and builder, whose format is the item's JSON

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `LOW` — the storage shape was read from nine real items on an ArcGIS Enterprise 2025.2 portal and the layout and widget shapes from two of them and from the seventy app templates Experience Builder Developer Edition 1.17 ships (§4). Nothing has been drawn yet, and no experience made here has been opened by ArcGIS |
| **Decided** | 2026-12-16, **by owner decision.** Asked why Studio has no Experience Builder, and then how Portal's works, the owner was offered three ways to give Portal's experience here: (1) our own builder and runtime that read and write Experience Builder's format, as ADR-320 did for Dashboards; (2) host the customer-installed Developer Edition next to the server and open it from Studio's app launcher; (3) a simple app builder of our own with no compatibility. The owner answered *"1"*. **That the format is Experience Builder's and that Studio both runs and builds it is the owner's. The recommendation the owner answered under — start with the 10–15 most-used widgets rather than all of them — and every other point in §5 marked `INFERRED`, is this ADR's.** |
| **Supersedes** | — (amends [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) §3.3 for the `Web Experience` type; leaves [ADR-321](ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md) standing) |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

> **Amended 2026-12-29 by [ADR-384](ADR-384-studio-runs-and-builds-stories-and-instant-apps.md).** The experience page also draws Instant Apps (§5.7 there), shows the pages of
> sites the administrator allows, and may be framed by this origin (§5.4 there). The designer tells the author before it writes over
> somebody else's change (§5.6 there). *Added rather than rewritten.*

---

## 1. Context

[ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) keeps a `Web Experience` item and its
resources, and §3.3 says **kept, not run**. [ADR-321](ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md)
then gave a customer Experience Builder by another road: Esri's Developer Edition, downloaded and installed by the
customer, signs in to this portal and builds on its maps and layers. Its §2 Alternative A named the cost — *"a GIS analyst
used to Content › Create app › Experience Builder in Portal gets a terminal"* — and its Alternative B, our own runtime,
was not chosen because Experience Builder has some seventy widgets.

On 2026-12-16 the owner asked why Studio has no Experience Builder. In Portal it is part of the product: a builder served
by the portal itself, an item written on the first save, a draft and a published configuration kept apart, and an app
opened at an address under the portal. Studio's app launcher points at a deployment page instead
([ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) §5.1). The owner chose to close that gap the way ADR-320 closed
it for Dashboards.

The Experience Builder app is Esri's and the copy inside ArcGIS Enterprise is not redistributable; the Developer Edition
is licensed to the customer who downloads it, not to this project. Its configuration format is not published as a
specification. What is public is what the builder does, on doc.arcgis.com and developers.arcgis.com, and what is
observable is the JSON a `Web Experience` item carries. That is the position ADR-288 and ADR-320 were in, and it is
answered the same way: read real items, write a specification in our own words, build from it, test against the real
client.

## 2. Alternatives considered

### Alternative A — Our own runtime and builder; the format is the item's JSON *(chosen, by owner decision)*

**Argument for.** An experience made in Portal and moved here opens here, and one made here opens in Portal's Experience
Builder. The analyst's path is Portal's: Content, Create app, a builder in the browser, Save, Publish. No install.

**Argument against.** The format is large and Esri moves it with every release (`exbVersion` 1.3 to 1.17 in the items
read, §4). Seventy widgets, five layout kinds, three screen sizes, pages, views, sections, dialogs, a header and footer,
themes, and a message-and-action system between widgets. Every widget drawn here is a reimplementation that will differ
from Esri's in details a user sees.

### Alternative B — Host the Developer Edition and open it from Studio

**Argument for.** Esri's own builder, every widget. The server-side work is done (ADR-321).

**Argument against.** The customer still installs Node and the Developer Edition, and the experience it publishes is not
an item here (ADR-321 §5.4). The owner did not choose it.

### Alternative C — A simple app builder of our own, no compatibility

**Argument for.** Smallest; its format is ours to keep stable.

**Argument against.** An organisation's existing experiences do not open, and the format is one nobody else reads. The
owner did not choose it.

## 3. Counterarguments to the preferred option

- **"Seventy widgets is the same objection ADR-321 accepted a month ago."** It is, and the answer is a subset rather
  than a rebuttal: §5.4 starts with the widgets real templates use most, draws the rest as a named box, and keeps their
  configuration untouched so that a save here does not damage what Portal made. A partial runtime that says what it does
  not draw is honest; one that drops what it does not understand is not.
- **"A builder that can write the format can write it wrong, and Portal will open it wrong."** Yes. Condition 3 is that
  Portal's Experience Builder opens what Studio saved, measured on the QA portal, before this ADR leaves `WITH
  CONDITIONS`.
- **"This is Tier 1 work on someone else's format."** It is, as ADR-320 was. Nothing of Esri's is shipped: the
  templates are read as data, as the Dashboards items were; the builder's JavaScript is not read (§5.8).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A Web Experience's draft is the item resource `config/config.json`; until it is published the item's data is `{"__not_publish": true}` | Nine `Web Experience` items, eight with `status: Draft` in `typeKeywords`, each with `config/config.json` among its resources and `__not_publish` as the only data key | ArcGIS Enterprise 2025.2 QA portal, read 2026-12-16 |
| Publishing writes the configuration as the item's data and marks the item | The one published item's data has the full configuration (`pages`, `layouts`, `widgets`, `dataSources` …) and its keywords carry `status: Published` and `publishVersion:1.10.0` | Same |
| A configuration's top-level keys | `pages`, `layouts`, `exbVersion`, `mainSizeMode`, `theme`, `forBuilderAttributes`, `template`, `widgets`, `widgetsManifest`, `views`, `sections`, `dialogs`, `messageConfigs` in all 70 templates; `pageStructure`, `header`, `footer`, `dataSources`, `screenGroups`, `screens` in some | Developer Edition 1.17 app templates; the two QA items |
| Layout kinds by frequency | `FIXED` 2,328, `ROW` 1,047, `COLUMN` 688, `FLOW` 107, `GRID` 57, `FLEX_ROW` 12, `ACCORDION` 6 | Same 70 templates |
| Widgets by frequency | text 1,484; row 1,047; column 673; image 664; fixed 346; button 343; card 189; divider 129; map 67; chart 57; sidebar 47; bookmark, share 40; navigator 40; menu 39; table, list 27; grid 21; controller 18; search 13; legend 13; filter 12; map-layers 12 … | Same |
| A FIXED layout places by percentages; ROW by a 12-column span; COLUMN stacks | `bbox` with `left/right/top/bottom/width/height` as `%` in FIXED; `{"left":0,"width":9,"height":"400px"}` in a ROW; `width`/`height` in px in a COLUMN | QA item `accd12d4…` (template *monitor*, 1.15.0) |
| A page keeps one layout per screen size | `"layout": {"LARGE": "layout_0", "MEDIUM": "layout_51", "SMALL": "layout_73"}` | Same |
| A map's data source names a portal item | `{"type":"WEB_MAP","itemId":"2b48…","portalUrl":"https://…/portal"}`; a layer inside it is addressed as `dataSource_1-<layer id>` | Same |

## 5. Decision

Studio runs and builds `Web Experience` items. The format is the item's JSON as ArcGIS writes it; the specification is
written in our own words in [web-experience-format.md](../research/web-experience-format.md) from the items and templates
read in §4, and grows as each widget is built.

1. **Storage is Portal's.** *(Owner's, by choosing the format.)* The builder saves the draft to the item resource
   `config/config.json`. Publish writes the same configuration as the item's data and sets `status: Published` and
   `publishVersion:<v>` in `typeKeywords`; an unpublished item's data is `{"__not_publish": true}`. A new item is
   created by New item › *Experience* with that data and the type keywords ArcGIS gives one (§4); the builder's first
   Save adds the draft resource and later ones replace it. Publish saves the draft, writes it as the item's data, and
   replaces only the `status:` and `publishVersion:` keywords, keeping every other one *(INFERRED (k))*.
2. **The runtime is at `/studio/experience.html?id=<item>`** *(INFERRED (a))* and draws the published configuration;
   with `draft=true`, to someone who may edit the item, it draws the draft. Sharing is the item's (ADR-264).
3. **The builder is the same page in edit mode** *(INFERRED (b))*, as the dashboard designer is
   ([ADR-354](ADR-354-the-dashboard-designer-takes-arcgis-dashboards-shape.md)): a widget panel, the page, and the
   selected widget's settings. A widget is dragged in and moved by dragging; in a `FIXED` layout it is resized by its
   corners and edges; in a `ROW` by its span. The owner's words on the dashboard designer the same day — *"ben kartları
   drag drop yapmak, resize etmek istiyorum. o + işi mantıklı değil"* — are taken as applying here too *(INFERRED (c))*.
   **The first version is narrower, and says so:** it edited the `LARGE` layout only — medium screens and phones are
   §5.14 since 2026-12-16 — and places, moves and resizes only
   on a `FIXED` layout — a widget in a `ROW` or `COLUMN` is chosen and set but not dragged, and a `ROW`'s span is not
   yet changed by the builder (§8). Pages and windows are §5.13. A widget added by a click goes to the first place on the page it overlaps nothing
   *(INFERRED (j))*; one dragged in goes where it is dropped. Keys do what the pointer does: arrows move by 1% (Shift,
   5%), Ctrl and an arrow resize, Delete removes. A new widget's name and first text are written in the author's
   language, as Portal's builder writes them *(INFERRED (i))*. Where the Embed widget keeps its address was not observed
   in any item or template; the builder writes it as `staticUrl` *(INFERRED (h))*, and condition 3 is where that is
   found right or wrong.
4. **Widgets, first set** *(INFERRED (d), from the recommendation the owner answered under; chosen by the frequencies in
   §4 and by what an analyst builds first)*: layouts **fixed, row, column, sidebar**; **text, image, button, divider,
   embed**; **map, legend, layer list, bookmark, search**; **table, list, chart**; and, added on 2026-12-16, **filter** (§5.11), **select** (§5.12) and **menu** (§5.13); and on 2026-12-17 **sections, views and the navigator** (§5.15), **card** and **share** (§5.16), the **widget controller** (§5.17) the **basemap gallery** (§5.18), **coordinates** (§5.19) and **feature info** (§5.20); and on 2026-12-18 **Survey123** (§5.34). Every other widget is drawn as a
   named, outlined box saying it is not drawn here yet, and its configuration is kept as it came — read, never rewritten
   — so that Studio's save does not lose what Portal made.
5. **Screen sizes.** The runtime picks `LARGE`, `MEDIUM` or `SMALL` by the window's width and falls back to `LARGE` where
   a page has no layout for the size *(INFERRED (e); the widths are measured from Portal before condition 2)*. A phone
   with no layout of its own is the exception: a `FIXED` layout is read one widget under another, each the full width,
   rather than shrunk to the phone's width until nothing in it can be read *(INFERRED (g); measured 2026-12-16 on the
   fixture, where the shrunk layout put a legend in a 120 px column)*. The order cuts the page into columns where a gap
   runs from top to bottom and into rows where none does, so a column is read to its end before the next: first written
   as *by top edge, then left*, which put a side column's filter and Select between a map and the table under it, 570 px
   from the rows they changed (second ux review, 2026-12-16). A widget holding text or a control is as tall as what it
   holds; any other keeps its height.
6. **Data.** The map, table, list and chart are drawn by the dashboard runtime ([ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)), from a dashboard written in memory of
   the experience's widgets, each keeping its id; the legend, layer list, bookmarks and search are that map's own panels.
   One copy of that code, not a second. A `WEB_MAP` data source opens through Studio's map code; a layer in it is addressed by
   `<dataSource>-<layer id>` as §4 shows. A data source whose `portalUrl` is another portal is read from this one by item
   id *(INFERRED (f): an experience moved here usually brought its maps with it)*.
7. **ADR-321 stands.** The Developer Edition remains the road to every widget this runtime does not draw.
8. **Clean room.** The templates and items are read as data. The builder's and widgets' JavaScript — in Portal and in
   the Developer Edition — is not read, and no template is shipped.
9. **The app launcher's *Experience Builder* opens this builder** instead of the deployment page, and
   [ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) §5.1 is amended with it: it opens `/studio/experiences`, a
   third gallery beside Forms and Dashboards (*My experiences*, *Shared with me*, *New experience*), whose cards open the
   runtime and the builder. New item has an *Experience* tile, and an experience's item page has *Open experience* and,
   for someone who may edit it, *Edit experience*. The deployment page (ADR-321) is reached from `docs/deployment.md`
   §9; ~~the builder does not link to it yet (§8)~~ *(it does since 2026-12-23, §5.35 step 48: from a widget drawn as a
   box, to someone who may change the experience)*.
10. **Choosing in one widget changes another.** *(Added 2026-12-16.)* A table, list or chart's selection is written as
    the format writes it — one `DATA_RECORDS_SELECTION_CHANGE` message of that widget in `messageConfigs`, with one
    action per target (format §6) — and the runtime reads it into the dashboard runtime's own `selectionChanged` events,
    so the zoom, pan, flash and filter are ADR-320's, not a second copy. The builder offers it in the widget's settings
    under *When something is chosen in it*: for each map, *stays where it is*, *zooms to it*, *pans to it* or *flashes
    it*, and *shows only what is chosen*; for each other table, list or chart, *filters it* *(INFERRED (l): one choice of
    movement per map, because Portal's builder lets an author add several and the runtime can do only one at a time)*.
    Actions of other names in the same message — Portal's *show on map*, a sidebar's open and toggle — are kept as they
    came and not offered. **What is not done:** ~~a map's own selection (clicking a feature) as a message~~ *(built
    2026-12-22, §5.35 step 6, for its actions on maps)*, `BUTTON_CLICK`
    and `VIEW_CHANGE` messages, a filter's own SQL on the action (`sqlExprObj` is written `null`), and Portal's implicit
    behaviour, if it has one, when an experience has no message at all — Studio's runtime then does nothing
    *(INFERRED (m): only what the configuration says; nothing in the nine QA items or the templates shows the implicit
    case either way)*.
11. **Filter widget.** *(Added 2026-12-16.)* Drawn as a switch for each filter (`triggerType: TOGGLE`, the default);
    a filter that is on narrows every map layer, table, list and chart reading its layer, through the dashboard runtime's
    filter actions, as a selection does (§5.10) — the filter becomes a source of the runtime that nothing draws. Filters
    on one layer join as the widget's `logicalOperator` says. The builder adds the widget and its filters: a name, a
    layer, one condition on one text or number field (*is equal to*, *is not*, *contains the text*; *is at least*, *is at
    most*), and whether it is on when the experience opens. **The filter item's shape is INFERRED (n):** no item or
    template read had one (format §5.3), so the builder writes the public API reference's SQL expression, and Portal's
    builder reading Studio's filter is condition 3's to measure. *(The shape is no longer inferred: the survey of
    2026-12-21 has 21,723 filters, read in §5.35 step 11.)* **Not done:** ~~a filter the reader fills in (a value asked
    when it is turned on), dates~~ *(built in §5.35 step 11, in the runtime)*, ~~more than one clause from Studio's
    builder~~ *(step 102)*, ~~the other trigger types and arrangements (drawn as switches)~~ *(buttons and side by side built in step
    11; `POPPER` since step 23)*, and a filter on a layer that no widget on the page reads, which filters nothing.
12. **Select widget.** *(Added 2026-12-16.)* Drawn beside the map it follows, with its layers and how many features of
    each are selected: *Select by rectangle* draws on the map, *Select what is in view* selects what the map shows —
    the way without a drag (WCAG 2.5.7) — and *Clear selection* lets go. The selection is outlined on the map and shared
    with every table and list reading the same layer, which shows the rows as selected, as Experience Builder shares a
    selection across the widgets of one data source. It does **not** do what its own selection does (§5.10): a table
    set to zoom to its selection zoomed the map after every Select, so *Select what is in view* pressed twice selected 14
    and then 11 (second ux review). A row picked in the table still does. It narrows nothing
    by itself. Every layer of the map is selectable while `mapInfo` is empty *(INFERRED (o); format §5.4)*. **Not done:**
    ~~selecting by attributes~~ *(§5.35 step 26)*, ~~by another layer's shapes (`spatialSelection`)~~ *(§5.35 step 24)*, ~~shapes other than the rectangle, and
    features the map has not drawn — the selection is of what the map holds, not a query of the whole layer~~ — the
    other shapes, the layers `mapInfo` names, and a query of the whole layer were built in §5.35 step 8.
13. **Pages, windows and the menu.** *(Added 2026-12-16.)* The builder lists the pages and the windows under Insert, and
    edits one at a time: a page as before, a window at its own size in the middle of the canvas. *Add a page* and *Add a
    window* make one with its own empty `FIXED` layout (format §3, §3.1); with nothing chosen, Settings is the page's —
    its name, whether it is the one the experience opens on, whether a menu lists it, Remove — or the window's — its
    name, width and height, whether it opens with the experience, whether it covers the page, Remove. A page or a window
    removed takes its widgets with it; a link to it is left, and the reader's page draws it as no link. A button opens a
    web address, a page or a window. The reader's page opens a window as a dialog — modal when it covers the page, beside
    what opened it when it is anchored — closed by ×, Escape or, when it says so, a click outside it, the focus going back
    to what opened it; the first window that opens with the experience opens once a visit. The Menu widget lists the
    pages a menu lists, the one shown marked current. Two shapes are Studio's own: the menu's `type` *(INFERRED (p): every
    menu is drawn as a row of links; the one template menu was a drawer)* and a window's `label` *(INFERRED (q): no window
    read had a name)*. **Not done:** ~~views and sections~~ *(§5.15)*, ~~a page in a folder of `pageStructure`~~ *(built 2026-12-23, §5.35 step 41)*, ~~anchoring a window from the
    builder, a window's position other than the middle~~ *(built 2026-12-23, §5.35 step 42)*, ~~its `MEDIUM` and `SMALL` sizes~~ *(built 2026-12-21, §5.35 step 18)*, ~~*confirm before closing*~~ *(built 2026-12-23, §5.35 step 42)*, ~~and an
    image~~ *(an image opens one through its link, as a button does)* or text that opens a window.
14. **Medium screens and phones.** *(Added 2026-12-16.)* The builder's bar chooses the size edited — *Large*, *Medium*,
    *Phone* — and the canvas takes that width (820 and 390 px). A size with no layout of its own shows the one it follows,
    as the reader's page would (a phone's read top to bottom, §5.5), and its widgets can be chosen and set but not moved;
    the page's settings say so and offer *Give this size its own layout*, which copies the layout it follows into the
    page's `layout[<size>]`, the same widgets where they were. From then on the size is placed on its own: a move there
    moves nothing at another size, and a widget added there is placed only there *(INFERRED (r): Portal's builder was not
    watched doing either)*. *Follow the larger layout again* removes the size's layout and every widget placed only in
    it. Removing a widget removes it at every size. **Not done:** ~~a layout of its own for a widget that holds others (a
    row, a column, a sidebar, which keep their large layout at every size)~~ *(built 2026-12-22, §5.35 step 17)*, ~~a window's sizes~~ *(its width and height, step 18)*, and ~~putting back at one
    size a widget removed there only — the builder has no *remove at this size*~~ *(built 2026-12-22, §5.35 step 16)*.
15. **Sections, views and the navigator.** *(Added 2026-12-17, the first of the widgets the owner asked for that night:
    *"eksik bileşenleri de koymaya başla"*, in the order of how many templates use them — format §5.) A section is a
    place on a page that shows one of its views, each a layout of its own (format §3.2). The reader's page draws every
    view of it once and shows one, so a map or a selection in a view keeps its state when the reader comes back; arrows
    at its sides and dots along its bottom change the view when the section says so, round from the last to the first,
    and so do a **Navigator** — a button for each view, or Previous and Next with where the section is (format §5.6) — and
    a link to a view, which is an address (`#page=…&view=…`) so that it is a link and not a script. Every change is
    announced (WCAG 4.1.3). Sections and views carry no name in any template; Studio writes `label` on both and names one
    without it by its place *(INFERRED (s))*. A navigator shows its section's views in order; one that lists fewer
    under a `type` other than `AUTO` shows those *(INFERRED (t): every observed one is `AUTO`)*. In the builder a
    section is chosen, moved, resized, stacked and removed as a widget is, though it is not one: its settings list its
    views, each opened to edit what is in it — the canvas shows that view alone at the section's size, as a window is
    edited — and *Add a view* adds one; removing a section removes its views and what was in them, and a section no
    layout places any more goes the same way. A button may open a view of a section on its page. **Not done:**
    ~~`transition` and `autoPlay` (a view that changes by itself needs a pause the format does not carry, WCAG 2.2.2), a
    view's own `MEDIUM` and `SMALL` layouts in the builder (the reader's page uses them when they exist), a view's
    background image, and a navigator's icons~~ *(built 2026-12-23, §5.35 step 43: the pause is the reader page's own)*
    ~~and `variant` styles~~ *(built 2026-12-24, §5.35 step 65)*.
16. **Card and Share, and what a widget holds.** *(Added 2026-12-17.)* A **Card** (format §5.7) is a frame with a layout
    of its own; when its pointed-at state is on, a second layout replaces the first while it is pointed at **or has the
    focus**, so a keyboard reaches what a pointer does. Its link — a page, a view, a window, an address — makes the whole
    card one link, unless the card holds a control or a link of its own, which a link cannot hold: then the link is kept
    in the configuration and not drawn. **Share** (format §5.8) copies the reader's address (into a box to copy by hand
    where the browser refuses), writes an email, opens the four sites' public share addresses in a new tab, and gives a
    QR code — drawn by the encoder the console already vendors — and an embed code, each in a small window when the
    tools are in a row, since a row is a strip; behind one Share button they open inside its window. Brand icons are
    not drawn: every tool is named in words. A new Share widget offers the link, email and a QR code, with the social
    sites and the embed code off until the author turns them on *(INFERRED (u): the templates' own defaults differ
    from widget to widget, and sending a reader to a third party is the author's choice)*. **What a widget holds** is
    edited on its own: a card's two faces, a sidebar's two panes, and a fixed, row or column layout widget's contents
    open alone on the canvas at the widget's size, as a window and a view are, and widgets added go into them — which is
    how an experience made in Portal, with its widgets inside such layouts, becomes editable here. A new card's
    pointed-at layout starts empty: a copy would put the same widgets in two layouts. **Not done:** ~~a card's background
    image~~ *(built 2026-12-23, §5.35 step 46)*, its `itemStyle` presets, ~~and its transition~~ *(built 2026-12-23,
    §5.35 step 46)*; ~~Share's `hideLabel`, colours and sizes~~ *(built 2026-12-24, §5.35 step 66)*; ~~moving a widget inside a
    row or a column (adding and removing work)~~ *(built 2026-12-21, §5.35 step 1)*.
17. **The Widget Controller.** *(Added 2026-12-17.)* A **Widget Controller** (format §5.9) is a row of buttons, or a
    column of them, each opening one widget — a legend, a layer list, a search, whatever the author put in it — in a
    panel beside the row. The panel is a non-modal window: the reader can go on using the map while a legend is open.
    Each button is named for its widget and says whether its panel is open (`aria-expanded`); the panel has its
    widget's name, a close button that the focus goes to when it opens, and Escape, which closes it and gives the
    focus back to its button. One panel at a time unless the controller says `onlyOpenOne: false`, and those named in
    `openStarts` open with the page. The widgets in it are listed in the controller's own layout, so their order is
    the buttons' order, and in the builder that list is edited as a card's faces are (§5.16): alone on the canvas,
    with widgets added from the panel. A panel is as large as `behavior.size` says for its widget and, where it says
    nothing, 320 × 420 pixels *(INFERRED (v): 16 of the 18 controllers in the templates carry an empty `size`, and
    what Portal then uses was not measured)*. Its buttons show the widget's name in words when
    `appearance.card.showLabel` is on and otherwise carry it as the button's accessible name, with the icon alone
    seen. **Not done:** ~~a panel dragged~~ ~~or resized~~ by the reader *(dragged since §5.35 step 67)*, ~~`displayType` other than `STACK` (every one
    observed is), `alignment`,~~ `arrangement`, ~~`overflownStyle`~~ *(built 2026-12-23, §5.35 step 44; `arrangement`
    only as far as a fixed one's panel is not resized)* ~~and `appearance.space`, and the widget icons the
    templates carry — a widget's icon is drawn from Studio's own set by its kind~~ *(step 67: the space apart, and a
    widget's own icon before the one drawn for its kind)*.
18. **The Basemap Gallery.** *(Added 2026-12-17.)* A **Basemap Gallery** (format §5.10) follows a map as a legend
    does and lists the basemaps the reader may put under it: the organisation's basemap gallery — the group the
    portal's settings name (ADR-184), read as Map Viewer and the dashboard runtime read it — then OpenStreetMap and
    no basemap. It is the dashboard runtime's own basemap panel, so a basemap chosen in either looks and behaves the
    same. A new one is written as `basemapsType: ORGANIZATION`, as Portal's are. **Not done:** ~~`CUSTOM`, a list of
    basemaps the author picks, which is kept as it came and drawn as the organisation's gallery; and thumbnails.~~
    *(Both done in §5.35 step 39; a basemap the list names from another portal is passed over and counted.)*
19. **Coordinates.** *(Added 2026-12-17.)* **Coordinates** (format §5.11) follows a map and shows where the pointer is
    over it and, when no pointer is, the map's centre — so a reader who pans with the keyboard has a position too, and
    the line says which of the two it is. It is not announced as it changes: a pointer moves too often for a live
    region. The systems are those of its list that Studio draws — WGS 84 in degrees with a hemisphere, Web Mercator
    in metres — with a choice between them where there are two, and latitude and longitude where the list names
    neither or is empty *(INFERRED (w): both templates list Web Mercator alone; a reader is likelier to want degrees,
    and a new widget Studio writes lists nothing, since Portal's entries carry a WKT Studio would have to make up)*.
    **Not done:** ~~other systems (a system Studio does not draw is passed over), elevation, `displayUnit`, and the
    click-to-pin mode~~ *(done in §5.35 step 40, but for elevation, which ArcGIS shows on a web scene only — and is shown on one since step 83)*.
20. **Feature Info.** *(Added 2026-12-17.)* **Feature Info** (format §5.12) shows the records of one layer one at a
    time, with Previous and Next and where it is among them; it is the dashboard runtime's details widget, so it looks
    and reads as that does (ADR-320). A row picked in a table or a list reading the same layer narrows it to that row,
    and letting the row go gives them all back; a Select widget's selection on the layer does the same *(INFERRED (x):
    in Portal a selection belongs to the data source and every widget using it shows it — read from what the widget
    is for, not measured; Studio writes it as the filter a dashboard's table puts on its details, which makes such a
    table's rows pickable even where the experience names no action)*. `title` shows the layer's name and the
    record's display value above it, and `noDataMessage` replaces *No data.* A Feature Info following a map alone,
    with no layer of its own, is drawn as its box. **Not done:** ~~the web map's pop-up — its field list, expressions,
    media and attachments (`styleType: usePopupDefined`) — for which every field is listed instead~~ *(built
    2026-12-22, §5.35 step 6)*; `lastEditInfo`;
    `limitGraphics`; its style.
21. **Grid, flow row and accordion.** *(Added 2026-12-17.)* The three layouts an imported experience most often
    holds that Studio did not draw (format §4.1–4.3). A **grid** is a tree: its splits share their place by the
    per cent each part carries, `splitSize` apart in `splitColor`, and its tabs are a tab list — arrow keys, Home
    and End, as the ARIA tabs pattern has it — over one panel at a time, opening on `activeTab` and keeping the
    reader's choice through a redraw *(INFERRED (y): `gridType` 0 is side by side and 1 is one above the other —
    measured from shares, not stated anywhere read)*. A place with no widget (`isPending`) is drawn empty, and says
    *Empty* only to the author. A **flow row** wraps its elements left to right at their size, stretched, or square
    by `aspectRatio`. An **accordion** gives each widget a heading — a button inside an `h3`, with `aria-expanded`
    and a labelled region — opens the widgets of `expandedItems`, one at a time under `singleMode`, and offers
    *Expand all* under `showToggleAll` *(INFERRED (z): an accordion whose `expandedItems` is absent opens with
    every panel closed — 79 of the 146 carry none, and the alternative, all open, would make `singleMode` mean
    nothing at first sight)*. While designing, every panel is open so each widget can be chosen.
    In the builder, what each holds is edited on its own, as a row's is (§5.16): its widgets are chosen and
    their settings changed, and a widget removed from a grid leaves its place empty, as the format keeps one, so
    the other parts keep their shares. **Not done:** ~~adding a widget into any of the three — where it would go is
    not decided, and the builder says so rather than placing it where the reader would not find it~~ *(built
    2026-12-21, §5.35 step 1)*; ~~dragging a
    split (`resizable`)~~ *(built 2026-12-23, §5.35 step 45)*; a grid's `style`, `expandable` and `paddingColor`;
    ~~an accordion's header colours, icons and widget icons~~ *(built 2026-12-23, §5.35 step 45, except the header's
    own icons)*; ~~the `FLOW` layout, still drawn stacked~~ *(built 2026-12-23, §5.35 step 45)*.
22. **Measurement.** *(Added 2026-12-17.)* **Measurement** (format §5.13) follows a map and is the dashboard
    runtime's measure panel (ADR-320), which an experience now configures: distance, area or both, each in the unit
    the widget names — `metric` and `imperial` choose the smaller or larger unit by the size measured — and the
    reader can change the unit, the last result said again in it. A widget switching both off offers both, as one
    offering nothing would be a box; the builder keeps one of the two on. Measuring needs no pointer: while a
    measurement is on, the map's centre is marked, the map is panned with the arrow keys, and Enter on the map adds
    its centre and Shift+Enter finishes — *Add a point at the map's centre* and *Finish* do the same from the
    panel (WCAG 2.1.1). **Not done:** ~~`arrangement` (both are drawn as the panel), snapping,~~ *(built 2026-12-24,
    §5.35 step 80)* and units the survey did not show (a unit Studio does not know starts as metric).
23. **Query.** *(Added 2026-12-17.)* **Query** (format §5.14), read from 104 widgets of the public survey — none of the
    templates or QA items had one, which is why it waited. Each query asks what its clauses ask: a text, one of the
    layer's own values, several, a predefined list, or a range of numbers or days, each labelled by the author's
    words and described by the author's hint. Apply runs the clauses it always carries with those answered — a
    clause left blank is left out, so a query asking three things runs with the one the reader gave — and lists what
    matches a page at a time (`defaultPageSize`, else 25), titled by `resultTitleExpression`, with up to three of its
    display fields, outlined on every map drawn here that shows the layer; choosing a result zooms to it and
    flashes it. Text is compared without case unless the clause says `caseSensitive`. More than one query is a list
    to choose from first, and *All queries* returns to it. A set's asking clauses are read as the query's own
    *(INFERRED (aa): how a set joins inside itself is not kept; 18 of 468 parts are sets)*. The builder keeps a
    query as it came and says so. **Not done:** ~~writing or editing a query in the builder~~ *(built 2026-12-21, §5.35
    step 1, one asking clause a query)*; ~~the spatial filter
    (`useSpatialFilter`, buffers, drawing)~~ *(built in §5.35 step 10, apart from `spatialRelationUseDataSources`)*;
    ~~`cascade` between asking clauses~~ *(step 25)*; ~~sort options~~ *(step 10)*; ~~the result's own data
    source (`outputDataSourceId`), so other widgets cannot act on a query's results~~ *(§5.35 step 51)*; ~~`arrangeType` `INLINE`~~
    *(step 27)*; and ~~the date-and-time editor, read as days~~ *(step 25)*.
24. **Print.** *(Added 2026-12-17.)* **Print** (format §5.15) follows a map and asks for a title, a layout and a file
    format; Print sends what the map shows — its extent, the layers switched on, each with the condition it is drawn
    with (its own definition and any filter on it), and the basemap in use — to this server's print service
    (`Utilities/PrintingTools`, ADR-265) as the `Web_Map_as_JSON` of ArcGIS's Export Web Map task, and lists each
    file as a link, newest first. The layouts are the widget's own templates where it lists them and the server
    composes them, else the server's nine; the formats are those the widget allows of the four the server writes.
    The server's layouts are said in the reader's language; an author's template keeps its name. The print service
    is always this server's *(INFERRED (bb): a widget's `useUtility` names a portal utility, and the experience has
    no other print service to reach; a new widget names none)*. The builder sets the title, the layout the reader
    starts on — written as the widget's templates with that one first, as Portal lists them — the formats offered
    and the one it starts on. Each print's link carries the time it was made, and the list can be cleared.
    **Not done:** ~~the template's own options (author, copyright, legend, scale bar units, north arrow, output
    spatial reference, DPI and size per print), `printExtentType` other than the current extent~~ *(built in §5.35 step
    12, apart from the north arrow; that since step 32)*, ~~the preview and `modeType`~~ *(step 99)*, and a basemap from outside this server, which the
    print service leaves out with a note.
25. **Draw.** *(Added 2026-12-17.)* **Draw** (format §5.16) follows a map and offers a button for each shape it
    lists that Studio draws — point, line, polygon, rectangle, circle, in that order, and all five when it lists
    none of them. A line and a polygon are drawn point by point, a rectangle and a circle by dragging; without a
    pointer, as Measurement's, the map's centre is marked and Enter on the map adds it — Shift+Enter finishes a line
    or a polygon, and a rectangle or a circle takes two Enters, corner to corner or centre to edge — and Escape
    cancels what is being drawn, or lets the shape go when nothing is begun. Each point added by key is said, a
    point on the last one is refused, and a line or an area with no size is not drawn. Undo takes back the last
    point while a line or an area is being drawn, and otherwise the last drawing; Clear takes all of them, and the
    count is said after each. With `measurementsInfo.enableMeasurements`, each drawing's length or area is said in metric units. A shape
    stays chosen after a drawing in `continuous` mode — the only one the survey showed — and in any other mode lets
    go after one *(INFERRED (cc))*. The drawings are the reader's, for that visit: nothing is saved, and a print
    does not carry them. The builder chooses the shapes (one is always kept), the mode and whether measurements are
    said. **Not done:** ~~`text`, symbols and colours,~~ ~~editing a drawing once made~~ *(built 2026-12-22, §5.35 step
    29; this line was left unstruck until 2026-12-24)*, ~~the measurement labels on the map
    and their decimal places,~~ ~~snapping and the other `drawOptions`~~ *(step 29)*, ~~`arrangement` `Toolbar`, redo, freehand,~~ ~~and
    3D~~ *(Draw draws on a scene since §5.35 step 93)*. *(Struck 2026-12-22: §5.35 step 13 draws text, a colour, freehand, Redo, the labels with their units and
    decimals, and the Toolbar.)* In Arabic an area's unit stays the symbol (`km²`) where a length's is translated, as in Measurement.
26. **Near Me.** *(Added 2026-12-17.)* **Near Me** (format §5.17) follows a map and searches the layers it names for
    the map's data source from a location — a point chosen on the map, or the map's centre — within a distance the
    reader can change, or, where the widget says `searchByActiveMapArea`, in the map's area. Each layer lists what it
    found in a section of its own with its count, nearest first with how far each is; `closest` keeps only the
    nearest. The area searched, the location and what was found are drawn on the map in the layer's colour, and
    choosing a result zooms to it. The location is sent in the layer's own spatial reference, as the server does not
    reproject a geometry it is given; the distance is the server's (`distance`, `units`) and the one shown is
    measured on the sphere. A distance with no unit named is in kilometres *(INFERRED (dd): 80 of 126 searches name
    none, and Portal's default follows the organisation's units, which Studio does not keep)*. While a point is being
    chosen, a click on the map is not also a request for its popup — and the same now holds while Measurement or
    Draw is in use; without a pointer, Enter on the map searches from its centre and Escape stops choosing. A
    distance of nothing, or past half the earth, is refused at its field, in the reader and in the builder. A layer
    that cannot be searched says so in its own section and in the status, beside what the others found, and the
    status counts each analysis by itself, since one feature can answer two. The builder sets the heading, the
    prompt, the text said when nothing is found, the distance and its unit, whether the reader may change it, whether
    the map's area can be searched, and the analyses — a row each, `proximity` or `closest`, added and removed one at
    a time, so a layer searched twice keeps both. **Not done:** ~~an address typed in to search from~~, ~~the reader's own
    location~~, ~~a line or an area drawn as the location~~, ~~the display field and highlight colour in the builder~~,
    ~~grouping and sorting by a field~~, ~~the feature's details or popup in the list, directions, exporting~~, ~~saving the
    features~~, ~~the author's text styles~~, and `includeFeaturesOutsideMapArea`. *(The three struck first were built on
    2026-12-22 as §5.35 step 15; the reader's location, the details, directions and exporting in step 33; saving the
    features is step 50's Save to My content; the builder's display field and colour and the text styles in step 64.
    `includeFeaturesOutsideMapArea` stays: true in 16 of the 1,411 searches of the survey of 2026-12-24, and Esri's
    page for the widget, read the same day, names no setting it could be — its nearest, "Find results within search
    area", is a different switch — so what it would leave out is not known, and a guess would drop results a reader
    was owed.)*
27. **Swipe.** *(Added 2026-12-17.)* **Swipe** (format §5.18) follows a map and draws the layers it names left of a
    divider only on the left, and those it names right of it only on the right; the others are drawn whole. Each is
    clipped as it is drawn — a canvas clip, or a scissor for a layer drawn with WebGL — so nothing is drawn twice. The
    divider is dragged by its handle on the map, and the slider in the panel moves it without dragging (WCAG 2.5.7)
    and says where it is, in the reader's language; a button turns the swipe off and on. The handle sits a third of
    the way down, clear of a location marked in the map's middle. Left and right are the map's: a map is not mirrored
    in Arabic, so neither is the slider nor the two lists beside it *(INFERRED (ee))*. The divider's and handle's colours are the author's where
    they are a colour or a theme variable. The builder puts each layer of the map on the left, the right or neither,
    and sets where the divider starts and whether the swipe is on when the page opens. **Not done:** ~~a swipe between
    two maps (`SWIPE_BETWEEN_WEBMAPS_OR_WEBSCENES`, 1 in 29) and the scroll mode, which are said rather than drawn;
    a vertical divider; and turning layers off from the panel (`isAllowDeactivateLayers`).~~ *(All four done in §5.35
    step 36.)*
28. **My Location.** *(Added 2026-12-17.)* **My Location** (format §5.19) follows a map. Its button asks the browser
    where the reader is, marks it with a circle as wide as the browser says it is accurate, goes there at the
    widget's scale; pressed again, it takes the mark away. How accurate it is is written beside the status and kept
    current, not announced with every fix. Where the widget follows the reader, the mark moves as they do and the map
    with it; a fix that is late or lost for a moment does not stop it, only a refusal does. A reader who moves the map
    is looking elsewhere: following pauses, says so, and *Follow me again* goes back. Where the reader refuses, the
    status says how to allow it;
    a page that is not secure, or a browser with no location, is said too. The location stays in the browser — it is
    not sent to the server — and nothing is kept. Where the widget says so, it asks on opening, as the author chose.
    The builder sets the scale, following, the accuracy circle and asking on opening. **Not done:** ~~the compass
    heading, the track kept while following (`watchLocationSettings`), `highlightLocation`'s features near the
    reader,~~ and the toolbar arrangement. *(Compass and track done in §5.35 step 35. `highlightLocation` is not
    features near the reader: it is whether the location is marked, and `highlightInfo` — the mark's colour, compass
    and accuracy circle — goes with it in the configuration; the sentence read the name and not the settings beside
    it. *(INFERRED (bbbbb))*)*
29. **Coordinate Conversion.** *(Added 2026-12-18.)* **Coordinate Conversion** (format §5.20) follows a map. A place
    is typed — latitude and longitude in decimal degrees, degrees and minutes, or degrees, minutes and seconds, with
    hemisphere letters or signs; UTM; MGRS or USNG — chosen on the map, or the map's centre, and is written in each
    notation the widget shows, each with a button that copies it. A typed place is marked and gone to at the widget's
    scale. UTM is the transverse Mercator on WGS 84 by Krüger's series to the third order, as Karney (2011) sets it
    out, and MGRS and USNG name its 100 km squares by the published lettering; both are written here, as Tier 1 text
    rather than a projection library, because they are a few formulas and a lettering table and a library's types
    would reach the widget *(INFERRED (ff))*. An MGRS reference read back is the middle of the square it names. The
    status says what was read and whether the map moved, so a place read the wrong way round is heard even with the
    map out of sight. What cannot be read — two latitudes among it — is refused at the field, with the forms it reads
    beside it, and the earlier result is taken away. The builder chooses the notations
    shown, at least one, and the scale. **Not done:** ~~`address`, which needs a geocoder (the format names Esri's;
    the organisation's own, `helperServices.geocode`, would answer it, as Directions' sources are answered since
    §5.35 step 14);
    the author's own patterns (`currentPattern`) and custom notations; the polar caps, which are UPS;~~ and the point
    symbol, which is drawn as Studio's own mark. *(Address, patterns, labels and UPS done in §5.35 step 34, which
    also corrects `xy`: it is longitude and latitude, not the map's metres.)*
30. **Add Data.** *(Added 2026-12-18.)* **Add Data** (format §5.21) lets a reader add layers to the page's map for the
    visit: found by a search of this portal, given by an address, or read from a file on their computer. The ways are
    tabs. The search looks for the layer types Studio draws — feature services, GeoJSON, CSV and KML items — in the
    scopes the widget lists (My content, My groups, My organization, Public, and the author's curated searches, each
    under its own label); the three of them that need a reader are said to need one when nobody is signed in. An
    address may name a feature layer, a feature or map service (each of its feature layers, up to ten), or a GeoJSON,
    CSV, KML or GPX file, **on this server only**: the experience page may only fetch from its own origin, and an
    address elsewhere is refused at the field and says why. A file — GeoJSON, CSV with latitude and longitude columns
    (English or Turkish names, comma or semicolon, decimal point or comma), KML or GPX, up to 20 MB — is read in the
    browser and never uploaded; a CSV's rows with no location are counted and said. A layer of this server is read a
    page at a time up to 10,000 features and drawn by its own renderer, through the dashboard runtime's renderer code;
    a file in the next of six colours *(INFERRED (hh): the 10,000 and 20 MB limits)*. Each added layer is listed with
    *Zoom to* and *Remove*, its features open the map's pop-up, and nothing is saved. The widget names no map
    (`useMapWidgetIds` is absent in the survey's instances); it adds to the page's map, and with more than one map the
    reader chooses which *(INFERRED (gg))*. The builder chooses the ways (at least one), the four portal scopes (at
    least one; Living Atlas and curated searches are kept as they came), and the text shown before anything is added.
    **Not done:** Living Atlas, which is Esri's content; addresses on other servers, which the page's content policy
    forbids; ~~shapefile zips; renaming an added layer (`disableRenaming`) and exporting it (`disableExport`,
    `notAllowedExportFormat`); and `displayedItemTypeCategories`~~ *(all done in §5.35 step 38, but for export as a
    shapefile, a file geodatabase ~~or an item~~ *(step 75)*)*.
31. **Directions.** *(Added 2026-12-18.)* **Directions** (format §5.22) follows a map. A reader gives two stops or
    more — typed as a coordinate in any form Coordinate Conversion reads, typed as the name of something drawn on the
    map, or chosen on the map by a click or by Enter on it for its centre — and the route is solved by this
    organisation's route service ([ADR-322](ADR-322-a-network-analysis-service-over-a-line-layer.md)'s `NAServer`,
    found as `helperServices.route`). The experience's route utility names a role rather than a server: one of this
    server's own route layers is used as named, and any other — Esri's world route, which every surveyed utility
    names — is answered by the organisation's *(INFERRED (ii))*. The route is drawn with its stops numbered, its length
    and time said, and its steps listed; a step marks and goes to its part. The steps are asked for in English and
    each is a sentence the page translates, its street set apart so a Latin name reads whole in Arabic. A name
    matched by several things asks which; a missing or unknown stop is refused at its field. Stops are added (up to
    ten), removed and reversed; the route is cleared. Names are looked up among the features drawn on the map, not
    by a geocoder, ~~which this server does not have,~~ nor by the widget's own search sources *(INFERRED (jj))*.
    *(Corrected 2026-12-22: this server has had a GeocodeServer since 2026-11-02, ADR-326, and the portal names the
    organisation's geocoders in `helperServices.geocode`; the sentence was wrong when it was written. Since §5.35
    step 14 the widget's sources are read, and (jj) holds only for a widget that names none.)* The
    builder sets the units and says which route service the page will use, or that the organisation has none. Where
    it has none, the reader is told so. **Not done:** ~~the widget's search sources (`searchConfig`),~~ saving a route
    (`enableRouteSaving`), travel modes, ~~barriers~~ *(§5.35 steps 31 and 57)*, ~~preset stops chosen in the builder
    (they are read when the experience has them)~~ *(step 102)*, ~~and printing the directions~~ *(step 31)*. Saving
    a route and travel modes stay out, for the reasons step 31 gives.
32. **Edit.** *(Added 2026-12-18.)* **Edit** (format §5.23) follows a map and lists the layers it edits. For each,
    the experience says whether a reader may add features, change their attributes, change their shapes and delete
    them; a flag it does not write — every surveyed layer writes all of them but one — is read as adding and changing
    on and deleting off *(INFERRED (kk))*. The layer's
    own answer for the reader decides as well: a flag the server does not grant (`capabilities`,
    `allowGeometryUpdates`) is not offered, so the widget never offers what the server would refuse. A reader adds a
    feature by choosing its layer and drawing it — clicks, or Enter on the map for its centre and Shift+Enter to
    finish a line or an area — then fills in its fields and saves; or chooses a feature on the map, by a click or by
    Enter for what is under the centre, and changes its fields, drags its shape's points or moves it to the map's
    centre, saves, or deletes it after a confirmation. Saving is one `applyEdits` on the layer; the map is asked again
    afterwards. The form shows the fields the widget lists, in its order, and every field the layer lets be edited
    where it lists none — whichever `layerHonorMode` it names, as the web map's form is not read on this page
    *(INFERRED (ll); the web map's form is read since §5.35 step 9)*; never the object id, the global id, editor tracking or the shape's length and area. A field is
    typed by its kind — text, whole number, number, date, or a list for a coded domain — and a wrong value is refused
    at its field, with a range domain and a text length kept. ~~Attribute mode (`editMode: "ATTRIBUTE"`), which edits
    the records other widgets select without a map, is drawn as a box *(INFERRED (mm))* — none of the six surveyed
    uses it.~~ *(Built in §5.35 step 52.)* The builder lists the map's layers to add, and for each one its four choices. **Not done:** ~~snapping
    (`featureSnapping`, `selfSnapping`, `defaultSnapLayers`, `snapSettingMode`), related records, attachments,
    templates and their filter~~ *(§5.35 step 30; the snapping layers, step 52)*, grouped fields shown as groups — no surveyed widget has one, and an entry with
    `children` is read as its fields in its place *(INFERRED (nn))* — ~~the
    web map's form~~ *(built in §5.35 step 9)*, ~~`liveDataEditing`, `initialReshapeMode`~~ *(step 52)*, ~~and a keyboard way to move one
    point of a line or area — a shape is moved whole to the map's centre instead~~ *(step 30: Previous point, Next
    point, and Move this point to the map's centre)*.
33. **Elevation profile.** *(Added 2026-12-18.)* **Elevation profile** (format §5.24) follows a map. A reader draws
    a line — clicks, or Enter on the map for its centre and Shift+Enter to finish — and the line is sampled at two
    hundred evenly spaced points by `getSamples` on an elevation image service of this server
    ([ADR-182](ADR-182-an-image-service-can-be-an-elevation-surface.md)). The profile is drawn as a chart with the distance along
    the bottom and the elevation up the side; the chart is a slider, walked by the arrow keys, Page Up and Page Down,
    Home and End or the pointer, and the point it is on is marked on the line on the map. The widget says the line's
    length and the range of its elevation, lists the statistics the experience chooses — of the ten it names, under
    this page's own names rather than the labels in the configuration *(INFERRED (pp))* — downloads the profile as
    CSV where `allowExport` is not off, and clears it. The ground the experience names is a role rather than a server:
    an image service of this server is used as named, and any other — Esri's world elevation, which 49 of the 51
    surveyed grounds name — is answered by the organisation's own surface, the image service marked as elevation
    that a search finds *(INFERRED (oo))*. Where it has none, the reader is told so. A line partly off the surface keeps
    its whole length; the statistics are read from the stretches on it, and the widget says how much that is. Units are metric unless the
    experience names feet, yards or miles; 50 of 51 name none. The widget opens ready to draw only when the reader
    asks — `isDrawToolActive`, true in 11 of 38, is not read *(INFERRED (qq))*, as a tool that takes the map's
    clicks as soon as the page opens takes them from every other widget on it. The builder chooses the ground among
    the organisation's surfaces, and sets the units, export and axis titles. **Not done:** ~~choosing a line already
    on the map (`isSelectToolActive`, `profileSettings.layers`, `selectionModeOptions`)~~ *(done in §5.35 step 37,
    `isSelectToolActive` left unread by (qq))*, more than one ground drawn
    at once, the legend, assets (`assetSettings`), volumetric objects, `keepResultsWhenClosed`, and ~~the configuration
    of a 3D scene's map~~ *(on a scene the profile is the SDK's own, §5.35 step 83)*.
34. **The Survey123 widget (2026-12-18).** *(Added 2026-12-18, after [ADR-362](ADR-362-graticula-forms-takes-survey123s-shape.md)
    as the owner ordered.)* **Survey123** (format §5.25) shows a survey in an experience; here the survey is a Graticula
    form and the widget is a frame of the form's own page, `/forms/{id}`, addressed with the link parameters that page
    already reads (ADR-362 §5.3, §5.11). The shape was derived from the configuration of 20 Survey123 widgets in 13 of
    600 public experiences, read as data and nothing else: every one names `surveyItemId`, an empty `portalUrl`,
    `embeds: ["fullScreen", "onSubmitted"]` and `hides`; 18 say `mode: "new"` and 2 no mode; 3, in one experience,
    map two fields of a map layer to two questions (`fieldQuestionMapping`, `activeLinkData: true`, the layer in
    `layerViewInfo`); and no message action targets the widget. No widget surveyed opens a record, so the other modes
    are the survey link's own, `edit` and `view`. Esri's widget source was not read.

    The widget reads the form's id from `surveyItemId`, else from the older `selectedSurvey`; the mode, `new` where it
    names none or one the page does not know; `hides`, which become `hide=`; and the layer whose selected record it
    follows — its data source, else the map layer `layerViewInfo` names. A form with no id says so. One whose portal is
    another site's, or whose id is not an item id of this server's kind, says it is not on this server, without asking;
    any other is asked for by its `form.json`, and a 404 there says it is not on this server or not shared with the
    reader, since the server's answer does not tell the two apart *(INFERRED (tt))*. The frame is titled with the form's
    title, fills the widget's box, and is in the Tab order as any frame is; the page in it does not take the focus when
    it opens (ADR-362 §5.3).

    **New** opens an empty response. Where the widget maps fields to questions and has a layer, the record selected in
    that layer — in a table or a list reading it, or by a Select widget — is read, and each mapped field's
    value goes in as `field:<question>=<value>`; selecting another record opens the form again with its values, and
    clearing the selection opens it empty *(INFERRED (rr): a mapping fills a new response only; a record opened to change
    keeps its own answers)*. **Edit** and **View** open the selected record with `mode=edit` or `mode=view` and its
    object id; with nothing selected the widget says *Select a record in {layer} to change it here* (or *to read it
    here*), in the middle of its box under the form's title, instead of a frame. The layer must be the form's own — the published top layer, the Inbox's view of it or the layer
    it submits through — and a widget following another layer says so rather than opening an unrelated record by its
    number *(INFERRED (ss))*; the reader is told *This survey can't open records here. The app's author needs to connect it
    to the survey's own layer*, and the builder's canvas keeps the author's sentence. Where several records are selected
    the first is opened and the widget says how many there are and which it shows, by its layer's display field *(INFERRED
    (ww))*. The selection is heard from the dashboard runtime, which now says on the window when a source's selection
    changes (`graticula-selection`). A table or a list reading the layer the widget opens records of, or fills a new
    response from, lets its rows be picked even with no action of its own: the experience writes `selectable: true` on it
    for the runtime, which until now made rows pickable only in the source of an action, so that a table beside the
    widget was a list nobody could pick from.

    **What the frame and the experience say to each other.** The frame's address carries `scheme=light` or `dark`, the
    experience's own, read from the first background behind the widget that is not transparent *(INFERRED (xx): an
    experience has no scheme setting of its own to read; its background is what the reader sees)*, so a device in dark
    mode no longer draws a dark form inside a light experience (ADR-362 §5.3). When a record is sent in the frame, the
    form's page says so to this origin (`graticula-form-sent`), and every widget of the experience reading the form's
    layer is drawn again and every map asked again; the selection stays, so a record changed stays selected. Before
    another record replaces the form, the widget asks the form's page whether it holds answers the reader entered and has
    not sent; if it does, the form stays and a line above it says *You have unsent answers. Send or discard them to open
    {record}.*, with **Discard answers** and **Keep answers**. The line takes the focus when it appears, which also
    brings it into view on a phone, and is announced; Escape on it keeps the answers. Either button puts the focus in
    the form without scrolling the page. While the line is up, and after Keep, the table's selection is put back on the
    record the form shows, so the two never disagree; Discard selects the record asked for and opens it. Discard
    throws the answers away for good: the form's page deletes its saved draft of them
    (`GraticulaFormFill.discard()`, ADR-362 §5.3), which otherwise came back the next time the record was opened.
    The line says what the answers stand before: *…to open {record}*, in New *…to start a new response from {record}*,
    and for a selection cleared *You have unsent answers to {record}. Send or discard them to clear the selection.* It
    is a labelled group that takes the focus, and is not also put in the live region, which is emptied when the line
    goes. Beside Discard and Keep it offers **Send answers**, which runs the form's own Submit
    (`GraticulaFormFill.submit()`), because the line can push the form's Submit below the column's visible bottom.
    Sending the answers while the line is up says *Changes to {record} were sent. Showing {record}.* — or, with no record
    waiting, *Changes to {record} were sent.* — and then opens the record that was held back *(INFERRED (yy): "unsent"
    is an answer the person entered, not one a link filled in; a record opened to read and a form already sent hold
    none)*. A reader is never given the author's sentences: with no
    form, no layer, an unpublished form or a layer that cannot be read, the reader is told what it means for them and
    the builder's canvas keeps the author's sentence. On a dark experience the widget's own title and sentence are drawn
    light. Inside the frame, a record opened to change or read offers no *Start a new form* and no *Fill in a new form*
    on its done screen, and a new form whose Drafts button is hidden offers no *Start a new form*, which would keep a
    draft nobody could reach. *Discard this draft* stays wherever a draft was reopened: in a record it discards the
    draft and opens the record again as stored.

    **A form's page may now be framed by this origin.** Until today `/forms/{id}` refused every frame unless the
    operator named sites in `Graticula:EmbedOrigins` (ADR-362 §5.3), and then admitted only those — so a frame of it in
    this server's own experience was refused. It now says `frame-ancestors 'self'`, with the operator's sites after
    it, and `X-Frame-Options: SAMEORIGIN` where no site is named. The frame is not sandboxed: it is this server's page,
    and a sandbox without `allow-same-origin` would cut it from the reader's session and its service worker, while one
    with it is no sandbox *(INFERRED (vv): a page of this origin gains nothing by refusing a frame of its own origin,
    which can already do whatever the page can)*. It is allowed the camera, location and microphone, as the form's
    own embed code allows them.

    The builder offers **Survey123** among the data widgets. A new one opens a new response with the five parts every
    surveyed widget may hide hidden — the commonest single choice, 6 of 20 — and the fill page's offer to keep the form on
    the device, which inside an experience would offer to keep the form and not the experience; it writes `embeds` as all
    twenty do *(INFERRED (uu))*. Its settings choose the form among the forms of this server the author can see (a
    search for `type:"Form"`), with one that is not on this server kept and named as such — and the widget takes the
    form's title as its name while its name is still the one it was added with; *What it opens* (*A new response*, *The
    selected record, to change it*, *to read it*); the layer its records come from, among the layers and the tables of
    the experience's web maps (a form with no location question publishes a table); for a new response, the field of
    that layer that fills each of the form's questions (the questions outside a repeat, read from `form.json`, a note
    left out; the object id, the GlobalID and the editor-tracking fields never offered, and the fields whose type holds
    the question's answer first); and the six parts it may hide. For *Edit* and *View*, a layer that is not the form's
    own is said under the layer's select, tied to it by `aria-describedby`, with the select marked invalid. Choosing another form clears the mapping and removes
    `selectedSurvey`, which would go on naming the form before; choosing a layer clears the mapping and
    `layerViewInfo`. **Not done:** ~~`embeds` is kept and not read~~ *(read 2026-12-24, §5.35 step 82)* (the reader's full-screen button and what happens on
    submit are the form page's own); `selectedSurveyQuestionFields` and `dsType`, empty or null in every surveyed
    widget, are kept and not read; a mapping into a repeat's questions; a selection made by a map click in an
    experience, which the map widget makes only where the dashboard runtime gives its layers events; opening a record
    by its GlobalID, which `surveyUrl` writes when it has one but the selection does not carry; and a survey on another
    portal, which is said rather than framed — to a reader as *This survey is on another site and can't be shown here*,
    the remark that its settings are kept as they came only on the builder's canvas.

    **Reviews.** UX review 48 (ux-designer, 2026-12-18) returned *rework*: one critical and five majors, everything
    else minor. **Critical:** a Table or a List on the form's layer drew no pick buttons, so *Edit* and *View* could not
    be reached from the widgets an author would put beside them — repaired with `selectable` above. **Major:** *Records
    from* listed no web map table; a record sent in the frame left the experience's tables stale; picking another record
    threw away typed answers without a word; a dark device drew the form dark inside a light experience; and the builder
    took a layer that is not the form's for *Edit* without a word. Each is repaired as written above. **Minor**, all
    taken: the reader's sentences written for the author; the empty state as a bare line at the top with no name, now
    centred under the form's title and naming where to select; Turkish *Opens* read as an address (*Açılacak adres*),
    now its own sentence, *What it opens* — *Ne açılacak*; `offline` hidden by default; the mapping listing the system
    fields; the several-selected note, now *2 records are selected. Showing {record}.*; an English question on an Arabic
    form page reading "?How many trees", now `dir="auto"` on each question's label (ADR-362's page); and the language
    file's translated `content:` words written in a `<style>` element that the pages' Content-Security-Policy refuses, so
    in Turkish and Arabic they had stayed English on every page — now a constructed sheet in `document.adoptedStyleSheets`,
    which the policy does not govern, measured on the home page in Turkish and Arabic with no refusal logged. No finding
    is disputed. The first round recorded one choice — the focus did not move to the unsent-answers line, so as not to
    take the reader's place in the table — and the second round reversed it, below.

    The second round of UX review 48 (2026-12-18) found twelve of the fourteen fixed and returned new findings, all
    taken. **Critical:** *Discard answers* did not discard — the page's saved draft brought the typed answers back with
    *Your unsent changes to this record were reopened*, and Submit wrote them; the page now deletes that draft when the
    widget discards. **Major:** the table highlighted the record picked while the form showed the one before, both while
    the line asked and after Keep (the selection is now put back); the line was ten Shift+Tabs from the table and 43 px
    above the top of a phone's screen, so the reader's place was already lost and the first round's choice protected
    nothing (the line now takes the focus, Escape keeps, and focus returns to the form with `preventScroll`, which also
    stops the 126 px jump a plain `focus()` on the frame caused); the empty state on a dark experience read at 1.08:1
    and 1.22:1; and an Edit frame offered *Start a new form*, which turned the widget into a new response and spoke of
    Drafts that `hide=navbar` had hidden. **Minor:** sending while a record waited moved to it without a word; the pick
    button was an 8 by 28 px digit (now at least 24 px wide, padded); in Arabic the selected row's bar sat mid-row (now
    at the row's start); the fixed Edit button covered Submit (a page holding a form now keeps its bottom 56 px clear
    of it, for the people who see it); and three reader states still carried the author's sentences (finding 7, now
    finished). Checked by
    `exb_survey_check.py` in English and Arabic, which now also reopens a discarded record, follows the selection through
    the line, its focus and Escape, measures the dark empty state's contrast and looks for the frame's hidden actions.

    The third round (2026-12-18) found every second-round fix holding, and one new major: round 2 had hidden the
    page's own *Discard this draft* in every framed page, so a draft reopened in a plain New widget, or in an Edit frame
    (999 trees against a stored 42), could not be thrown away unless the widget was switching records. It is shown again;
    in a record it confirms, discards and reopens the record as stored, and in a New frame with Drafts hidden the
    *Start a new form* that would have kept an unreachable draft is hidden instead. Its minors, all taken: an empty name
    in *Showing .* after a selection was cleared; the cleared-selection wording, which did not say first before what;
    the New-mode wording, which said *open*; the line announced twice, as a focused group and from the live region; the
    line pushing Submit out of view at 1280 by 900 (now **Send answers** on the line); and the focus outline cut at the
    top at 390 px (`scroll-margin-top`). The script now also discards a reopened draft in a New and an Edit frame and
    checks the stored record comes back.

    The fourth round (2026-12-18) was a verification round: every third-round item held, and with its first finding
    fixed the reviewer's verdict is *accept with minors*. That finding was older than the widget: in a record, emptying a
    stored answer was not a change, so the page kept no draft and said nothing was unsent, and picking another row threw
    the edit away without the line. A record's answers are now compared with the ones loaded (ADR-362 §5.11). Its
    minors, all taken: the after-send sentence named the record by the value it was opened with, not the one just sent
    (now read after the layer is asked again; a new response is not "changes to" its source); after *Discard this
    draft* the record page said only *Record opened.* with the focus on the page's body (now *Draft discarded. The
    record is shown as stored.*, and the focus on its first field); a missing answer found by *Send answers* at 390 px
    scrolled the summary under the frame's top edge (the summary now comes into view at the top first); and a record
    page offered *Start a new form*, which is no longer offered there (ADR-362 §5.11, INFERRED). Checked by
    `exb_survey_check.py` (English and Arabic) and `forms_edit_check.py`, both passing.

35. **The rest of Experience Builder (2026-12-21).** *(Added 2026-12-21, by owner decision: "experience builder
    eksiklerine başlayalım. Gece".)* Esri's widget overview lists 66 widgets in six groups (read 2026-12-21). Studio
    draws 44 of them, Section counted as Esri counts it; the builder adds 36, and adds nothing into a grid, a flow row or an accordion. The work is
    taken in this order, each step with its review, its check script and CI before the next:

    1. **The builder's layout widgets.** Fixed panel, Row, Column, Sidebar, Grid, Flow row and Accordion are offered
       in a *Layout* group. A widget is added into a grid, a flow row and an accordion, and moved and spanned inside a
       row and a column. Query is offered, which the runtime already draws (§5.23).
    2. **Menu and toolbar.** Login, Language Switcher and Theme Mode Switcher.
    3. **Data.** Date Filter, Timeline and Feature Report. Feature Report uses this server's feature reports
       ([ADR-301](ADR-301-a-feature-report-is-a-word-template-filled-per-record.md)).
    4. **The header and the footer**, drawn and edited (§8 left them out of the first set).
    5. **Placeholder**, and Analysis over this server's geoprocessing services.
    6. *(Added 2026-12-22, by owner decision: "pop-up ve tıklayarak seçimle devam et", and the widgets' own
       not-done lists after it.)* **The web map's pop-up, and a click on the map that selects.**

    Each format is read from the public Web Experience items of §4's survey, widened on 2026-12-21 from 600 to 3,000
    items, or from an item made in Portal's builder on the QA portal, as Query's was. Esri's widget code is not read
    (clean room, §5 of CLAUDE.md).

    **INFERRED (zz).** These widgets are not built, and each says so by name as any widget not drawn here does (§5.4):
    - Business Analyst: its infographics are made from Esri's demographic data, which this server does not have.
    - Document Explorer, Document Viewer and Link Explorer: they read Autodesk Construction Cloud.
    - QuickCapture: it opens Esri's field app.
    - Floor Filter: it needs ArcGIS Indoors' floor-aware layers.
    - Oriented Imagery Viewer: it needs an oriented imagery layer, which this server does not serve.
    - The four imagery widgets (~~Processing Templates~~, Image Display Order, ~~Image Collection Explorer~~, Image Change
      Detection), Suitability Modeler, ~~3D Toolbox, Fly Controller and Building Explorer~~ *(built in §5.35 steps 84
      and 85; the rest decided in step 85)*:
      each needs a server capability or a 3D map that Studio's experiences do not have yet. Each is a decision of its
      own when that capability exists.

    **Step 1, built 2026-12-21.** The *Layout* group offers the seven layout widgets, each written with the layouts it
    holds (a sidebar two `FIXED` panes, `FIRST` and `SECOND`; the others one). A widget added into a grid fills its first
    pending leaf, or a new leaf beside the others with the shares made even; into a flow row it is 240 × 160 px, into an
    accordion 300 px high, into a row the columns after the last element (a new line of twelve when none are left) with
    `heightMode: "fit"`. Each widget inside a container is moved earlier or later, and inside a row given its starting
    column and its span; a row is laid out again from column 0 after a move, each element keeping its span. A grid's
    split is across, down or tabs. Query is offered with an editor for one asking clause per query: the layer, the field,
    a condition by the field's kind (text: is, contains, starts with, is any of; number: is, at least, at most, between;
    date: between, on, before, after — the commonest of the survey for each), the layer's own values as a list, the
    label and hint the reader sees, and the result title. Each query writes its result data source as Portal's builder
    does (format §5.14). A query made elsewhere that asks more than that is kept as it came, its name alone editable.
    **INFERRED (aaa):** a new sidebar is side by side, folds its `FIRST` pane, is 300 px and opens unfolded
    (`defaultState: 1`). Measured over the 9,214 sidebars of the 3,002 public items: `HORIZONTAL` 4,809 to 4,405,
    `300px` 2,872 (the next, `350px`, 587), `defaultState` 1 in 4,929 to 0 in 4,285 — **but `collapseSide` is `SECOND`
    in 5,008 and `FIRST` in 4,206**, so the folding pane is not the survey's commonest. It is chosen because a pane
    that folds on the reading side, before the map, is what the word *sidebar* promises, and the author changes it in
    one field. The format does not say which Esri's builder writes first.
    *(2026-12-21, ux review of §5.35 step 1: **rework**, then **rework** with one Major. Fixed: a condition that forced
    the list left it ticked after it was left; a complete query said nothing of what the reader gets, and now says it
    in one sentence under its name; a row's start could overlap a neighbour, and now pushes the later ones along and
    names them; the Turkish and Arabic move buttons used the words for stacking order; a gap or size past its bounds
    was saved as another number than the field showed; *Equals* was left in English; under 900 px the builder laid
    the page out at no width, and now stacks page, settings and Insert; the reader read a query's label twice. The
    single date conditions write `DATE_PICKER`, as 43 of the survey's 49 `IS_ON` clauses do, not a text box.)*

    **Step 2, built 2026-12-21.** Login, Language Switcher and Theme Mode Switcher are drawn and offered (format
    §5.26–5.27). Login signs in through this server's own sign-in page (`/rest/login?return=`), which brings the reader
    back to the experience — to the page `afterLoginLinkParam` names, when it names one — and signs out through
    `/rest/auth/logout`. The Language Switcher lists the experience's `translations`; a choice opens it again with
    `?locale=`, and the reader sees the configuration with each translated text put at its key, a key left empty
    keeping the main language's. The builder sets the main language and the languages offered, and writes each one's
    words — widget names, a Text's words, a Query's names, page names — to `draft/translations/` on saving and to
    `translations/` as well on publishing. A path in a translation file reaches only a text already in the
    configuration; one that would reach an object's prototype is refused.
    **INFERRED (bbb):** the switcher changes the experience's own words, not the page's — its buttons and messages stay
    in the reader's Studio language (ADR-351, ADR-357), which is the reader's choice for every page and is not taken
    away by one experience. The reader's choice of language, and of light or dark, is kept per experience in the
    browser's local storage.
    **INFERRED (ccc):** dark is Studio's dark, not the experience's: the runtime reads no experience's theme colours
    (format §2), so the dark palette is the console's dark values with the theme's light and dark exchanged. An
    experience whose author chose dark colours of their own is drawn with Studio's.
    *(2026-12-21, ux review of step 2: **rework** with one Critical, then **pass**. Fixed: the button variant's list was
    clipped by its widget's box — the switcher is now a button opening a menu over the page, in both variants, since a
    `<select>` that reloads on an arrow key moves the reader without asking (WCAG 3.2.2); the focus is back on it after
    the reload; settings that redraw lost the focus; the languages overflowed the panel and were sorted by code — they are
    sorted by name, the chosen first, with a search; the words to translate are grouped by widget, the original above
    each field; an icon-only Login looked the same signed in and out, and now shows the initials and says *Sign out*.)*

    **Step 3, built 2026-12-21 — Timeline, Date Filter and Feature Report.** The Timeline (format §5.28) steps
    the time of the layers of the map it follows, or of its own layers, by a slider, the arrows beside it, or Play; the
    map's layers with time are filtered by SQL on their time fields, its own layers as a Filter widget's are, every
    widget reading them with them. It honours the web map's time slider when told to; otherwise its own step, what each
    step shows, and its speed. A switch on the widget shows all time again. Play does not start by itself for a reader
    who asks for less motion. The Date Filter (format §5.29) keeps the features of its layers on a day or a range of
    days, at once or on Apply; the builder lists the web map's layers that have a date field, each with its date field
    and, for features that last, its end field. Two widgets filtering one map layer by time both hold: their conditions
    are joined.
    **INFERRED (ddd):** a Timeline whose `applyFilteringByDefault` is absent filters — it is absent in 90 of 107 items,
    and without it the widget moves a slider and changes nothing on the map.
    **INFERRED (eee):** a Date Filter's day is a UTC day, as the layers' times are kept and the Timeline writes them; a
    reader east or west of UTC sees the day the data says, not the day on their own clock.
    **INFERRED (fff):** a Date Filter's opening days filter as it opens even when it waits for Apply — the boxes show
    them, and a box showing a day the map does not would say one thing and show another; Apply waits for the reader's
    own changes.
    *(2026-12-21, ux review of step 3: the Timeline **rework**, then Timeline and Date Filter together **rework**.
    Fixed: a span was written "X to Y" in every language — it is the language's own range now, an open step end said
    as the last moment in it; the arrows disabled themselves under the focus, which fell to the page; *Unit* was the
    address key (tr *Daire*), and Near Me's distance unit had the same word — both have their own now; Play said
    *Pause, pressed*; the arrows were not mirrored right to left; the builder's words; the end dates sat under the
    buttons; a day's step ran noon to noon from the layers' first time, which is now put back to its unit's start; the
    widgets said *Shown* while another widget's condition left the map empty — they say what they chose; a reversed
    range was not tied to its boxes and did not clear; Enter in a box did nothing. Found on the way and fixed across
    the reader: the text on every primary-filled button, twelve rules, was the dark theme's navy in dark mode
    (3.3:1), since `--white` is remapped there — `--on-primary` is not. Left: a message when the joined conditions
    leave nothing, the map's first unfiltered query before the time arrives, and a start, end and number of steps in
    the Timeline's own settings.)* *(Third round: **rework**, small — at 390 px the Timeline's end times overflowed its
    track, which now takes a line of its own when the widget is narrow; the refusal of a reversed range fell below the
    Date Filter's frame, which is taller by default now and scrolls the message into view; a pair typed reversed is
    marked when Apply finds it, and put right the line says again what is applied; the Arabic "Day" read as "today".)*
    *(Found by the owner the same night: Preview opened the saved draft, so changes not saved yet were not in it and a
    new experience showed as empty. Preview now saves them first, as Experience Builder keeps its draft saved.)*
    **The calendar on the page, built 2026-12-21.** A Date Filter whose `filterStyle` is `INLINE` is drawn as a month
    (format §5.29), the week starting on the language's own first day — Sunday in American English, Monday in Turkish,
    Saturday in Arabic — and its days chosen as a date picker's are: the arrows, Home and End, Page Up and Page Down,
    Enter; a month and a year from two lists; one day, or a range by its first and last day. The builder's settings
    choose it (*Shown as*), and a widget too short for a month grows to hold one. On a phone the calendar takes the
    height it needs.
    **INFERRED (kkk):** a range on the calendar filters when its last day is chosen, not at its first — otherwise one
    choice changes the map twice; the line under it asks for the last day meanwhile. The date boxes are unchanged.
    **INFERRED (lll):** a calendar that opens on no day shows the month of its first layer's latest day, not today's:
    the data may be months behind today, and the reader should not page back to it a month at a time.
    *(2026-12-21, ux review of the calendar: **rework** with six majors — Apply and the line hidden under the widget's
    own scroll on a phone; the line saying what was applied while the grid showed what was not; days outside the month
    1.75:1 from the month's own; Apply's text gone on hover, from a list of filled buttons whose hover text was the
    dark theme's navy — the whole list is fixed; the calendar opening on today, sixteen months from the data; Turkish
    weekday letters repeating P and C — all fixed, with five minors: hover not the range's fill, a stronger band in
    dark, today a dot rather than a second ring, every day of a range selected for a screen reader and its ends named,
    the header drawn once. Second round: **rework** for one major — the Month and Year lists shrank in a narrow widget
    until the year read "20"; the year keeps its width now, the months are short under 300 px, and the header wraps
    under 260 px. Its two minors were taken: the line says what is shown while a choice waits for Apply, and Arabic's
    weekday names, whole words, are its single letters under 340 px. The reviewer said that with the major fixed it
    ships; the fix was measured, not reviewed a third time. Left: the builder's toolbar over a widget at the page's top
    edge, as for every widget.)*

    **Feature Report, built 2026-12-21** (format §5.30, read from the newest public items, since the QA portal was out
    of reach: 33 widgets in 20 items, 18 naming a survey). The widget makes reports of the records chosen on its
    layer with this server's feature reports (ADR-301, ADR-302), which a form already has. The reader lists the chosen
    records, by a line the author writes with `{field}`, and offers the form's templates, a file name, a format and, for
    two records or more, one document for all or one each; *Make report* downloads it, and every report made stays
    under *Reports made* until the page is left. A table that shows the layer lets rows be picked, as for every widget
    that follows a selection. A reader who is not signed in is told that reports are for signed-in members, with a
    link to sign in; a form not published, with no template, or whose layer is not the one the widget reads is said to
    the author in the widget's place. The builder chooses the form, the layer the records come from (the form's own,
    by default), the templates offered, the file name, the line each record is listed as, and the fields hidden.
    **INFERRED (mmm):** the templates offered are named here, by their file names. Survey123 names them by item id
    (`reportTemplateIds`), and no item id of Esri's names a template of this server, so an item brought in from Portal
    with ids, or none, offers all the form's templates rather than none.
    *(2026-12-21, ux review of the widget: **rework** with four majors — the reader's notices looked like an author's,
    the button gave no reason when it could not be pressed, a made report had no link once the download was missed,
    and the file name's hint did not change with one document or several — all fixed, with minors five to eleven;
    twelve and thirteen were declined. Second round: **rework** for one major — the heading with its count was joined
    in code, so the page's translator left it English; it is one sentence with the count in it now, and the same
    fault was fixed in the Date Filter's waiting line and in the message for a PDF that could not be laid out. The
    reviewer said a look at the Turkish page would do instead of a third round; it reads *Seçili kayıtlar (2)*.)*

    **Step 4, built 2026-12-21 — the header and the footer.** The page's settings show the header and the footer on
    that page or not, and edit them; showing or editing one the experience has none of makes it, empty and 75 pixels
    high, as most are (format §3). Editing one shows it alone on the canvas at the page's width, and widgets added go
    into it; its settings are its height, a background colour of its own and, for the header, staying at the top when
    the page scrolls. Escape or Back returns to the page. The reader draws a sticky header and a band's text colour.
    Only the large screen's layout and height are edited, as a window's are; a medium or phone layout of a band an
    item came with is kept and drawn.
    The first ux review sent it back, and what it changed is the shape rather than the wording. A widget inserted into
    a band took the page's offer, so a Text was six pixels high: it now fills 80% of the band. A dark background left
    the text unreadable at 1.03 to 1, so the colours became a pair, background and text (`textColor`), with the text
    turned near-black or white when a background would push it below 4.5 to 1, and the contrast said when the author
    picks text below that. Editing was half in place and half alone: on the page the header and the footer are now
    each chosen whole, and what is in them is chosen only while the band is edited on its own. Once a widget there was
    chosen, only Escape led back to the band's settings: a press on the band's empty part and a Back button now do too.
    The second review passed it with six minors, all taken: the band's tag on the canvas was English in every
    language (a data attribute shown by CSS, which the page's translator does not reach); the position field said
    "From the start" in Arabic while the format stores, and the reader draws, a physical left, so it says "From the
    left" in every language; the automatic text colour chooses black or white and says when even the better of them
    stays under 4.5 to 1 (a mid grey); a press that lets go puts the focus on the band's settings, and does so
    anywhere on the canvas; the tag hangs outside the band, not over its words.
    **The canvas, by owner decision 2026-12-21.** Asked whether Portal's builder looks like this one — *"sadece dışı
    gözüküyor ve etrafı belli değil"* — Esri's builder was run (Developer Edition 1.17 against the ADR-321 fixture)
    and compared: there the page stands on a dark surround so its edge is plain, a widget pointed at has a dashed
    outline, a chosen one has corner marks, a small toolbar beside it and a path (*Page › Sidebar › Map*) at the
    bottom; here the page is white on near-white, and a widget has no edge until it is chosen. The owner chose
    *"ArcGIS gibi tuval"*: Studio's panels stay light, and the canvas takes that behaviour. It is the next piece of
    work, before step 5.
    **The canvas, built 2026-12-21.** The page stands on a dark stage (#3b4250, and #02060d in the dark theme),
    measured at 10:1 and 20:1 against the page. A widget pointed at, or focused, has a dashed edge and its name above
    it, inside its top corner where the canvas would cut it. A chosen one keeps its border and handles, its corners
    are marked where it has no handles, and a toolbar stands above it — its place in the stack where it is placed
    freely, its settings, Remove — each button pressing the settings' own, so the two cannot differ; with no room
    above it goes inside the widget's far corner, or below a short one. Under the canvas a path reads Page › what is
    being edited › the widgets the chosen one is inside › the chosen one, each step but the last a way there. A
    first Tab stop skips Insert to the page. The first review found that a widget's own controls (a timeline's five)
    still took the keyboard while designing, a comment saying the opposite: they are taken out of the Tab order as
    they are drawn, late ones included. The second found the toolbar of a narrow widget at the start edge sent off
    the canvas; it is now moved back by what sticks out, at either edge. The third passed it. Left as a known minor:
    a widget's handles at the page's edge make the canvas scroll sideways by a few pixels. Not taken from ArcGIS: its lock and duplicate buttons (duplicating copies a
    widget's nested layouts, and is work of its own) and its dark panels, which the owner did not choose.
    The owner then found Map layers with no edge at all: the resting dashed edge had been given to a list of kinds
    rather than to every widget. Every widget but the Map, which draws its own, now has it; pointing at one turns
    it solid in the accent colour (the first try used the faint accent line, which made a widget fainter on hover,
    and the review caught it); and a widget's own content is inert while designing, so a table's scroller no
    longer takes a Tab stop.
    ~~Not done: Feature Report (one item in the survey,
    with no survey named) waits for an item made in Portal's builder.~~ *(built 2026-12-21, read from public items
    instead; step 3 above.)*
    **Step 5, first half, built 2026-12-21 — Placeholder** (format §5.31). An empty place is drawn on the canvas, dashed,
    with a + and its name, and chosen as a widget is; its settings are its position, where it is placed freely, and
    Remove. Insert offers one (Layout › Empty place: one name, in the tile, the path and the settings). With an empty place chosen, choosing a widget in Insert puts it
    there, at the place's position and size, and a widget dragged onto one goes into it. The reader draws nothing for
    an empty place. Checked with the format's own: a public item's window with two empty places opens with both
    drawn, and its reader shows neither.
    Two ux rounds. The first sent it back for seven things: Insert did not say that a tile now fills the place, a drag
    over a place lit the page and the place both, the path's last crumb was English, focus after Remove went to the
    settings, two names were used for one thing, a place over a widget hid that widget's words, and a chosen place had
    no toolbar. The second shipped it, with two minors taken: focus after Remove goes to the place's neighbour in its
    layout, not to the first shield on the canvas, and an idle place over a widget keeps a small + in its corner so it
    still reads as a place.
    **Step 5, second half, built 2026-12-21 — Analysis** (format §5.32). The reader lists the widget's tools; choosing
    one opens a form made from its task's parameters — text, a choice, several choices, a number or whole number, yes
    or no, a distance with its unit, a date, an address, and a layer chosen from the map's layers of this server — with
    the name of each new layer a tool makes. Run checks each field and says on it what is wrong, then runs the task
    (`execute` or `submitJob`, followed to its end, with Cancel), and lists what came back under Results: a value as
    it is, a new layer drawn on the map with Zoom to and Remove, or with Add to the map where the author said not to
    put it there. The builder offers the tile (Map › Analysis) and, in its settings, every tool of this server's
    toolboxes to add, each tool's name, whether its new layers go on the map, and Remove. Run against a toolbox
    published for the check — a text back, a count of a map layer, a buffer that comes back as a layer — in English,
    Turkish and Arabic. Two ux rounds. The first sent it back: every layer result was named tool — output, so two runs
    gave two rows nobody could tell apart. Results are now named by the layer's own name, and a repeated value is
    numbered. A refused Run's status repeats the field's own message. Required fields are said required. Each tool's
    row in the builder names its task as Add a tool does. The page's Edit button no longer covers the widget's end.
    The second shipped it. A count of wrong fields was taken out of the status, because Arabic's dual reads wrongly
    with a figure. A cancelled job no longer says that nothing was made: the server may have finished before the
    cancel reached it.
    **INFERRED (iii):** a tool is offered only where this server runs it. A tool at another address is listed with why
    it cannot be run — the page's policy keeps its requests on this origin, as Add data's do — and a tool of ArcGIS's
    own analysis engine (none in the public set) is listed as not offered. Studio adds tools from this server's
    toolboxes; the Spatial Analysis Service's tasks (ADR-222) are not offered here yet.
    **INFERRED (jjj):** a new layer goes on the map unless `addResultLayersToMapAuto` says `false` for it — all 36
    public entries say `true`, and a tool's whole point is usually the layer. It stays for the visit; the layer the
    server made is the reader's own content, as a toolbox run makes it in Content.
    **INFERRED (ggg):** the reader shows nothing for an empty place, not a frame or a note — it is a place the author
    left for later, and a reader has nothing to do with it; `placeholderStyle` (92 of 873) is kept, not drawn.
    **INFERRED (hhh):** with an empty place chosen, choosing any widget in Insert fills it rather than adding the
    widget elsewhere; a section, and a second placeholder, are added as before.

    **Step 6, built 2026-12-22 — the web map's pop-up, and a click that selects.** Until now a map in an experience,
    and in a dashboard, drew a feature's every attribute when clicked, whatever the web map said, while the map viewer
    drew the web map's pop-up (ADR-110, ADR-118, ADR-122, D-569). The drawing is now one file, `popup-card.js`, and the
    three draw through it: the pop-up's title with its fields filled in, the fields it shows in order under their
    labels, each in its format, a coded value by its name, the text, the image from a field, a pop-up made of elements,
    and its Arcade expressions; a layer with no pop-up of its own lists its fields as before, and a layer whose pop-up
    is off (`disablePopup`) opens none, as the web map specification says. Several features under one click are one
    card with Previous and Next. A Feature Info whose `styleType` is `usePopupDefined` shows the same card for its
    record. An experience's map reads `disablePopUp` (2,472 of the public survey's 10,138 maps carry it, 1,586 true),
    `showPopupUponSelection` (a row picked in a table or a list of one of the map's layers opens its pop-up; 996 true)
    and `selectionHighlightColor`.
    A click on a feature selects it in its layer, as in Portal's builder; a click on nothing, or on the chosen feature
    again, lets it go, and Previous and Next in the card select the feature they show. The selection is the layer's:
    a Feature Report, a Survey123 widget and a Feature Info reading the layer follow it, and the map's own
    `DATA_RECORDS_SELECTION_CHANGE` message (1,128 in the public survey) runs its zoom, pan, flash and filter on maps.
    Its actions on data sources rather than widgets — *select data record* (1,562) and *filter data record* (471), which
    join two layers by fields — and opening a sidebar (128) or a controller's widget (30) are kept as they came and not
    done. The map's `EXTENT_CHANGE` message (2,722: keeping another map on the same place, 27,090 actions, and
    filtering by the map's area, 836) is not read yet; the dashboard runtime already does both for dashboards.
    *(Read since — step 7.)*
    **INFERRED (nnn):** `$layer`, `$map` and `$datastore` are not lent to a pop-up's Arcade here, as the map viewer
    lends them: an expression reading one is named under the card with why. The page fetches no FeatureSets for a
    click it may not need.
    **INFERRED (ooo):** a `selectionHighlightColor` that is transparent (326 of 1,227 are `rgba(0,255,255,0)`) is
    ignored and the runtime's own highlight is drawn: an outline of nothing would leave a click with nothing to show.
    **INFERRED (ppp):** a Feature Info reading one of a map's layers follows a click on that map with no message saying
    so, as a table's selection reaches it under INFERRED (x): in Portal a selection is the data source's.
    **INFERRED (qqq):** a Feature Info with no `styleType` written shows the web map's pop-up, as one with
    `usePopupDefined` does — five of the seven template widgets say so, and the other two are empty.

    **Step 7, built 2026-12-22 — a map that moves another, and filters by its own area.** A map's `EXTENT_CHANGE`
    message becomes the dashboard runtime's `extentChanged` event, which dashboards already run: `zoomToFeature` and
    `panTo` on another map keep that map on this one's place, and a *filter data record* entry filters every widget
    reading its data source to what this map shows. An entry's `config` is one data source or a list of them, and both
    are read. Widgets on the moving map itself are not filtered by it. An entry that filters by an expression of its
    own rather than by the area is kept as it came and not done.
    **INFERRED (rrr):** a *filter data record* entry with no `enableQueryWithCurrentExtent` written filters by the
    map's area, as one saying `true` does: the area is the only thing an `EXTENT_CHANGE` carries, and an entry with no
    expression of its own would otherwise do nothing.

    **Step 8, built 2026-12-22 — the Select widget's own tools.** The Select widget now offers the drawing tools its
    `interactiveTools.tools` names, in Portal's order — rectangle, polygon, circle, line and point (all five in 269 of
    the public survey's 530, the rectangle alone in 141) — and selects in the layers its `mapInfo` names (filled in
    410; with `syncWithMap`, in 25, or none named, every layer of the map, as before). A shape is no longer matched
    against what the map has drawn: each layer is asked on the server, within the layer's own definition expression
    and the filters on the page, so a feature off screen or not yet drawn is selected too. With `partiallyWithin`
    false a polygon, a circle or a rectangle selects only what lies wholly inside it. The builder offers each tool and
    *Select features partly inside a shape*, and keeps one tool on. Several layers get a checkbox each, so a reader can
    leave one out. Escape stops a drawing. **Not done:** ~~selecting by attributes (`dataAttributeInfo`, 8 with an
    expression)~~ *(step 26, from `mapInfo`)*, ~~by another layer's shapes (`spatialSelection`, on in 119)~~ *(step 24)*, ~~a Select
    with no map (`useMap: false`, 20 of 533, its layers in `dataAttributeInfo`), and `allowGenerated`~~ *(§5.35 step 51)*.
    **INFERRED (sss):** a line and a point select what they touch whatever `partiallyWithin` says: nothing lies
    wholly inside either.
    **INFERRED (ttt):** a Select with no tool named offers the rectangle, which is what Portal's builder writes for a
    new one.
    **INFERRED (uuu):** a shape selects at most 2,000 features of a layer, and says so when it stops there: a
    selection is drawn and sent to every widget reading the layer, and a larger one would stall the page.

    **Step 9, built 2026-12-22 — the Edit widget fills in the web map's form.** The public survey has 762 Edit
    widgets and 696 layer entries; 593 entries say `layerHonorMode: "WEBMAP"`, which means the layer is edited as its
    web map says. The Edit widget now draws that layer's `formInfo` (ADR-313) when it has one. The fields come in the
    form's order and under its labels, and each description is the field's hint. A text element is drawn, and its
    markdown too. A group becomes a disclosure, which starts closed when the form says `collapsed`. The form's
    expressions are run each time a value changes, with form-info.js, the same logic as the map viewer's editing
    card. A field is shown, required or editable as its expressions say. A calculated value fills its field and is
    saved with the rest. A field that is hidden is not read, and a value that becomes hidden is cleared unless the form
    keeps it. An entry that says `CUSTOM`, or a layer with no form, works as before.
    **INFERRED (vvv):** a `WEBMAP` entry on a layer with no form shows the fields the widget lists, or else every
    field it can edit, as before. Portal's widget then uses the layer's pop-up fields, which this widget has not been
    shown to do.
    **INFERRED (www):** a field the layer does not let be edited is not drawn. Neither is an attachment element, a
    related-records element or a group with no field left. The map viewer's editing card shows the first read-only;
    this widget's form holds only what it can save. Attachments and related records are still on the widget's
    **Not done** list.

    **Step 10, built 2026-12-22 — a query's order, its spatial filter and its messages.** The public survey has 1,203
    Query widgets with 2,879 queries. A query now lists its results in its own order (`sortOptions`, in 790), with
    the object id last so that a page always holds the same rows. Where `useSpatialFilter` is on (79), the form asks
    where to search. The reader can choose anywhere, the map's current area (`CurrentMapExtent`), or a shape drawn on
    the map (`InteractiveDrawMode`). The shapes are the ones `spatialInteractiveCreateToolTypes` names (point, line,
    polygon, rectangle, circle), and all five where it names none. A distance around the shape is offered where
    `spatialInteractiveEnableBuffer` is on, set to the author's distance and unit. Apply without a shape is refused,
    and focus goes to the first tool. Escape stops a drawing, and Reset removes the shape. The widget's own messages
    are read on maps (format §6). Its results' `DATA_RECORD_SET_CHANGE` zooms (541) or pans (213) the maps to what was
    found, and shows the results (`showOnMap`, 595). A chosen result's `DATA_RECORDS_SELECTION_CHANGE` zooms (711),
    pans (288) or flashes (442). A drawn shape, and the Select widget's (step 8), are now sent in the layer's own
    spatial reference, because the server does not reproject a geometry it is given. A Select on a Web Mercator layer
    was refused before this. **Not done:** ~~`spatialRelationUseDataSources` (a filter by another layer's features)~~
    *(step 27)*, the
    builder's settings for the order and the spatial filter (it keeps both as they came), and the actions on data
    sources rather than widgets.
    **INFERRED (xxx):** the spatial filter starts at *anywhere*. A query opens with no shape drawn, and an area
    chosen before the reader asks for one would narrow the first Apply without their knowing.
    **INFERRED (yyy):** a buffer distance is a distance on the ground. The server buffers in the layer's own units
    (FeatureServerQueryParameters), and a Web Mercator metre stretches with latitude, so on such a layer the distance
    is divided by the cosine of the shape's latitude. At Ankara an 800 m buffer otherwise reached about 610 m.
    **INFERRED (zzz):** a Query widget with no message of a kind keeps the runtime's own behaviour for it: its results
    are outlined, and a chosen result is zoomed to and flashed, as before. A widget that sends a results message but
    no `showOnMap` does not outline them.
    **The ux review of steps 6–9** sent all three pieces back, and its findings were fixed the same day.
    - *The pop-up card.* The page's translator was rewriting the author's labels and the feature's values: `Open`
      became `Aç`. The card's body is now kept out of translation, in popup-card.js, so the map viewer's card is
      fixed too. A pager button at its end now stays focusable (`aria-disabled`), so focus no longer jumps to Close.
      The counter is a live region. The layer name, pager and Close stay in view while the body scrolls. On a phone
      the card is docked across the map, and the map moves so that the point clicked is above the card.
    - *The Select widget.* A tool now says what to do and that Escape stops it. The tools are a labelled group, and
      they are 44 px on a touch screen. A phone scrolls the map into view, and an empty shape says so.
    - *The Edit form.* A corrected field loses its error at once. A group with nothing shown is hidden. A calculated
      field says *Calculated by the form*. Authored text reads in the page's direction.
    - *Turkish.* A selection's count now says *detay*, the word the rest of Studio uses for a feature.
    The Feature Info's own Previous and Next stay as text buttons; the reviewer counted them as a second pager design
    (minor).
    **The second ux round** passed the Edit form and sent the other three back again; this is what was fixed.
    - *The pop-up card.* Turning a page rebuilt the whole card, live counter included, so a screen reader heard the
      new count late or not at all, and focus was lost. The card is now built once, and a page turn changes its text.
      Under reduced motion the map still moves the clicked point above the card, without the animation. The sticky
      head has the card's own background, so the body no longer shows through it.
    - *The Select widget.* On a phone the instruction was under the map after the scroll. A drawing tool now puts its
      instruction and a 44 px Stop button on the map on a touch screen or a narrow window. A touch screen's words say
      *tap*, not *click*.
    - *The Query widget.* The click that drew a point also went on to the map as a click: a pop-up opened and took
      focus. A map held for a drawing is now held until OpenLayers has decided the click was a single one, about
      400 ms, in the Select widget too. A distance below 0 is refused and said, not run as no distance. The area a
      buffer searches is drawn, and it is redrawn as the distance changes. The geometry service of this server makes
      it with the same parameters the query sends, so what is drawn is what is searched. The rectangle is dragged, as
      in the Select widget, and both widgets give the same instructions. The tools are a named group, and the controls
      are 44 px on a touch screen.
    **The third ux round** passed the pop-up card and the Select widget and sent the Query widget back once more. On a
    touch screen it said *Tap Stop to cancel* and had no Stop: it now puts its instruction and a Stop button on the
    map, as the Select widget does. The distance field is 44 px on a touch screen (a more specific rule had kept it at
    34). A number the browser could not read is named in the reader's language. An empty distance says that the
    search is inside the shape only.

    **Step 11, built 2026-12-22 — the Filter widget as the public survey writes it.** §11 built the Filter widget from a
    shape that no item had (INFERRED (n)). The survey widened to 10,002 items on 2026-12-21 has 7,976 Filter widgets,
    7,782 of them with filters, 21,723 filters in all (format §5.3), and they are now read:
    - *What a filter asks.* 6,855 filters ask the reader for a value (`USE_ASK_FOR_VALUE`), and their stored `sql` is
      empty. The runtime used to show them as switches that could not be turned on. They now show the controls a Query
      widget shows for the same clauses — the module's `askControls`, shared by both — under the filter's switch.
    - *SQL from the parts.* Where the stored SQL cannot stand — it asks, or it names a day relative to today, which
      Experience Builder froze into the SQL on the day it was saved — the SQL is made from the clauses, as of the
      reader's now. The survey's other conditions are read: blank and not blank, none of, not between, on or before,
      on or after, in or not in the last or next so many units, and this year or month. A stored SQL that stands is
      used as it is, and a clause Studio does not read keeps it.
    - *A group.* 2,740 filters are one clause on several layers (`sqlExprObjForGroup`), with each layer's own field.
      Each layer is now filtered by the clause on its field.
    - *Buttons, side by side, Reset and Turn all off.* `triggerType: BUTTON` (1,444 widgets) is drawn as buttons that
      stay pressed, `arrangeType: INLINE` (1,896) side by side, and `resetAll` (1,580) and `turnOffAll` (334) add
      their buttons.
    - *The builder* writes a filter's layer in `useDataSources` and its `type`, as 20,787 of the 21,723 do; it wrote
      `useDataSource`, as 934 do.
    **Not done:** ~~`POPPER` arrangement (742, drawn as a column)~~ *(step 23)*, ~~`cascade` between asking clauses, an asking clause on
    a date relative to today (28), date-only~~ and time-only fields (their stored SQL is used), ~~`collapseFilterExprs`~~,
    `groupByLayer` ~~and the filters' icons~~. *(Struck 2026-12-22: §5.35 step 25. `groupByLayer` is on in none of the
    3,208 Filter widgets surveyed, and a time-only clause has no field on this server to compare with.)*
    **INFERRED (aaaa):** an answer turns its filter on, and emptying every answer turns it off again. Typing into a
    filter's question means filtering by it, and a switch the reader must find and turn on as well would make the
    answer seem to do nothing; a filter left on with nothing to filter by would say the opposite of what the map shows.
    **INFERRED (bbbb):** a day picked in Experience Builder, stored in milliseconds, is read as the UTC day nearest to
    it. It is the author's midnight, which is within twelve hours of that day's UTC midnight in any time zone.
    **INFERRED (cccc):** Today, Yesterday, Tomorrow and *in the last* are reckoned from the reader's clock, not the
    author's, and a day from 00:00:00 to 23:59:59 as the Query widget already reckons one.

    **The fourth ux round** passed the Query widget and sent the Filter widget back. Reset and Turn all off sat below
    the visible edge of a widget sized to the page: they now come first. Side by side, a filter with a question took
    a third of the row and pushed the rest into a ragged third one: such a filter now takes the whole line. Emptying
    the question left the filter on while it filtered nothing, and said it was filtering (INFERRED (aaaa) now covers
    both ways). A filter that cannot be turned on says why. Each change now says how many records each filtered layer
    shows of how many, or that none matches. The switches are drawn as switches, a track and a thumb whose side shows
    the state, where they had been checkboxes with the switch role. A field's name put into a message — the Query
    widget's *Enter a number in …*, Print's range message — is now translated, where it had stayed English. The same
    night's own check of Print found that a common DPI replaced the template's map size: export options are now merged as
    layout options are.

    **The fifth ux round** sent the Filter widget back once more, and Print's *More options* with it. A pressed
    filter button under the pointer took the dashboard's hover ink, 1.23:1 on its own colour. It now keeps its own
    ink, and so do the pressed buttons of Query's drawing tools, Coordinate Conversion, Swipe, My Location and Near
    Me, which had the same fault. Side by side, filters are 20 px apart. A box the author sized smaller than its
    filters shades the edge that has more beyond it. Arabic counts its records with the plural the number takes.
    Print keeps what the reader typed when the layout changes. A refused setting says why under the field, which
    points to it, and the reason and the status go once it is mended. The scale and the spatial reference are asked
    for as what they are, not as a range to infinity. *Map only* no longer offers the author, the copyright, the
    legend and the scale bar units (INFERRED (hhhh)).

    **Step 12, built 2026-12-22 — what a Print template lets the reader change.** The survey's 25,728 templates (format
    §5.15) switch on what the reader may set, each with a value to start from. The Print widget now has *More options*,
    drawn for the chosen layout. It holds the author, the copyright, whether the legend is printed, the scale bar's
    units, what to print (the map's area, its current scale, or a scale the reader sets), the quality in DPI, the map's
    size for *Map only*, and the spatial reference of the output. Each setting is offered only where its template
    switches it on. Where the template does not override them (24,443), the widget's `commonSetting` values stand. A
    number out of its range is marked and said, and nothing is sent. The print service already took all of these
    (`WebMapPrintRequest`). One unit choice gives the service's two bars: Miles and Kilometers give kilometres and
    miles, and Meters and Feet give metres and feet. A legend left out is sent as no layers. **Not done:** ~~the north
    arrow (19,893 templates offer it, and this server's layouts have none to turn off)~~ *(step 32)*, ~~custom text
    elements~~ *(step 59)*, feature attribution *(deliberate since step 99: this server's print writes no attributes)*,
    ~~the builder's own settings for these (it keeps what came)~~ *(step 102, for step 12's options)*, and a datum transformation.
    **INFERRED (dddd):** a scale bar unit of the widget's four stands for a pair of bars, its own and the nearest of
    the other system's, because the print service always draws one metric and one non-metric bar.
    **INFERRED (hhhh):** *Map only* offers no author, copyright, legend or scale bar units, even where its template
    switches them on, because a map printed alone has no page to carry them.

    **Step 14, built 2026-12-22 — where a Directions looks a stop up.** 274 Directions widgets in the survey (format
    §5.22); 159 name one search source and 58 more than one. They are now read:
    - *A layer of the experience* (`FeatureService`, 113 sources): a typed stop is looked for in the source's search
      fields — a text field holding it, case aside, or equal to it where the source matches whole (`searchExact`),
      and a number field equal to it — within the map's extent where the source says so, and each place found is
      named by its display fields and its source's label.
    - *A geocoder* (`GeocodeService`, 243): the organisation's first geocoder on this server
      (`helperServices.geocode`) is asked, whatever the utility names *(INFERRED (iiii))*. Where the organisation has
      none, the reader is told so at the field.
    - *Suggestions* (`maxSuggestions`, 6 in 86 of 105): a source gives at most that many places, and more than one
      asks which, as before.
    - *The author's hint* (`generalConfig.hint`, 55) replaces the field's hint, followed by the coordinate the field
      always reads; with no hint, the hint names what the sources take.
    - *The reader's location* (`isUseCurrentLoation`, true in 88): the start offers *Use my location*; a browser
      that does not share it is said at the field.
    A widget with no source looks names up among what is drawn on the map, as before *(INFERRED (jj))*. Looking up
    is said while it runs, and a source that cannot be asked is said apart from one that found nothing.
    **Not done:** ~~a list of suggestions while typing (a combobox)~~ *(step 31)*, ~~the geocoder's `countryCode`~~
    *(step 81)* and `zoomScale` *(deliberate since step 102: none of the 274 Directions widgets carries it)*, ~~a
    source's own `hint`~~ *(read for Search in step 81; Directions keeps the widget's)*, ~~the builder's own settings
    for the sources (it keeps what came)~~ *(step 102)*, saving a route, travel modes ~~and barriers (`barrierLayers`,
    8)~~ *(step 31)*.
    **INFERRED (iiii):** a geocoder utility, Esri's world geocoder in every one read, is answered by the
    organisation's own geocoder, as a route utility is by its route service (INFERRED (ii)): the utility names a role
    rather than a server, and the reader's token goes to no other server.

    **The sixth ux round** passed Filter and Print and sent the Draw widget back. Its one critical finding: a
    rectangle and a circle said *drag on the map* but a drag moved the map, and only click, move, click drew them. They
    are now drawn by dragging, as Select and Query draw theirs. What the widget says now sits under its tools, where it
    is seen when a tool is pressed; it was below the fold of a box the author sized. An empty text is refused under its
    field, which points to the reason. A unit chosen again names the unit and the newest drawing of that kind. A touch
    screen is told to tap, each point a click or a tap adds is said, and the centre button names a corner or the
    circle's centre and edge as the shape needs. A unit row wraps in a narrow box. Labels that would sit on one another
    are thinned, and the centre's mark shows only while the keys can use it. A length's unit is in the page's language,
    as an area's was, and Arabic counts the drawings in one phrase. The same night's own check of Near Me found that
    an area drawn anticlockwise was refused by the server as a hole: rings are now sent shell first, clockwise.

    **The seventh ux round** passed Near Me and sent Draw and Directions back. Thinning Draw's labels had hidden whole
    drawings — a point's mark, a placed text — under one another: only the measurements are thinned now, and a placed
    text is drawn on a layer that never is. Arabic called an acre a feddan, a different unit, in every list that offers
    acres; it is an acre now. The centre's mark no longer stays on a finished shape. Directions' first field had been
    squeezed to 18 px on a narrow phone by its two buttons, which now wrap under it, and its controls are 44 px on a
    touch screen. Where more places match than the widget offers, the reader is told to type more of the name, and the
    map fits the stops as well as the route. Near Me's minor findings were taken too: a Finish button and a touch
    screen's words for a line or an area, each point a click adds said, the centre marked while the keys draw, a
    record inside the shape said to be *inside the shape* rather than *0 km*, and group headings one level under the
    widget's own. Declined: fixed decimals for Near Me's distances, which follow the unit's own rule everywhere else.

    **The eighth ux round** passed Draw and Near Me's minor findings, and sent Directions and the builder's sizes
    back. Directions' touch rule had come before the rule it was to override, so most of its buttons stayed 34 px on
    a phone: it comes after it now, and the author's hint is a line of its own. Inside a container opened at the phone
    size, the size bar still showed *Large*, and pressing a size left the container without a word: the bar now shows
    the size the contents are edited at, and changes it without leaving. The canvas's Remove is named *Remove at this
    size* where that is what it does, *Follow the larger layout again* says beforehand how many widgets placed only
    there it removes, and leaving a container names the size the page is on. Turkish says *the larger layout* and
    *widget* one way each, Arabic quotes a name one way and counts the removed widgets with the dual. The same night's
    own check of step 18 found the phone canvas holding everything to 390 px, a narrower window included; a window is
    drawn at its own width now. Declined from round 7, again: fixed decimals for Near Me's distances.

    **Step 16, built 2026-12-22 — a widget removed at one size, and put back.** Of the survey's 5,107 pages with a
    phone layout of their own (3,070 experiences), 4,296 leave out something their large layout shows, and 4,463 show
    something only on the phone. Studio could do the second and not the first. Where the size being edited has a
    layout of its own and another layout also holds the widget, its settings now offer *Remove at this size* beside
    *Remove at every size*; the canvas's Remove and the Delete key take the first, the one that loses nothing. The
    widget stays in the experience and at the other sizes. The page's settings at that size list what another of its
    sizes shows and this one does not, and *Put back at this size* places it where it is at the size it came from, or
    where this layout puts what is added when either layout is not free-form. The same survey counts what is still
    not built here: 1,658 of the 5,033 windows have a phone size, which the builder edits at the large size only,
    while the reader already draws it.

    **Step 17, built 2026-12-22 — what a container holds, at a size of its own.** 51,559 of the survey's 139,600
    layouts held by containers — those of rows (10,194), columns (9,910), cards (6,898), sidebars (5,664), fixed
    panels (5,070), lists and others — have a phone layout of their own, and 39,260 a medium one. The reader drew them already; the builder
    edited a container's contents at the large size only. Opened at a medium or phone size, a container's contents
    are now edited at that size. Where they follow a larger layout the canvas says so and nothing moves, and the
    settings offer *Give this size its own layout*, a copy of the one followed; *Follow the larger layout again*
    removes it, and every widget placed only there. Remove at this size works inside as on the page, and Back returns
    to the size the page was shown at. **Not done:** ~~a controller's widgets at a size of their own (3,988 controller
    layouts have a phone one; Studio edits and draws its list once)~~ *(step 20)*, and ~~*Put back at this size* inside
    a container (on the page only)~~ *(step 21)*.

    **Step 18, built 2026-12-22 — a window's size on a phone.** 1,658 of the survey's 5,033 windows have a phone size
    (`sizeMode.SMALL`) and 810 a medium one. A window opened in the builder at a medium or phone size is now drawn at
    the size it takes there, and its width and height are those of that size. Where it takes a larger size's, the two
    fields are disabled and say so, and *Give this size its own window size* copies that size for the author to
    change; *Follow the larger size again* removes it. The reader already drew each size. **Not done:** ~~a window's
    layout at a size of its own (1,655 have a phone one), which the builder edits at the large size only~~ *(step 19)*.

    **The ninth ux round** passed Directions and the builder's sizes inside containers, and sent step 18 back. The
    phone canvas drew a 600 px window at 600 px, while the reader opens a window no wider than 96 % of the screen, so
    the author saw a window no phone shows: the canvas now draws it as the reader does at the medium and phone sizes,
    and under the fields a line says how wide it is shown there. Disabled fields now look disabled and not only act
    it. A width under 120 or a height under 80 was dropped without a word: it is refused at its field, which says
    the range, and a size that is kept is said. Pressing a size while a window is open left the window: it stays in
    it now, as a container does. Arabic makes the adjective agree with the dual and the plural in the two sentences
    that count removed widgets; Turkish says *only* one way.

    **The tenth ux round** passed the disabled look, the refused sizes, the size bar in a window and both languages'
    wording, and sent two things back. The line saying how wide a phone shows the window was written once and went
    stale when the width changed; it follows the width now. And the reader opened a 600 px window at 356 px on a
    390 px phone, not the 374 the canvas and the line said, because the browser holds a dialog to its own narrower
    cap: a window is held only by the 96 % it is given, so the three agree. The sentence that says a new size was
    left in English in every language: the catalogue's extractor reads a sentence that begins with a value and a
    colon as code, so it now begins with the window's name. A refused field is marked by its border as well as by
    its message.

    **Step 19, built 2026-12-22 — a window's widgets at a size of their own.** 1,655 of the survey's 5,033 windows
    have a phone layout (`layout.SMALL`) of their own. The reader drew it already; the builder edited a window's
    widgets at the large size only. A window opened at a medium or phone size is now edited at that size: where it
    follows the larger layout the canvas says so and nothing moves, and its settings offer *Give this size its own
    layout*, a copy of the one followed, beside the window's own size. *Remove at this size*, *Put back at this size*
    and *Follow the larger layout again* work in a window as on the page. A page, a window and a container's slot
    each hold the same `{ LARGE, MEDIUM, SMALL }` map of layouts, so the four things done with it — give a size its
    own, follow again, what a size lacks, put it back — are written once for any of the three, and the page's and the
    container's own functions call them.

    **Step 20, built 2026-12-22 — a controller's widgets at a size of their own.** 3,988 of the survey's controller
    layouts have a phone one, which the reader read and the builder did not: a controller was always opened at the
    large size. It is opened at the size the page is edited at now, as any container is (step 17), and the size bar
    keeps it open. Its list follows the larger one until it is given its own; then a widget can be left off the phone's
    list, and put back. The order set with *Move up* and *Move down* is set in the list of the size it is set at, which
    the sizes that follow it share; a size with a list of its own keeps its order, and a move at the large size says
    so *(INFERRED (llll): a phone that lists fewer widgets is one whose order the author is setting apart)*.

    **Step 21, built 2026-12-22 — Put back inside a container.** A container's contents at a size with a layout of
    their own now list in its settings what a larger layout shows and this one does not, and *Put back at this size*
    places it as on the page: where it was when both layouts are free-form, otherwise where the layout puts what is
    added — at the end of a row, a column or a controller's list *(INFERRED (mmmm): the end, not the place it had in
    the larger list)*.

    **The twelfth ux round** passed steps 19 and 21 and sent step 20 back for one Major: at the phone size, while the
    controller's list still followed the large one, *Move up* and *Move down* reordered the large list, and said only
    *Moved*. A list that follows is not reordered from a smaller size now: the buttons say why, and the first thing
    offered when it opens is *Give this size its own layout*. A move in a list of its own names the size. The window's
    two fieldsets are *Size on phones* and *Layout on phones*, the outline is headed *In this window* while a window is
    edited, a Text is listed to put back by what it says as well as its name, and the reader's controller buttons
    are 44 px on a phone.

    **Step 22, built 2026-12-22 — Near Me's summary.** A layer searched for a summary (`analysisType: summary`, 245
    of the survey's analyses, 26 different) shows what the features found add up to rather than a list of them: each
    of its `summaryFields`, with the author's label and the number formatted as `numberFormat` says, and the count
    alone where it names none. Every one of the survey's 36 summary fields is a statistic of one field — `SUM` in 22,
    `COUNT` in 14 — and one adds a text after it (`+ " hectares"`); those are read, and an expression of any other
    shape is passed over. The numbers are the server's (`outStatistics` over everything the search finds, with the
    same place and distance), not a sum of the first thousand features sent; where the statistics cannot be asked
    for, the features that came are added up. The builder offers *A summary of what is found* beside the two other
    kinds, and for it a total or a count of a field, with a label; a total of a field that is not a number is refused
    at the field *(INFERRED (nnnn): a total and a count only, the two the survey uses)*. The features are still drawn
    on the map, and a summary lists none of them *(INFERRED (oooo))*.

    **The thirteenth ux review (2026-12-22, of 26c1909d) shipped the twelfth's three minors and sent steps 20 and 22
    back.** A move at the large size replayed the swap in a phone's own list, which made an order nobody set: a move
    is now made in the list of the size it is made at, which the sizes that follow share, and a move at the large size
    says that a size with its own order keeps it. The reader's controller buttons were still 36 px on a phone, because
    the 44 px rule stood before the base rule of the same weight; it stands after it. Near Me's summary wrote
    `SUM({reading})` as the label of a total whose label was left empty, and readers saw it: an empty label is now the
    statistic and the field (*Total of reading*). Its add form was crushed to 80 px beside its labels: each label is
    above a full-width control, and the kind of search has a row of its own. A total offers only fields of numbers, a
    correction clears the refusal, and a label the summary already shows is refused at the label.

    **The fourteenth ux review (2026-12-22, of 0c08fdbe) shipped the thirteenth's controller fixes and sent the rest
    back, most of it for Turkish and Arabic.** The summary's label left empty was stored in English whatever the
    author's language, so readers saw *Total of reading*: it is written in the author's language now, and a label that
    differs only in case or spaces is refused as the same one, under the field it is about. A filter's popper button
    moved to another line when it opened, away from the pointer that pressed it: the buttons are a row of their own
    and the open filter is under the whole row; its chevron points down and up in Arabic too, its name and state are
    apart, and the state is *Active*, because Turkish *Açık* also means *open*. Selecting by another layer's shapes
    left single words and the selected count in English: each relationship is a phrase in plain words (*have bounding
    boxes that overlap theirs* for `EnvelopeIntersects`), the count is the reader's, a corrected distance clears its
    refusal and the refusal is tied to the field, and the builder says the box needs two layers. **A sentence the
    script had already put in Turkish was translated again by the page and garbled** (*henüz* became *saenüz*): the
    page now leaves alone any text that holds a sentence the script put in the reader's language, which covers every
    script that writes one, not only this widget's.

    **The fifteenth ux review (2026-12-22, of b87fd911) found two of the fourteenth's fixes wrong, and both were
    this branch's own.** The page left alone any text that held a sentence the script had already translated, so a
    sentence half in the reader's language and half English stayed English (*“reading toplamı” added to the
    summary.*); the page now holds those sentences out as values, translates the rest whole, and takes the whole only
    where it kept every held sentence and no English word, else sentence by sentence — measured in Turkish and Arabic
    on the joined Select message, the summary's announcement and Coordinate Conversion's *Copied*. The filter's
    panel under the row of buttons opened below the widget's view, and Tab went along the row instead of into it:
    each panel is now a popover under its own button (`popover="auto"`, a group named by the button), in the top
    layer, next in the Tab order after its button, with Escape and one-at-a-time the popover's own. The builder had
    rounded a distance of 12.5 to 13 and called it out of range; a distance keeps its decimals. Every refused field's
    colour is the page's alert colour, which is defined for the dark theme, in 36 rules that named an undefined
    `--danger`. **Before the round's fixes went back for review they were measured on the fixture in three
    languages, and that measuring found two more of them wrong**: a closed popover was drawn, because the filter
    row's own `display` beats the browser's hiding of it, and `flex-shrink: 0` let the filters' Reset row take the
    widget's whole height. Both are fixed, and the checks now test them.

    **The sixteenth ux review (2026-12-22, of 5e096e8c) found the fifteenth's fixes stopped short of their
    siblings, and found the cause under the garbled Turkish.** The catalogue's `{0} h{1}` (an hour, from the store's
    durations) has no word of its own, so it was tried against every text and read any Turkish word starting with
    *h* as an hour: *her* became *saer*, *haritası* *saaritası*. A key with no word of its own now takes no value glued
    to a letter that begins with a letter, and a test holds it; plural glue in a key with words of its own
    (`membership{1}`) is unchanged. Titles and labels are now translated around what the script already said, as
    text is; the plain Select's joined message is made in the reader's language, as the by-shapes one was; a held
    sentence keeps its mark through the sentence-by-sentence fallback, and a fragment is taken only where it left
    none of its English. The filter's panel opens under the whole row of buttons, so it covers none, and closes when
    the focus or its button leaves it. The Edit widget's destructive hovers take the theme's alert colours (2.07:1
    in the dark theme before). The builder's distance takes a decimal comma, as a Turkish author types it (*12,5*
    was stored as 125), and an emptied field shows what was kept. Arabic *Active* is the neutral *نشط* and 49 Arabic
    strings took the « » the rest use. The owner's Edit link is *Edit this experience* and 44 px on touch.

    **The seventeenth ux review (2026-12-22, of 3a49fa86) found a regression of the sixteenth's own making.** The
    test for a key with no word of its own was *nothing left once the values are taken out*, which `{0} item{1}`
    also passes, so every counted word in the console stayed English in Turkish and Arabic (*44 items*). It is now
    *no two letters together once the values are taken out*, and a test runs every glued key of the real Turkish
    catalogue against its English plural, and fails with the old rule. Measuring the console in Turkish and Arabic
    before this went back to review found three more, older: a service's facts said *3 layers, 1 group* as one
    text, read as `{0} layer{1}, {2}` with the group left English; the services count had its number alone in
    bold, so *services* was never a sentence; and a sentence around a short Turkish value went back to English
    whole, because the check for English left behind read *grup* as English. Each count is now its own text, the
    count is bold as a whole, the reasons are made in the reader's language and joined as that language joins a
    list, and a word of the reader's own catalogue is not taken for English (a word the English keys use as well
    still is, since the check cannot tell them apart). On a phone the filter's panel, opened above the buttons,
    covered Reset and Turn all off; it now opens above those too, and a check opens every panel at 390 px and
    fails on the old placement. A panel closes when less than half its button is in view. The builder's distance
    reads a mark the way the page's language writes numbers — *1,250* is 1250 in English and 1,25 in Turkish, a
    mark written twice between threes of digits is grouping in either — and whenever the reading differs from
    what was typed it says what was stored: *“1,250” was read as 1250.*

    **The eighteenth ux review (2026-12-22, of baf2cc54) passed the panel, its closing and the reading of numbers
    in all three languages, and sent back what the seventeenth's fix did to the service facts:** a span for each
    count sat in a flex line whose gap stood around the comma, and Arabic got a Latin comma. The counts are now one
    text again, made in the reader's language and joined as that language joins a list — *3 layers and 1 group*,
    *3 katman ve 1 grup* — as the reason to unpublish already was. The builder's distance takes Arabic-Indic and
    Persian digits and their decimal and grouping signs; it says what a number was read as only where a mark was
    read otherwise than the page's language writes it (not *12.50* read as 12.5), and a reading that needs no word
    clears the last one, which had named a value no longer stored. What the review found on the Services page that
    this branch did not cause — the table 676 px wide at desktop width, status words and some labels with no key,
    an attribute that took an English tail as a value, the Arabic dual after نشر — is
    [D-652](../architecture-debt.md).

    **The nineteenth ux review (2026-12-22, of 2cc8bc97) answered *ship*,** with three notes, which this follows:
    the distance takes digits with at most one decimal mark and nothing else (it had taken *0x10* as 16 and *1e3*
    as 1000), what a value was read as is cleared as soon as the next one is typed (one typed again unchanged fires
    no change and left the last reading said), and D-652 is scheduled for after this branch rather than waiting
    on an event that had already happened twice.

    **Step 23, built 2026-12-22 — the Filter's `POPPER` arrangement, and the builder's arrangement and trigger.**
    742 Filter widgets in the survey say `arrangeType: POPPER`, a button for each filter that opens what it asks.
    Each filter is now a button with its name, which says *On* while the filter is on; it opens the filter's switch or
    button and its asking clauses under it. One is open at a time, and Escape closes it and gives the focus back to
    its button. It opens as a popover under the row of buttons, over the page, and no button moves or is covered (rounds 14–16);
    ~~it opened in place, pushing what was under it down *(INFERRED (pppp))*~~. The builder's Filter settings now offer the arrangement — *One under another*, *Side by side*,
    *A button each that opens it* — and the trigger — *A switch* or *A button that stays pressed*.

    **Step 24, built 2026-12-22 — Select by another layer's shapes.** `spatialSelection` is on in 119 of the survey's
    530 Select widgets, 75 different: what is selected in one layer selects, in the others, the features that stand
    to it in a relationship the reader picks, with a distance around it where `buffer` is on (59, in feet in 41). The
    reader's Select widget now has a box for it: the layer whose selection is the shapes (the ones `useDataSources`
    names among those the widget selects in, else any of them), the relationships the widget offers in Portal's
    order (`Intersects` in 70 of the 75, then `Contains`, `Within`, `Touches`, `Overlaps`, `EnvelopeIntersects`,
    `Crosses` and `IndexIntersects`), and the distance, which starts at the widget's and is in its unit. Each other
    layer is asked on the server with the source's selected shapes as one geometry, within its own definition
    expression and the page's filters, as a drawn shape is; the source keeps its own selection, and the message
    names the source. A distance below 0 is refused at the field. The builder offers it on and off, the relationships
    (one stays), and a distance with its unit. A relationship is said of the features being selected: *contain*
    selects the features that contain the shapes *(INFERRED (qqqq))*. The builder does not name the source layers;
    what came is kept, and one it writes selects from any.
    ~~**INFERRED (pppp):** a filter's popper opens in place: a panel floating over the page would cover the map or the
    list the filter narrows, which is what the reader is turning it on to watch.~~ **Withdrawn 2026-12-22, by
    measurement rather than by the owner:** in place, the panel moved the buttons after it (ux review 14) and then,
    under the row, opened out of the widget's view (ux review 15). It floats, as the arrangement's name says; it is
    no longer an inference to confirm.
    **INFERRED (qqqq):** the relationship is the selected features' to the shapes, because the box reads *selects the
    features that …*; Esri's own `spatialRel` is the query geometry's to the features, so *Contains* is asked as
    `esriSpatialRelWithin` and *Within* as `esriSpatialRelContains`.

    **Step 25, built 2026-12-22 — the rest of what a Filter and a Query ask.** Section 2 of the comparison with
    ArcGIS (the owner's order of 2026-12-22, *"2'yi tamamen bitir"*) starts with the asking clauses, which the Filter
    and the Query share. Read from the 3,208 Filter widgets of the survey:
    - *A relative day asked* (`DATE_OPERATOR_IS_IN_THE_LAST` and `…_NEXT` with `USE_ASK_FOR_VALUE`, 25): a number and
      a unit — minutes to years — under the clause's label, the unit the author stored chosen. It had been drawn as a
      date field whose answer the clause could not read, so the filter did nothing.
    - *What the author put in an asking clause* is what its control opens with: a day relative to today (in 27 asking
      *is on* clauses and 9 asking ranges) as the reader's day, a picked day, a number of
      units. A Filter's answers are those until the reader changes them; Reset goes back to them, not to nothing.
    - *Date-only fields* (`DATE_ONLY_OPERATOR_*`, 84): this server stores a date-only value as a date at midnight
      (ADR-362), so the clause is a date clause on that day. A stored *before today* whose SQL was written on the
      day the author saved it is now asked as of the reader's today.
    - *A date and time picker* (`DATE_TIME_PICKER` and its range, 19 asking): a moment, compared to the minute in the reader's own
      time and sent as UTC *(INFERRED (rrrr))*.
    - *`cascade`* (`ALL` 498, `PREVIOUS` 413): a list of the layer's own values is narrowed by the other clauses'
      answers, or by those before it, and drawn again as they change; what was chosen in it stays where it is still
      among the values. Clauses join with AND for this *(INFERRED (ssss))*.
    - *`collapseFilterExprs`* (739 filters that ask): what the filter asks is folded under *Show what it asks*, a
      button that says whether it is open.
    - *The filters' icons* (6,657 of 10,327 filters): beside the name, as an image mask in the text's colour or the
      author's, so nothing in the SVG runs; on a pressed button it takes the button's colour.
    A time-only clause still uses its stored SQL: this server has no time-only field to compare with.
    **INFERRED (rrrr):** a moment the reader picks is in their own time zone, as the browser's picker shows it, and the
    server is asked in UTC; a picked minute takes in its 59 seconds, as a picked day takes in its whole day.
    **INFERRED (ssss):** a cascaded list is narrowed by the other answers all together (AND), whatever the filter's own
    `logicalOperator`: a list narrowed by *either* answer would offer values that cannot be chosen with them.

    **Step 26, built 2026-12-22 — Select by attributes.** The survey's Select widgets name their layers in `mapInfo`,
    one entry a map's data source; 37 turn `enableAttributeSelection` on there, and a layer of such an entry that
    carries `sqlExpression` can be selected by it. The reader's Select widget now has a form for it under *Select by
    attributes*: a choice of layer where more than one has an expression, the author's hint (`sqlHint`), and what the
    expression asks, drawn with the Filter's and the Query's controls (step 25: lists of the layer's values, a range,
    a relative day, `cascade`). *Select them* asks the layer with the expression, its own definition expression and
    the page's filters; what matches is the layer's new selection, outlined on the map and shared with the tables
    and lists reading it, and the other layers keep theirs. A clause left unanswered is left out, as a Query's is;
    an expression with nothing left selects nothing and says to answer first, and one that asks nothing is run as
    it is stored. A layer with
    no expression is not offered: there is nothing to ask. ~~Not done: a Select with no map (`useMap: false`, 20),
    whose layers are in `dataAttributeInfo` and whose selection would go to readers that no map names, and
    `allowGenerated`, which would let it select in another widget's results — no widget here publishes its results
    as a data source yet.~~ *(Step 51. `allowGenerated` turned out to be about layers added at run time, not about
    another widget's results: Portal's developer guide says users cannot select in output data sources.)*

    **The fifth-round repairs of steps 25 and 26 (ux review 20, 2026-12-22).** A number asked of the reader — by a
    Filter, a Query or a Select — is typed into a text field and read as the page's language writes numbers, by the
    same reader the builder's distance field uses (`typedNumber`, moved into the runtime from the builder): "1,5" is
    one and a half in Turkish, Arabic-Indic digits are digits, and "0x5" and "5e0" are refused as they are there. A
    number field had dropped "1,5" and "١٠" to nothing, and the script's own English sentence reached the reader. What
    is not a number is now marked at its field, with the reason under it in the page's words, and nothing is run; a
    Filter keeps what it had until the field reads. *So many days* with no number, or 0, is no answer rather than
    "the last 0 years", which had hidden every row. A list narrowed by another answer keeps its element, so the
    reader's focus is not dropped while it is narrowed. In Select by attributes the author's hint describes the form,
    a layer that asks nothing says the expression it selects by, and the sentence saying what was selected is scrolled
    into the widget's view. The builder's distance field, refusing a value, keeps the distance it had rather than 0.

    **Step 27, built 2026-12-22 — a Query by what another layer has selected, and its arrangement.** 3,070 Query
    widgets in the survey:
    - *The spatial filter's own flag* (`useSpatialFilter`): 339 queries name spatial filter types and write no flag.
      The filter is now off only where the flag says `false` *(INFERRED (tttt))*.
    - *`spatialRelationUseDataSources`* (127 queries): the Where choice gains *Related to what is selected in
      another layer*. The reader picks the layer, the relationship (among the query's `spatialRelations`, in Portal's
      order; *intersects* where it names none) and, where `spatialRelationEnableBuffer` allows one, a distance. The query is asked with the other layer's
      selected shapes, as Select's selection-by-shapes asks (step 24); nothing selected there is said, not run.
    - *`arrangeType` `INLINE` and `POPPER`* (18 and 23 with more than one query): a row of buttons, one a query, with
      the query chosen under it *(INFERRED (uuuu))*.
    **INFERRED (tttt):** a query that names spatial filter types and writes no `useSpatialFilter` uses them: the flag
    is written only by builders newer than those types, and 339 queries would otherwise lose a filter their author set.
    **INFERRED (uuuu):** a `POPPER` arrangement is drawn as the row of an `INLINE` one: a panel that closed when the
    reader drew a shape on the map would lose the shape.

    **Step 28, built 2026-12-22 — what a Query's results show.** The results are now read as the widget sets them:
    - *The pop-up's title and fields* (`resultDisplayType` `PopupSetting`): a result is titled as the web map's
      pop-up titles it and lists its visible fields; Arcade expressions in it are not run.
    - *Expanded or not* (`resultExpandByDefault`): `false` gives each result *Show details*, a button that says
      whether it is open; with no setting the first three fields are shown, as before.
    - *Several results chosen* (`resultSelectMode` `Multiple`): each result is a pressed-or-not button, and the count
      chosen is said.
    - *Download* (`allowExport`): *Download the results (CSV)* writes up to 2,000 rows, with a byte-order mark so a
      spreadsheet reads the page's letters.
    ~~Not done: a result's own symbol on the map (`resultSymbol`), and the results as a data source other widgets
    read (`outputDataSourceId`, read by 12 of 3,070 experiences).~~ *(Step 51: the output is built; `resultSymbol`
    is in none of the corpus' 462 queries that a survey of 2026-12-24 read, so there is nothing to read.)*

    **Step 15, built 2026-12-22 — what a Near Me searches from, and how it lists.** 1,626 Near Me widgets in the
    survey (format §5.17). They are now read:
    - *A line and an area as the location* (`sketchTools`: `showPolyline` true in 906, `showPolygon` in 975). Each is
      a button beside the point. A line or an area is drawn by clicks, or by the keys as Draw's are (Enter adds the
      map's centre, Shift+Enter finishes, Escape stops). What lies within the distance of it is found, and a distance
      of nothing finds what the shape touches. Where `showPoint` is false, neither a point nor the map's centre is
      offered.
    - *The tool pressed when the widget opens* (`activeToolWhenWidgetOpens`, `point` in 322): pressed at load,
      without taking the focus from where it was.
    - *An address to search from* (`showInputAddress`, true in 1,468): a field, shown only where the organisation has
      a geocoder on this server *(INFERRED (kkkk))*, which searches from the place it finds first.
    - *Sorting by a field* (`sortFeaturesByDistance` false, 624, with `sortFeatures`): a layer's list in the field's
      order, ascending or descending; the distance is still shown.
    - *Grouping* (`groupFeaturesEnabled`, 320; `subGroupFeatures`, 31): a layer's list under a heading for each value
      of the field, with its count, in the field's order or largest first (`sortGroupsByCount`) *(INFERRED (jjjj))*;
      a record with no value is under the widget's `noValueGroupLabel`, or *No value*. A subgroup is a second heading
      level, read the same way.
    **Not done:** ~~the `summary` analysis type (245)~~ *(step 22)*, ~~the reader's own location~~ *(step 33)*, ~~the builder's own
    settings for these (it keeps what came)~~ *(step 63)*, and the rest of the list above *(item 26, which says what is
    left)*.

    **Step 63, built 2026-12-24 — Near Me's own settings in the builder.** The ways to choose the location — a point
    (with the map's centre and the reader's own location), a line, an area — are switches written as `sketchTools`;
    the address as `showInputAddress`, with a note that it is shown only where the organisation has a geocoder; the
    tool pressed on opening is chosen among those offered (`activeToolWhenWidgetOpens`), and one switched off stops
    being it. A widget left with no way to choose a location at all says so under the switches. Each layer that
    lists what it finds sets how: sorted by distance or by a field and its order (`sortFeaturesByDistance`,
    `sortFeatures`), grouped by a field with the groups in its order or largest first and the heading for records
    with no value (`groupFeatures`), and then by a second field (`subGroupFeatures`) that cannot be the first. A
    layer's ids are not offered: a group per object id lists every record under its own heading. Check
    `exb_nm63_check.py`, en, tr and ar.

    **Step 64, built 2026-12-24 — Near Me draws and writes as its author set it.** The search area takes the widget's
    `searchAreaSymbol` (1,060 of 1,212 widgets): its fill and border colours with their transparency, its border's
    width and dashes. What the reader sets as the location — the point, the line or the area — is drawn in the
    widget's `highlightColor` *(INFERRED (ccccccc))*, unless that colour is transparent, as in 73, where the page's own
    is kept so the location can still be seen. The prompt and the no-results message take the author's bold, italic,
    underline, strike, a size other than the builder's 12 px and a colour that is not the theme's own *(INFERRED
    (ddddddd))*. The builder sets each layer's display field, whether its results are drawn on the map, and their
    colour (`displayField`, `highlightResultsOnMap`, `highlightColorOnMap`).

    INFERRED (ccccccc): the general `highlightColor` is Portal's *Sketch color*, which Esri's page for the widget says
    colours "points, lines, and polygons drawn with the widget's sketch tools"; the page names no other general colour,
    and a per-layer *highlight color* already colours the results.
    INFERRED (ddddddd): the author's font family is not followed. Avenir Next, Esri's own face, is the face of both texts in 1,064 of
    the 1,212 widgets — the builder's default, not a choice — and a face the reader's machine lacks would fall back to
    one the page does not use. Sizes of 12 px, the builder's default, and the theme's colour variables are likewise
    defaults, not choices.
    **INFERRED (jjjj):** groups sorted by count put the largest first, because a reader who asks for groups by count
    is asking where most of what was found is.
    **INFERRED (kkkk):** the address field is drawn only where the organisation has a geocoder on this server, as
    Directions' geocoder source is answered (INFERRED (iiii)); with none, a field that can only fail is not offered.

    **Step 13, built 2026-12-22 — the Draw widget as the survey writes it.** The survey's 2,156 Draw widgets (format
    §5.16) are now read beyond their five shapes:
    - *Text and freehand.* `text` (1,323) places the words typed in the panel where the map is clicked, or at its
      centre by Enter; without words it is refused and the field given the focus. `freehandPolyline` and
      `freehandPolygon` (about 300 each) are drawn by dragging, and by the keys as a line is.
    - *Measurements on the map.* Where the widget measures (1,138), each drawing's length, area or place is drawn
      beside it in the widget's font size, colour and halo, and said. The units are the ones the widget switches on
      (`activated`, or `actived` as most spell it). Where a kind has two or more, the reader chooses among them, and a
      new choice relabels every drawing. The decimals are the widget's, 5 for a point and 3 for a line and an area
      where it gives none, as 1,806 do. A point's place is in decimal degrees or degrees, minutes and seconds.
    - *A colour.* Each drawing keeps the colour chosen when it was drawn, from five named ones.
    - *Redo* puts back what Undo took; a new drawing or Clear forgets it.
    - *Toolbar* (562) draws the tools, the style and the edits in one row that wraps.
    - *The builder* lists the five shapes and text for a new widget, as 978 do, offers freehand and text, and writes
      `arrangement`.
    **Not done:** ~~editing or moving a drawing once made, symbols beyond a colour (line width, fill, marker shape),
    snapping,~~ ~~the grid~~ *(step 55)*, ~~tooltips~~ and the other `drawOptions`, ~~import and export (`enableExport` 130,
    `enableImport` 82)~~, ~~`layerListMode`~~, 3D, and ~~the builder's own settings for units and decimals (it keeps what
    came)~~. *(Struck 2026-12-22: step 29; 2026-12-24: step 54.)*
    **INFERRED (eeee):** with no unit switched on, a length or an area is given in the metric unit its size suits and
    a point in decimal degrees — the first as the runtime already measured — because the 1,562 widgets that switch
    none on still measure. **INFERRED (ffff):** `decimalPlaces` is the most decimals shown, not a fixed count: *1,000 m*, not
    *1,000.000 m*. **INFERRED (gggg):** the hemisphere letters of a place (N, S, E, W) stay as letters in every
    language, as a map's labels do.

    **Step 29, built 2026-12-22 — changing a drawing, its look, snapping, the measurement while drawing, and a file
    of drawings.** Of the survey's 2,229 Draw widgets, 1,077 write `drawOptions`:
    - *Changing a drawing.* *Change a drawing* — Portal's Draw documents selecting a drawn graphic to move, reshape or
      delete it — lets the reader click a drawing to choose it, drag it to move it and drag its corners to reshape it. Without a
      pointer, *Previous drawing* and *Next drawing* choose one (the map pans to it), *Move this drawing to the map's
      centre* moves it as the tools draw, by panning the map first, and *Delete this drawing* or the Delete key takes
      it away. A chosen drawing is drawn with a white band and a dashed line round it, and is said with its place in
      the order drawn, its kind and its measurement.
    - *Its look.* An outline's width (thin, medium, thick, very thick) where a line or an area is drawn, a fill (none,
      light, strong) where an area is, and a point's shape (circle, square, triangle) where a point is. They apply to
      the next drawing, and to the chosen one while changing.
    - *Undo of every step.* Undo and Redo now take back and put back a move, a reshape, a new look, a deletion, a
      file's drawings and Clear, not only the last drawing.
    - *Snapping* (`featureToFeatureEnabled` 971 of 1,058, on at first in 138): a switch that snaps what is drawn or
      reshaped to the other drawings and to the features of the layers the map shows *(INFERRED (vvvv))*.
      `Prescriptive` (80) fixes it at the widget's default.
    - *The measurement while drawing* (`tooltipEnabled` 981, on at first in 230): a line's length or an area's size
      beside the pointer as it is drawn, in the units chosen, whether or not the widget labels its drawings. It is for
      the eye only; the status line says each point as before.
    - *A file of drawings* (`enableExport` 130, `enableImport` 82): *Download the drawings (GeoJSON)* writes them in
      degrees with their kind, colour, width, fill, shape and words; *Add drawings from a file* reads a GeoJSON file
      of at most 5 MB — this one or another program's — each part of a multi-part geometry a drawing of its own, at
      most 1,000, and fits the map to them *(INFERRED (wwww))*.
    **Not done:** ~~the grid (`gridEnabled` 931) and geometry guides (`geometryGuidesEnabled` 949), which are the 3D-era
    sketch aids of the ArcGIS Maps SDK and have no OpenLayers counterpart here~~ *(corrected 2026-12-24: that reason
    was wrong — the SDK offers both on a 2D map, and what OpenLayers lacks is only a ready-made one; built in step 55)*;
    ~~the snapping layers chosen one by one (`defaultSnappingLayers`, a list in 153); segment labels
    (`segmentLabelEnabled`, 8); rotating and scaling a shape as a whole~~ *(step 54)*.
    **INFERRED (vvvv):** a widget that writes no `drawOptions` (1,152 of 2,229, written before those settings existed)
    offers neither snapping nor the measurement while drawing, nor a file; and snapping takes in the reader's own
    drawings as well as the map's features, as one switch, because the survey's settings name no separate switch for
    the drawings and a line that cannot meet the area it was drawn from is the first thing a reader notices.
    **INFERRED (wwww):** the file is GeoJSON. Portal's documentation does not name the format its Draw widget writes,
    and GeoJSON is the one a reader can open elsewhere; a drawing's look travels in its properties under Draw's own
    names, and a file without them is drawn in the defaults.

    **Step 54, built 2026-12-24 — the layers snapped to, each segment's length, turning and sizing a drawing, the
    drawings among the map's layers, and the builder's units and decimals.** Counted again over 592 distinct Draw
    widgets, of which 383 write `drawOptions`:
    - *The layers snapped to* (`defaultSnappingLayers`, a list in 125 of 375). Read as Edit's `defaultSnapLayers` are
      (step 52): the map's layers the list names are snapped to at first, and each of the map's layers is a switch
      under *Layers to snap to* unless the widget is `Prescriptive`. The Draw's own drawing layer, which Portal names
      in the list too, is not a switch: the reader's drawings are always snapped to *(INFERRED (oooooo))*.
    - *Each segment's length* (`segmentLabelEnabled`, 6 of 218; on at first in 4). A switch, *Show each segment's
      length*, puts the length of every side of a line or an area at its middle, on the drawings and on the one
      being drawn, in the unit and decimals the widget gives lengths in. A shape of more than 60 segments — a
      freehand one — is not labelled side by side *(INFERRED (pppppp))*.
    - *Turning and sizing.* With a drawing chosen to change, *Turn left* and *Turn right* turn it 15° about its middle,
      *Make larger* and *Make smaller* make it a quarter larger or a fifth smaller, each a step Undo takes back. Not
      for a point or a text. Portal draws handles to drag for both; buttons are what a keyboard and a screen reader
      can use, and a reader who drags still has the corners *(INFERRED (qqqqqq))*.
    - *The drawings among the map's layers* (`layerListMode`, `show` in 180 of 535, `hide` in 355). The drawings are
      listed in the map's Map Layers, and in its own layer list, under the widget's label, to be hidden and shown
      there. The list now draws itself again when a layer comes or goes, so the layers Add Data and Analysis add
      while the page is open are listed too, which until now they were only if they came before the list was drawn.
    - *The builder* writes units for each kind (`measurementsUnitsInfos`, spelt `actived` as Experience Builder writes
      it now, the older `activated` dropped so the two cannot disagree), decimals for each kind from 0 to 10, and
      whether the reader is offered snapping, the measurement while drawing, each segment's length, a download and
      a file to add from, and whether the drawings are listed among the map's layers. A switch taken off also takes
      off its `default…`.

    INFERRED (oooooo): the reader's own drawings are snapped to whatever the snapping list names, as before step 54,
    because the list's drawing-layer entry names a layer that is made afresh on every visit, and a reader drawing
    next to their own shape expects it to hold.
    INFERRED (pppppp): a shape of more than 60 segments is not labelled segment by segment, because its segments are
    the pointer's steps rather than sides the reader chose, and sixty labels cover what they label.
    INFERRED (qqqqqq): turning and sizing are buttons, by 15° and by a quarter, rather than Portal's handles, because
    a handle is for a pointer only; the steps are what a reader can count, and Undo takes each back.

    **Step 55, built 2026-12-24 — the grid and geometry guides.** Offered in 279 and 292 of 372 widgets writing them;
    on at first in 41 and 85.
    - *Show a grid and snap to it.* While a shape is drawn or a drawing changed, a grid is drawn over the map in steps
      of 1, 2 or 5 times a power of ten of the map's units, the smallest at least 32 pixels apart, every fifth line
      darker. It is drawn again as the map moves and goes when the tool is put down. The pointer is taken to a crossing
      within 10 pixels, or to the one line within 10 pixels *(INFERRED (rrrrrr))*.
    - *Snap straight on and at right angles.* While a line or an area is drawn, the pointer is held to the line through
      the last corner straight on from the side before it, or at a right angle to that side, when it comes within 10
      pixels of one; the guide is drawn dashed while it holds *(INFERRED (ssssss))*.
    - A feature or drawing snapped to wins over both: the grid and the guides move the pointer first, and snapping then
      looks from there.
    - *The builder* offers both, beside the other offers of step 54.
    INFERRED (rrrrrr): the grid's steps are in the map's units — Web Mercator metres on most maps, which are not ground
    metres away from the equator — because the grid is a drawing aid for straight and even shapes, not a measure; and
    its spacing follows the zoom, as the SDK's grid does when it is left to scale itself.
    INFERRED (ssssss): the guides are the two the SDK documents first — straight on and at right angles to the last
    side — and not the parallels to other sides or to the map's features, which a reader would need to be shown before
    they could use.

    **Step 30, built 2026-12-22 — what an Edit widget adds with, snaps to, and keeps beside a feature.** Of the
    survey's 791 Edit widgets:
    - *Templates.* A layer's feature templates — its own and each type's — are each a button by the template's name,
      with its description, and the layer's name under it where there are several layers. Adding with one sends the
      template's attributes with the new feature. A layer with no templates, or only the one named after it with no
      attributes, which is what this server writes for every layer, is one button by its name, as before. Where there
      is more than one, the widget's search over them (`templateFilter`, true in 551 of 747) filters them as typed.
    - *Snapping* (`selfSnapping` 67 of 784, `featureSnapping` 111 of 782): a switch for each the widget offers, to the
      feature being drawn and to the features of the map's layers, on at first where `defaultSelfEnabled` (32) or
      `defaultFeatureEnabled` (78) says so; `PRESCRIPTIVE` (35) fixes them there.
    - *The measurement while drawing* (`tooltip`, true in 555 of 748; on at first in 29): as Draw's, step 29.
    - *One point of a shape by the keys.* For a line or an area, *Previous point* and *Next point* choose one of its
      points, marked on the map, and *Move this point to the map's centre* moves it there — the keyboard's way to
      reshape what the pointer reshapes by dragging (WCAG 2.5.7).
    - *Attachments*, where the layer has them (`hasAttachments`): a new feature's files are chosen before Save and
      uploaded when the server has given it an id; an existing feature's are listed with their size, downloaded, and
      deleted after a confirmation in place. The server's `addAttachment`, `deleteAttachments` and attachment
      endpoints, already there for ArcGIS clients, are what is called.
    - *Related records* (`relatedRecords`, true in 576 of 746): a feature's records in each of its layer's
      relationships are listed under it, read by `queryRelatedRecords`.
    **Not done:** ~~attribute-only mode (`editMode: ATTRIBUTE`, 107), which picks a feature from a table or list rather
    than the map; adding, changing or removing a related record (the list is read-only); batch editing (`batchEditing`
    true in 138)~~ *(step 52)*, ~~copy and paste (50), split (22) and merge (2), which need the server's geometry operations wired to
    the widget~~ *(step 53)*; ~~grid snapping (24) and segment labels (6), for the same reason as Draw's grid~~ *(step 56;
    the reason was withdrawn with Draw's, step 55)*; ~~editing other readers'
    changes as they arrive (`liveDataEditing`, 39); opening a chosen feature with its shape ready to reshape
    (`initialReshapeMode`, 69) — a chosen feature is reshaped at once here, so nothing is missing but the setting —
    and the snapping layers chosen one by one (`defaultSnapLayers`)~~ *(step 52; `liveDataEditing` was misread here,
    see (ffffff))*.

    **Step 31, built 2026-12-22 — a Directions' preset stops, barriers, way of routing, suggestions and print.** Of the
    survey's 341 Directions widgets:
    - *Preset stops as the survey writes them.* `presetStart` and `presetEnd` (6 and 5 with a place) are
      `{ name, geometry }` with the geometry in Web Mercator; they were read as `{ x, y }` in degrees, so none of them
      opened with its stops. Both are read now, and a point off the world is no stop.
    - *Barriers* (`routeConfig.barrierLayers`, 15 of 222): the points of each layer named are sent as the solve's
      `barriers`, at most 250 a layer, and the route found says how many it goes round. A line or an area layer is
      named as one this route service cannot go round: this server takes point barriers only (`NaParameters`
      refuses `polylineBarriers` and `polygonBarriers`).
    - *The way of routing.* *Route by* time (fastest) or distance (shortest), sent as `impedanceAttributeName`
      (`TravelTime` or `Kilometers`); changing it after a route takes the route away, as a changed stop does
      *(INFERRED (xxxx))*.
    - *Suggestions while typing* (`suggestionConfig`, 105): from three letters and a pause, the places the widget's
      sources name — at most its `maxSuggestions` from each — are listed under the field; their number is said, Down
      goes to the first, and choosing one sets the stop. A coordinate is not looked up.
    - *Print.* *Print the directions* prints the stops, the length and time, the steps and, where the map's pixels can
      be read, the map as drawn; the rest of the page is hidden for the print and given back after.
    **Not done:** saving the route (`enableRouteSaving`, true in 4 of 25), which in ArcGIS writes a Route Layer item —
    nothing here reads one, nor a feature collection, so a saved route would be an item no map can open; ~~line and
    area barriers, for the server reason above~~ *(step 57)*; travel modes beyond time and distance (walking, trucking), since this
    server's route service has one network and publishes no `supportedTravelModes`; ~~`showRuntimeLayers` (3)~~ *(step 57)*.
    **INFERRED (xxxx):** where the route service publishes no travel modes, the two costs it does have — time and
    distance — are offered as the reader's choice, time first, because ArcGIS's own default mode is the fastest and a
    choice of one would be no choice; the words are *Time (fastest)* and *Distance (shortest)*, which say what each
    does rather than naming a vehicle the network does not model.

    **Step 57, built 2026-12-24 — line and area barriers, the barriers counted on the way, and the route among the
    map's layers.**
    - *Line and area barriers.* A barrier layer of lines or areas is no longer passed over: its features (at most 250
      a layer) are sent as `polylineBarriers` and `polygonBarriers`, and this server's own route service now reads
      them ([ADR-322](ADR-322-a-network-analysis-service-over-a-line-layer.md) §5.6, amended the same day): a line
      closes every street it crosses, an area every street its edge crosses or that lies inside it. A route service
      that still refuses them — one backed by the routing engine — is asked again without them, and the layers are
      named as ones it cannot go round, as before.
    - *The barriers counted.* *It goes round N barriers* counted the barriers within about a kilometre of the route
      found, so one that closed a street the route would have taken, and sent it the long way far from there, was not
      counted (the ux round's *still not done*). The count is now of the barriers standing on the route found with no
      barriers — the way they turned it from — within 30 metres, or crossing it, or, for an area, holding part of it.
      It costs a second solve, made only where there are barriers.
    - *The route among the map's layers* (`showRuntimeLayers`, true in 3 of 28): the route and its stops are listed in
      the map's Map Layers, to be hidden and shown there, as the drawings of a Draw are (step 54).
    **Still not done:** saving the route and travel modes, for the reasons above.

    **Step 32, built 2026-12-22 — a print's north arrow, and its scale as the reader writes it.** Of the survey's
    25,930 Print templates:
    - *The north arrow* (`enableNorthArrow`, true in 19,901 of 22,650) is a choice under More options, on unless the
      template's `layoutOptions.elementOverrides` turns its `CIMMarkerNorthArrow` off (2,910), on its own or inside a
      group's `elements`. Turned off, the print is sent with that override — the public Export Web Map
      specification's member — and **this server's print service now reads it**: `WebMapPrintRequest.NorthArrow`,
      and `PageFurniture` leaves the arrow off. Every layout here had drawn one regardless; the comment that said they
      had none to turn off was wrong, and is gone.
    - *The scale to print at* is typed as the reader writes a number — "30.000" in Turkish is thirty thousand —
      where a number field had read it as thirty or refused it.
    **Not done:** ~~custom text elements (`enableCustomTextElements` true in all 25,831, with names in about 70 — a
    subtitle, notes, a reference), which fill text boxes that Esri's layout files define and this server's layouts do
    not have; the legend, scale bar and other elements in `elementOverrides` beyond the arrow (the legend is already
    turned off by `legendOptions`)~~ *(step 59)*; a datum transformation (`enableDatumTransformation`, true in 6),
    which the print service would have to apply when reprojecting; Esri's own layout items (`customLayoutItem`, 21)
    and reports (`supportCustomReport`, 157).

    **Step 59, built 2026-12-24 — a template's custom texts, and its element overrides as written.**
    - *Custom texts.* A template's `layoutOptions.customTextElements` — a list of one-name objects, `[{"Subtitle":
      ""}]` — is offered under More options, a text field for each, labelled with the name the author gave it and
      holding its value, where the template offers them (`enableCustomTextElements`); the print is sent them as
      typed. This server's print service now reads them ([ADR-265](ADR-265-the-server-prints-a-web-map.md) §5.2,
      amended the same day) and sets the values on one line under the title *(INFERRED (zzzzzz))*.
    - *Element overrides.* The template's `elementOverrides` are sent as the template wrote them, with each north arrow
      in them — alone or in a group — shown or not as the reader chose; before, only an arrow turned off was sent, under
      a name of its own, and the template's other overrides were dropped. The print service now also reads a scale bar
      or scale line turned off, and a legend turned off.
    **Still not done:** a datum transformation, Esri's layout items and reports, as above.

    INFERRED (zzzzzz): the custom texts are set under the title, joined with a middle dot, at most six — a layout of
    this server's has one title band and no named boxes, and a value the reader typed and was not printed would be a
    field that does nothing.


    **Step 33, built 2026-12-22 — Near Me from where the reader is, a result's details, the way there, and a download.**
    - *My location*: beside "Use the map's centre", the browser's own location is searched from, where the widget
      offers a point *(INFERRED (yyyy))*. A browser that will not share it, or cannot, is said so, with a point on
      the map offered instead.
    - *The distance* is typed as the reader writes a number, as Select's and the Query's are since round 21.
    - *A result's details* open under it: the fields its layer's pop-up shows, or the layer's own where the pop-up
      names none, each value said as the pop-up says it — a date as a date, a coded value by its name.
    - *The way there*: from the search location — the point, or the nearest part of a line or area — to the nearest
      part of the result, by the organisation's route service, with the length and the time under the button and the
      route drawn on the map. Where the organisation has no route service, or none reaches the result, it is said.
    - *A download*: a layer's results as CSV with the fields the widget names (`fieldsToExport`, in 5,931 of 6,436
      layers), `esriCTApproxDistance` (1,536) as the distance column in the search's unit, nearest first, a date as
      ISO 8601, with a byte-order mark so a spreadsheet reads the letters.
    - *The distance reaches as far as it says.* A layer in Web Mercator is filtered by the server in that
      projection's metres, so around Ankara a 3.5 km search had reached 2.7 km while the list said each result's true
      distance. The page now asks as far as the place's latitude stretches the metres and leaves out what lies beyond
      the true distance. The server's meaning, and Select's and the Query's distance searches that share it, are
      [D-653](../architecture-debt.md).

    **INFERRED (yyyy):** the reader's own location is a way to search wherever the widget offers a point. ArcGIS's
    Near Me searches from the map's My Location when it is on; a page here has no My Location of its own to share,
    and a button that asks the browser is the shortest equivalent. Nothing is kept: the place is used once, for the
    search, and is not sent anywhere but the layer's query.

    **Step 34, built 2026-12-22 — Coordinate Conversion's labels, patterns, address, and the poles.** Of 459 widgets:
    - *A label* the author changed (38) is shown as written; one left at the builder's English default is said in
      the reader's language.
    - *A pattern* the author changed (20 widgets — Google Maps' "Y, X" and its Street View address, longitude
      first, minutes without seconds' marks) is followed, its letters standing for the parts (Y and X the degrees,
      A–D minutes and seconds, N and E the hemispheres; Z, B, S, X and Y for UTM's and MGRS's parts). A run of
      letters is the place's only if every letter in it is one of them, so "Nord" stays a word and "ZSXY" is four
      parts. The defaults keep Studio's spaced notation *(INFERRED (zzzz))*.
    - *`xy` is longitude and latitude*, signed: the builder labels it "Long-Lat" in 318 of 328 and its pattern is
      "X°, Y°". **This corrects item 29 above**, which had shown the map's own Web Mercator metres; a reader copying
      the row into Google Maps got a number it could not read. A widget whose input is `xy` (41) reads a typed pair
      longitude first, and its hint and example say so.
    - *The address* (shown in 250): the place's address by the organisation's first geocoder on this server — the
      widget names Esri's World geocoder, as Directions' sources do — in full where the widget asks (94). An address
      typed in the field is looked up the same way when it is not a coordinate: one match is gone to, several (up to
      the widget's `maxSuggestions`, at or above its `minCandidateScore`) are offered to choose from.
    - *The poles*: north of 84° and south of 80° S, UTM is UPS — the letter (A, B, Y, Z) and the easting and
      northing — and MGRS and USNG use the polar squares of the same standard (NGA TM 8358.1); the North Pole is
      ZAH, the South Pole BAN. Both are read back when typed.
    **Not done:** ~~a datum other than WGS 84~~ *(not a gap: the format has no key for one — none of the 1,074
    notations of the 157 widgets of the corpus of 2026-12-24 carries a datum, a wkid or a spatial reference, so there
    is nothing to read)*; Esri's "basemap" notation, which no widget in the survey shows; ~~the builder does not yet
    edit labels or patterns — they are read as the author wrote them in ArcGIS~~ *(step 60)*.

    **Step 60, built 2026-12-24 — the builder edits Coordinate Conversion's labels and patterns.** Under each notation
    shown, a group named for it holds its label — empty is the builder's own, which the page says in the reader's
    language — and, but for the address, its pattern, with the letters the pattern takes said once under them; empty
    is Studio's notation. Both are written where Portal's builder writes them (`outputSettings[].label`,
    `currentPattern`, keeping `defaultPattern`). *Address* is offered among the notations *(INFERRED (aaaaaaa))*, and a
    notation added to the list — Address, or one a new widget starts without — takes the builder's own label rather
    than its name in capitals, which the page had shown as an author's label ("ADDRESS", "XY").

    INFERRED (aaaaaaa): Address is offered in the builder although a new widget starts without it (format §5.20),
    because 132 of the 157 widgets of the corpus show it, and the page answers it with the organisation's geocoder or
    says there is none.

    **INFERRED (zzzz):** a pattern the author left at the builder's default is not followed literally. The default
    patterns run a degree sign into the hemisphere letter ("39.92080°N"); Studio's notation spaces them and uses the
    prime and double prime, which screen readers say as minutes and seconds. Only a pattern the author changed says
    something the author meant.

    **Step 35, built 2026-12-22 — My Location's compass and track.** Of 235 widgets:
    - *Which way the reader faces* (`showCompassOrientation`, true in 63 of the 91 that say): a pointer beside the
      mark, turned with the map, and a sentence under it — "Facing north-east (45°)" — from the device's heading
      while it moves, else from its compass (Chrome's absolute orientation, Safari's compass heading, which Safari
      asks the reader for on the press that starts it). A relative orientation says nothing of north and is not used.
    - *A track* where the widget follows the reader and says how often to record (`watchLocationSettings`, 20): a
      point each so many feet or metres moved, or each so many seconds, drawn as a dashed line under the mark. Where
      the widget says `manualPathTracing` (12) the reader starts and stops it; else it is recorded while the location
      is shown *(INFERRED (aaaaa))*. The box under it says how many points and how long; the track downloads as CSV
      with the fields the widget names (`selectedFields`, 87: time, latitude, longitude, altitude, speed, heading,
      accuracy, the line it is on) and is cleared by the reader. It stays in the page and is sent nowhere.
    - *Zoom and mark*: `zoomToLocation` false (4) leaves the scale as it is, `highlightLocation` false (11) leaves
      the mark off *(INFERRED (bbbbb))*; the widget's time-out (`timeOut`, 13) is how long a fix is waited for.
    **Not done:** ~~the track as a layer in the map's layer list (`showRuntimeLayers`, true in 4)~~ *(step 61)* and
    ~~saving it to a feature layer, which ArcGIS does from that layer's own menu~~ *(step 50: My Location's data
    actions act on the track's points, and Save to My content makes them an item of the reader's own, CSV or GeoJSON,
    which the portal publishes as a hosted feature layer like any other file — INFERRED (bbbbbbb))*.

    **Step 61, built 2026-12-24 — the track among the map's layers.** Where My Location records a track and says
    `showRuntimeLayers`, the track is a row of every Map Layers on the same map, named *Track* in the reader's
    language, and its box hides and shows it there, as Directions' route (step 57) and Draw's drawings (step 54) are.
    Without the key nothing is listed, which is how the 231 other widgets of the survey have it.

    INFERRED (bbbbbbb): saving the track to a feature layer is the item Save to My content makes from the track's
    points (step 50) and the publishing every CSV or GeoJSON item already has, rather than a layer written in one
    step from the track's own menu, because the page has no editable layer to write into that the reader did not
    choose, and an item is the reader's to publish, keep or delete.

    **INFERRED (aaaaa):** a track the widget does not say is the reader's to start (`manualPathTracing` false or
    absent) is recorded from the moment the location is found until it is turned off, which is what a widget that
    names an interval and no button can mean. It is said when it starts, so a reader is not recorded unawares.

    **INFERRED (bbbbb):** `highlightLocation` is whether the reader's location is marked on the map. It is read from
    the configuration's shape — the mark's colour, compass and accuracy circle (`highlightInfo`) appear with it in
    every widget that has both — and not from any published description, which this survey did not find. Off, the
    location is still found, followed and recorded; only the mark is not drawn.

    **Step 36, built 2026-12-22 — Swipe between two web maps, across the map, and through a list of layers.** Of 661
    widgets:
    - *Two web maps* (`SWIPE_BETWEEN_WEBMAPS_OR_WEBSCENES`, 100, 90 of them on a map with two): the map draws its own
      web map, and the swipe draws the other into it — its basemap and feature layers, styled as the map widget styles
      its own, under the map's layers so what other widgets draw stays on top — on the side the widget's order
      (`mapUseDataSourcesOrderList`) puts it. Each side is named by its web map. **This was refused before**, with a
      sentence saying so. A web scene is not swiped *(2026-12-24: a Map widget draws a scene since step 83; Swipe still does not)*.
    - *Across the map* (`SIMPLE_VERTICAL` and `ADVANCED_VERTICAL`, 14): the divider is a line from side to side, the
      layers above and below it, the slider saying how far from the top.
    - *A scroll* (the advanced style with `scrollMapViewList`, 12): the layers listed are swiped in one over the last —
      the slider runs a hundred steps for each, the ones before the one being swiped drawn whole and the ones after it
      not at all — with Previous and Next buttons that go a layer at a time, and the slider saying which layer, by
      name, and how far.
    - *The sides' names* (`leadingLayersAlias` 91, `trailingLayersAlias` 79) head the lists, with which side each is;
      the lists are in a disclosure, open where the widget says (`detailsVisibility`, false in 362 of 460).
    - *The layers swiped are turned on* while the swipe is (`toggleLayerVisibility`, 123) and back as they were after;
      where the widget allows it (`isAllowDeactivateLayers`, 37), each layer in the lists has a box the reader clears to
      hide it.

    *INFERRED (ee)* holds for the divider across the map as it does for the one along it: top and bottom are the
    map's, in every language.

    **Step 37, built 2026-12-22 — Elevation profile: a line chosen from the map.** Of 676 widgets, 400 name line
    layers a reader may choose from (`profileSettings.layers`). Where any of them is on the map, the widget's home
    has a second button beside drawing, and a profile shown has one beside drawing another. Choosing takes a click on
    a line of those layers, or the line nearest the map's centre — from a button, or Enter on the map, so the map's
    arrow keys and Enter choose as they draw. Where the widget allows several (`selectionMode` other than `single`),
    each line chosen is said, by the layer's display field where it has one, and Finish (or Shift+Enter on the map)
    joins them end to end, each turned round where its far end is the nearer, into the one line that is sampled.
    Where it allows one, the line is profiled as soon as it is chosen. A line chosen twice is said rather than
    counted twice, and a click on no line is said. Cancelling (Escape) brings back the profile shown before, with its
    line. Neither the select tool nor the draw tool is made ready when the page opens (`isSelectToolActive`,
    `isDrawToolActive`): either would take the map's clicks from every other widget on it, which is the reasoning of
    *INFERRED (qq)*, confirmed, and holds for choosing as it does for drawing. **Not done:** more than one ground
    drawn at once — every one of the 16 widgets that name a second surface names Esri's or another server's, which
    this server does not draw; volumetric objects and assets, which are scene content.

    **Step 38, built 2026-12-22 — Add Data: zipped shapefiles, renaming and export.** A zip a reader chooses is read in
    the browser and never uploaded, as every other file is: its directory, then each `.shp` with the `.dbf`, `.prj` and
    `.cpg` of the same name beside it, inflated by the browser's own `DecompressionStream`. Each shapefile in the zip is
    a layer, named by the zip where it holds one and by its own name where it holds several. Points, multipoints, lines
    and polygons are read with or without Z and M, a polygon's holes put in the outer ring that holds them, and each
    record's row is its feature's attributes, in the code page the `.cpg` names — UTF-8 where it names none and the
    bytes are valid UTF-8, else Windows-1252 *(INFERRED (ccccc))*. Degrees, Web Mercator and UTM are read here, a UTM zone
    on ETRS89, NAD83 or ITRF as on WGS 84 *(INFERRED (ddddd): within a metre of it)*; any other system the `.prj` names —
    by an EPSG code, or by its definition alone as ArcGIS writes a national grid's — is projected by this server's
    GeometryServer, whose `project` now reads an `inSR` written as WKT as ArcGIS's does (it read only `outSR` so). A
    TUREF / TM33 shapefile and the same in UTM 36N land within 2.5 m of each other. A zip with no shapefile, one that is
    no zip, and a shapefile with no `.prj` whose coordinates are not degrees are each refused, saying why. An added
    layer is renamed in place where the widget allows it (`disableRenaming`, 131 of 1,279) — Enter or leaving the field
    keeps the name, Escape the old one — and exported as CSV, GeoJSON, KML or Esri JSON, in degrees, less the formats
    `notAllowedExportFormat` names and none where `disableExport` is set. The search leaves feature services out where
    `displayedItemTypeCategories` names no feature layers (16 widgets name the categories at all). **Not done:**
    export as a shapefile, a file geodatabase ~~or an item~~ *(built 2026-12-24, step 75)*, and Living Atlas, which is
    Esri's content.

    **Step 39, built 2026-12-22 — Basemap Gallery: the author's list, and thumbnails.** Where a gallery is `CUSTOM`
    (1,650 of 2,487), the basemaps its list names that are web maps of this portal are listed in its order, under the
    titles the author gave them; one named from another portal — Esri's, which most lists name — is passed over and
    counted in a line above the list. With none of them here, the organisation's gallery stands in, and the line says
    why. An author's list is the choice: OpenStreetMap and no basemap are offered only beside the organisation's gallery
    *(INFERRED (eeeee))*. Each row has its item's thumbnail, read with the reader's token as the console reads them,
    or a plain box. The builder chooses between the organisation's gallery and *Basemaps I choose*, which lists the web
    maps of the organisation's basemap gallery and the author's own to tick, in the order ticked.

    **Step 40, built 2026-12-22 — Coordinates: every system, its units, a placed point and Copy.** Every system the
    widget lists is offered: WGS 84, Web Mercator and UTM zones are read here, and any other is projected by this
    server's GeometryServer once the pointer rests, through the datum transformation the widget names
    (`datumWkid`, `transformForward`). Each is written in its display unit — decimal degrees, degrees and minutes, or
    degrees, minutes and seconds; metres, kilometres, feet or US feet — where a Web Mercator system shown in degrees
    shows WGS 84's, as 161 of the 1,065 Web Mercator entries surveyed ask. The decimals, thousands separators and order (`XY`: longitude, or x, first) are
    the widget's, or the system's where it overrides them. *Place a point* is a toggle: the next click on the map, or
    Enter on it for its centre, places a point that is held, marked and named while the pointer moves, until the button
    lets it go; *Copy* puts what is shown on the clipboard. Both are always offered *(INFERRED (fffff): the format has
    no key for either)*. They speak through a status line of their own; the position that follows the pointer is
    still in no live region. **Not done:** ~~elevation, which ArcGIS shows on a web scene only and the experience runtime draws no scene yet (Studio's scene viewer does; see the withdrawal under step 79)~~ *(shown on a scene since step 83)*.
    **The ux review of steps 27–28 (round 21) asked for, and got:** the Query's distance fields read as the reader
    writes a number ("1,5" in Turkish is one and a half, which a number field read as 15), as Select's was; the
    results chosen where several may be are the layer's selection — outlined apart on its maps and shared with every
    table and list reading the layer — where before nothing a reader could see changed; a relative day ("in the last
    so many years") stops at the first day of year 1 and the last of 9999 and writes its year in four digits, and a
    condition the server still refuses is said at the top of the Filter, with what was shown left shown, where before
    every table read "no data"; Reset clears the reason a field was wrong; the reason is scrolled into view; a value
    committed by Tab in the builder's settings goes on to where Tab was going; the experience's language is said only
    on the author's own words, not on the buttons around them, which are in the reader's Studio language (WCAG 3.1.2);
    a heading of author's words is isolated rather than turned by `dir="auto"`; switching queries says the last
    results were cleared.
    **The ux review of steps 29–40 (round 22, four reviewers) shipped** Print, My Location, Coordinate Conversion and
    Elevation, **and sent back** Draw, Edit, Directions, Near Me, Coordinates, Swipe, Add Data and the builder's
    basemap list. What it asked for and got: Draw's measurement no longer stays on the map after its sketch ends — the
    sketch's listeners were left on the geometry that became the drawing — nor falls outside the map on a right-to-left
    page, where an OpenLayers overlay is placed from the right edge (Edit's too); what Draw says is written a sentence
    to a node, so it is translated; the controls Draw shows on demand are brought into its view. Edit reads a number
    as the page's language writes it, as Print's scale already did ("1.234" in Turkish is 1234, where an integer field
    refused it and a decimal one would have stored 1.234); Escape closes an attachment's question; an attachment's
    Delete looks as the feature's does. Directions leaves out a barrier point a stop stands on — the route goes to
    it, and says so — where the solve failed and blamed the street; what it says of barriers is shown and printed,
    not only spoken, and counts only the barriers near the route; printing takes the page's width; on a phone the map
    is brought into view when a step is chosen or a point is to be picked; suggestions are a list the arrow keys walk;
    Clear goes back to the author's stops. Near Me counts and draws, dashed, the walk from the search point to the
    street and from the street to the feature, which the route service leaves out; nothing found is said once, with
    "Try a larger distance". Coordinates keeps a coordinate out of the page's translator, which turned its order and
    its unit round in Arabic; says the value the server answers when it comes; lets Escape go from anywhere in the
    widget; does not copy "Not available"; and reads no point more than 45° from a UTM zone's central meridian
    *(INFERRED (ggggg): the zone is stretched round the world past that, and a value there means nothing; a system
    the server projects is not yet held to the same bound, which is **not done**)*. Swipe's side names are
    translated; a scroll opens with its first layer whole *(INFERRED (hhhhh))*; the handle stays whole inside the map
    at the ends; across the map, Up moves the divider up. Add Data's Export is a visible disclosure; its buttons are
    named in the reader's language; adding from a search keeps the focus; a refusal is marked as one; a rename can be
    cancelled by touch; a CSV of lines or areas says it keeps no shapes; every control is 44 px on touch. The builder's
    basemap list shows the order readers get, numbered, with Move up and Move down, and marks one not on this portal;
    the reader says why a basemap is not listed — not on the portal, or a web map with no basemap. **Not done from
    the round:** ~~Draw's crosshair after a mouse click, Edit's touch sizes beyond its search and checkboxes, Elevation's
    readout beside the chart, its axis units and its joining note, Directions' scroll inside a scroll, My Location's
    disabled track button, and the Swipe across-style's value counting from the bottom~~ *(step 62)*.

    **Step 62, built 2026-12-24 — what ux review 22 left.** Draw's and Near Me's centre mark is the keys' aim, so a
    click or a tap on the map hides it and the next key brings it back; their own centre buttons keep it, by touch as
    by keys. Elevation writes the place the chart points at above it, as the slider already said it (hidden from a
    screen reader, which hears it once); without axis titles the last tick of each axis carries its unit ("860 m",
    "2 km"); lines chosen or sent that do not meet say they are joined by a straight piece, and how long it is — a gap
    under a metre is the lines' rounding and is not said; where lines can be chosen, its hint names both ways and the
    second button is the secondary one. My Location's Record a track is no longer a disabled button no key reaches: it
    waits with `aria-disabled` and the reason under it, "Show your location first.", which a press says. Swipe's
    across style counts from the bottom, so Up raises the slider's value and the divider together, and the slider says
    it is vertical. Coordinate Conversion isolates an author's label in a `bdi` kept from the translator rather than
    turning the whole term round, which set the Arabic list's labels against its edge; it and Near Me bring the map
    into view when a pick on it begins and it is off screen. Directions and Near Me shade their bottom edge while more
    of the panel is below it. Every control of Edit is 44 px on a coarse pointer, a tablet's too, where it had been so
    only under 600 px. Check `exb_l62_check.py`, en, tr and ar.

    **The round's re-checks shipped all twelve** (2026-12-23). Most of what the first re-check still sent back was
    English in Turkish and Arabic, and the cause was the order the locale tools were run in: built before the new
    words were extracted, so the new keys never reached the files the page loads. In the same pass: stop inputs
    became comboboxes, so the expanded state they carry is allowed on them; printing waits for the map picture; Near
    Me adds the walk to the route's time; an added search result is named with the words its button shows; and the
    builder's position description is "Position {0} of {1}", because a bare "{0} of {1}" reduced to "of" once its
    values were taken out, which the extractor reads as code. A drawn or edited ring with no area shows no measure,
    where it showed nought. **Still not done:** ~~a Directions barrier far from the street network can change the
    route without being counted~~ *(step 57)*, Conversion's C2 and C4, and ~~the page-level landmark findings axe reports on every
    experience~~ *(built 2026-12-23, §5.35 step 47)*.

    **Section 3 of the comparison, from 2026-12-23** — the builder's and the page's own gaps, the owner's *"3'ü de
    bitir"*. Measured first against 9,226 experiences (the public corpus and the QA items), as the widget steps were.

    **Step 41, built 2026-12-23 — folders, link pages and the menu's two levels.** `pageStructure` lists each top-level
    page or folder with the pages under it as ids (all 1,916 in the corpus; an older nested shape is read too). A
    **folder** (`type: FOLDER`, 122) has no layout: a menu shows it as a heading for its pages, and an address naming
    it shows its first page. A **link page** (`LINK`, 657) opens its `linkUrl` — a web address or `mailto:` only;
    `#`, which 57 carry as a placeholder, is its name and no link — in a new tab unless `openTarget` is `_self` or
    `_top`. Neither is ever the home page. The **Menu** draws its `type` and `vertical`: a row, a column, or a
    **drawer** (`drawer`, 1,839 of 6,377 — *INFERRED (p)* is superseded) whose button opens the pages in a modal
    panel at the side `anchor` names, a side of the screen and not of the reading direction. Pages under a folder or
    a page drop down under a row and fold open in a column, or are always shown where `submenuMode` is `static` (337).
    A folder is a button that shows its pages; a page with pages under it keeps its own link and gets a second button
    beside it, named for the pages it shows. The drop-down closes on Escape, giving the focus back, on a click
    elsewhere, and when the focus leaves the menu; a column opens the entry holding the page shown. `menuStyle`
    `pills` fills the page shown in; the others underline it. In the builder, Insert lists the pages as the menu
    has them; *Add a folder* and *Add a link* sit beside *Add a page*; a page's settings put it at the top or under a
    top-level page or folder, and *Move earlier* and *Move later* order it without a drag. A page with pages under
    it stays at the top, as a menu has two levels. A link's address is checked as it is written. A widget dropped on
    a folder is refused and said. The Menu's own settings choose a row, a column or a drawer, how pages under others
    show, and the side a drawer opens from. **INFERRED (iiiii):** removing a folder, or a page with pages under it,
    moves those pages up to where it was rather than removing them; Portal's builder was not watched doing either.
    **Not done:** ~~a menu's `variant` colours, its icons, and `paper`~~ *(built 2026-12-24, step 65)*.

    **Step 42, built 2026-12-23 — how a window opens, where, and what it asks.** The corpus has 9,847 windows. Of the
    places their sizes name, 10,066 are the middle; the rest use the other eight of nine places (`MIDDLE_RIGHT` 433,
    `BOTTOM_CENTER` 329 and so on, and the older names `CENTER`, `LEFT`, `RIGHT`, `TOP` and `BOTTOM`, read as the
    nine's); 467 sizes move from the place by `offsetX` and `offsetY`, and 345 are stretched between margins
    (`widthMode` or `heightMode` `STRETCH`). The reader's page now puts a fixed window where it says, moved as Portal's builder
    describes — a negative x to the left, a negative y up — on the screen's sides, not the reading direction's. A
    fixed window with `blockPage` false opens without covering the page, which stays usable; an anchored one opens
    under what opened it, or above it where there is no room below, kept on the screen in either direction. Its
    `effect` (`FADE_IN` 1,252, `FLOAT_IN` 348, `FLY_IN` 143, `ZOOM_IN` 128, `WIPE_IN` 87) plays only for a reader who
    has not asked for less motion; its `dialogBackground` picture is drawn where it is on this server. **What it asks
    before it closes** (`interactionType`, 2,165): a box and, unless `NO_BUTTON`, a button beside it or under it. With
    `confirmBeforeClose` the window closes no way at all — ×, Escape, a click outside, the button — until the box is
    ticked, and says so beside the box, the focus moved to it; ticked, it is not opened with the experience again in
    this browser unless `alwaysShowConfirmation`. Without it the box is *Don't show this again*, which keeps a window
    that opens with the experience shut on later visits. An anchored window asks nothing, as the format has it. In the
    builder the window's settings choose how it opens — over the page, in its place with the page usable, or beside
    what opened it — its place and offsets at the size edited (a smaller size that follows the larger one shows the
    larger one's, not editable, and why), whether a click outside closes it, its effect, and what it asks, with the
    box's and the button's words and their layout. A choice that changes which settings there are keeps the focus on
    it. Also fixed: an anchored window in a right-to-left page was put at the screen's right edge, its `left` dropped
    for the dialog's inline end. **INFERRED (jjjjj):** a box or a button whose words the author left empty reads *I
    have read this and agree* for a confirmation, *Don't show this again* otherwise, and *Okay* (ux review 23: the extractor takes an all-capitals word for a name, so *OK* could not be translated); `SPIN_IN` (2 windows)
    is drawn as `ZOOM_IN` and the builder offers no spin, a turning window being motion no reader needs. **Not
    done:** an effect's `direction` option, and a picture chosen from the builder.

    **Step 43, built 2026-12-23 — a section's motion and a view's own look.** Of the corpus's 10,403 sections, 1,435
    name the view they open on (`defaultView`), which the reader's page now opens on where the section still holds it.
    600 name a `transition` — `PUSH` 198, `FADE` 169, `CUBE` 89, `BOX` 69, `COVER` 13, the rest `None` — across or,
    with `direction` `V`, down; the view leaving and the one arriving are drawn together for a moment and move from
    the side the reader is going to, on the screen's side in either reading direction, and not at all for a reader who
    asked for less motion. 208 play their views by themselves (`autoPlay`), every `interval` seconds, round again only
    with `loop`. The format carries no pause, so the reader's page gives one: a button at the section's top corner
    that pauses and plays it, named for the section, and the section waits while the pointer or the focus is in it and
    while the page is hidden (WCAG 2.2.2). One that does not loop stops on its last view, and the button then plays it
    from the first. A view's `backgroundColor`, `textColor` (2,049) and picture (`backgroundIMage`, so spelled; 373
    with an address, placed as `backgroundPosition` says) are drawn, the picture where it is on this server. A
    Navigator whose `display.standard.showIcon` is on (1,129 of 6,474) shows each view's `icon` — an SVG string,
    drawn as a mask over the text's colour so nothing in it runs — and where `showText` is off (719) keeps the view's
    name for a screen reader and as the button's title. The section's dots now carry a light ring, so the one shown
    is seen on a dark view. In the builder a section's settings choose the view it opens on, how it goes from view to
    view and which way, and whether it plays by itself, for how many seconds and whether it starts again; a view's
    settings give it colours of its own, kept readable as a band's are, and the size bar keeps the view, edited at
    that size, with its own medium or phone layout or the larger one it follows (11,830 of 35,785 views have all
    three). **INFERRED (kkkkk):** a section that plays with no `interval`, or one under a second, changes every five
    seconds, the interval the corpus names most. **INFERRED (lllll):** a reader who asked for less motion finds a
    playing section paused, its button there to play it; the format's author asked for it to play, but a view that
    changes by itself is motion that reader asked not to have. **Not done:** ~~a navigator's `variant` styles, its
    `previousIcon` and `nextIcon`~~ *(built 2026-12-24, step 65)*, ~~and a view's picture chosen from the builder~~
    *(built 2026-12-24, step 73)*.

    **Step 65, built 2026-12-24 — a Menu's and a Navigator's own look and icons.** Where a menu or a navigator has its
    `advanced` switch on, each state of an item — its own, pointed at, the one shown, one that cannot be used — takes
    the `variant`'s text colour, fill, bold, italic, underline, strike, size, corners and border, and its icon's
    size and colour; the gap between items and the box's corners follow, and a menu's `paper` gives the box round it
    its colour, text colour, padding and border. Only colours, lengths and the theme's variables are kept, written into
    a rule for that one widget, so nothing an author wrote can run or reach another widget. A page's own icon is drawn
    before or above its name where the menu shows icons (591 of 6,422 menus; 1,921 of 21,757 pages carry one), the
    name kept for a screen reader where the menu hides text. A drawer's own icon (1,439 of 1,865 drawers) replaces the
    three lines at its size and colour. A step navigator's own arrows (678 of 703) are drawn with the words kept for a
    screen reader and as a title, turned for a right-to-left page as the buttons are. A navigator's `alternateIcon`
    and `activedIcon` (71 of 6,539) are drawn for the views with no icon of their own, the second for the one shown.
    Every icon is a mask over the text's colour, never run. Along the way: the step navigator's *"3 of 3: End"* stayed
    English on every other language's page, because the element is kept from the translator for the view's name and the pattern was
    left for the translator to find; it and four fallback names under the same mark (*Query {0}*, *Query*, *Group*,
    *Related records*) are now translated before they are written. Check `exb_nv65_check.py`, en, tr and ar.

    INFERRED (eeeeeee): a navigator's `alternateIcon` is for a view with no icon of its own and `activedIcon` for the
    one shown, read from their names alone: 71 navigators carry each and Portal's builder was not watched setting
    them. A view's own icon is kept because an author who drew one chose it.

    **Step 66, built 2026-12-24 — the Share widget's own design.** Every one of the corpus's 5,038 Share widgets carries
    an `inline.design`, and none of it was read: each way to share was a text button. Each is now an icon in a button
    of the size `size` names (`sm` 2,021, `default` 2,709, `lg` 308), its name under it or, where `hideLabel` (2,646),
    kept for a screen reader and as the button's title; in a column where `direction` is `VERTICAL` (210). A widget
    with a fill of its own (`btnColor`, 1,519) draws its buttons in it with its corners (`btnRad`); one without draws
    the page's own round button (3,519 leave the fill empty). The icon takes
    `iconColor` where the author chose one; the name takes `labelColor`. A pop-up Share's button takes its own icon
    (2,159) at its size and colour, the word *Share* kept for a screen reader, and its `tooltip` as its title; its
    window shows the ways to share in the page's look, as `design` belongs to the row. The icons are drawn here — a
    chain, an envelope, a code, a pair of brackets — and a social site is named by its own letters, not its mark. The
    builder sets the layout, the size, the names, the fill and its corners, the icon colour, and a pop-up's tooltip.
    Check `exb_share66_check.py`, en, tr and ar.

    INFERRED (fffffff): with no icon colour, the icon is black or white, whichever reads better on the fill laid over a
    white page. The common fill, `rgba(0,0,0,0.4)` (1,518), is a mid grey over white, on which a white icon reads at
    2.85:1, below the 3:1 a control's graphic needs, and a black one at 7.37:1; what icon colour Portal draws there was
    not watched. An author who chose white still gets white.

    **Step 67, built 2026-12-24 — a Widget Controller's own look, and a panel the reader moves.** All 13,178
    controllers in the corpus carry an `appearance`, and only `showLabel` was read. Now the buttons stand
    `appearance.space` apart (1,159 set one) and take the size `card.avatar.size` names — `sm`, `default`, `lg`, or
    the `custom` button and icon sizes of 544 — and its shape (`circle` 7,246, `rectangle` 5,925, `square` 7). An open
    widget's button carries a dot where `showIndicator` (1,106), and a hidden name is the button's title unless
    `showTooltip` is false (912). Where `advanced` is on (8,152), `card.variant` gives each state its fill, text and
    icon colour, bold, border and shadow, through the same rule a menu's variant is drawn by (step 65). A widget's own
    icon — an SVG, or a picture uploaded with the experience — is its button's, before the one drawn for its kind. A
    floating panel is moved by dragging its head or its move button; a floating panel that only resized kept
    whatever it opened over in the way. The move button's arrow keys move it twenty pixels a press and say where it is, and pressed, it offers
    buttons that move it a step at a time and one that puts it back beside its button (WCAG 2.5.7). The panel stays on
    the screen. A fixed panel is not moved. The builder sets the size, shape, space, dot and tooltips. Check
    `exb_ctl67_check.py`, en, tr and ar.

    **Step 68, built 2026-12-24 — a card's text and border, and its second face's look, in the builder.** The reader
    drew a card's border and text colour in both states since step 46; the builder offered neither, nor anything for
    the pointed-at face. A card's settings now give its look at rest — fill, picture, text colour, border width and
    colour, corners — and, where it has a second face, the same for that face but its corners, which are the card's.
    What the second face leaves unset is as at rest, as the reader draws it, and the settings say so. A border that
    came nested (`border.border`, as some of Portal's presets write it) is shown as it is and written back as one
    level. Where a state's text and fill — each falling back to the resting one — read below 4.5:1 together, the
    contrast is said beside them as a view's colours are. Check `exb_card68_check.py`, en, tr and ar.

    **Step 69, built 2026-12-24 — an accordion header's own icons, and its headers in the builder.** Of the corpus's
    3,213 accordions, 3,163 give their headers an icon to open with (`header.expandIcon`) and 3,153 one to close with
    (`collapseIcon`); they were drawn with the reader's own chevron. A header now shows its own: the one to open while
    closed, the one to close while open, each at its size and colour and not turned, as the chevron was. A widget
    with an icon of its own shows that icon in its header, at `widgetIconSize`, rather than its kind's. In the
    builder an accordion's settings now give its headers: whether they show their widgets' icons, whether the mark
    is at the end or at the start, and colours of their own — closed, open and text — said beside them where the text
    reads below 4.5:1 on either. **INFERRED (ggggggg):** colours of their own start as light grey closed, a darker
    grey open and near-black text, which read at well over 4.5:1; Esri's documentation gives no default to copy.
    Check `exb_acc69_check.py`, en, tr and ar.

    **Step 70, built 2026-12-24 — a scrolling page's screen groups.** The corpus has 142 screen groups in 68
    experiences, placed on `FLOW` layouts by 196 `SCREEN_GROUP` elements, over 334 screens. Each screen has a main
    stage, always a `FIXED` layout, and — all but 48 — a panel, a `COLUMN` layout. A group is now drawn as one
    element across the page: its stage held on the screen while the panels scroll past it, the stage showing the
    screen whose panel last crossed the trigger line (`triggerType`), and changing as `transitionType` says — fading
    (91), covering (45) or pushing (6) —, at once for a reader who asked for less motion. A panel lies over the stage
    (`overlay`, 190) or beside it, the stage then taking the rest of the width; it sits at its side (`left` 110,
    `right` 94, `center` 82) at its width and `offset`, with its padding, space, colours and picture, and the stage
    with its own. A screen with no panel is given a screen's height of scrolling, so that its stage is seen. The
    stages not shown are inert, so that neither the keyboard nor a screen reader reaches what cannot be seen; the
    group is a region named by its label. In the builder each screen is drawn as its own block, its panel over or
    beside its stage, so that every widget in it can be chosen. Four corpus experiences with groups were opened on
    the fixture: each drew its groups, one stage shown in each, with no page error. **INFERRED (hhhhhhh):** the
    trigger line is at the top of the screen for `TOP`, a quarter down for `UPPER`, three quarters for `LOWER` and the
    bottom for `BOTTOM`, and half way where it is missing; Esri's documentation names the four without placing
    them. **INFERRED (iiiiiii):** a `FADE` panel fades in as it comes into sight, a `PUSH` one scrolls in as it is;
    `stretchPanel` makes a panel at least a screen tall; a percentage `verticalSpace` is a share of the screen's
    height; `left` and `right` are the screen's left and right in either reading direction, as they are named.
    **Not done:** ~~the builder does not yet change a group or a screen's settings, nor add or remove a screen; it
    draws and chooses what is there~~ *(settings, order and removal built 2026-12-24, step 71; adding a screen, step 72)*.
    Check `exb_sg70_check.py`, en, tr and ar, and with less motion.

    **Step 71, built 2026-12-24 — a screen group in the builder.** A button over each group chooses it; its
    settings give its name, how its stage changes, where a panel changes it, how a panel arrives, the space between
    panels as a percentage of the screen's height — refused past 0 to 100, the last value kept and said — and
    whether each panel is at least a screen tall; and for each screen its name, its panel's side and width and
    whether it lies over the stage, moving it earlier or later, and removing it with its layouts and the widgets in
    them, which Undo brings back. A group keeps one screen at least. The canvas shows each change at once. **Not
    done:** ~~adding a screen. A new screen's stage and panel are empty layouts, and the builder puts a widget only on
    the page, a view, a window or what a widget holds; a screen is none of these, so a screen added now could not
    be filled. It waits for a screen to be edited on its own, as a view is~~ *(built 2026-12-24, step 72)*. Check
    `exb_sg70_check.py`.

    **Step 72, built 2026-12-24 — a screen's stage and panel edited on their own, and a screen added.** As a view is,
    a screen's stage or its panel is now opened on its own from the group's settings, at the size it has on the page
    — the panel at its width —, with its colours and padding; a widget added from Insert goes onto it, and its
    settings move between the stage and the panel and back to the page, where the group is chosen again. Escape and
    the path above the canvas leave it as they leave a view. *Add a screen* puts a screen at the end of the group, an
    empty stage and an empty white panel on the left over it, and opens its stage. Check `exb_sg70_check.py`, en, tr
    and ar.

    **Step 73, built 2026-12-24 — a view's picture in the builder.** Of 36,079 views in the corpus, 373 have a
    background picture (`backgroundIMage`), placed by `backgroundPosition` — `fit` 250, `fill` 117, `center` 5,
    `stretch` 1. The reader drew it since step 43; the builder only said it was kept. A view's settings now give its
    picture's address and how it fits, the canvas showing each at once. An address typed replaces the picture it came
    with, keeping what Portal stored beside it only where the address is the same; an emptied one takes the picture
    away. One on another site is said not to be shown, as a card's is, and is not drawn. Check `exb_vp73_check.py`,
    en, tr and ar.

    **Step 74, built 2026-12-24 — a Text widget's dynamic content.** Of the corpus's 189,630 texts, 20,263 hold
    dynamic content: 35,698 `<exp>` elements, each naming a data source (`data-dsid`) and an expression of fields,
    functions, operators, numbers and strings, with a number format in 2,639. They were drawn as their placeholder
    text. Portal's guide was read for it (*Text widget*, and *Select data*'s *Dynamic content*): an attribute is the
    value of "the first feature (based on the sort settings in the data view)"; a statistic is over "the feature set
    defined by the specified data view"; the expression's title "displays as the no data message". The reader now
    works each out so: the source itself (20,811 of the elements), one of its data views (10,119), with the view's
    condition and order, or its selected records (4,768), which have nothing until a record is selected anywhere
    on that layer and then follow the selection. The functions — `COUNT` 3,906, `SUM` 1,990, `MAX` 526, `AVERAGE`
    372, `MIN` 245, `STANDARD_DEVIATION` 75, `PERCENTILE_CONTINUOUS` 18 — are asked of the layer as statistics, one
    request for a view's; `+`, `-`, `*`, `/` and brackets combine them, `+` joining where a side is text. A number is
    written as its `numberFormat` says (grouping, fraction digits, notation), a date in the reader's language, a
    coded value by its name. Where there is no value — no record, no selection, a division by nought — the
    expression's name is shown. The builder shows each by its name in braces. **Not done** *(both done in step 79)*: content inside a List
    (15,428 of the field parts are `isFromRepeatedDataSourceContext`), because Studio's List is drawn by the
    dashboard runtime as rows of text, not as the widgets the List holds, so those texts are not drawn at all; and
    the one `ARCADE` part. A Filter's or a Date Filter's condition counts, as the guide says: one on the source
    reaches all its views, one on a view only that view; the layer's own definition counts too, and each is worked
    out again when a selection or a filter changes. Check `exb_tx74_check.py`, en, tr and ar.

    **Step 75, built 2026-12-24 — Add Data's export to an item.** `notAllowedExportFormat` names `Item` beside the
    file formats (5 of the corpus's 1,216 Add Data widgets refuse it), which is Esri's export of an added layer to the
    reader's own content. A signed-in reader's Export menu now ends in *Save to My content*: the layer, every feature
    and attribute, in degrees, is added to their content as a GeoJSON item through the portal's `addItem`, titled by
    the layer's name and tagged `Experience`, and the status says how many features went. A widget refusing `Item`,
    or every export (`disableExport`), offers none; a reader not signed in sees only the files; the menu is there for
    `Item` alone where every file format is refused. **INFERRED (jjjjjjj):** the item is GeoJSON. Esri's help names
    the choice but not the type it makes; GeoJSON keeps every geometry and attribute, which CSV does not, and is an
    item Studio adds to a map. **Not done:** shapefile and file geodatabase, which would need a writer for each in the
    browser or the server's `createReplica`, which makes a sync replica rather than an export. Check
    `exb_item75_check.py`, en, tr and ar.

    **Step 76, built 2026-12-24 — records selected by the page's address, and Near Me run from them.** Near Me's
    `urlParametersEnabled` is on in 911 of the survey's 1,626 Near Me widgets, off in 337 and unnamed in 378. Portal's
    guide, read for it the same day, says only that with it on "the Near Me widget runs automatically for features
    selected with URL parameters", and points at the one such parameter it documents, `data_s`:
    `#data_s=<id|where|geometry>:<data source>:<condition>`, several separated by commas. Studio did not read `data_s`
    at all, so the page now does, once it is drawn: ids joined by `+`, a where clause (inside the layer's own
    definition) or a geometry's JSON, under the source's own id or under a map's view of it, which Portal writes with
    the map widget's id first. What each names is that layer's selection — outlined on the maps that show it and
    handed to the tables, lists and Feature Infos that read it, as a selection made on the page is — and a Near Me
    whose setting is on searches from the selected shapes as it does from records set as its location (step 50): at
    once where it is drawn, or when it is first drawn, where it waits in a panel not yet opened. A source the page
    does not have, or a part that cannot be read, is left out without a word. **INFERRED (kkkkkkk):** unnamed is off;
    a widget without the setting is probably older than it, and running a search a page's author never asked for is
    the larger surprise. **Not done:** ~~`data_s` on another
    widget's output (a Query's or a Near Me's results), which only the running page makes~~ *(built 2026-12-24, step 78)*; ~~and whatever other data parameters
    Portal's URL page lists, which were not read for this step~~ *(read in step 87)*. Check `exb_urlsel76_check.py`, en, tr and ar.

    **Step 77, built 2026-12-24 — Collapse and Expand on a controller's panel.** Portal's guide for the Widget
    Controller says the reader can "use the Expand and Collapse buttons to change the amount of space that panels take
    up without fully closing them"; it is no setting, and no key in the 7,149 controllers of the survey's recent part names it. Every
    panel a controller opens, floating or fixed, now has a button beside Close: collapsed, the panel is its head
    alone, in the same place (on a phone, where it is a sheet at the screen's foot, it folds down to that foot), still
    open, its body hidden and its corner grip gone; expanded, it is as it was,
    including a size the reader gave it. The button says which it will do (`aria-expanded`, *Collapse “…”* or
    *Expand “…”*), keeps the focus, and the change is said. **INFERRED (lllllll):** the two are one button, not two;
    Portal's guide names both and shows neither. Check `exb_fold77_check.py`, en, tr and ar, at 1440 px and at 390 px
    with touch.

    **UX review 29, 2026-12-24, over steps 50–76, four reviewers.** One critical defect and nine major ones; all
    critical and major points but one are fixed. *Fixed:* the data actions menu could open off the screen at a
    widget's foot — it now opens below or above, where the room is, and scrolls in that room. A card's readability
    warning stood away from the fields it warns about — it now stands under the text colour, both colour fields point
    to it, and it is shown in the alert colour. An accordion's open and closed marks were not checked — the builder
    now warns when the mark is under 3 to 1 against its section's head. A screen group's stage did not follow the
    keyboard — focus in a panel now brings its stage into view, and a stage whose focus is lost gives it to its own
    slot; on a phone (under 600 pixels) a panel is the screen's width less 32 pixels, at most 480, and never beside
    another. A pressed screen button lost its colour under the pointer. On a controller, the current widget's icon
    vanished in forced colours, the Move menu was clipped by the panel's height, and an icon that would not load left
    an empty box (it now falls back to the widget's own mark). Near Me's subgroups are indented by level, its
    summary's checkbox no longer takes the row's width, and the author's style for *nothing found* is the style the
    sentence is shown in. Add Data says *Saving …* while it saves and shows the wait; once saved, the button says so
    and a second press says the layer is already there, until the layer is renamed. A page whose address selects
    records (`data_s`) says how many it selected, and its outline (and the Query's) is `#00797a`, where `#00a3a3` was
    2.7 to 1 against white; Near Me's builder has the setting `urlParametersEnabled`. *Declined, with the reason:* a
    screen reader's reading order through a screen group's stages — the hidden stages are `inert`, which is what keeps
    Tab out of them, and the order could not be heard without NVDA in this run *(and will not be: by the owner's
    decision of 2026-12-24 no NVDA run is made for it; the order is measured by the keyboard, `exb_stage78_check.py`)*; the panel's physical side on a
    right-to-left page stays as INFERRED (iiiiiii) decided. *Minor, not done:* ~~the Statistics title's wording, the
    record-count option's place, the off-site hint's style, focus after a picture's address~~ *(done 2026-12-24: the
    window says Statistics with the record set's name under it; the record-count option stands outside the actions'
    fieldset, off while actions are off; a picture from another server or an address that is not one is warned in
    the warning style and tied to its field; a change committed by Tab moves the focus on, or back with Shift+Tab,
    after the settings are drawn again)*, ~~`dir="ltr"` on address
    fields~~ *(done 2026-12-24: every address field is written left to right)*, ~~an error for an invalid picture
    address, the Navigator tile's name, a hint that wraps in Turkish~~ *(done 2026-12-24: "This is not a picture
    address"; Navigator is Gezgin, أداة التنقل, Navegador and नेविगेटर in the four sentences that name it; the
    builder's status has its own row below 1,500 px)*, ~~Feature
    Info's dates in the reader's format~~ *(done 2026-12-24: a date with no locale named is written in the page's
    language — the dashboard runtime had named the browser's, so a Turkish page wrote 12/24/2025 beside 3,25; the
    pop-up card does the same where the page is not English; `exb_fidate_check.py`)*, ~~the share pop-up's label, an
    icon colour warning, the pop-up's title, the open dot's place, the controller's tooltips, the address row shown
    without a geocoder, and the map's zoom buttons~~ *(done 2026-12-24, with the rest of reviews 29–31's minor
    findings: a pop-up Share's name is its tooltip (WCAG 2.5.3) and its window has a visible title; the builder warns
    when a chosen icon colour stands out from the button's by less than 3 to 1 (white on the dark see-through grey,
    2.8); the open mark is a short bar, centred, since a dot under a narrow icon read as "!"; the controller's and the drawer's missing tooltips and icons follow
    the author's config (`standard.showIcon`, the tooltip switch), so they are not changed; Coordinate Conversion
    draws no address row without a geocoder, and a cell with more below shows a shadow at its edge; a map's zoom
    buttons are 32 px wide, 44 on touch. Also: Near Me reads a theme colour by name (`var(--black)`, the builder's
    default) and its Details button sits on its result's row; a table's error says "that can be read here", not
    "this dashboard"; a value a record lacks reads in italic grey; the page drawn again at the 600 px step gives the
    focus back to the control it was on; a map's selection, a Query's and an address's are one colour, the map's
    `selectionHighlightColor` or `#00797a`, where the map's had been `#00a3ff` (2.4 to 1 on a light basemap); Add
    Data's file picker is a button in the page's words, not the browser's "Choose File"; a floating controller
    panel keeps room under its body for the corner grip. `exb_share66_check.py`, `exb_conv34_check.py`,
    `exb_near33_check.py`, `exb_add38_check.py`, `exb_ctl44_check.py`, `exb_rot81_check.py`)*. Checks: the steps'
    own, rerun in en, tr and ar.

    **UX review 30, 2026-12-24, over review 29's changes and step 77, four reviewers.** Accepted for the builder's
    warnings and the data actions menu, and for screen groups; sent back for the controller's Collapse (two major) and
    for `data_s` (one major). *Fixed:* collapsing a panel closes its resize and move lists and their buttons say so, and
    a folded panel can still be moved by its buttons; a panel opened above its button is held by its top while folded,
    so its head stays under the pointer; on a touch screen the head's buttons line up and the head is 44 pixels; the
    move list keeps room above the corner grip; the Navigator's icon-only buttons are 44 pixels wide on touch. The
    outline drawn from a page's address goes as soon as the reader chooses anything else in that layer — it stayed,
    and the map and the table disagreed — and an address that matches nothing is said on the page's line as well as to
    a screen reader. Add Data's saved button is not dimmed (it keeps the focus) and the busy cursor reaches it; its
    name is translated (the key began with a placeholder, which the extractor does not take). A Near Me searched
    from points gives a result at one a distance, not *inside the shape*. Turkish writes *İçeriğim* one way and a
    contrast ratio as Turkish writes a number, without a suffix that was wrong for most values; the accordion's mark
    warning says what to change and its colour fields point to it; a field whose control already points to a
    warning keeps both. A chart keeps its data actions button off the plot. Review 30 also found, in screen groups,
    a defect older than review 29: a control in any stage but the one shown when the keyboard entered could not be
    reached, because the stages come before the panels and the others are inert. Each panel now ends with *Go to
    this screen's content*, shown while its stage has a control; Tab past the stage's last control, or Shift+Tab
    before its first, comes back to it. A panel reached while it fades in is shown at once, one jumped past is seen,
    the builder's phone view draws panels as a phone does, and a panel keeps room for a line of words just above
    600 pixels. ~~*Not done (minor):* the focus kept across a redraw at the 600-pixel breakpoint; one selection colour
    for a map's own selection (`#00a3ff`, a dashboard's) and the experience's (`#00797a`).~~ *(Both fixed in review
    29's round: the focus goes back to its control, and the three selections take one colour.)*

    **UX review 31, 2026-12-24, over review 30's changes, two reviewers.** Accepted for the controller's Collapse;
    sent back for two major points, both fixed. The new way into a stage opened a worse order: the shown stage is
    not inert, because the pointer needs it, and stands before the panels, so Tab met its controls before its panel
    and Shift+Tab went round in a loop. A stage's controls are now out of the Tab order until its button lets the
    keyboard in, and back out when the focus leaves that stage; every screen's button is shown or hidden at once, so
    one is there from either direction. The sentence for an address that matches nothing stayed on the screen over
    the data: it now goes after eight seconds or at the reader's first choice, and stands above the *Edit* link.
    Also fixed: a collapsed panel moved and expanded comes back at its height, and a move made while folded is kept;
    no empty margin under a folded panel's move list; the way into a stage stands on its panel's side; a panel
    reached by the keyboard does not fade; a stage beside a panel leaves room for the panel's 280-pixel least
    width; Arabic writes *My content* one way. ~~*Not done (minor):* the browser's own file picker words in Add Data;
    a touch screen's corner grip over the body's corner.~~ *(Both fixed in review 29's round: the picker is a button
    in the page's words, and the panel keeps room for the grip.)* Checks: `exb_stage78_check.py` and `exb_fold77_check.py`,
    en, tr and ar.

    **UX review 32, 2026-12-24, one reviewer.** The keyboard order through screen groups is accepted, the same in
    both directions, from the page's start and end, on a phone and in all three languages. One major point, older
    than these steps and now carrying the new sentence: the page's status line was placed from the inline start at
    50% and shifted back by half its width, which in Arabic put half of it off the screen, and capped it at half the
    phone's width. It is now centred whatever the direction. The same placing was in a controller's open dot and a
    sidebar's toggle; both are centred by a physical side now. A panel expanded near the screen's foot is kept on the
    screen. By the owner's decision of 2026-12-24 this round's major point was fixed and measured
    (`exb_r32_check.py`) and no further round opened. *Not done (minor):* ~~a click on a row the address already
    selected clears all of them, where ArcGIS keeps that row~~ *(done 2026-12-24: where more than one row is chosen, a
    chosen row pressed again keeps that row alone; `exb_urlsel76_check.py`)*.

    **Step 78, built 2026-12-24 — an address selecting in another widget's output, and a card's widgets one by one.**
    Portal's `data_s` may name a widget's output (`widget_q_output_q2`, or the same with the reading widget's id in
    front, as Portal writes it). An output has no records until its producer has a result, so the address waits: when
    the Query (or any producer) first publishes its output, the records the address names are looked for among that
    result, selected in every widget reading the output, and the page says how many, as for a layer. A record the
    result does not hold selects nothing and says so. Check `exb_out78_check.py`, en, tr and ar. A **Card**'s
    `transitionInfo.oneByOneEffect` (`FADE_IN` or `FLOAT_IN`) now plays: as the card turns to its second face, that
    face's widgets fade or rise in one after another, each half the pace after the one before; the pace is
    `option.configType` — `STIFF` 300 ms, `GENTLE` 600 ms, `SLOW` 900 ms — and 450 ms where it names none. A reader
    who asked for less motion sees them at once. The builder asks *Its second face's widgets arrive*: all at once,
    fading in or rising in, and writes it as Portal does, keeping the pace the item had. **INFERRED (mmmmmmm):** the
    450 ms default and the half-pace stagger; Portal's documentation names the effect and the paces, not the timing.
    Check `exb_card78_check.py`, en, tr and ar.

    **Step 79, built 2026-12-24 — a List's rows as its Text widgets write them, and the Arcade part.** Step 74 left
    out the 15,428 field parts read from a List's record (`isFromRepeatedDataSourceContext`), because the List is drawn
    by the dashboard runtime as rows of text and the widgets in its template were not drawn at all. Its rows are now
    those Text widgets, top to bottom, each a block: a field alone is the record's value, shown as the layer shows it
    (a coded value by its name); an expression of fields, strings, numbers and operators is worked out for each row; an
    `ARCADE` part is its script, run for the row with the record as `$feature`. The one `ARCADE` part of the corpus's
    Text widgets is run too outside a List, for the first record of its view, as step 74's fields are. Each row's text
    takes its direction from its own words, so an English row stays in order on an Arabic page. **INFERRED
    (nnnnnnn):** an expression asking for statistics inside a List row shows its name, as a Text widget shows one
    with no value; ~~a List's template widgets that are not Text (images, buttons) are not drawn in its rows~~ *(undone by step 104, by the owner's instruction of 2026-12-25)*. Check
    `exb_list79_check.py`, en, tr and ar.

    **Will not be done, and why (2026-12-24).** What is left of Experience Builder after step 79 falls in three parts:
    what this server cannot do because it is Esri's content, product or service; what waited on another system (the
    conditions measured on a production portal, and a screen reader); and what could be built. The second and third
    were the night's work. The first is recorded here so that it stops reading as a list of gaps. **INFERRED
    (ooooooo):** the owner's instruction that night named the second and third parts and not this one; it is read as
    agreement that these are not done, and listed for confirmation.
    - *Living Atlas* in Add Data: it is Esri's content, and this server has no copy of it.
    - The widgets of INFERRED (zz) that need what only Esri has: Business Analyst (Esri's demographic data), Document
      Explorer, Document Viewer and Link Explorer (Autodesk Construction Cloud), QuickCapture (Esri's field app), Floor
      Filter (ArcGIS Indoors' floor-aware layers) and Oriented Imagery Viewer (an oriented imagery layer, which this
      server does not serve). Each stays a box that names it.
      ~~the four imagery widgets, Suitability Modeler, 3D Toolbox, Fly Controller and Building Explorer (an imagery or
      3D capability this server does not serve)~~ *(withdrawn 2026-12-24, evening: the premise was false — see below)*.
    - Print's *layout items and reports*, its *datum transformation* and its *north arrow*: they are parts of Esri's
      print service and layouts; this server's print service has its own layouts, which have no north arrow to turn
      off and take no transformation.
    - ~~*Elevation* in Coordinates and anything that needs a 3D web scene: ArcGIS shows them on a scene only, and Studio
      draws none.~~ *(Withdrawn 2026-12-24, evening — see below.)*
    - Directions' *saving the route*, which writes a Route Layer item that nothing here opens, and *travel modes*
      beyond time and distance, which this server's route service, with one network, does not publish.
    - Add Data's export to *shapefile* and *file geodatabase*: each needs a writer of Esri's formats, in the browser
      or on the server; CSV, GeoJSON, KML, JSON and an item in the reader's content are
      offered.
    - The Card's eleven *`itemStyle` presets*: what each puts into a new card is not in Esri's documentation, so
      offering them would be inventing looks under Esri's names; a card's written look is drawn.
    - A *fixed* controller panel's *nine points*: no controller in the corpus carries one, so there is nothing to place
      it by.

    **Withdrawn the same evening: 3D and imagery were never out of reach.** The owner asked *"bizde 3B yok mu?"* — and
    the answer is that we do. Studio has drawn scenes since November: `scene.html` with the Maps SDK
    ([ADR-253](ADR-253-openlayers-draws-2d-and-the-maps-sdk-draws-scenes.md)), web scenes, scene layer packages and
    generated I3S, building scene layers, 3D Tiles, elevation surfaces and editing in the scene
    ([ADR-269](ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md) to
    [ADR-282](ADR-282-3d-models-are-converted-by-assimp-in-its-own-process.md)); image services, mosaics as catalogs
    and raster function chains likewise ([ADR-043](ADR-043-imageserver-and-the-raster-face.md),
    [ADR-152](ADR-152-a-mosaic-is-a-catalog.md), [ADR-325](ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md)).
    The list above was written without looking, and INFERRED (ooooooo) was confirmed on that false premise; the
    confirmation stands for what is left in the list and not for what is withdrawn. What is true is narrower: the
    experience runtime's Map widget draws no web scene yet *(it does since step 83)*. That, elevation on a scene, and the 3D and imagery
    widgets (Fly Controller, 3D Toolbox, Building Explorer, the four imagery widgets, Suitability Modeler) are back in
    scope, each built or decided on its own from what the server serves.

    **Step 80, built 2026-12-24 — Measurement's arrangement, snapping and perimeter.** Esri's documentation names two
    arrangements, *Classic* and *Toolbar*, and says no more of how each looks; all five Measurement widgets of the
    production portal say `CLASSIC`. `TOOLBAR` now draws the tools as icons in one row — distance, area, clear —
    each named for a screen reader and as its title, 36 px (44 on touch), the unit and the result under them as in
    `CLASSIC`; the builder offers the two. The same documentation says the pointer snaps to the map's features and
    that holding Ctrl turns it off while held: while a measurement is drawn, the pointer snaps to the map's shown
    features and to the measurement's own points, within 10 px, and Ctrl held turns it off until released; no snap
    is left on the map once the measurement ends. *INFERRED (ppppppp):* the setting that turns snapping off for a 2D
    map is not read — no widget of the survey carried it and its name was not seen — so a Studio Measurement always
    snaps; a widget that turns it off snaps here. The area tool reports its perimeter too, as the documentation says,
    in the distance unit. `exb_measure_check.py`, en, tr and ar.

    **Step 81, built 2026-12-24 — Search reads its own sources.** Until now a Search widget was the map's search panel,
    which looks the typed words up in each layer's display field and reads nothing of the widget's configuration. The
    production portal's 35 Search widgets name 62 sources (`datasourceConfig`: 32 geocoders, 30 layers of the
    experience), a hint (31), how many suggestions and results a source gives (`maxSuggestions`, `resultMaxNumber`, 6
    in all of them), and a few recent searches, an automatic first result and the reader's location. They are now
    read, through the same reading of sources as Directions (step 31), which this step moved into one function:
    - *A field that suggests while typing.* From two letters and a pause, each source suggests at most its
      `maxSuggestions` — a layer its records whose search fields hold the text, the geocoder through its `suggest`
      operation — in a list under the field. The field is a combobox: the arrow keys walk the list while the focus
      stays in the field (`aria-activedescendant`), Enter chooses, Escape closes it, and the count is said once.
    - *The sources.* A widget with more than one offers *Search in*, all of them or one; a source chosen shows its
      own `hint`, and with none chosen the widget's hint, or else the sources' names. A geocoder source's
      `countryCode`, where it names one, is sent with what it is asked; Directions sends it too.
    - *Results.* Enter or *Search* asks every chosen source for at most `resultMaxNumber` places; one is gone to at
      once, more are listed to choose from (the first gone to at once with `isAutoSelectFirstResult`). A place gone to
      is zoomed to, flashed and marked; a suggestion from the geocoder is looked up by its `magicKey`. A coordinate
      typed is gone to without a lookup. A geocoder the organisation lacks is said plainly.
    - *Recent searches* (`isShowRecentSearches`, 2 of 35), this visit's, at most `recentSearchesMaxNumber`, are
      offered on an empty field; *Use my location* where `isUseCurrentLoation` says so.
    A Search with no source of its own is the map's search panel, as before. *Not done:* `searchResultView` and
    `arrangementStyle` (one value each in the 35, `Result_Panel` and `Style1`, which is what is drawn),
    ~~`enableFiltering` (24), which in ArcGIS filters the layer's other widgets by the result, and a Search with no map
    (`sourceType`, 3), which is drawn as a box as before~~ *(built 2026-12-24, step 86)*. `exb_search81_check.py`, en, tr and ar.

    **Step 82, built 2026-12-24 — the Survey123 widget's `embeds`, and Portal's other address parameters.**
    - *`embeds`.* Every surveyed Survey123 widget writes `["fullScreen", "onSubmitted"]`, and Studio kept it unread:
      the experience was always told of a sent answer (step 34 and ADR-362 §5.3) and there was no full screen. Now
      `fullScreen` puts a *Full screen* button over the form, which fills the screen with the widget — the hold line
      for unsent answers included — and gives the page back from the same button or Escape, `aria-pressed` saying
      which; `onSubmitted` is what lets a sent answer redraw the widgets reading the form's layer. The builder offers
      both. *INFERRED (qqqqqqq):* a widget with no `embeds` is older than the setting and gets both, and one that
      names an empty list gets neither.
    - *Address parameters.* Esri's page "Use URL parameters" (read 2026-12-24) lists more than `data_s` (step 76).
      Read now: `?views=` (a section's view, by id; Studio's own `#view=` wins where both are given), `?dlg=` (the
      window it names, by id or by its label), `?data_filter=ds:where` (several by commas; each a filter on the layer
      it names, applied to every widget and map layer reading it, for as long as the page is open, as a Filter
      widget's is), `zoom_to_selection` (true zooms each map to what `data_s` selected, false pans), a map's own
      `#<map>=center:x,y,wkid`, `scale`, `level`, `rotation` and `marker:x,y;wkid;title;label` (the marker a pin with
      its label, its title said), and a Search's `#<search>=text:` (typed and searched once the page opens). Each value
      is checked against what it is for and one that does not fit is left out. ~~*Not done:* `block_id`,
      `disable_window_focus` (read, not acted on), `print_preview`, `org`, `data_version` (no versioned geodatabase
      here), the legacy `data_id`, a map's `viewpoint`, `layer_visibility` and `active_datasource_id`, a Filter
      widget's `filters`, a Search's `search_status`, and the two `arcgis-auth-*` parameters, which concern ArcGIS
      Online's sign-in between frames~~ *(done or decided 2026-12-24, step 87)*. `exb_url82_check.py`, `exb_survey_check.py`, en, tr and ar.

    **Step 83, built 2026-12-24 — the Map widget draws a web scene.** A Map widget whose data source is a `WEB_SCENE`
    was drawn as nothing. It is now drawn by the ArcGIS Maps SDK, as `scene.html` draws one
    ([ADR-253](ADR-253-openlayers-draws-2d-and-the-maps-sdk-draws-scenes.md), [ADR-269](ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md)):
    the scene's item read from this server's portal, OpenStreetMap from its one address as the scene viewer draws it,
    pop-ups unless `disablePopUp`, and the view's zoom, pan/rotate toggle and compass unless `toolConfig.canZoom` is
    false. The SDK is fetched only when a scene is on the page, from the address the server gives (`surface.js`), so an
    experience without one fetches nothing more; a browser without WebGL is told it cannot draw a 3D scene. While the
    experience is built the scene takes no pointer, so a click still selects the widget. The builder lists web scenes
    beside web maps, in groups of their own, and writes a `WEB_SCENE` data source for one chosen.
    The widgets that follow such a map, as Portal's do on a scene: *Legend*, *Map Layers*, *Basemap Gallery* and
    *Search* are the SDK's own on the scene's view — ADR-270's split, the SDK's widgets drawing into the scene;
    *Bookmark* lists the scene's slides, which are a scene's bookmarks, and a slide moves the view; *Measurement*
    measures a distance or an area in 3D; *Coordinates* shows the pointer's place in WGS 84 and its **elevation**, and
    the view's centre when no pointer is over it; *Elevation Profile* is the SDK's, the ground's line and the scene's.
    *INFERRED (rrrrrrr):* a map widget naming both a web map and a web scene draws the first it names,
    `initialMapDataSourceID` first; Portal's widget switches between the two, and Studio does not yet.
    **Not done:** ~~that switch~~ *(built 2026-12-24, step 88)*; ~~Swipe between scenes~~ *(built 2026-12-24, step 89)*; ~~a scene's initial camera from the experience
    (`initialMapState` is a 2D extent and is not applied to a scene)~~ *(wrong as written, and built 2026-12-24, step 90)*; ~~the map's own tools other than zoom
    (`canSearch`, `canLayers` and the rest are drawn into a web map only)~~ *(built 2026-12-24, step 91, on both)*; ~~Coordinates' other systems on a scene~~ *(built 2026-12-24, step 92)*; and
    ~~the widgets that work on the map's features — Select, Draw, Near Me, Directions, Query, Edit, Add Data, My
    Location, Coordinate Conversion, Print, Analysis, ~~Swipe~~ *(step 89)*, data actions — which say the map they follow is not drawn
    here~~ *(built 2026-12-24, step 93, in three parts; Print says a scene is not printed, as Portal's does)*. `exb_scene83_check.py`, en, tr and ar.

    **Step 84, built 2026-12-24 — 3D Toolbox, Fly Controller and Building Explorer.** Counted first: of 2,871
    experiences in the public survey and 6,286 in its recent half, 3D Toolbox is in 17 and 49, Fly Controller in 8 and
    26, Building Explorer in 1 and 4. Each works on the scene its map shows (step 83); over a web map it says it needs a
    3D scene, and a Fly Controller that names no map — 12 of the first survey's 16 write `useMapWidgetIds` inside their
    config or not at all — follows the page's only scene.
    - *3D Toolbox* (`tools`, `arrangement`): a button for each tool it enables, in its order — the survey's toolboxes
      name five, `daylight`, `shadowcast`, `lineofsight`, `weather` and `slice`, and any other is passed over — which
      opens the SDK's own widget under the row with the toolbox's settings: Daylight's play buttons, date picker, time
      zone, shadows and `dateOrSeason`; Shadow Cast's date picker, time zone and `visType`; Slice's tilt and
      `excludeGroundSurface`; Weather starting on `weatherType`. One is open at a time, pressing it again closes it,
      and `activedOnLoad` opens it with the page. `direction` lays the row out across or down.
    - *Fly Controller* (`itemsList`, `layout`): *Rotate* turns the view around its centre, clockwise or not, at
      `defaultSpeed`, pausing `rotationPauseTime` seconds after each full turn; *Draw a path* takes points clicked on
      the scene or the view's centre — so a keyboard draws one — and *Fly the path* flies along it, forward or back, at
      the height the view had; *Stop* ends either and gives the focus back. `ROUTE`, in use in none of the survey's
      sixteen, is passed over.
    - *Building Explorer* (`general.zoomToLayer`): the SDK's own on the scene's building scene layers — levels, phases,
      categories — zoomed to the first; a scene without one says so.
    *INFERRED (sssssss):* an `icon` toolbox draws its tools as named buttons, as a `list` one does, and a `PALETTE` fly
    controller as a row: Portal draws icons, whose pictures are Esri's. *INFERRED (ttttttt):* a rotation is 6° a second
    at `default`, half at `slow` and twice at `fast`; a path is flown at 150 m a second at `default`, tilted 60°.
    **Not done:** ~~Daylight's `timeSliderSteps`, `dateTimeAutoPlay` and `currentSeason`; the weather's own cloud and
    precipitation values; Slice's saved `analyses`; Shadow Cast's `defaultTimePeriodSettingMode`; Building Explorer's
    `applyFilterOnDs`~~ *(built 2026-12-24, step 94)*; ~~the builder offering the three (a widget of an experience that has one is drawn and kept)~~ *(built 2026-12-24, step 95)*. The
    Building Explorer was measured on a scene without buildings only — the fixture has no building scene layer.
    `exb_scene84_check.py`, en, tr and ar.

    **Step 94, built 2026-12-24 — the 3D Toolbox's own settings and the Building Explorer's.** Counted first, in the
    three corpora: 131 Daylight tools, 130 Weather, 131 Shadow Cast, 129 Slice, five Building Explorers.
    - *Daylight:* `timeSliderSteps` (5 in all 131) is the slider's steps in minutes; `dateTimeAutoPlay` plays the day as
      it opens, unless the reader asked for less motion; `defaultTimeSettingMode: syncWithCurrentDateAndTime` (1 of 60
      that say) starts from today's date and time, `syncWithScene` from the scene's; `currentSeason` is applied only
      where the widget shows seasons — set on a date it moved the sun to that season of 1970 (measured), and all 131 say
      `syncedWithMap`, which keeps the scene's. `dateTimeToggle`, true in all 131, changes nothing that was found.
    - *Weather:* each weather's own values (`sunnyConfig` … `foggyConfig`: cloud cover, precipitation, fog strength),
      the one it starts on and each other when the reader turns to it.
    - *Shadow Cast:* `defaultTimePeriodSettingMode: syncWithCurrentDateAndTime` (3 of 60) starts from today.
    - *Slice:* a slice the author placed (`analyses`) is drawn as it opens. *INFERRED (zzzzzzz):* its form is the SDK's
      `SliceAnalysis` — all 129 of the corpus are empty, so there is no written one to read it from.
    - *Building Explorer:* the layers `mapSettings.<data source>.layersOnLoad` names (`<map>-<data source>-<layer>`),
      every building layer where it names none; `layerMode: SINGLE` explores one; `enableLevel`, `enablePhase` and
      `enableCtegories` (so spelled) show each part; `applyFilterOnDs` makes the level and phase chosen — the solid
      blocks of the explorer's filter, not the x-ray ones around them (same INFERRED) — the filter of every widget
      drawn here whose data source is under that layer, as a source of the page's own.
    Measured on a building scene layer the test browser serves itself from the fixture's origin (`bsl_fake.py`): no
    server here writes one, and the page's policy admits no other origin. It has no geometry, so what was measured is
    the explorer, its parts and its filter, not a building drawn. `exb_toolbox94_check.py`, en, tr and ar;
    `exb_scene84_check.py` again.

    **Step 95, built 2026-12-24 — the builder offers the three 3D widgets.** 3D Toolbox, Fly Controller and Building
    Explorer are in the builder's Map group, each with an icon of its own, following the page's map as the others there
    do, and saying in their settings that they work on a 3D scene. A new one starts as the corpus's common case: the
    five tools listed across, none open; both ways of flying at the default speed; the explorer zoomed to its building
    and not filtering the data. Settings: the toolbox's tools (one stays), the one open with the page, across or down,
    Daylight playing as it opens, Daylight and Shadow Cast starting from today, the weather it starts with; the fly
    controller's ways (one stays), the rotation's direction, one speed for both, across or down; the explorer's zoom,
    filter of the data, and levels, phases and categories, written under the followed scene's data source — offered only
    where the map shows a scene. `exb_builder95_check.py`, en, tr and ar: written, then read back by the reader on the
    scene.

    **Step 98, built 2026-12-24 — printing a map of image layers, measured, and three faults found by it.** Step 85
    left *printing an image layer was not measured*; measured, an experience's print of a web map holding one image
    layer was an empty frame. Three faults, each fixed:
    - *The print service refused the page's own layers.* The services answer at `/rest`, `/studio/rest` and
      `/portal/rest` alike, and the Print widget asks the service at `/rest`; a layer named by `/studio/rest` was judged
      another server's and left out (ADR-265 §5.3, amended). The test is the same for every layer, so a feature layer
      named under `/studio/rest` or `/portal/rest` was left out the same way. Measured after: a feature layer under each of the three bases, printed through
      `/rest` and through `/studio/rest`, is drawn in all six. *What else carries this:* a form's layer address
      (`SubmissionTarget`) refused `/studio/rest` and `/portal/rest` when the server runs at the root; it now takes
      both, with a test.
    - *An image layer was printed as published.* The widget now sends it as an `ArcGISImageServiceLayer` with the
      raster function a Processing Template chose and the mosaic rule an Image Collection Explorer set, and the service
      draws with both (ADR-265 §5.2, amended). An image the explorer added to the map for the visit is printed too,
      above the layer, alone. Measured: with Hillshade chosen, the printed picture differs from the one as published.
      WMS `GetMap` draws an image service through the same code, and so now chooses a mosaic's images as `exportImage`
      does — by their `ZOrder`, where any has one — where it did so for a multidimensional service only.
    - *What a print left out was not said.* The service's warnings — a basemap of tiles from elsewhere, a layer of
      another server — were in its answer and the widget showed none. They are now said under the printed file and in
      the widget's status, in the service's words.
    `exb_print98_check.py`, en, tr and ar; `exb_print59_check.py` and `exb_ice97_check.py` still pass.
    `exb_print32_check.py` fails on the element overrides its step wrote, which step 59 replaced and
    `exb_print59_check.py` checks; it is stale, not broken by this step.

    **ux round 89, 2026-12-24 — steps 86 to 98 reviewed by four reviewers at once.** Reviewer A read Search, the
    address parameters and the map switch; B the scene widgets of steps 90 to 93; C the 3D tools, imagery and print;
    D the builder's settings. Thirteen major findings, none critical; each was fixed and measured in en, tr and ar by
    `c89.py`, and the minors with them. *Majors:* OpenStreetMap was refused on a scene the SDK drew itself — a second
    scene behind a swipe — because the SDK asks `a.`, `b.` and `c.tile`, which the page's policy does not name; a
    request interceptor now sends every such tile to the one address the policy names (A1). The scene's surface is
    named (A2). Leaving the print preview gives the focus to the page (A3), and no welcome window opens over the
    preview (A4). A Swipe pressed while its second view is still drawn keeps what was asked and says so (A5). A data
    action gives the focus back to its Actions button, unless it gave it to something of its own (B1). On a scene a
    rectangle is drawn by clicking two corners, as the SDK's sketch draws it, and the hint now says that instead of
    *drag*, which moves the scene (B2). A Query's results are no longer squeezed to 60 pixels by the widget's column
    (B3). *Show pop-up* on a scene gives the pop-up the focus, docks it where the view is too short to show its title,
    and says it is open (B4). *Edit this experience* moves to the first corner where it covers no focused control,
    as WCAG 2.4.11 asks (B5). *Place a point* gives the focus back to its button after the click, on a scene and on
    a web map (B6). The scene's Basemap tool listed nothing — the SDK's default source asks for Esri's own group — and
    now lists this portal's gallery, as the 2D gallery reads it, then OpenStreetMap and the scene's own (B7). The 2D
    map's tools, the scene's own buttons, a table's sort headers and row buttons and the Actions button are 44 pixels
    at a phone's width as well as on a touch screen (B8, B9, A9, A14). *Minors:* the Search's filter sentence and its
    Turkish and Arabic were rewritten, and an emptied field clears *Found* (A6, A7); a scene's credits are translated
    and the second view's are drawn over the first's, not through them (A10); *Default map view* has one Arabic name
    (A11); the count of a Query's results says that they are outlined (B11); a table's caption is translated (B12);
    *Pan to* and *Set as analysis input* read as Turkish (B13, the parts this page writes); a box too short for its
    sentence keeps its link and says the sentence to a screen reader (B14); a change of coordinate system is said
    (B15); a radio's focus ring is round (B16); a layout the experience names but does not hold is folded away on a
    phone, and someone who may edit is told why it is empty (B17). Print names the layers it left out, once, under
    the file (C1, C2); the map's own tools follow its zoom in the tab order (C7, and A12); *Add to map* and *Slice*
    read correctly in Turkish and Arabic (C3, C4); the Building Explorer says which building layer could not be
    loaded (C5); a value the page translates inside a sentence of its own is translated when it is itself one of the
    page's sentences of five words or more (C5's Arabic). The builder: the last tool, way or part cannot be turned off
    and says why, the hints are tied to their fields, *Images per page* is clamped with a message, and six look-alike
    icons were redrawn (D1–D10). *Not changed, and why:* strings the SDK writes itself — Elevation Profile's Turkish
    and Arabic, *Powered by Esri* — are its own translations, not this page's (B13, A10); the SDK's zoom and home
    change the view without a message, as on Portal (B10); the scene's credits come before its tools in the tab order
    because the SDK puts them there (B16); a no-map Search filters what reads its layer, and the map draws the web
    map's own layer, which is another data source — the sentence now says *wherever {1} is used* (A8;
    *INFERRED (bbbbbbbb), confirmed 2026-12-24:* Portal does the same, not measured there); the coordinate system stays a native select,
    which is accessible and is what every other select on this page is (B15); *Edit this experience* is shown only to
    someone who may change the experience, since a reader is not sent to a builder (C9). The toolbox and Fly
    buttons are 44 pixels at a phone's width (C6). Because majors were found, round 90 reviews these
    fixes.

    **ux round 90, 2026-12-24 — round 89's fixes reviewed by two reviewers.** Reviewer B confirmed fixed fourteen
    of round 89's findings (B1 to B9 at desktop width, B11, B12, B14, B15, A9) and reported one major and three
    minors. The major: on a phone, the cell around a part whose layout is missing kept a full screen's height,
    844 pixels, with a short sentence at its top (B1); the cell is the sentence's direct parent and carried an
    inline height, so it now folds to its content when the page is stacked — measured 35 pixels in en, tr and ar.
    The minors: radio buttons were drawn as ovals (B2), now 16 by 16; on a phone, focus returned to *Place a point*
    and to a query's draw button below the screen's edge (B3), now brought into view, and again once the page has
    translated the sentence above it, since in Turkish and Arabic that sentence is longer and pushed the button
    21 pixels out — measured at the edge, 800 to 844, in all three; four groups of controls were under 44 pixels at
    390 (B4), now none. Reviewer A confirmed A1 to A4 and A6/A7 of round 89, C1, C3, C4, C7, D1, D4, D8 and D10,
    and reported four majors and six minors over two passes. The second pass was measured after a restart,
    because during the first one the fixture stopped answering signed-in callers; that is recorded below.
    *A print's status was English with one word translated in Turkish and Arabic* (A5): the two sentences were
    joined into one text before the page could match either, so the page matched a single word; each is now
    translated before they are joined. *Images per page announced 200 but the field kept 999* (A6): the field now
    shows the number kept. *Three "at least one stays on" hints were not tied to their checkboxes* (A7: the 3D
    toolbox, the fly controller, the building explorer — and Add data's ways, which had the same shape): each
    checkbox now names its hint. *The building explorer's filter said "kat" where its hint and section say "düzey"*
    (A8): one word now. *The print-limit refusal cited an ADR* (A9): it now says the server is already drawing its
    most prints at once; the five other refusals of the same kind (ADR-204's shares and the platform store's
    gate) carried the same reference and lost it with this one. In Arabic, *Found: {0}.* now reads as the other
    two sentences that begin the same way (A10). The scene's credits overlapped while swiping (round 90 A2): each
    view's credits now sit at their own end, measured apart in en, tr and ar at 1280; the swipe's second view is
    named (A3). Not changed, and why: *the swipe's Layers list names the wrong sides* (A1) — measured, the view
    clipped to the left is the web map and its credits are the left ones, which the list says; the left side was
    grey while its tiles loaded and drew at 390. *The print preview shows a white panel* (A4) is this fixture's
    layout, which puts a Search over the map, not something the preview adds. The Arabic weather word for snow
    cover is not this page's: no locale here carries it, so it comes from the SDK's widget (A10). The Search's label and its button read alike in Arabic because they read
    alike in English: the label is the part's own name, which defaults to *Search* (A10). The outage: after
    Npgsql timed out for a while, every signed-in request was refused until the server restarted. The cause was a
    breaker probe spent on the anonymous caller's held grants, which never read the store; it is repaired and
    tested, and recorded as D-657, closed. Round 91 reviews the fixes to
    this round's majors only: B1, A5 and A6; A1 and A4 were measured and judged rather than changed.

    **ux round 91, 2026-12-24 — round 90's three majors, re-measured by one reviewer in en, tr and ar.** All three
    fixed, and no new critical or major finding on those screens: the cell around a missing layout is 35 pixels at
    390 (B1); a print's status is wholly Turkish or Arabic (A5); *Images per page* shows 200 after 999 and 1 after 0,
    valid, with the announcement translated (A6). The builder was measured offline, with no request but GET. The
    ux rounds of steps 86 to 98 are closed.

    **Step 97, built 2026-12-24 — the explorer's image type filter and list settings; the builder offers both
    imagery widgets.** Counted: of the corpus's three Image Collection Explorers, all three have list settings on and
    one has the image type filter. ArcGIS's help describes the filter as one choice, *Include overviews*, and list
    settings as the fields shown for each image and a thumbnail, applied by *Done*.
    - *Include overviews* (`enableImageTypeFilter`): where the catalog has a `Category` field, as a mosaic dataset's
      does, its overviews are left out until the box is ticked (`Category IS NULL OR Category NOT IN (2, 3, 4)`). This
      server's catalogs have no overviews and no such field; there, the widget says that every item is an image and
      offers no box. *INFERRED (aaaaaaaa):* categories 2 to 4 are the overviews (overview, unprocessed overview,
      partial overview), and the list leaves them out as it opens.
    - *List settings* (`enableListSettings`): a button that opens a panel of the catalog's fields, without its id, name
      and shape, and *Thumbnails*. *Done* applies them and closes the panel, Escape closes it unchanged, and the focus
      goes back to the button either way. A field chosen is shown under each image's name. A thumbnail is the image
      alone over its own footprint, drawn by the service's `exportImage` locked to that image with the layer's raster
      function, 72 pixels square; the list then asks for the footprints. *INFERRED (aaaaaaaa):* the list opens as it
      did before, the name and the date, no thumbnail, until the reader chooses otherwise; nothing is kept between
      visits.
    - *The builder* offers Processing Templates and Image Collection Explorer in the Map group, each with an icon of
      its own, following the page's map. Processing Templates has nothing to set and says so. The explorer offers its
      eight switches and the images per page (1 to 200). A new one starts as two of the corpus's three: filtered by name
      and to the view, sorted, list settings, details, zoom and adding to the map on, the image type filter off, 60 a
      page. A switch the experience does not write is shown as the runtime reads its absence.
    - *Found while measuring, and fixed:* two image exports at once could answer 500. The output directory's sweep
      (`ExportOutputs`) ordered its `ConcurrentDictionary` directly, and `OrderBy` copies a collection through
      `ICollection.CopyTo`, which throws when another request adds an entry between its count and its copy. *What else
      carries this:* five more sweeps did the same — the print and offline packaging jobs, the tile cache index, the
      service thumbnails, the basic credentials. All six now order the dictionary's own `ToArray`, a snapshot taken
      under its locks. 180 exports at once, 30 at a time, all answered 200 afterwards.
    `exb_ice97_check.py`, en, tr and ar: the builder writes the settings, and the runtime reads them, with the
    catalog given a `Category` field through a route and as served; `exb_imagery85_check.py` and
    `exb_imagery96_check.py` still pass.

    **Step 96, built 2026-12-24 — Processing Templates and Image Collection Explorer on a scene.** Both widgets said
    over a web scene that they work on a 2D map; they now work on the scene's image layers as they do on a 2D map's.
    A template sets the layer's raster function (`renderingRule` on the service's `exportImage`), *As published*
    takes it off, and each layer keeps its own choice. The explorer lists the catalog's images, *Show only this
    image* locks the raster on the scene's layer (`mosaicRule` `esriMosaicLockRaster`) and pressed again shows every
    image, *Zoom to* moves the camera to the image, *Add to map* adds the image alone to
    the scene as a layer of its own, and *only the images in view* follows the scene's extent when it stops moving.
    The 2D code is unchanged: on a scene the widgets are handed the same context — the scene's extent in Web
    Mercator, a draw layer, a zoom — through a shim. `exb_imagery96_check.py`, en, tr and ar: the scene asks both
    image services for pictures, and none is refused; `exb_imagery85_check.py` still passes on the 2D map.

    **Step 85, built 2026-12-24 — image layers on an experience's map, Processing Templates and Image Collection
    Explorer; the other imagery widgets decided.** *Found first:* the dashboard runtime, which draws an experience's 2D
    map and a dashboard's, passed every image service layer over — a web map of imagery drew only its basemap. It now
    draws one as the Map Viewer does (`webmap.js`): a picture from the service's own `exportImage`, with the web map's
    `renderingRule` and `mosaicRule`, fetched through the page's own requests so a tab signed in by token is not
    refused (it was, 401, until this step's check measured it). Dashboards gain it too. A layer's title in Map Layers
    and the legend is now marked `translate="no"`: a layer named *CI imagery* was turned into Arabic by the page's
    translator, which had matched it to a sentence of the catalogue.
    Counted: of 9,157 experiences in the two public surveys (2,871 and 6,286), Processing Templates is in 2, Image
    Collection Explorer in 3, Image Change Detection in 3, Suitability Modeler in 8, Image Display Order in none.
    - *Processing Templates* (no settings in the survey): the raster functions the image service lists
      (`rasterFunctionInfos`), with *As published* first, one pressed at a time, for the image layer chosen where the
      map has two or more. This server lists its functions rather than saved templates, and most need arguments a
      template would carry (measured: of eleven, Hillshade, Slope, Aspect, Statistics and Arithmetic draw without
      any); so a function is asked of the service once, over the map's view, before the layer is drawn with it, and
      one refused says the service's reason and leaves the layer as it was.
    - *Image Collection Explorer* (`enableAttributeFilter`, `enableSpatialFilter`, `enableSort`,
      `enableViewImageDetails`, `enableZoomTo`, `enableAddToMap`, `maxImageItemCountPerPage`): the images of the
      layer's catalog, a page at a time with *Show more*, their number said; filtered by a part of the name in any
      case, and to the map's view; sorted by a field, newest first where there is a date. Each may be shown alone on
      the layer (a lock-raster mosaic rule, pressed again to show all), zoomed to by its footprint, its attributes
      read, or added to the map as a layer of its own, listed in Map Layers for the visit. *INFERRED (uuuuuuu):* the
      attribute filter is a part of the image's name — Portal's builds a where clause on any field.
    - **Decided, not built — INFERRED (vvvvvvv), the owner's *"each decided from what the server serves"*:** *Image
      Change Detection* compares two image layers by a change raster function (Compute Change) that this server does
      not have, and its raster functions draw one service at a time; *Suitability Modeler* needs a weighted overlay
      this server does not have; *Image Display Order* has nothing in either survey to take its settings from — each
      stays a box that names it. *Oriented Imagery Viewer* stays as INFERRED (zz) left it.
    **Not done:** ~~Processing Templates on a scene's imagery (the widgets work on a 2D map and say so over a scene)~~
    *(done by step 96)*; ~~the explorer's image type filter (`enableImageTypeFilter`) and list settings
    (`enableListSettings`)~~ *(done by step 97)*; ~~printing an image layer was not measured~~ *(measured and fixed by
    step 98)*. `exb_imagery85_check.py`, en, tr and ar.

    **ux round 86, 2026-12-24 — steps 80 to 85 reviewed, by two reviewers at once.** The scene and 3D widgets: no
    critical finding, six major, five minor. Fixed: the focus on *Stop* is moved before it is disabled when a
    flight ends (A1); a measurement button gives the focus back, though the SDK takes it late, and pressed again
    puts its tool away, with a line that says where to click (A2, A8); *Rotate* pressed again stops and says so
    (A3); the 3D Toolbox ignores a tool asked for before the one it is still loading (A4); the Fly controller's
    status line sits above its buttons and its parts fit a phone (A5, A6); the toolbox is a group, not a toolbar
    whose arrow keys it did not handle (A7); a slide shown is marked current and said (A9); and a reader who asks
    for less motion gets a path flown in jumps and a turn of 30° every two seconds (A11). Writing that last one
    shadowed the Fly controller's own `calm()`, so pressing *Rotate* threw; the check found it, not the review.
    The imagery, search and measurement widgets: one critical, five major, four minor. Fixed: *Only images in the
    map's view* sent the view's extent in the map's system to a catalog in another, and found nothing (B1, now
    sent with its own `inSR`); an image added to the map stays marked *Added to map*, keeps the focus, and pressed
    again says it is already there (B2); the functions a service lists are tried before they are offered, and
    those it refuses without arguments are set apart under *Not available on this layer* (B3, the server side is
    [D-656](../architecture-debt.md)); a polygon's perimeter is in the system its area is in (B4); the controls
    are 44 pixels where the pointer is coarse (B5); a pressed measurement button is marked by more than colour
    (B6); an image's details leave out the object ID and shape fields and round their numbers (B7); one image is
    said as one (B8, in part). **Not done:** ~~Search's list does not reopen on the down arrow and its recent
    searches are not said (B9); the pressed colour, `#00797a`, is written in rather than taken from the theme (B10);
    a list of names is not joined by `Intl.ListFormat`, and the Arabic plural of a count is not chosen (B8, the
    rest)~~ *(closed with the minors of rounds 86 to 88)*; a native speaker has not read the Arabic and Hindi of these
    widgets (A10). The checks of steps 83, 84
    and 85 and of the measurement widget gained one for each fix, en, tr and ar.

    **ux round 87, 2026-12-24 — the fixes of round 86 checked again.** Of the twelve critical and major findings, ten
    held. Two did not, and are fixed: on a phone the Fly controller grew as a path was drawn but its cell did not, so
    *Stop* lay under the next widget — round 84's check had resized a page drawn wide, which leaves room a page loaded
    at 390 pixels does not have; a scene widget's cell now grows with what it holds (A5). The measurement widget's
    unit list, *Add a point at the map's centre* and *Finish* stayed 32 pixels on a touch screen because the rule
    raising them came before the rule it raised (B5). Also fixed: the focus a measurement button takes back from the
    SDK is taken back once, so a reader tabbing on is not returned to it; the Turkish *Yol boyunca uç'a basın* names
    the button instead of suffixing it. ~~**Not done (minor):** on a phone the measurement hint still speaks of keys
    and is cut at the panel's edge; Map Layers' checkboxes and the map's zoom buttons are under 44 pixels there.~~
    *(Closed with the minors of rounds 86 to 88; the checkboxes themselves, not only their rows, since step 100.)*

    **ux round 88, 2026-12-24 — the two fixes of round 87 checked, and the rounds of steps 80 to 85 closed.** A page
    loaded at 390 pixels in en, tr and ar: *Stop* is reached at its centre and its corners, its focus ring is not
    covered (WCAG 2.4.11), no widgets overlap, the scene keeps a usable height, and the layout at 1440 is unchanged
    (A5). The measurement controls and the *Not available* summary are 44 pixels, the summary keeping its marker
    (B5). No new critical or major finding. Seen in passing, not filed: on a phone the owner's *Edit this
    experience* button floats over a table's rows.

    **Step 86, built 2026-12-24 — a Search that filters, a Search with no map, and the Search's settings in the builder.**
    Of the corpus's Searches, `enableFiltering` is written in 7 (5 true, 2 false); a result of a layer then filters what
    reads that layer — tables, lists, charts and the map's own drawing of it — to the record found, until the field is
    emptied, and the Search says so. A Search with no map, which was a box naming it, now searches its layers alone and
    always filters, as it has nowhere else to show a result; an address search and the reader's location, which need
    a map, are not offered there. *INFERRED (wwwwwww), confirmed 2026-12-25:* left unwritten, `enableFiltering` is off — a filter the author
    did not ask for would hide records. The builder had no settings for a Search at all; it now offers the layers of
    the experience's web maps to search (each by its display field, or its first text field), the organization's
    address search, the hint, the counts of suggestions and results, recent searches, going to the first result, the
    reader's location and the filter; with nothing chosen the Search is the map's own, `MapCentric`, as before.
    *(Closes step 81's* `enableFiltering` *and* `sourceType` *items.)* `exb_search86_check.py`, en, tr and ar.

    **The minors of rounds 86 to 88, closed 2026-12-24.** Search's list opens again on the arrow keys and its recent
    searches are said (B9); pressed buttons and the Fly path take the theme's `--primary`, with a forced-colours style
    (B10); lists of names are joined by `Intl.ListFormat` in the page's language, and 94 Arabic strings that put a
    count before a noun use the language's six plural forms, checked through `i18n.js`'s own `fill` at 0, 1, 2, 3, 11,
    100 and 101 (B8). The Arabic and Hindi of these widgets were read again by a language reviewer — not a native
    speaker, which A10 asked for and which this project does not have: seven Hindi strings now use the file's own
    terms, and Arabic *Slice* and *Stopped* were corrected (A10, as far as it can go here). On a touch screen the
    measurement hint names its buttons instead of keys and its panel grows to hold it, Map Layers' rows, the zoom
    buttons and the map's credits are 44 pixels, and on a phone *Edit this experience* ends the page instead of
    floating over its rows.

    **Step 99, built 2026-12-24 — the sweep of the *Not done* lists, part one: a grid's parts, Feature Info, Print's
    preview, KML, a link that opens a window, and the profile's legend.** The owner's *"yap, sürüm çıkart"* asked for
    every unstruck *Not done* item of this ADR to be checked against the code, the built ones struck with their step,
    the deliberate ones said so, and the rest built before a release. The sweep found 22 items still open; this step
    and the four after it are them.
    - *A grid's parts.* A part the reader may expand to fill the grid for a while follows its own `expandable`, and
      the grid's where it has none; the grid's `padding` and `paddingColor` are drawn round the parts.
      *INFERRED (cccccccc), confirmed 2026-12-25:* of the corpus's grids whose setting says false, every part says false too, so the part's
      value is what the builder wrote last and the grid's is the default for new parts.
    - *Feature Info.* `lastEditInfo` adds who edited the record last and when, where the layer tracks edits; a
      `custom` text style is drawn in `style`'s colour, size and background; `limitGraphics` with `maxGraphics` keeps
      that many records. *INFERRED (dddddddd), confirmed 2026-12-25:* `styleType` is the text's style, not what is shown — from Portal's
      guide: text follows the theme, *Custom* sets its size and colour.
    - *Print.* `modeType: COMPACT` draws the widget as one button and a short form, and `enablePreview` outlines on
      the map the area the print will take, in `previewBackgroundColor` and `previewOutLine`. The builder sets the
      mode and the preview. *INFERRED (eeeeeeee), confirmed 2026-12-25:* a preview fill given at full strength is laid at a
      quarter, as an opaque one would hide the map under it. Feature attribution stays out on purpose: this server's
      print service writes no attributes to attribute.
    - *KML* among a layer's data actions, written by the KML writer Add Data already reads with.
    - *A text's link to a window* (`linkType: DIALOG`) is a button inside the sentence, looking as the author made the
      link look, that opens the window.
    - *Elevation profile.* `showLegend` draws a legend naming the ground's line, and
      `keepResultsWhenClosed` keeps the profile when the widget's panel is closed and opened again; Near Me keeps its
      results the same way (`keepResultsWhenClosed`).

    **Step 100, built 2026-12-24 — part two: My Location's toolbar, a pin's symbol, a window's way in and its look, a
    projected system's bound, the touch sizes, and a survey opened by its record's GlobalID.**
    - *My Location* draws its buttons in one row where `arrangement` is `TOOLBAR` (71 of the 102 that write one; 31
      are `PANEL`), and the builder offers the switch.
    - *Coordinate Conversion's pin* is the widget's own `defaultPointSymbol` (459 of 459 widgets carry one: 447
      picture markers, 12 simple markers). A symbol's `xoffset`, `yoffset` and `angle` are now drawn for every Esri
      picture and simple marker the page draws, not only this one.
    - *A window's way in.* Of the corpus's 2,157 window effects, 420 name a direction, 578 are a float, a fly or a
      wipe, and 1,539 name a pace. A float and a fly come from the side named and a wipe opens from it; the pace
      stretches the time — gentle half as long again, slow twice, very slow three times — and a bounce overshoots a
      little and settles. *INFERRED (ffffffff), confirmed 2026-12-25:* the sides are the screen's, not the language's. *INFERRED
      (gggggggg), confirmed 2026-12-25:* those three multiples, as no source states the times. The builder offers the direction and the
      pace, and a window's background: a colour of its own, a picture, and how the picture fills the window.
    - *A projected system's bound.* Coordinates in a projected system now say "none" outside the system's own area,
      as they did for UTM, on a map and on a scene. The area is asked of this server: **`GET /rest/references/{wkid}`**
      answers `{ wkid, domain: [minX, minY, maxX, maxY] }`, the area of use the server's own projection catalogue
      holds, or `domain: null` where it holds none. It is behind the sharing filter and governed as a system service,
      as the geometry service beside it is; it reads, and writes nothing. A new endpoint rather than the geometry
      service's `project`, because the question is the system's area, which no ArcGIS operation answers.
    - *Touch sizes.* Map Layers' checkboxes themselves are 44 pixels on a touch screen and on a narrow one (their rows
      were already); a controller's panel opened from the list keeps its body at least 48 pixels after a resize.
    - *A survey opened by its record.* The Survey123 widget's edit and view modes read the layer's `globalIdField` and
      open the record by its GlobalID where the layer has one, by its object ID where it has none. Mapping a map's
      field into a repeat stays out on purpose: 0 of the corpus's 331 mappings name a repeat's question, and `field:`
      fills only the questions outside repeats.

    **Step 101, built 2026-12-24 — part three: what a message does to data, a condition on a message, and the widget
    messages.** Format §6.
    - *Data actions* (`selectDataRecord`, `filterDataRecord`, `zoomToFeature`, `panTo`, `flash` on a data source
      rather than a widget): a selection or a filter on one source is carried to another by the same records, by a
      field's values (`returnDistinctValues`, at most 1,000) or through a relationship (`queryRelatedRecords`), and the
      target is filtered, selected, zoomed to, panned to or flashed. A filter so made is a source of its own on the
      page, `xbm:`, as a Filter widget's is.
    - *A condition.* An action with `sqlExprObj` runs only where the records match it; a map's click action and a
      selection's skip an action whose condition they cannot test.
    - *Widget messages.* `BUTTON_CLICK`, `VIEW_CHANGE`, a selection and the reader's location open, toggle or close a
      sidebar, a widget or a controller's widget, clear every selection or every filter (each said), change a view,
      and send Near Me to the point found. A disabled button that sends a click message is enabled.

    **Step 102, built 2026-12-24 — part four: the builder's Filter with several conditions, a Query's order and
    spatial filter, Directions' sources and stops, and Print's options.** A filter in the builder holds one condition
    or several, joined by *All of these* or *Any of these*; a condition with no field or no value is left out until it
    has both, and says so. A Query's builder sets the order of the results, the area it may search in — anywhere, the
    map's current area, or a shape drawn (at least one shape stays offered) — with a distance round the shape in
    metres or kilometres, and a filter by what is selected in other layers — whose control was missing until ux round 91
    asked where it was, and is now built (below). Directions' builder chooses the geocoder and the
    layers stops are looked up in, the hint, the suggestions, the reader's location, and the stops it opens with, as
    latitude and longitude with a name; a value that cannot be read is refused and the stop kept as it was. Print's
    builder sets the mode, the preview, and the template options step 12 reads: author, copyright, legend, scale bar
    unit, resolution, the area printed and its scale. Directions' `zoomScale`
    stays out on purpose: none of the corpus's 274 Directions widgets carries it.

    **Step 103, built 2026-12-24 — part five: what a widget makes, offered as data; and a MapCentric Search's own
    sources.** A chart, a Search, a Directions, an Elevation profile and a My Location each list outputs
    (`outputDataSources`), with a schema, that other widgets read as a layer — format §6.2 counts them: 5,594 chart
    statistics, 4,529 Search results, 1,032 parts of routes (stops, steps as points and lines, the summary), 461
    profile statistics and 278 parts of tracks (points, points by line, lines), and their readers: a chart's by 10
    tables, 3 Text widgets, 2 charts and a Feature Info; a Search's by 8 queries, as the shapes of a spatial filter,
    and 3 buttons; a profile's by 8 Text widgets, counted for this step; a route's and a track's by none. What each
    holds is read from its schema rather than its id, since the ids are not one pattern; over the public survey's two
    roots, 100 Search outputs name no source the widget keeps, and stay empty. Each producer now hands what it drew to
    the page — a chart its statistic rows, a Search the result chosen, a route its stops, summary, and steps, a profile its
    statistics, a track its points and lines — and a widget reading the output reads those records as it reads a
    data expression's: filtered, ordered and summed in the page, drawn again when they change. Nothing is sent to a
    server for them. A Query whose spatial filter names a Search's output takes the result's shape, and says when
    there is none yet. *INFERRED (iiiiiiii), confirmed 2026-12-25:* a profile's output is in metres and degrees whatever unit the widget
    shows, as its schema names the statistics and no unit.
    Counting the Search outputs showed a larger fault: 4,092 of the corpus's 8,535 Searches are `MapCentric`, their
    sources kept per map in `dataSourceConfigWithMapCentric`, and the runtime read only `datasourceConfig`, so each
    was drawn as the map's own search and every layer its author chose was ignored. They are read now, and the builder
    lists them; the first change makes them the widget's own list. *INFERRED (hhhhhhhh), confirmed 2026-12-25:* the first map the Search
    names is the one whose sources are used, as the page draws one Search for one map; a key naming none of its maps
    falls back to the first. Check `exb_out103_check.py`, en, tr and ar: a chart's rows counted, summed and listed by a
    Text widget and a table, a MapCentric Search suggesting from its map's layer and its chosen result read by a Text
    widget, My Location's toolbar, and `/rest/references` — whose area is null on the local PostGIS, which has no
    `postgis_srs()`, as the admin screen's is there; on the development server 32636 answers 30° to 36° east, 0° to
    84° north, 2154 France's, and 999999 none.

    **ux round 91, 2026-12-24 — steps 99 to 103 reviewed by two reviewers.** Reviewer B read the page and found one
    critical, five majors and six minors. *A Search's suggestions were clipped by its own widget* (B1, critical): the
    list now floats over the page under the field, follows it on scroll and resize, and closes on a click outside;
    measured in en and ar, the point at the first suggestion's centre is the suggestion. *Emptying a Search left its
    output holding the old result* (B2): emptying the field or searching for nothing now offers an empty output, and a
    Text reading it says *Nothing found* again — measured. *A chart under the Actions button lost its axis* (B3): the
    plot's height now leaves the button's room. *Authors' names were offered to the browser's translator* (B4): a
    widget's frame is named by a hidden span marked `translate="no"`, and so is a table's caption. *The grid's expand
    button sat on the part's Actions button and on a map's zoom* (B5): it moves beside the Actions button, and on a
    map it and the map's Actions button keep to the physical right, since the map's zoom is on the left in both
    directions. *On a phone the grid is stacked, and expanding a part drew it at no height* (B6): a stacked grid
    offers no expand button. Reviewer B judged the window's screen-side entrances right in Arabic: a wipe with no side
    mirrors, one that names a side does not. Its six minors are fixed too, by owner decision of 2026-12-25 (*"Her turda
    küçük bulgular bulup çözmüyorsun"*: a minor is fixed in its own round, not listed as not done). *A Text that
    changes is not announced* (B7): left silent, as the reviewer advised — a live Text would speak at every filter,
    and the Filter's and the Search's own sentences already say what changed. *The expand button came last in the Tab
    order though it is first on the screen* (B8): it is now its part's first element. *A Button that opens or turns
    over a sidebar did not say so* (B9): it now names the sidebar's panel (`aria-controls`) and says whether it is open,
    and follows the panel when the sidebar's own toggle or a message turns it over. *A Button and a sidebar's toggle
    were under 44 pixels on a phone* (B10): 44 now. *An Arabic page wrote a length with a Latin "m"* (B11): the
    measurement text the dashboards and experiences share (`measureText`) now has the browser write metres,
    kilometres, feet, yards, miles, hectares and acres in the page's language (`25 مترًا`, `1.25 كم`); the other units
    keep their symbol.
    *A Filter's sentence named the service, not the layer* (B12): it uses the title the map gives the layer. Measured
    in en, tr and ar (`r91_reader_check.py`), with the Arabic units read in Chrome.
    Reviewer A read the builder and found one critical, four majors and nine minors. *A window's "Comes in from" and
    "Pace" were text inside another control's label* (A1, critical): a parenthesis was misplaced; they are controls
    now. *A filter's condition rows overflowed the settings panel* (A2): the set and its selects may now shrink.
    *Adding or removing a condition threw away the rows not yet complete* (A3): those rows are kept by their place
    across the redraw, still marked as left out. *Directions' refusal of a stop was a passing announcement* (A4): it
    now sits under its field, tied to it, with the reader's text isolated so an Arabic sentence keeps its order, and a
    good value takes it away and says the stop was set — measured in en, tr and ar (`exb_r90_dir_check.py`). *On a
    phone the builder's checkboxes, buttons and fields were under 44 pixels* (A5): they are 44 now. Reviewer A also
    asked where the builder sets the filter by what is selected in other layers that step 102 said it set; it did
    not. A query now lists every other layer of its map, ticks those it names, and writes each as Portal's builder
    does (`<data source>-selection`, format §2), with a distance around the selection; the list is drawn again when
    the query's layer changes, so a query is never limited by its own layer. Measuring it found a fault of the same
    kind: writing the query's condition replaced the selection with the new item's empty list, so a layer ticked
    before the field was chosen was lost; it is kept now. Check `exb_query_build_check.py`, en, tr and ar, 24 passes.
    Its nine minors are fixed. *A filter's conditions had no heading the author could see, and "Condition" was said
    twice* (A6): each condition is a group headed *Condition n*, and its operator is called *Comparison*. *Directions'
    two stops had fields both called "Its name"* (A7): *The start's name* and *The end's name*. *A query's distance,
    unit and relation were offered with nothing asking for them* (A8): they wait for their box and for an area. *Print's
    modes were sentences cut off in their select* (A9): *Classic* and *Compact*, with what each does under the select.
    *Print's values had the names of the switches above them, and the scale was asked for when no scale is set*
    (A10): each value says it is what the print starts with, and the scale waits for *A scale I set*; and the map's
    width and height a *Map only* print starts with are now set here (`exportOptions`), which the review also found
    missing. *"None means every record" under a number* (A11): *0 means every record.* *A window's picture was not
    said, and its colour started white with nothing said* (A12): both are said. *A layer was offered under a raw item
    id* (A13): where the experience's data source names no title, the web map's own is read. *A widget added to a
    full page was put over the last one placed* (A14): it goes where it covers least, and the author is told the page
    had no free place. Measured in en, tr and ar (`r91_builder_check.py`).

    **Step 104, built 2026-12-25 — a List's pictures and buttons.** By the owner's instruction that night (*"Hepsini
    sırayla yap, eksik konu kalmasın"*), given in answer to a list of what was left that named this first, the half of
    INFERRED (nnnnnnn) that left a List's template widgets other than Text undrawn is undone; its other half, a
    statistics expression in a row showing its name, stands. Counted in the survey's 2,672 Lists
    (`list_survey.py`): their templates hold 5,537 Text, 2,412 Image and 1,298 Button widgets and nothing else, and
    1,236 of the Images and 390 of the Buttons read the row's record. A template that holds an Image or a Button is now
    drawn as its card places it: the card's widgets in bands top to bottom, those whose boxes overlap in height side
    by side, each with its share of the card's width (`cardConfigs.DEFAULT.cardSize.LARGE`) and the gap before it;
    a picture keeps its height and keeps its room when a record has none, so the row's other widgets stand where the
    card puts them. **INFERRED (jjjjjjjj):** a card sized in percent of the List (some 300 of the survey's) is read
    as 360 by 120 pixels, the List's own default card, since its pixel width is the page's and not the item's.
    - *Image:* `BYDYNAMICURL` reads the record. An address from an expression (`srcExpression`, with
      `dynamicUrlType` null, 1,166, or `EXPRESSION`, 45) is drawn where it is this server's; another site's is a link
      to it, *Picture on another site* with its host on a line of its own, because the page's policy loads no other
      site's picture (§5.4's Image, the same rule). `ATTACHMENT` (358) is the record's first attached picture, the
      rows' attachments asked for in one `queryAttachments` and each read with the page's token. `SYMBOL` (514) is
      the symbol the record is drawn with, at `symbolScale`, named by its class's label where it has one.
      **INFERRED (kkkkkkkk):** the symbol is the layer's own renderer's, not a web map's override of it, as the
      dashboard runtime's other symbols are. Any other is the picture chosen in the builder, the item's resource.
      Its alt text and tooltip are its expressions.
    - *Button:* its text and tooltip from their expressions; a web address from the record where an expression gives
      it (360 web addresses, 357 with an expression), a page or a view of the experience, or a window it opens
      (`DIALOG`, 286), which opens from the row as from a page's own button and gives the focus back to it. A link
      the record leaves empty draws nothing; a button its author gave no link is drawn dimmed. Its colours, edge,
      corners and text are the author's (`styleConfig.customStyle.regular`), the text colour held to 4.5:1. `BLOCK`
      (3) is drawn without a link.
    - A press on a row's link or button does not choose the row. Check `exb_list104_check.py`, en, tr and ar, 26
      checks.

    **ux round 92, 2026-12-25 — step 104, one reviewer: rework, six major, seven minor; all fixed the same night.**
    - *Major, fixed:* a card with links and buttons was still a listbox of options, which may hold nothing a reader
      presses (axe *nested-interactive* on every row, and each row named by all its words twice) — such a List is
      now a plain list, each row chosen by a button of its own named by the card's words, lying under the whole card
      so that a press anywhere chooses it, its links and buttons above it, the arrow keys moving between rows as a
      table's do; the focus ring of another site's link was cut off by the picture's box; that link's words were cut
      off too, its host first — the box now grows with them and the host breaks only at its dots; a button whose
      record gave it no address looked live and chose the row — it is not drawn; nothing marked where one record ends
      — a line between rows and more room inside a card; a chosen row could not be seen in forced colours — an
      outline now.
    - *Minor, fixed:* a picture named by the row's own word is not named again, and an attachment's file name is no
      name; a link that opens a new tab says so; the symbol is no longer cut at a phone's width, and is named by its
      class; a filled button no longer shows the default blue rim; the author's text colour is checked; the chosen
      row's mark is on the start side in Arabic.

    **ux round 93, 2026-12-25 — step 104 again, one reviewer: rework, two major, seven minor; all fixed the same
    night.**
    - *Major, fixed:* choosing a row by Enter dropped the focus to the page, because the row's key was on the card
      rather than on the button that chooses it — the key is the button's now; the symbol was drawn two pixels wide —
      it is a square of its own size.
    - *Minor, fixed:* a layer drawn by one symbol named it by the layer's name, which says nothing — such a symbol has
      no name; another site's host broke the wrong way round in Arabic — it is set left to right inside the sentence;
      the line breaks offered inside the host changed the link's spoken name — the link has its name written out; the
      card's words were said twice, by the button that chooses the row and by the text — text that holds no control
      is hidden from a screen reader where the row has its button; a row with no words was named *(blank)* in English
      — it is named by the layer's display field, and failing that by the translated *(no name)*; the off-site link's
      ring sat on its underline — it stands two pixels off. The seventh needed no change.

    **ux round 94, 2026-12-25 — step 104, third look: accept.** Every fix of round 93 measured in English, Turkish and
    Arabic, in forced colours and at 390 and 360 pixels; axe-core reports nothing on the List. Its one minor, the
    fallback name *(blank)* in no locale, is fixed: it is the existing *(no name)*.

    **Step 105, built 2026-12-25 — an empty place is moved, resized and removed as a widget is (condition 4).** A
    placeholder on a fixed page had only its settings' fields, so the builder's condition — every widget of §5.4
    added, moved, resized and removed by pointer and by keyboard — failed on it alone of the 57 tiles. Chosen, it now
    has the eight handles, drags by its face and its handles, and takes the widgets' keys on its shield: the arrows
    move it, Shift five times as far, Ctrl and the arrows resize it, Delete removes it through *Remove this place*;
    each says what it did, and the focus stays on the place or, after Delete, goes where a removed widget's goes. Its
    shield is described by the same sentence on moving as a widget's. A widget or place touching the page's left,
    right or bottom edge draws the handles on that side inside itself, where outside they made the canvas scroll
    sideways by a few pixels (the Date Filter round's minor, below). `c4_builder_all.py` adds, moves, resizes and
    removes each Insert tile by pointer and by keyboard, measured on the widget's own cell: 57 of 57 in English and
    Turkish. In Arabic the first run failed the pointer move of 43 tiles, and the fault was the script's: it grabbed
    a widget 30 pixels in from its top-left corner, which in a right-to-left page is where the toolbar sits when the
    widget is at the page's top; it now grabs the middle.

    **The old rounds' minors, measured again on 2026-12-25 and closed.** Each review above that ended with *Left:*
    was read again against the code of this night; what had been fixed since is said, and the rest was built.
    - *Timeline (step 3's second round):* a time the page's other filters leave nothing in said nothing, and the map
      drew empty — the Timeline counts what its map drew at that time and says *Nothing here has this time*, adding
      *with the page's other filters* where other conditions are on its layers. The map asked for every time first and
      then again with the Timeline's: a Timeline drawn with its map now holds the map's first query, eight seconds at
      most, and hands over its time before it, so the map asks once. The Timeline's own settings had no start, end or
      number of steps: *Starts at* and *Ends at* (the layers' first or last time, today, or a date), a sentence and
      `aria-invalid` when the end is not after the start, and *Steps*: a step length, or a number of equal steps
      (`dividedCount`). `minors_check.py`, en, tr and ar.
    - *Date Filter's round:* the builder's toolbar over a widget at the page's top edge was fixed on 2026-12-21, when
      the toolbar went inside such a widget's top corner; the handles at the page's edge are step 105's.
    - *Measurement (§5.25) and Elevation profile:* area units were Latin in Arabic — square metres and kilometres take
      the language's own narrow symbol squared (`2.50 كم²`, `250 م²`); Intl names no square unit, so the length's
      narrow symbol is used inside the short form's own order where it is four letters or fewer, and the symbol
      otherwise. The Latin *m* was fixed by B11 (round 91).
    - *Add Data:* the 34 px targets were raised to 44 px on a coarse pointer and at a phone's width in a later round;
      measured again, nothing left.
    - *Directions:* the route's colours were fixed in the code, out of the theme's reach on the map's canvas — the
      route, its halo, the step and the stop markers are read from the page's `--primary` as each is drawn, the stop's
      number in the readable ink on it, and are the system's Highlight, Canvas, Mark and HighlightText in forced
      colours; Near Me's route and legs take the same. **INFERRED (mmmmmmmm), not changed:** the widget's own scroll
      box inside a scrolling column is kept. The column scrolls because its widgets are taller than it is; a widget
      the author gave a fixed height scrolls inside that height, as in ArcGIS, and one sized *auto* has no box of its
      own. Taking the box away would let a fixed-height widget run over the next one.
    - *Edit:* the builder's canvas showed the widget empty until its map was drawn — it says *Waiting for the map…*
      until then. A point placed in a shape with no size was dropped with the shape — the shape is refused and its
      points kept, the drawing carrying on from them, and the same in Draw, Near Me and the Elevation profile.
    - *Elevation profile:* the bar over a phone's map covered the attribution while drawing — the attribution and the
      scale are lifted above it; a stretch off the surface was a gap that read as a cliff — it is a hatched band from
      the last sample on the surface to the next; the touch wording was chosen by the window's width — by the pointer
      now (44 px targets were already given to both); the builder's warning of no surface was colour alone — it has a
      mark and a link to the server's services, where a surface is marked.
    - *Controller (round 26):* the panel's body at 47 pixels was fixed in round 26 itself, measured after the change.
    - *Not taken from ArcGIS, unchanged:* its lock and duplicate buttons. They were a decision of the canvas round
      (*Not taken*), not a minor left over, and are put to the owner with the other deliberate exclusions. The survey has `setting.lockLayout` true on 8,738 layout items and
      `forBuilderAttributes.lockLayout` true in 229 of 3,127 experiences, so the lock is read by Portal's builder and
      is kept untouched by this one.
    - *Found on the way:* step 103's outputs named the widget by a variable the Elevation profile, Directions and My
      Location tools do not have, so a finished profile, a found route and a recorded track each stopped with an error
      — on dev only, as step 103 is in no release. They are named by the widget's id passed in.
    - *Image services (D-656):* an image service listed every raster function the server has, and Hillshade, Slope,
      Aspect, Statistics and Arithmetic were the only ones that drew by name alone. It now lists, for its own band
      count, the functions that run as listed, as ArcGIS Server lists the templates saved with a service: a band
      function asked for by its name alone is given the arguments the map viewer first chooses (**INFERRED
      (llllllll)**: NDVI of bands 3 and 4 and a false-colour 4-3-2 on four bands or more, the first two and three on
      fewer, ADR-151 and ADR-158), and Clip, Remap and Mask, which have none to give, are not listed. Asked for with
      arguments, every function still runs. On the fixture's two single-band services the list is six, and each draws
      by its name; `BandFunctionTests` holds the one, three and four band lists.

    **ux round 95, 2026-12-25 — step 105 and the old rounds' minors: rework.** Two Critical. In forced colours the
    Directions and Near Me markers were not drawn: the canvas was given the name *Highlight*, which OpenLayers cannot
    read — a system colour is now resolved to its value by a probe, again when forced colours change. In Arabic the
    handles resized the wrong way: they were placed by logical sides while the box is stored by physical ones — they are
    placed by left and right, and the edge classes too. Majors fixed: the Timeline's empty sentence said *nothing here*
    beside layers it does not filter — it names the timed layer, or says *none of the timed layers*, and the slider's
    spoken value says it too; the start and end lists were cut off — each stands over its date; *Today* was never
    compared with the other end — it is; after a shape with no size was refused the focus jumped to the place
    button — Edit and Elevation keep it on the map; the wide touch wording named a bar not drawn at that width — it
    names this widget's buttons; an empty place's hint said Enter opens its settings — it has its own, which says
    where they are. Minors, all fixed in this round: Escape on a chosen place lets it go and stays on it; a move the
    page's edge stops says *It is already at the page's edge* rather than repeating the last place, for places and
    widgets; removing the last place lands on Insert's *Empty place*, not the title; the empty-page note is not shown
    beside a place; the Timeline warning has its mark; a count of 0 is 1, only an empty box is 10; an empty date box
    says which time is used; *Begins at* pairs with *Ends at* in Turkish; with no surface the Elevation ground list
    says *No elevation surface yet* and does not open, and a search that fails says the surfaces could not be listed,
    not that there are none; the hatched band is darker and named *No elevation data* where it is wide enough, and the
    chart's inks are the theme's, or the system's in forced colours; the *more below* shade is not drawn in forced
    colours, where it read as a line; Near Me counted one point short; an area of fewer than three points says so.
    A side handle's hit area reached into a 32-pixel widget and took the drag meant for its middle — side handles
    reach outward only. Measured: `c4_builder_all.py` 57 of 57 in English, Turkish and Arabic; `minors_check.py`
    and `p95_check.py` pass in all three.

    **ux round 96, 2026-12-25 — round 95's fixes, second look: rework.** Twenty-one of the twenty-two verified in
    English, Turkish and Arabic, with forced colours and 390 pixels. The Major: the Elevation chart read its inks from
    custom properties no stylesheet defined, so in the dark theme its ticks stood at 2.34:1 and the hole's label in a
    white halo — the properties are now set for both themes (7.31:1 in the dark one), the position line takes the
    same ink, and the chart is drawn again when the page's theme class changes, since an SVG attribute does not follow
    a stylesheet. Minors, all fixed in this round: Near Me told an area of two points it had no size — it says what an
    area lacks, as Edit and Elevation do; a double-click on an area of two places was refused by OpenLayers without a
    word and counted a point twice — the count is of distinct places, and the refusal is said, in Near Me, Edit and,
    because it carries the same counter, Draw; Edit on a touch screen still said click and the arrow keys — it says
    tap and names this widget's buttons; two Turkish wordings for kept points became one; in Arabic the Near Me count
    lost its space to the line's direction — it stands apart by a margin.

    **ux round 97, 2026-12-25 — round 96's fixes: accept.** The dark chart measured 7.31:1 for its ticks, label and
    position line after the theme class alone changed; the three-points sentence the same in Near Me, Edit and Draw in
    the three languages; no regression of round 96's items. Its one minor, fixed: in forced colours the profile's key
    stayed in the author's colour beside a line drawn in Highlight — the key is Highlight too. With it, two findings
    of the 3D scene's review on the branch that replaces the map library, in this page's own stylesheet: on a phone a
    page no taller than the screen, one map or scene, ended with the Edit link below the fold, where a drag panned the
    map instead of scrolling — the page measures whether it fits the screen, and there the link floats and its
    landmark takes no room, while a page that scrolls still ends with it (round 88); in Arabic the link covered the
    end of the map's credit line — it stands 42 pixels up, and the status line above it.

    **Step 87, built 2026-12-24 — Portal's other address parameters.** Read from Esri's page on them. A map's
    `viewpoint` (its rotation, scale and target, a point or an extent; its own center, scale and rotation override
    it) and `layer_visibility` (data source → layer → shown, a layer named `<data source>-<layer>`) are applied once
    the map is drawn; `active_datasource_id` is read for the map that holds two sources (step 88). A Filter widget's
    `filters` turn on each item they name and answer its asking clauses by their place; a Search's `search_status`
    chooses the source it names and searches its text. `disable_window_focus`, read since step 82, now acts: a window
    the page opens of itself — the splash, or `?dlg=` — opens without taking the focus, inert for the moment it opens,
    so a page embedded in another does not pull its host to it. `block_id` scrolls to the block named,
    `<layout>_<item>`, split where the page has both. `print_preview` shows the page as it prints, with a bar that
    prints it or leaves the preview; *INFERRED (xxxxxxx), confirmed 2026-12-25:* Esri's page says only that it turns print preview mode on.
    **Decided, not built:** `data_id`, which Esri's page names as older, about to be deprecated, and gives no syntax
    for — `data_s` does its work; `org`, which sends a private app's reader to an organization's own sign-in, where
    this server has one organization and its sign-in is already that; `data_version`, as there is no versioned
    geodatabase here; `arcgis-auth-origin` and `arcgis-auth-portal`, which pass an ArcGIS Online sign-in between
    frames, a sign-in this server does not use. `exb_url87_check.py`, en, tr and ar.

    **Step 88, built 2026-12-24 — a map widget that holds two maps switches between them.** Portal's Map widget may
    hold two data sources, web maps or scenes, and readers switch between them with a button on the map; Studio drew
    the first and left the second unused (INFERRED (rrrrrrr)). The map now carries a button naming the other — by its
    item's title, or *Show the 3D scene* and *Show the 2D map* until the title is read — in a corner the map's own
    buttons do not use. Switched, the page is drawn again, as the legend, layer list and other widgets that follow
    the map must follow the one now shown, and the focus comes back to the button with the map now shown said. The
    choice is the page's, kept apart from the experience, which is saved. `active_datasource_id` opens the map on the
    source it names. The builder offers a second map or scene beside the first. `exb_switch88_check.py`, en, tr and
    ar.

    **Step 89, built 2026-12-24 — a Swipe on a web scene.** Portal's swipe between web maps or web scenes takes a
    scene; its swipe between the layers of one map and its scroll do not. On a map showing a scene, the map's other
    source — a second scene, or a web map, drawn in 3D — is drawn in a second view over the first and cut at the
    divider, and whichever view the reader moves leads the other's camera, so the two sides are one place seen two
    ways. The second view is seen and not used: it takes no focus, and the screen reader hears the scene. The slider,
    the drag handle, the button and the lists of each side's layers are the 2D swipe's. A swipe between one map's
    layers says on a scene that it compares two maps or scenes; on a 2D map whose other source is a scene, the swipe
    says it is drawn on the scene and offers a button that shows it. `exb_swipe89_check.py`, en, tr and ar.

    **Step 90, built 2026-12-24 — where a map opens, on a scene and in the builder.** Step 83 said `initialMapState`
    is a 2D extent; it is not. Of 597 map widgets in the corpus that show a scene, 153 set their own initial view, and
    every one carries a `viewPoint` with the camera's place, heading and tilt beside the extent, with `viewType: "3d"`.
    A scene now opens at that camera; one with only an extent goes to the extent. The address's `viewpoint` is taken
    whole on a scene, its camera with it, after the author's view; its `center`, `scale` and `rotation` stay a web
    map's, as Esri's page says. A web map's own initial view now turns to its `rotation` as well as fitting its extent.
    The builder had no Initial view; it now has Portal's two — where the web map or scene opens, or a view the author
    sets — and a button that keeps the map's view as it is on the page, a scene's camera with it. `exb_view90_check.py`,
    en, tr and ar.

    **Step 91, built 2026-12-24 — the Map widget's own tools, on a web map and on a scene.** Esri's page lists
    fourteen: Zoom, Home, Navigation, My location, Compass, Search, Layers, Basemap, Measure, Fullscreen, Scale bar,
    Select, Extent navigate and Overview map. Of 597 map widgets in the corpus that show a scene, 558 turn zoom on,
    537 Home, 411 Navigation, 315 the compass, 282 Search, 241 the scale bar, 204 My location, 163 Fullscreen, 129
    Measure, 92 Select, 43 Extent navigate and 26 the overview map. Studio drew zoom, Search, Layers, Basemap and
    Legend on a web map and zoom alone on a scene, and the rest on neither. On a web map, Measure and My location are
    now the dashboard runtime's own; Select opens the Select widget's tools, every shape of them, in the map's tool
    bar; Home, the compass, Previous and Next view and Fullscreen sit under the zoom buttons; and the scale bar and
    the overview map are the map library's. On a scene the zoom, the pan and rotate toggle and the compass follow the
    widget's switches — they were always drawn — Home, My location and Fullscreen are the SDK's, and Search, Layers,
    Basemap, Measure, Select and the overview map each open from a button. Select on a scene asks each feature layer
    for what a rectangle, polygon, circle, line or point drawn on the ground touches, or what the view holds, and
    highlights it; the scale bar is measured on the ground across the middle of the view. The builder had only the
    zoom switch; it now has all fourteen. A scene's toolConfig set over again fails in SDK 5.2, so the tools turned off
    are taken away one by one — which was also why a scene with zoom turned off failed before. `exb_tools91_check.py`,
    en, tr and ar.

    **Step 92, built 2026-12-24 — Coordinates on a scene in the widget's own systems.** Step 83 showed a scene's
    position in WGS 84 degrees alone. Of the corpus' 1,761 systems listed by 1,224 Coordinates widgets, each names an
    `elevationUnit` (METRIC 1,583, IMPERIAL 178), and every widget an `altitudeDecimal` (2 in 1,116). On a scene the
    widget now offers every system it lists, as on a web map — degrees, Web Mercator and UTM worked out here, any other
    projected by this server's GeometryServer once the pointer rests — in its units, decimals, separators and order;
    with the ground's elevation under the pointer and the camera's altitude, in the system's elevation unit to
    `altitudeDecimal` places; a point placed by a click, said once its value is read; and Copy. Esri's page says a
    scene offers WGS 84 and CGCS 2000 only; every system listed is offered here, which is more than Portal's and
    takes nothing away. `exb_coords92_check.py`, en, tr and ar.

    **Step 93, built 2026-12-24 — a scene's layers as data, and the widgets on its features (part one).** A data
    source under a web scene — `dataSource_s-obs`, a layer of the scene — was read as nothing: a Table, List, Chart or
    Query on a scene's layer had no records. It is now read as a web map's layer is, from the scene item's operational
    layers. Esri's pages say Print needs a map widget with 2D data, Edit edits in 3D (merge, split and paste aside),
    and Draw draws on a scene; the rest say nothing either way. On a scene, Select is step 91's — the widget's own
    shapes, the layers it names — and what it selects is the selection of every Table, List and Feature Info reading
    that layer, as on a web map; Draw is the SDK's Sketch, on a layer of its own; My Location is the SDK's Locate, or
    its Track where the widget follows the reader; Coordinate Conversion and Edit are the SDK's own; and Print says
    that a scene is not printed, as Portal's does. `exb_scenew93_check.py`, en, tr and ar.

    **Step 93, part two — Near Me, Add Data and Directions on a scene.** Near Me searches around a place clicked on the
    scene or around its centre, in each layer the widget names (every feature layer where it names none), within its
    distance, and lists what it finds by layer, nearest first, highlighted; a result chosen is gone to. Add Data adds a
    layer of this server by its address, an item of this portal found by the 2D widget's own search, or a GeoJSON or
    CSV file, for the visit, each listed with Remove. Directions takes its stops typed — an address the organization's
    geocoder finds, or a coordinate — or clicked on the scene, and solves with the route service the 2D widget asks;
    the route is drawn on the ground, with its length, time and steps, and a step chosen is gone to. Not the SDK's
    Directions: it reads a route service's description this server does not write, and said *Cannot load route
    service* (measured). `exb_scenew93b_check.py`, en, tr and ar.

    **Step 93, part three — Query, data actions, Analysis and the page's filters on a scene.** A Query on a scene's
    layer outlines what it found on the scene and the results chosen apart from them; its *In the map's current area*
    is the scene's view, and its shape is drawn on the scene's ground with the SDK's sketch, a click at a time, then sent
    with x and y alone — the sketch gives heights, and this server refuses a shape that carries them rather than drop
    them (ADR-074; measured, the first run said so). The data actions offer a scene as a map: *Zoom to* frames the
    records keeping the camera's tilt and heading, *Pan to* moves to their middle, *Show on map* and *Add marker* draw
    on the ground until cleared, *Show pop-up* opens the scene's pop-up with the layer's own template where the scene
    holds the layer. An Analysis that follows a scene offers the scene's feature layers as inputs, and a layer a tool
    made is added to the scene — the service's own layer, drawn by the SDK, where the tool made one; its features
    where it gave them back — with Zoom to and Remove. A Filter, a Date Filter, a Timeline, a Search, a data action's
    *Set filter* and the page's `data_filter` narrow the scene's layer of the same id, joined with its own definition,
    as they do a web map's: they target the scene's layer as `<map>#<layer>`, which the dashboard runtime passes by
    and the page applies (INFERRED (yyyyyyy): a scene's layer is filtered by the same sources as a web map's; not checked
    against Portal running a scene, which this check does not reach).
    `exb_scene93c_check.py`, en, tr and ar; `exb_query2_check.py`, `exb_analysis_check.py`, `exb_da49_check.py`,
    `exb_da50_check.py` and `exb_url82_check.py` again on a web map.

    **Step 44, built 2026-12-23 — the Widget Controller's own behaviour.** Of the corpus's 13,124 controllers, 4,559
    name an `alignment` (`end` 1,988, `start` 1,899, `center` 672): where the controller is longer than its buttons
    they now sit at its start, its middle or its end, in the reading direction. 724 open widgets `SIDEBYSIDE`: with
    more than one open at a time, a panel opened while others are opens beyond them along the bar, on the far side
    where the screen ends first, and over them only where the screen has no room either way. 2,949 say what is done
    with buttons that do not fit (`overflownStyle`): `ARROWS` (817) puts an arrow at each end, held there as the
    buttons move, each off where there is nothing further; `POPUP_WINDOW` (2,132) shows the buttons that fit and a
    *More widgets* button that lists the rest — Esri's documentation names it so — measured again whenever the
    controller changes size, an open widget's button never put behind it. A widget opened from that list is marked
    open on its own button, and closed gives the focus back to *More widgets*. Esri's documentation says a reader
    resizes a floating panel by its corners; a panel now has a corner the reader drags, and the same control takes
    the arrow keys, twenty pixels at a time, saying the size reached (WCAG 2.5.7). It is a physical corner, as the
    panel grows from its left and top edges in either reading direction. In the builder a controller's settings
    choose where its buttons sit, what is done with those that do not fit, and — where more than one opens at a
    time — whether they open over each other or side by side. **INFERRED (mmmmm):** a `fixed` controller (3,277)
    opens its panels beside their buttons as a floating one does, but without the corner to resize them: Esri's
    documentation places a fixed panel at one of nine points of the canvas with offsets, and no controller in the
    corpus carries such a point, so there is nothing to place it by. **Not done:** ~~a panel the reader moves~~ *(built
    2026-12-24, step 67)*, a fixed panel's nine points, ~~the controller's *expand* and *collapse*~~ *(built 2026-12-24,
    step 77)*, ~~and `appearance.space`~~ *(built 2026-12-24, step 67)*. *(The nine points were looked for again on
    2026-12-24, in the place Portal keeps a controller's panels: the 2,210 fixed controllers of the survey's recent part, 1,102 of them with an
    `_openwidget` layout, and every one of those layouts empty — no point, offset or size in any. Portal's guide
    names the nine points and the offsets as a setting, but what it writes for them is not in any experience the
    survey holds, so there is still nothing to place a panel by.)*

    **Step 45, built 2026-12-23 — scrolling pages, splits the reader moves, an accordion's look.** The corpus has
    7,691 `FLOW` layouts, the layout of its 4,493 `AUTO_SCROLL` pages, which were drawn as a plain stack. A FLOW page
    now lays its elements one under another `gutter` pixels apart (976 set one), each centred and as wide as its
    `setting.width` says (`100%` 3,843, `90%` 3,245) and as tall as its content, or as its box where its
    `heightMode` is `fixed` (16,885 against 24,837 `auto`). 538 elements float (`isFloating`): one stays in its area
    of the screen as the page scrolls, and of the canvas while it is designed. 721 arrive with an effect as they are
    scrolled into sight (`SCROLL_IN`: fade, float, fly, zoom, wipe), except for a reader who asked for less motion
    and in the builder; a floating element does not take one, since it is in sight from the start. Its 187 screen
    groups are still not drawn. In the builder an element of a FLOW page has its width in percent and its height
    chosen beside the buttons that move it. 248 grids are `resizable`: between their parts the reader now has a bar
    with a grip, dragged or moved by the arrow keys, Home and End — the ARIA window splitter — from a tenth to nine
    tenths of the pair, kept while the page is open and not offered on a screen narrower than 600 pixels. The
    builder offers it for a grid whose places are side by side or one above the other. Of 3,204 accordions, 1,001
    show their widgets' icons in their headers, which they now do, at `widgetIconSize`; a header takes its closed
    and open colours, its text colour, weight and size, padding, corners and top and bottom lines, and a panel its
    text colour. **INFERRED (nnnnn):** an element with no `setting.width` is the page's whole width; one whose
    height is its content's is no shorter than its box, so that a map or a table is not drawn with no height;
    `floatingArea` 1 to 9 is read across and down from the top left, and `offsetX` and `offsetY` move it inward
    from the edges it is held to. None of the four is in Esri's documentation or measured against a rendered page;
    each is a reading of the stored values, to be checked when a FLOW page is opened beside its ArcGIS original. **Not done:**
    ~~screen groups~~ *(drawn 2026-12-24, step 70)*, ~~an accordion header's own expand and collapse icons, and the header colours chosen in the
    builder~~ *(built 2026-12-24, step 69)*.

    **Step 46, built 2026-12-23 — a card's look.** The corpus has 12,051 cards. Their look was drawn from a border,
    a colour and a shadow; it now also takes the corners of 3,132 (`borderRadius`), the text colour of 1,917, and the
    border that some presets write one level deeper, as `border.border`. A card's picture (233 at rest, 200 pointed
    at; 207 of the first from the item's own resources) is placed as its `fillType` says — `fit` 133 inside the
    card, `fill` 87 over it, `center` at its own size, `stretch` to its shape — and, as a view's picture is (step 43),
    shown only from this server: one on another site is neither shown nor fetched. 2,870 cards turn to a second face
    when pointed at, and 403 say how (`transitionInfo.transition`: `FADE` 325, `COVER` 48, `CUBE` 24, `BOX` 4,
    `PUSH` 2): both faces are now stacked and the second fades, slides over, pushes the first out, turns like a cube
    or grows from the middle, across or down, in the reading direction; the face not shown is hidden from the focus
    and from a screen reader, and a reader who asked for less motion sees the faces swap at once. In the builder a
    card's settings give it a background colour, a picture and how it is placed, its corners, and — where it has a
    second face — how it turns to it. **Not done, and why:** the eleven `itemStyle` presets (`STYLE10` 2,627,
    `STYLE0` 1,843, `STYLE9` 1,784, …) are not offered. The corpus shows that a preset is only a name once chosen —
    every card carries its look written out in `DEFAULT` and `HOVER`, and that is what is drawn — and what a preset
    puts into a new card in Esri's builder is not in Esri's documentation, so offering them would be inventing
    eleven looks under Esri's names. Also not done: ~~a card's own `oneByOneEffect` (fewer than ten cards set an effect other than `NONE`)~~
    *(built 2026-12-24, §5.35 step 78)*, and ~~a pointed-at state's picture and text colour chosen in the builder~~ *(built 2026-12-24, §5.35 step 68)*.

    **Step 47, built 2026-12-23 — what axe reports on every page.** An experience with a header, a footer, a page
    and a Button that opens another page was measured with axe in the reader and in the builder, in English,
    Turkish and Arabic. In the reader it reported three things. A Button that is a link drew its words at 2.4:1:
    the rule that makes a widget-sized link fill its widget also gave it the colour around it and a block's shape,
    and it was more specific than the button's own; it now passes the Button by. A text whose words are longer than
    its box scrolled without being reachable by the keyboard (WCAG 2.1.1): such a text now takes the focus as a
    region named by its widget for as long as it scrolls, and gives it up when its words fit — not in the builder,
    nor inside a link. And *Edit this experience* stood outside every landmark; it is now in a navigation region of
    its own. In the builder the page's header was a second banner beside the builder's bar, and the page had no
    level-one heading: the canvas is now the builder's one main region, holding the page, its header and its footer
    as groups, and the experience's name in the bar is the page's heading. axe now reports nothing on either.
    The measured page holds few kinds of widget, so this says nothing about findings inside the others: those are
    each widget's own, and a run over a page holding every kind is still owed.

    **Step 48, built 2026-12-23 — the road to a widget this runtime does not draw.** §5.7 keeps ADR-321 as that road,
    and nothing pointed to it. A widget drawn as its box (§5.4) now says, to someone who may change the experience,
    that Studio can't show that kind yet, with a link — *How to show it with Esri's Experience Builder Developer
    Edition* — to deployment.md §9 in a new tab, as the console links to that guide's other sections. The link says
    *how to show it* and not *edit it there*, because an experience the Developer Edition publishes is kept on its own
    server (ADR-321 §5.4), so it does not open this item. Anyone else is told only that this part of the page can't
    be shown here: a widget's kind is a word for the person who built the page, not for the person reading it. A reader who may not change the experience is not sent to
    a builder; the box drawn on the builder's canvas carries no link, the canvas's widgets being chosen rather than
    followed, and the widget's settings carry it instead. A box waiting for a map or a layer, or one that failed,
    has none: the Developer Edition is not the answer to either.

    **Step 49, built 2026-12-23 — data actions on a table, a list and a Feature Info** (format §6.1). A reader of one
    of these widgets has a menu button in its top corner — *Actions for* the widget's name — unless the widget says
    `enableDataAction: false`. The menu offers each group of records the widget has: the records shown (*All 4
    shown*), and the records selected in it where any are; a Feature Info offers *This record*. For each group it
    offers *Zoom to*, *Pan to* and *Show on map* on every map drawn on the page, each named after its map where there
    are several, and *Export to* CSV, JSON and GeoJSON. Once records are shown on a map, *Clear from map* takes them
    off. An action `dataActions` turns off is not offered, and neither is exporting where the data source has
    `disableExport` or a format `exportOptions.formats` leaves out. Records are asked of the layer by their ids, 500
    at a time, with every field and their shapes in WGS84. A CSV has a byte order mark, CRLF line ends, dates as ISO
    8601 times in UTC, and `x` and `y` columns for points; JSON is an Esri feature set; a file is named after the
    widget. What each action did is said to a screen reader. The builder draws no button: a widget there is chosen,
    not used.

    INFERRED (ooooo): exporting is offered where nothing turns it off. Esri's documentation says data actions are on
    by default and the format turns exporting off by `disableExport`, so an author who said nothing has it.
    INFERRED (ppppp): the menu groups actions by the records they act on — selected, shown, or a Feature Info's one
    record — rather than asking which records first. Esri's menu acts on what the widget holds at the time.
    INFERRED (qqqqq): records shown on a map without the author's symbol are drawn in a light blue (`#00b7ff`), apart
    from the map's own selection colour, and a widget's records replace those it showed before on that map.
    INFERRED (rrrrr): a table or a list with data actions lets its rows be picked, as it does when it is the source of
    a message, because an action on the selected records needs a way to select them.
    INFERRED (sssss): the records shown are drawn over the map rather than added to it as a layer, whatever
    `isOperationalLayer` says, because a layer would appear in the map's layer list and outlive the page's state.

    **UX review 27, 2026-12-23, over step 49.** One reviewer; three major defects and three minor ones, all fixed.
    The *Edit this experience* link was drawn over the menu's last item, and on a phone over a widget's button, where
    a tap opened the builder: the menu now sits above the link, and a page read on a phone ends with room for it. A
    Feature Info's filter line ran under the button, and now ends before it as the count and the title do. Tab from
    the menu sent the focus to the edit link at the end of the page; it now goes back to the button and on from
    there. The group headings lost the paragraph margins and are 12 pixels, a hovered item keeps its colour, and the
    menu is tall enough for two groups at 900 pixels.

    **UX review 28, 2026-12-23, over round 27's changes.** Accepted: the three major defects are fixed and nothing new
    is critical or major. The one minor point left, a button the keyboard reached after every row of its table, is
    fixed: the button is now the widget's first control.

    Not done: ~~`setFilter`, `dataStatistics`, `relatedData`, `viewInTable`, `addMarker`, `showPopup`, `addToTable` and
    `locate`; export to an item in the portal; and data actions on a map, Map Layers, a chart, Query, Select, Near Me,
    Add Data and My Location~~ *(step 50)*.

    **Step 50, built 2026-12-24 — every data action, on every source widget.** The owner's *"experience builderin tüm
    kalanlarını gece modunda bitir"*. Portal's matrix of which widget offers which action was read from its public
    pages (the 12.0 *Add actions to widgets* page and the developer guide's widget pages, format §6.1) and is
    `DATA_ACTION_MATRIX`; Analysis, which has no records here, is the one source left out. The actions:

    - *Add marker*: a marker for each record — a point at itself, a line at the middle of its first path, an area at
      the middle of its box — over every layer; one is panned to and several are framed, as the developer guide says.
    - *Show pop-up*: the records' card on the map, as a click on them opens it, with Previous and Next; at most fifty.
    - *Statistics*: a dialog where the reader picks a field — any but the object id, a shape, a global id, a blob or a
      raster — and reads its count, and for a number its sum, least, greatest, mean and standard deviation (the
      sample's, as SQL's and a layer's `stddev` are). The layer is asked (`outStatistics`) where the records are many;
      the page counts them where they are its own or at most 2,000 by id.
    - *Related records*: for each relationship of the layer, the related records of these, from the layer's
      `queryRelatedRecords`, as a table under the relationship's name.
    - *Set filter*: a condition in SQL the reader writes, with the layer's fields to insert, tried on the layer
      before it is set — refused, it is said at its field — and then a source of its own (`xbs:<widget>:<source>`)
      that filters every widget and map layer reading the layer, as a Filter widget's does. *Clear filter* takes it
      away. A Query's offers its own condition to start from.
    - *View in table* and *Add to table*: the records as a sheet of a Table on the page, named after the widget and
      the group they came from, chosen and drawn, with a close button. This needed a Table of several sheets, which
      it was not: a table's `layersConfig` was read for its first layer only. Every layer of it is now a tab, the
      first drawn by the dashboard runtime as before and the others by the page, in their own fields.
    - *Set location* (`locate`): a Near Me on the page searches around the records — one point as a point, anything
      else as one shape of its kind, which needed Near Me to send a multipoint, a multi-path line and a multi-ring
      area, as it now does.
    - *Save to My content as CSV* and *as GeoJSON* (Portal's export to an ArcGIS item): the records as an item of the
      reader's own, through the portal's `addItem`, titled with the widget's name and the time; offered to a reader
      signed in, for each format the data source lets them export.

    The sources: the table, the list and Feature Info as in step 49; the chart, on the records of the categories
    selected in it and on all of them; the map, from a button in its pop-up, on the feature shown; Map Layers, a
    button on each layer's row, on the whole layer; Query, beside its count once it has results, on the result
    chosen, the results shown and all it found; Select, on what is selected, a group a layer; Near Me, on what it
    found, a group a layer; My Location, on the reader's location and the track's points; and Add Data, a button on
    each layer added, on all of it. Each widget's `dataActions` entries turn single actions off, as in step 49, and
    each menu offers only what the matrix gives its widget: Statistics on a Near Me is not offered, because Portal
    does not offer it. An action that acts on all of a layer reads at most 10,000 records and says so where it stops.
    Query's own *Select* action is not a menu item: choosing a result already makes it the layer's selection (step 27).

    INFERRED (ttttt): an action on every record of a layer reads at most 10,000 of them, ten times the Query's and
    Near Me's own pages, because Portal names no ceiling and a browser that asked for a whole layer of millions would
    stop answering; where it stops, the reader is told.
    INFERRED (uuuuu): Show pop-up opens a card for records whose layer the map does not draw, listing every field,
    where Portal's needs the layer visible on the map; a reader who asked to see the records is shown them.
    INFERRED (vvvvv): Set filter on a layer of Map Layers filters that layer on that map only, where on any other
    widget it filters every widget reading the layer, because Map Layers names a map's layer and not a data source a
    table could share.
    INFERRED (wwwww): View in table or Add to table sent again from the same widget and the same group replaces the
    sheet it made rather than adding another, as Portal's *Open in the same sheet* does when it is set, which is the
    one of its two behaviours that cannot fill a table with copies.
    INFERRED (xxxxx): `locate` is Portal's *Set location* — the action that sends records to a Near Me — because it is
    the one action of the matrix with no other key, and the pages name no data action *Locate*.
    INFERRED (yyyyy): Save to My content is offered on every source that exports, where Portal's pages name it on
    Query, My Location, Near Me and Add Data, because an item is the same records as the file the reader may already
    download; JSON is not offered as an item, because an Esri feature set has no item type a portal reads back.
    INFERRED (zzzzz): Show on map draws in the source widget's own symbol, else in the one the target map's
    `showOnMap` names (10,721 maps of the survey carry one), else in the step 49 colour, because the map's setting is
    what Portal's builder writes where the author chose a symbol on the map.

    **Not done:** ~~Directions' *Directions from*, *Directions to* and *Plan route*, Edit's *Edit* and Elevation
    Profile's *View elevation profile* as data actions, which are the target widgets' own and are next; Portal's
    *Show all data count*; *Set as Analysis input*, for which no tool here takes a layer from another widget~~
    *(step 58; the reason given for the last was wrong — an Analysis tool's layer field already took a map's layer, and
    the server's toolbox reads a layer with a `filter`)*; and exporting to a shapefile, a file geodatabase or KML, which
    needs the layer's `createReplica` — this server's is a sync replica, not an export.

    **Step 58, built 2026-12-24 — the target widgets' data actions, all data counted, and the builder's Actions
    settings.** The owner's *"experience builderin tüm kalanlarını gece modunda bitir"*. A source widget's
    `dataActions` keys for them were counted in the corpus of 2026-12-24: `DirectionsFrom` 21, `DirectionsTo` 19,
    `PlanRoute` 17, `edit` 22, `setAsAnalysisInput` 11, and `view` 34 *(INFERRED (tttttt))*. They are
    `TARGET_ACTIONS`, offered from every source of the matrix where a widget of the target's kind is drawn on the page
    and the records fit it *(INFERRED (yyyyyy))*:

    - *Directions from* and *Directions to*: one point record is the start or the destination; *Plan route*: several
      are the stops, in their order, at most the ten Directions takes, each named by its layer's display field
      *(INFERRED (uuuuuu))*. Once every stop has a place the route is asked for.
    - *View elevation profile*: the records' lines, joined end to end where there are several, are profiled as a line
      chosen on the map is.
    - *Edit*: offered where the Edit widget may change the records' layer; one record opens in it, several together
      where it edits several at once (`batchEditing`), else the first *(INFERRED (vvvvvv))*.
    - *Set as analysis input*: the layer — a layer of this server's, the one a tool can read — is offered in every
      layer field of the Analysis widget's tools, in a group of its own, and chosen in the open tool's first empty
      field. It is sent as `{ url, filter }`: the records' ids where records were chosen, the layer's condition where
      all of it was *(INFERRED (wwwwww))*.
    - *Show all data count* (`showAllDataCount`, at the widget's top level, true in 330 and false in 400 of the
      widgets of the corpus that write it): the group of all the data says how many records it holds, counted when
      the menu is opened *(INFERRED (xxxxxx))*.
    - *The builder's Actions settings*, which there were none of: for every source widget, whether it offers the
      Actions button (`enableDataAction`), each action it may offer — the matrix's for its kind, and the targets'
      where such a widget is in the experience — written as `dataActions[name].enabled`, keeping any settings the
      entry already had, and whether all the data's group is counted.

    INFERRED (tttttt): the key `view` is Elevation Profile's *View elevation profile*; the corpus writes it on maps,
    tables, lists, Select, Query and Near Me — the sources of a line — and no public page names the key.
    INFERRED (uuuuuu): *Directions from* and *Directions to* are offered on one record and *Plan route* on several,
    because a start is one place and a route of one record has nowhere to go; a route sent from more than ten records
    takes the first ten, and says so.
    INFERRED (vvvvvv): Edit on several records where the widget does not edit several at once opens the first and says
    it edits one at a time, rather than offering nothing.
    INFERRED (wwwwww): the condition sent for chosen records is their ids, at most 1,000, as `objectid IN (…)`; the
    records' layer is given, not a copy of them, so the tool reads them as they are when it runs.
    INFERRED (xxxxxx): `showAllDataCount` absent is off, because a count is a query each time the menu opens.
    INFERRED (yyyyyy): the targets' actions are offered on every source the matrix names, not only on those the
    corpus shows them on, because each depends on the records and the target rather than on the source.

    **Step 51, built 2026-12-24 — widget outputs, and a Select with no map.** Two items of the step 49 list.

    - *Outputs.* A Query's results (`outputDataSourceId`) and a Near Me layer's results (named
      `<widget>_output_<analysisType>_<analysisId>`, as all 5,953 Near Me outputs of the corpus are) are now data
      sources other widgets read. A table, a list or a chart reading an output reads the layer the producer searched,
      under a source of its own, `xbo:<output>`, whose condition is the producer's last result: the query's own
      condition, or its results' ids where a shape limits them; the ids of what a Near Me layer lists. A Query reading
      an output searches only what the output holds. The survey of 2026-12-24 counted who reads outputs: Near Me's are
      read by 101 texts, 41 lists, 25 images, 16 tables and 11 buttons; a Query's by 28 tables, 23 texts, 14 charts,
      8 queries, 4 Filters and 4 lists.
    - *Select with no map* (`useMap: false`, 35 of 962 Selects in the corpus). Its layers are the data sources
      `dataAttributeInfo.dataSourceItems` names. Each is selected by its attributes, where it has an expression, and by
      another layer's selection, where `spatialSelection` is on, as Portal's guide says both are offered with either
      source. There are no drawing tools, as there is nothing to draw on. The selection goes to every table, list and
      Feature Info reading the same layer. The widget is the map's Select, on a map of its own that is never shown, so
      the two cannot drift apart.
    - *`allowGenerated`*, Portal's *Allow selection of data generated at run time*: the developer guide says it is
      for layers added at run time *"with widgets such as the Add Data widget"*, and that *"users cannot select
      features from output data sources"*. The step 49 entry had read it as the second; it is the first. A layer that
      Add Data brings from a service joins the list.
    - *`resultSymbol`*: none of the 462 queries the survey read carries it, or any other symbol or highlight key, so
      there is nothing to read and the item is closed.

    INFERRED (aaaaaa): under `allowGenerated`, a layer Add Data brings from a service joins a Select with no map, and
    one it reads from a file does not, because the Select asks the layer's service and a file's features are held only
    in the page.
    INFERRED (bbbbbb): an output holds nothing until its producer has run, so what reads it is empty, and it is emptied
    again when the producer's results are cleared, because Portal's output data source is the producer's results and a
    reader showing the whole layer before a search would show what nobody searched for.
    INFERRED (cccccc): a Near Me layer's output is every feature it lists, nearest first, at most the thousand it asks
    for, and a Query's limited by a shape is its first 10,000 results by id, the ceiling of step 50 (ttttt).
    INFERRED (dddddd): a Select with no map asks a layer with the layer's own condition and its output's, if it reads
    one, and not with other widgets' filters, because without a map there is no map's wiring to read them from.
    INFERRED (eeeeee): a Filter on a layer also filters what reads an output of that layer, because the output's
    records are that layer's.

    **Not done:** the other widgets' outputs. A chart's statistics (5,594 outputs, read by 16 widgets), Search's
    results (4,529, read by 11), a route (1,032), an elevation profile (461) and a track (278) are not a layer's
    records, and none of them is read as one. ~~A text's dynamic content, which most readers of outputs are, is not
    built for any data source.~~ *(Built 2026-12-24, step 74, for a layer's records and its views; a chart's or
    Search's output is still not a layer's records.)*

    **Step 52, built 2026-12-24 — Edit with no map, several records at once, related records, the reshape mode and
    the layers snapped to.** Portal's developer guide for the Edit widget was read for it.

    - *Attribute mode* (`editMode: ATTRIBUTE`, 107 of 764). The guide: *"a feature must be selected in the other widget
      for its data to appear in the Edit widget"*. The widget has no map. It lists the records selected in the tables,
      lists and Feature Infos that read its layers, by the layer's display field, and opens one to change or delete. A
      selection made by a Select widget reaches it through those readers. It is the map's edit tool on a map of its own
      that is never shown, as the Select with no map of step 51 is. A record opens only when it is chosen in the list,
      not when it is selected elsewhere, so a reader picking rows in a table keeps the focus there.
    - *Batch editing* (`batchEditing`, true in 138). Where several records of one layer are selected, *Edit these N
      records* opens one form for all of them. A field left empty keeps each record's own value, and nothing is
      required. Save updates every record and Delete deletes every one, after a question that names how many. With a
      map, the records selected elsewhere are listed under the map's tools in the same way. The guide's limit of 500 is
      kept.
    - *Related records.* Where the related table lets the reader, each related record has *Change* and *Delete*, and
      each relationship has *Add a related record*. A small form with the table's editable fields opens under the
      record; a new record is linked by the relationship's key. The guide does not say whether Portal's removing a
      related record deletes it or only unlinks it. Here it is *Delete*, and it is named so.
    - *`initialReshapeMode`* (true in 69 of 584, false in 515). A chosen feature is first moved whole by dragging, and
      *Reshape* shows its points to drag one by one. Where the setting is true its points are shown at once. A new
      feature's points are always shown.
    - *`defaultSnapLayers`* (named in 54 of 676). Where the widget names layers, snapping to the map's features snaps
      to those layers only, and under the snapping switch each of the map's layers is a switch of its own, unless the
      settings are prescriptive.
    - *`liveDataEditing`* (true in 37). The guide does not name it; its *Runtime data editing* — editing layers added
      at run time with Add Data — is the setting it matches. A layer Add Data brings from a service joins the
      widget's layers to add to and choose from, as far as the reader's rights allow. Its features are read again
      from the service after each edit.

    INFERRED (ffffff): `liveDataEditing` is Portal's *Runtime data editing*, the one Edit setting of the guide that has
    no other key, and it is not editing other readers' changes as they arrive, as the step 30 entry read it.
    INFERRED (gggggg): `initialReshapeMode` false is a chosen feature moved whole first, and true its points shown at
    once, because the guide's *Display vertices while editing* is the behaviour it switches and 515 of 584 widgets
    write false.
    INFERRED (hhhhhh): in attribute mode a record selected in another widget is listed and not opened by itself, because
    opening it would take the focus from the table the reader is selecting in.
    INFERRED (iiiiii): deleting a related record deletes it, rather than unlinking it, because a record unlinked from a
    form's repeat has no parent left to be found by, and the button says *Delete*.
    INFERRED (jjjjjj): in a batch form nothing is required and an empty field is left as each record has it, because a
    required field would force one value on every record when the reader meant to change another.

    ~~**Not done:** copy and paste, split and merge, which are step 53.~~ *(Built in step 53.)*

    **Step 53, built 2026-12-24 — copy and paste, split and merge.** Portal's advanced editing tools, each on by its
    own key under the group's switch: `copyPaste` (true in 50), `splitButton` (22) and `mergeButton` (2), on a map.

    - *Copy* is in the form of a feature, and *Copy these N* in a batch form. It copies the features' shapes and
      attributes, without their ids, editor tracking or the shape's measures. The guide's limit of 200 is kept.
      *Paste the copied features into the layer* is then on the widget's home. It adds the copies to the layer they
      came from, where they were, and can be pressed again.
    - *Split this feature*, for a line or an area the reader may change and the layer may add to. The reader draws a
      line across it, by clicks or by the map's centre and Enter as a new feature is drawn. The server's geometry
      service cuts it (`cut`). The first piece keeps the feature's id and every other piece is added with its
      attributes, which the reader then changes one by one. A line that does not cross the feature splits nothing and
      says so.
    - *Merge these N into one*, in a batch form of lines or areas, where the widget has batch editing, as the guide
      requires. It asks first, then the server's `union` makes one shape of them. The feature with the lowest id keeps
      it and the others are deleted, in one edit.

    Two faults of this server's geometry service were found and mended on the way, neither of them new:
    - `union` answered `{ "geometries": [g] }`, a list of one, where ArcGIS's answers `{ "geometry": g }`. No ArcGIS
      client reads the first.
    - `union` was exact. Two areas sharing an edge that had been through Web Mercator on the way were 1e-15 of a
      degree apart, and the answer was two parts, which a single-part column then refused. It now unions within
      ArcGIS's default xy resolution (1e-9 of a degree, 0.0001 of a metre), as ArcGIS's does.

    Each has a conformance test: `Union_answers_one_geometry_of_both_areas` and
    `Union_closes_a_seam_finer_than_the_resolution`.

    INFERRED (kkkkkk): each advanced tool is on by its own key, and `advancedEditingTools: false` turns them all off,
    because the guide draws the group as one switch with the tools under it, and the corpus has tools set with the group
    unset.
    INFERRED (llllll): Paste puts the copies back into the layer they came from, at the place they came from. The
    guide's other choice, a template of another layer of the same geometry, is not offered, because no surveyed widget
    edits two layers of one geometry.
    INFERRED (mmmmmm): after a split, every piece keeps the feature's attributes and the first keeps its id, where the
    guide has the reader set attributes for each piece. The reader opens each piece afterwards, because a form for
    several pieces at once is the batch form, which would give them all the same values.
    INFERRED (nnnnnn): a merge keeps the feature with the lowest id, because the guide does not say which one Portal
    keeps, and the oldest record is the one other records are most likely to refer to.

    **Step 56, built 2026-12-24 — Edit's grid and segment lengths.** Edit's `gridSnapping` (true in 22 of 48, on at
    first in 10) and `segmentLabel` (true in 6 of 85) were left out *for the same reason as Draw's grid*, which step 55
    found wrong. They are now Draw's own, not a copy: the grid, the guides and the segment lengths are one helper the
    two widgets share (`sketchAids` in `experience.js`), so a change to one is a change to both. In Edit, *Show a grid
    and snap to it* works while a feature is drawn or its shape changed, and *Show each segment's length* labels the
    feature being drawn and, while Reshape is pressed, the one whose points are being moved. Edit writes no guides key,
    so it offers none.

    **UX review 23, 2026-12-23, over steps 41–48.** Four reviewers covered pages and the page as a whole, windows and
    sections, the widget controller and cards, and scrolling pages, grids and accordions. Steps 41 to 46 came back
    to be reworked and 47 and 48 were accepted. What was changed:

    - *Pages (41).* A menu link with no address says so to a screen reader. A folder that holds the page shown says
      so too. An address naming a folder, a link or no page is rewritten to the page actually shown, including when
      only the hash changes. The reader's page has a level-one heading, the experience's name, for a screen reader.
      The builder no longer shows the empty-page note on a folder's or a link's page, which has a note of its own.
      A vertical menu scrolls inside its widget, and menu rows and targets are 44 pixels on a touch screen.
    - *Windows (42).* What a window asks is drawn under the author's height, not inside it: the window grows, up to
      92 % of the screen, and the builder's canvas draws it the same way. Offsets that would carry a window off the
      screen are held 8 pixels inside it. A window's name is the author's, which a page translator leaves alone. One
      that must be confirmed says so before anyone tries to close it, and has no × until the box is ticked. The
      control that opened it says it is open and which window it opens, and Escape there closes it. One beside what
      opened it starts from the reading side, and a wipe comes in from there. The default button reads *Okay*,
      because *OK* is refused by the extractor's rule against identifiers in capitals and was never translated. The
      builder says each change, says an offset out of range rather than putting it back silently, and has no place
      or offsets on a stretched window, which has neither.
    - *Sections (43).* The play button no longer holds the section it plays: pointing at it or pressing it stopped
      the views from moving at the moment they had been asked to. The focus in a navigator of the section holds it.
      A view chosen by the reader, or the button pressed, gives the view its full time again. The button comes first
      in the section and the views make room for it. The dots name their views in the author's words. Arrows, dots,
      the button and a navigator's buttons are 44 pixels on a touch screen. The builder says each change, says that
      under five seconds is too short for most readers, and says what a reader who asks for less motion gets.
    - *Widget controller (44).* On a phone, one panel is open at a time. A panel's corner is a control in its own
      right: named *Resize*, it opens a short list of sizes on a click (wider, narrower, taller, shorter, the original
      size), works from the reading side, and says when the panel is as small as it can be. A panel opened where
      there is no room beside the others goes under the lowest one. The scroll arrows are marked off rather than
      disabled at their ends, so the focus stays on them, and a reader who asks for less motion gets no smooth
      scroll. *More widgets* says what it controls, and Tab leaves its list for what follows it.
    - *Cards (46).* A card turns on the pointer, on a keyboard focus that can be seen, and on a focus inside its
      hover face — no longer on any focus inside it, which turned it under a click. A card with no link and no
      controls is a named group that the keyboard can reach and turn with Enter or Space. Its hidden face is clipped,
      not removed, so it is still read. The builder says when a picture on another site will not be shown.
    - *Scrolling pages, grids and accordions (45).* A grid's bar says each part's share and names the part it sizes.
      A section scrolls into view at a smaller threshold. A scrolling page keeps room at its end for the elements that
      float there. An accordion's header keeps its colour under the pointer and draws its focus in it. A floating
      element is sized in pixels in the builder, a width that is not a percentage is named and kept, a number out
      of range is said, and turning on a grid's movable bar is said.

    Not done, each for a reason. A folder under a page (A6) is not offered until Portal's builder is seen to allow
    it. Where *Pages* sits in the Insert panel (A9) and numbering pages per kind (A11) are the builder's arrangement,
    which the reviewer preferred and nothing requires. The controller's *arrangement* setting (C14) is kept as it
    came. A card's padding (K4) is the author's layout~~, and its border and text colours (K5) are not offered yet~~
    *(offered 2026-12-24, §5.35 step 68)*.
    A floating element's place stays physical in a right-to-left page (D9), because it is a place on the screen,
    which Portal writes in pixels from the left. The link to the Developer Edition's guide is not marked as leaving
    the site (item 2-7) — it tells a screen reader it opens in a new tab, and the console's links to the same guide
    carry no mark either — and is not pinned to a
    release tag (item 2-8), because the guide is kept on main and a tag would point at an old one. A kind's name in
    the builder's heading is not translated for a kind Studio does not know, because it is Portal's identifier.

    **UX review 24, 2026-12-23, over round 23's changes.** Windows came back accepted; the other five were reworked
    again, and what the reviewers found was mostly the same two faults. One was a rule for touch screens written
    before the rule it was meant to change, at the same weight, so it did nothing: the split bar's grab area, the
    builder's add buttons and the controller's More widgets list. The other was a state that could be entered and
    not left. What was changed:

    - A card is turned by one class the page sets, not by CSS states. The class is set by a mouse over the card, the
      focus inside its second face, or a tap, Enter or Space, which also turn it back. Before, a focus that could be
      seen turned the card, so Enter could only turn it one way. A touch kept `:hover` after a tap, so a second tap
      never turned it back. And the second face was hidden from the keyboard, so a control on it was never reached.
      Both faces now stay in the page, the one not shown clipped.
    - A section is held only by a mouse over it, or by a keyboard focus that can be seen inside it or in its
      navigator. A tap left the focus on the arrow it pressed, and touch kept `:hover`, so the section stopped for
      good while its button still said *Pause*.
    - The controller's size list is in the panel's flow, and the panel grows until it fits. Escape closes the list
      alone. The size it reports is the size the panel measures.
    - The manager's box sentence is translated before the kind's name is put into it: the page's translator could
      not match a sentence split by the name's `<bdi>`. An empty folder's note says it has no pages and where to
      add one.
    - The split bar's grab area is above both parts, and PageUp and PageDown move it by ten. A height that grows
      with its content is a short option, with what it means said under it. A number the builder rounds is shown
      rounded. A refusal in the bar is cleared when another widget is chosen.
    - A window's hint sits under its box, and once the box is ticked it says the window can close, so the row
      does not jump under the finger. A box label of several lines starts beside its first line. Offsets read left
      to right in Arabic, and the canvas draws the hint.

    Not done, each for a reason:
    - The reader's *Edit this experience* button can cover a widget in the bottom corner (D3, X1). It is the
      reader's chrome, not this round's, and it is recorded rather than moved here.
    - The builder's fields are not 44 pixels on a touch screen everywhere (D8). That is the whole builder, not
      these steps.
    - The section's play button is not drawn on the builder's canvas (S2). The canvas edits a view, and the
      button belongs to the section.
    - The box on the canvas still has no link to the Developer Edition (A24-4). §5.35 step 48 puts it in the
      settings, because the canvas's widgets are chosen, not followed.
    - A text that overflows by a pixel or two is still a tab stop (A24-5). axe counts any overflow as a scrolling
      region that the keyboard must reach.

    **UX review 25, 2026-12-23, over round 24's changes.** Two reviewers. Pages, the box and sections were accepted.
    Cards, the controller, scrolling pages and windows came back with defects in the round-24 fixes themselves.

    Cards:
    - A tap never reached a card that holds a control. The test for "a control was tapped" took the page itself
      for one, because the page has a tabindex.
    - The face not shown was shrunk to a pixel. Its text then overflowed, became a scrolling region the keyboard
      could reach, and dropped the focus to the page when the card turned and the text fitted again. The hidden
      face now keeps its full size, clipped to nothing.
    - A mouse click no longer turns away a card the pointer is turning.

    Controller:
    - With the size list open, the panel keeps room for the list and for a little of what it holds.
    - A width the screen stops is announced as the largest the panel can be here.

    Windows:
    - The hint's place is as tall as the longer of its two sentences, which sit unseen beneath it. Before, the
      row still jumped in Turkish, where the first sentence wraps.
    - Beside the box, the box's words wrap in their own column, so the button keeps its place.

    The builder:
    - A refusal in the bar is cleared after the settings are drawn for another thing, whichever of the builder's
      twenty-odd ways chose it. Clearing it in one of them had left the others.

    Scrolling pages:
    - The split bar follows from where it was grabbed.

    Sections:
    - A hold that ends gives the view its full time.

    **UX review 26, 2026-12-23, over round 25's changes.** One reviewer. Cards, windows, the builder's refusal,
    the split bar and sections were accepted. One major defect and one minor defect remained, and both are fixed:
    - Controller (major): with the size list open, every Wider and Narrower was announced as "the smallest it can
      be". The list grows the panel to its least height, and that height limit was reported for a change of
      width. Each limit is now said only for the side that was asked to move. Original size says a limit only
      where the size it asks for was cut.
    - Split bar (minor): the bar moved about 2.4 pixels for a half-pixel drag at its ends. The bar's centre is now
      mapped over the span the parts share, not over the bar as well.

    Not done: the panel's body is 47 pixels rather than 48 just after the list opens. This is cosmetic.

## 6. Consequences

**Positive.** Content › Create app › Experience Builder works as an analyst expects, with no install. Existing
experiences open here.

**Negative.** It is the largest client this project has taken on. It will trail Esri's widget list for as long as it
exists, and each release of Experience Builder may add keys this runtime has not seen; §5.4's box is the answer for
widgets, not for a changed layout kind. Two roads to Experience Builder (this and ADR-321) have to be explained.

**State.** None new. The experience is the item, data and resources ADR-264 already stores, in the catalogue; nothing
is held at runtime on the server, and no migration.

## 7. Conditions

1. The format specification exists and covers every key the runtime reads. **DISCHARGED 2026-12-24.** Measured rather
   than claimed: every key of the survey's 9,157 experiences (104,069 distinct) that the reader's, the core's or the
   builder's code names — 1,150 — was looked for in [web-experience-format.md](../research/web-experience-format.md),
   and 349 were not there. Less the property names of the DOM, CSS and JavaScript, which only coincide, 259 were left;
   each was traced to the line that uses it. 119 are keys the page reads from an experience, and are now written in
   the specification's own sections (Print's switches, Near Me's styles and URL parameter, data views, screen groups,
   the navigator's and controller's looks, Coordinates, Edit's and Draw's defaults, among them). The other 140 are not:
   fields of a service's answer or of a layer (`Match_addr`, `objectid`, `exceededTransferLimit`), words Studio writes
   in a request or a default it saves (`oneByOneEffect`, `labelGrowth`, `resourcesPrefix`), and CSS or JavaScript
   words. Three Print keys are carried into each template and read by nothing, and the specification says so. Check
   `c1_keys.py` with the DOM filter of `c1_keep.json`; run again, 135 of the 259 remain absent and every one is of
   the second kind.
2. The runtime draws the nine QA items and ten of the Developer Edition's templates without an error, each widget of §5.4
   drawn and every other one shown as its box.
   *(2026-12-24: still open, and not for want of trying. The QA portal answered 403 to every request that night,
   `generateToken` included, so its nine items could not be read again; two of them are kept from 2026-12-16. Measured
   instead, as a wider test of the same claim: 40 experiences drawn at random (fixed seed) from the survey's 9,422,
   each opened in the reader and in the builder — 80 pages, none with a page error (`c2_corpus.py`). That is not the
   condition's measurement, which names the QA items and the templates, and it is recorded so that the next night
   with QA up starts from it.)*
   **PARTLY DISCHARGED 2026-12-24.** By the owner's decision that night, a production Enterprise portal (2026.1)
   stands in for the QA portal, and its 39 Web Experience Template items stand in for the Developer Edition's
   templates, which are not on disk here. 40 of its 892 experiences, drawn at random (fixed seed), and 10 of its
   templates were read, copied to the fixture and each opened in the reader and in the builder: 100 pages, none with a
   page error, and no widget shown as a kind Studio cannot draw (`prod_c2.py`). 76 widgets were shown as boxes, every
   one of them a widget waiting for its data — 60 maps, 4 tables, 2 charts, 2 bookmarks, 2 searches, 2 swipes, 2 map
   layers — because their web maps and layers live on the production portal and the copies ran on the fixture, which
   does not reach it. *Open:* the same widgets drawn with their data, which needs the copies' data sources pointed at
   data the fixture can read.
   **DISCHARGED 2026-12-31**, drawn with data. The production portal was not read again: the 50 kept documents (40
   experiences, 10 templates) were rewritten to 50 local layers and 93 local web maps and scenes, each layer with the
   fields its experience names and 24 rows, and drawn on the fixture in the reader and in the builder. 100 pages, none
   with a page error. The 76 boxes became 26, thirteen widgets seen in both: eight maps, a table, a search, a bookmark, a
   swipe and a map-layers widget whose own document names no web map, layer or map widget (the swipe names a map widget
   that has none), so they say that nothing is chosen yet, as they should. Every widget whose document names a source drew
   it; 28 of the 29 maps the reader opened hold features. The rows are invented, so what this proves is that the widgets
   draw, not that they show the numbers the originals did.
3. An experience saved and published by Studio opens in Portal's Experience Builder on the QA portal, and one made there
   opens in Studio; measured, both ways. **PARTLY DISCHARGED 2026-12-16.** An experience Studio's builder made and
   published on the fixture — text, map, legend, pie chart — was added to the QA portal (Enterprise 2025.2) as its data
   and its draft resource, its web map data source pointed at a web map there, and Portal's own viewer drew every widget
   where Studio had placed it: the text, the map with its basemap, the legend's frame and the chart's frame, with no
   widget refused. What is not shown: the chart's and legend's data, because QA's federated server answered 500 to every
   request that day, `/server/rest/info` included, so no layer on QA could be read by anyone; and Portal's builder,
   which opened the item but whose own panels had not drawn after 25 s, so it is not counted. Measuring it found one
   difference, now written: Portal lists the fields a chart reads on its data source use (`fields`), and Studio's
   builder did not (format §5.1). The other direction is condition 2's: the nine QA items drawn in Studio.
   *(2026-12-24, on the production portal that stands in for QA, by owner decision. Made there, opened in Studio: the
   50 items of condition 2, without a page error. Made in Studio, opened there: an experience Studio's builder made on
   the fixture — text, image, button, divider, card, menu, section, embed, share and a column, no data — was added to
   the production portal once, as the owner permitted (one item, private, deleted after): it was added, stayed
   private, and was deleted, and the deletion was confirmed. Nothing was measured, because the browser did not sign
   in: the portal's built-in form is hidden behind an *ArcGIS login* button, and Portal's viewer and builder,
   opened without a session, refused the private item. The sign-in has since been mended and checked without writing
   anything, by opening an existing experience there in both (`prod_signin_probe.py`), and `prod_c3.py` now signs
   in before it adds anything. The measurement waits for the owner's leave for a second item.)*
   **DISCHARGED 2026-12-24.** The owner gave leave for a second item that morning, on the same terms. Signed in first,
   the same Studio-made experience was added (private), and Portal's own Experience Builder drew all nine widgets in
   its viewer and in its builder — text, image, button, divider, card, menu, share, embed and the column — where
   Studio had placed them, with no page error and no console error; the one empty state shown is Portal's own for an
   image and an embed given no address. The item was deleted and the deletion confirmed (`prod_c3.py`). With the
   2026-12-16 measurement on QA (a map, a legend and a chart drawn by Portal's viewer) and condition 2's fifty items
   made in Portal and opened in Studio, both directions are measured. *Not shown, in either:* a data-bound widget's
   data in Portal's builder, because neither portal could read the fixture's layers.
4. The builder adds, moves, resizes and removes each widget of §5.4 by pointer and by keyboard; ux-designer review
   passes. *(2026-12-16: the first review answered **rework**, with one critical and eight major findings: no way to move
   or resize without a drag (WCAG 2.5.7), focus lost after Save and Publish, the wrong state after Publish, Settings
   fifteen Tabs from the page, widgets unreachable on a crowded page, the dark theme ignored, the status cut at 1024 px,
   misleading wording, and a scrolling text box. All were taken and fixed — position and size fields, Bring to front and
   Send to back, the page's widgets listed under Insert, Enter to Settings and Escape back, Insert before the page in the
   document, the console's colour tokens, the sentence on its own line below 1200 px — and checked on the fixture
   (`exb_build_check.py`, 33 checks). The checking found one more, now fixed: the position fields were not refreshed after
   a drag. Two were left, because the Forms and Dashboards galleries share them: an empty gallery shows New twice, and
   New item's Back leads to New item's first step when it was opened from a gallery. Open until a second review passes.)*
   *(2026-12-16, second review, after the night's filter, Select, pages, windows and sizes: **rework** from both, with
   no critical finding. The builder's eight — the pressed size button's focus ring invisible, the medium canvas
   narrower than 820 px in a 1280 px window, every new filter named *Filter*, each map's action choice unnamed, focus
   lost after removing a page, `aria-pressed` on the page and window lists where `aria-current` is meant, and Turkish
   wording twice — were all taken. Of the reader page's twelve, eight were taken: a filter's result never announced,
   the selection's live region absent until its first sentence, Select moving the map (§5.12), focus left on the
   document after the splash and after a page change with the title unchanged, a phone reading the side column between
   a map and its table (§5.5), a selected row marked by a 1.15:1 tint alone, English author text flipping its full stop
   in an Arabic page, and the Edit button over the page's last control. Four were not: the row toggles' underline and
   the map's region named twice are the Dashboards app's and passed its reviews; the layer names were the fixture's,
   whose web map gives its layers no titles; and the splash's size is its author's. Checked on the fixture by
   `exb_ux2_check.py` (19 checks) and every earlier script. Open until a third review passes.)*
   *(2026-12-17, third review, of §5.15–5.17's sections, navigator, card, share and widget controller: **rework** from
   both, with no critical finding. Of the reader page's eight, all were taken: text in a linked card was a scrolling box
   that took the focus inside the link and then vanished with its face; the card's link took its name from the face it
   shows when focused, so a screen reader never heard what it says at rest — it is now named by its rest face and the
   other is hidden from it; its focus ring was clipped by the widget's frame; the controller's panel ran off a phone's
   window and covered what it was opened beside — it is now cut to the room there, flips above its button, and is a
   sheet on a phone; in a right-to-left page it was pinned to the window's edge; Tab from it went to the end of the
   page; open and current buttons were lost in forced colours; and the QR window did not say what it was for. Of the
   builder's ten, seven were taken: what a widget holds is now opened by pressing its shield twice too, and a shield
   says so; the controller's widgets were 35 px columns of a waiting legend and are now a list, ordered by buttons in
   its settings; card, controller, share, navigator and layout widgets have a 3.5:1 edge while designing; Escape
   leaves a view or a held layout; the chosen size survives forced colours; Share starts tall enough for its row; a
   view's row shows it opens; plainer wording. Three were not: focus goes to a view's Name field on purpose, since it
   is the first thing a view is given; a card under a section is the fixture's layout, and the page's widget list
   reaches it; and the top-left Back is every Studio builder's. Checked on the fixture by `exb_controller_check.py`
   (19 checks, English and Arabic), `exb_card_share_check.py` and every earlier script. Open until a fourth review
   passes.)*
   *(2026-12-17, fourth review, of the third's fixes and of §5.18–5.20: every earlier fix verified by both, and
   **rework** from both on what was new. The builder's six were taken, one by changing the code rather than the words:
   entering a controller's widgets put the focus on its disabled first ↑ and so on the page; Escape did nothing from a
   shield inside a held layout or a view, where the keyboard is; a view opened by pressing twice put the focus in a
   field Escape cannot leave; *double-click* described a second press that also works by touch; Feature Info offered
   actions for a choice nothing makes in it; Coordinates broke its hemisphere onto a hidden line. Of the reader's
   eight, seven were taken: a controller's panel left open under the control the keyboard moved to — it now closes
   when the keyboard leaves it, though not when the pointer goes to the map — and as tall as asked for two rows;
   Coordinates was a status region by being an `<output>`; Feature Info lost the focus at its last record, said
   nothing on paging and read its counter and dates backwards in Arabic; the basemap list pressed nothing at first —
   it now starts with the web map's own basemap, pressed — had no name, and lost its pressed state in forced colours.
   The details and basemap panels are the dashboard runtime's, so Dashboards gain the same. Not taken: a card whose
   pointed-at face says something else than its rest face, which is what its author wrote. Checked by
   `exb_controller_check.py` (22 checks), `exb_basemap_coords_check.py`, `exb_feature_info_check.py` (English and
   Arabic) and every earlier script. Open until a fifth review passes.)*
   *(2026-12-17, fifth review, a narrow one of the fourth's seventeen fixes: fifteen verified and **rework** on two,
   both mine and both fixed. Making the controller's panel as tall as its content had left its body 0 px tall, so
   every panel opened as an empty title bar with its controls unseen behind it — a critical the fixture checks had
   not caught, because they counted the widget in the panel without measuring it; they now measure it. And the
   record announced on paging was dropped by the experience page, which takes only the runtime's errors: the runtime
   now marks the sentences meant for the reader, and the page says them in its own language. One more was taken: the
   map's own basemap and a gallery entry of the same name were two rows saying the same thing. Open until a sixth
   review passes.)*
   *(2026-12-17, sixth review, of those three: the announcement and the basemap list verified; the panel verified at
   1440 px and **rework** on a phone, where the sheet ran 31 px off the bottom with its last control focused out of
   sight (WCAG 2.4.11). Its place was computed from its height before its widget had drawn — hidden while the body was
   empty. The sheet is now held to the bottom edge, and on a wide window the panel is placed by the most it may be
   rather than by its height at that moment, growing upward from its button when it opens above it. The fixture
   check now opens it on a phone and low on a page. Open until a seventh review passes.)*
   *(2026-12-17, seventh review, of the panel's placement alone: **pass**, both panels in English and Arabic at
   390, 768 and 1440 px and low on a page, every focused control inside the window and unobscured. With it every
   finding of the third to sixth reviews is verified fixed or recorded above as declined. The seventh was narrow by
   design, so this condition is not marked discharged here: whether a full review of the builder is still owed is the
   owner's call.)*
   *(2026-12-17, eighth review, of §5.21's grid, flow row and accordion, reader and builder in two parts: **rework**
   both. Fixed: a grid of text alone was 0 px tall on a phone (WCAG 1.4.10) — a phone now reads a grid top to bottom;
   the selected tab was hard to tell in forced colours; the tab list had no name; an accordion panel was a region
   inside its widget's own; Arabic lacked the new words because the language scripts were not rebuilt; the
   builder's hint promised what it then refused, its tiles looked open inside these layouts, a widget chosen in a
   hidden tab stayed hidden, focus after a delete landed on a closed tile, an empty place and a flow row's elements
   had no visible edge, and an accordion's headings looked live while designing. An empty tab is no longer offered
   to the reader. Declined: one widget's two names in the outline and on its shield, from the third review's rule
   that a name inside its kind is said once. The measure panel's results were never in the catalog and so never
   translated, in dashboards either; found while checking §5.22, and fixed for both.)*
   *(2026-12-17, ninth review, verifying the eighth and reviewing §5.22: ten of the eleven fixes **pass**; the
   eleventh — accordion headings still Tab stops while designing — is fixed by making them inert. Measurement was
   **rework**: a point by keyboard cost sixteen key presses, the instruction spoke of the mouse alone, nothing
   marked the centre being added, and an old result stayed when a new measurement began. Now the map's centre is
   marked while measuring, Enter on the map adds it and Shift+Enter finishes, the instruction says so, and starting
   again replaces the result. An author's names are no longer translated where they matched one of Studio's words.
   Declined: panning in steps finer than the map's own keyboard pan, and the panel's height on a phone, which is the
   experience's layout rather than the widget's.)*
   *(2026-12-17, tenth review, §5.23 Query: **rework**. Opening a query from the list left focus on a button that
   was gone; a hint was shown but not tied to its input; a number or date the browser could not read was sent as
   empty and quietly matched everything; a range whose From was after its To was asked and found nothing; the
   chosen result was marked only by a shadow, which forced colours removes; the text was smaller than the rest of
   the page; and an author's Arabic or Hebrew names were laid out left to right. Now focus goes to the query's
   heading, each input names its hint, both of those wrong answers are refused before anything is asked, saying
   which question is wrong, the chosen result carries an outline, the text is the page's size, and author strings
   take their own direction. The count of results was reworded so it reads in Arabic without a plural form.
   Declined: `%` and `_` typed into a *contains* answer stay wildcards, as they are in the SQL the answer becomes,
   because the server's WHERE grammar has no `ESCAPE` to make them literal — adding one is a query-path change, not
   a widget fix.)*
   *(2026-12-17, eleventh review, §5.24 Print: **rework**, nothing critical. A request that never reached the
   server said the browser's own English *Failed to fetch*; two prints with the same settings were two links with
   one name; the builder could not choose the starting layout or narrow the formats; the success did not name the
   print; a settings hint was not tied to its field — in every widget's settings, not only Print's; the filled
   button did not change on hover; and it was 36 px high on a phone. All fixed: the failure is said in the reader's
   words, in Query too; each link ends with its time and says it opens a new tab; the builder has both settings;
   the success names the title; every hint describes its field; and printed files can be cleared. Declined: the
   comma and dash between the link's parts stay ASCII in Arabic, as punctuation alone cannot be a catalogue key and
   the reading order is right; and the empty space under the button on a phone, which is the experience's layout.)*
   *(2026-12-17, twelfth review: the eleventh's fixes **pass**; one more — the last format box stays ticked with
   no reason given — is fixed with a hint, and the same for Draw's shapes. §5.25 Draw: **rework**. A point added by
   key was not said; a line or polygon with no size was drawn; Undo during a line took away a finished drawing;
   Escape with nothing begun said *cancelled*; the buttons were 34 px on a phone; and *pressed* was a border alone in
   forced colours. All fixed as §5.25 says. Left: area units are not translated in Arabic, which is the shared
   measurement text Measurement uses too, and is for both or neither; redo, freehand, symbols, editing a drawing and
   labels on the map, recorded as not done.)*
   *(2026-12-17, thirteenth review, verifying the twelfth: every fix **passes**, nothing new at Major or worse. Its
   one minor point — focus after the last point is undone went to the first shape rather than the chosen one — is
   fixed.)*
   *(2026-12-17, fourteenth review, §5.26 Near Me: **rework**. Critical: the builder kept one analysis per layer, so
   ticking a second layer silently took away the item's `closest` search of the first. Major: a layer whose search
   failed vanished, its error overwritten by the others' count; choosing a point had no keyboard path; and the
   distance error was not tied to its field, while the builder stored 0. Minor: one station counted twice in the
   total; a name and its distance ran together, with trailing zeros; the `closest` section started folded; and the
   fields were 34 px on a phone. All fixed as §5.26 says, and the builder gained the heading, prompt, empty text,
   area search and changeable-distance settings it lacked. Left, as §5.26's *not done*: the display field and colour
   in the builder, an address, the reader's location, a drawn line or area, popups, directions and export.)*
   *(2026-12-17, fifteenth review, §5.27 Swipe and §5.28 My Location: **rework** for both. Major: any error from the
   position watch ended following, though the browser goes on looking; every fix undid a reader's pan; the location
   was hidden under the swipe handle; and the slider's spoken value and the located status were English or garbled in
   Turkish and Arabic — the page's translator did not read `aria-valuetext`, and a second sentence appended to the
   status was swallowed by the first one's placeholder. Minor: the side lists were mirrored in Arabic; the accuracy
   went stale; the handle lost its grip lines in forced colours and was 32 px wide; and two builder hints were not
   tied to their fields. All fixed as §5.27–28 say; `aria-valuetext` is now translated on every page, and each
   sentence of a status is its own node. Declined: scrolling the map into view on a phone when the location is
   found, which would take the focused button off the screen — the status says the location is on the map instead;
   and renaming the pressed button, as *Show my location, pressed* is how Near Me's *Choose a point* reads too.)*
   *(2026-12-18, sixteenth review, verifying the fifteenth: seven of eight fixes **pass**; the eighth passed as asked
   but made a new Major — a location never found left *Still looking* standing for ever. Fixed: before the first fix
   an error ends the search and says so; after it, following goes on and the accuracy line says when the location
   was last found. The accuracy line now sits above the status, so a long status cannot push it out of a short
   widget. Left: the Latin unit in Arabic, the shared measurement text again.)*
   *(2026-12-18, seventeenth review, §5.29 Coordinate Conversion: **rework**, small. Major: a refused entry left the
   earlier result and *Converted* standing; the status never said what was read, though on a phone the map is off
   screen and a longitude-first paste reads as a wrong place; and the owner's floating *Edit* link covered the last
   Copy. Minor: an example broke inside itself; *39 N 32 N* was read; stopping a pick said nothing in two of three
   places; the builder's hint was heard once per box, and was wrong; the last box gave no sign it could not be
   unticked; Turkish wording; and *Map X and Y* named no units. All fixed: the Edit link's room is now kept under
   every scrolling panel (Near Me, Swipe, My Location, Print too), and Draw's and Print's groups take the same
   one-hint, last-box-disabled form. The parser read every real-world form the review tried, ASCII quotes, `geo:`
   and Google's paste among them. It also confirmed the sixteenth's fix: a location never found now ends.)*
   *(2026-12-18, eighteenth review, verifying the seventeenth: seven of nine **pass**. Two Major: in Arabic the
   coordinate said back in the status was turned round, as it was set into a right-to-left sentence unisolated —
   it is now isolated left to right; and a COLUMN whose widgets are taller than its frame cut off what was below, so
   at 1440 and 1280 a mouse could not reach the last Copy — such a column now scrolls, for every widget in it.)*
   *(2026-12-18, nineteenth review, §5.30 Add Data: **rework**. Its Critical — the widget's foot out of reach at
   1280×800 — was measured on the widget's own scroll box only; the column around it scrolls since the eighteenth
   (744 px shown of 870), so it is not taken. Taken, all fixed: the search said *20 layers found* of 27 — it now says
   how many there are and offers *Show more*; the results pushed the tabs and the added list out of sight — they
   now scroll on their own, under the status, and the heading counts what was added; one layer could be added twice
   — an added item's button says *Added*, and adding it again by address or file says it is on the map and goes to
   it; a message from one tab stayed under another — a tab change clears it; in the builder the scopes stayed
   changeable with the search off, a curated scope went unnamed and did not count toward the one kept — all three
   fixed. Minor, fixed: a file named two ways while read, the item type untranslated, Arabic counts in the status
   without their plural forms, the empty-text hint. Left: 34 px targets, as every widget on the page has.)*
   *(2026-12-18, twentieth review, §5.31 Directions: **rework**. Six Major, all fixed: a stop's name was put into a
   translated sentence as an English word (*From girin…*), and *Stop {0}* was the verb's key — every sentence about a
   stop is now written whole, and a stop between is *Stop no. {0}*; after Reverse or any change to the stops the old
   route stayed on show — it is now taken away and the status says to get directions again; *Get directions* lost
   its label on hover (1.23:1) — it joins the filled buttons the page's hover rule spares; focus fell to the page
   while solving — the button stays focusable and focus goes to the steps; a failure quoted the service in English —
   it now says to move the stop nearer a street or choose it on the map; and *Choose on map* was named otherwise than
   it reads (WCAG 2.5.3) — it is named by its words and described by its stop's label. Minor, fixed: stops between
   read *Finish at* and *Start at* (now *Arrive at*, *Leave*); the summary was shown twice; *Which one?* sat against
   its first choice; the marked step's band left out its number; the builder named the service by its path and
   mixed spellings; and the form showed buttons before the map was drawn. Left: the widget's own scroll box inside a
   scrolling column, as every widget on the page has, and the route's colours, which are drawn on the map's canvas
   where the theme's tokens do not reach.)*
   *(2026-12-18, twenty-first review, §5.32 Edit: **rework**. Its Critical, taken and fixed: after a save or a delete
   only the map was asked again, so a table on the same layer still counted the old rows — the page now draws again
   every widget that reads the edited layer. Major, fixed: the delete question was not tied to its answers — it now
   describes both and is said in the status; Delete and *Delete it* turned the accent's blue on hover — they keep the
   danger colour, and *Delete it* is filled; an area with no size was refused in a sentence overwritten at once — the
   refusal now stands; on a phone the map was out of sight while the widget asked for it — it is brought into view;
   the add buttons looked like boxes to type in and were named by their layer alone — they are drawn as actions,
   described by their heading; choosing a feature by keyboard meant going back to the map — *Use the map's centre*
   is offered while choosing, and Escape on the widget stops drawing, choosing or the question; the Turkish answers
   *Sil* / *Silme* and the choosing sentence are rewritten. Part of M5 taken: the status line is moved above the
   form, where a long form does not push it out of sight; the owner's floating *Edit* link covering a field is not
   taken — only the owner sees it and the widget's end padding lets anything under it be scrolled clear. Minor,
   fixed: the chosen feature is named by the layer's display field; a text without a real limit is a single line;
   no empty hint; hover on Save and the pressed button; read-only fields dashed; 44 px controls on a phone; a
   sentence said twice is said again; key names set apart in Arabic; in the builder a layer with every choice off
   says so and Remove names its layer; *Remove the last point* (and Backspace on the map) while drawing. Left: the
   builder's canvas shows the widget's instruction only until a map is drawn.)*
   *(2026-12-18, twenty-second review, §5.32 Edit, round two: eighteen fixes verified in the render, the table's
   among them; **rework (small)**. Fixed: *Remove the last point* counted only points added from the keyboard, so a
   clicked one could not be taken back and the next was numbered wrong — points are now counted from the drawing
   itself; on a phone the sentence and the drawing buttons were still below the screen — a bar on the map repeats
   them while the map is used, its buttons pressing the widget's own; the delete question stayed in the status after
   *Keep it* — it leaves with its box, and while open it is heard rather than shown twice. Minor, fixed: hover on the
   add buttons, the empty status's gap, and the builder's warning, now tied to the layer's choices and announced.
   Left: a point placed in a shape with no size is dropped with the shape.)*
   *(2026-12-18, twenty-third review, §5.33 Elevation profile: **rework**. Its Critical, taken and fixed: a line
   running partly off the surface was reported as only the part on it — length, axis and statistics — and nothing
   said so, because samples with no value were dropped; every sample is now kept, the line keeps its whole length,
   the statistics are read from the stretches on the surface, the chart is empty where the surface is not, and a
   sentence says how much of the line the profile covers. Majors fixed: the elevation numbers crossed the axis in
   Arabic (the chart inherited the page's direction); on a phone the drawing buttons were below the screen — a bar on
   the map repeats them, as Edit's does, the hint says tap, and a tap on the chart sets its place; the builder said
   nothing when the organisation has no surface — it now warns that readers cannot draw a profile. A *Show on map*
   button was not added: at a phone's size the map and the chart cannot both be in view, and a button that scrolls
   to one takes the other away. Minor, fixed: points clicked are said, as keyed ones are; the sketch is drawn in the
   profile's colour; a larger marker; an explanatory line before drawing; the reader's no-surface sentence no longer
   describes an administrator's procedure; the read failure gives a next step; 12 px chart text. Left: the Arabic
   symbol for metres, which is the shared measurement formatter's and already the owner's to decide.)*
   *(2026-12-18, twenty-fourth review, §5.33 Elevation profile, round two: the Critical and the three Majors
   verified in English, Turkish and Arabic; **accept**, with ten Minor. Fixed: the default ground's name was cut off
   in the closed list — it is now *Default: name*, with the full text as its title; the phone's status and chart hint
   still named keys — a touch phone is told to tap; the access failure gives a next step; a gap shorter than 2 % of
   the line went unsaid — any sample off the surface is now said, and *the parts* when there are two. Left: the bar
   covering the map's attribution while drawing, a hatched band for the uncovered stretch, choosing the touch wording
   and 44 px targets by the pointer rather than the width (the rule every widget here shares), and an icon and a link
   in the builder's warning.)*
   **DISCHARGED 2026-12-25.** Every tile Insert offers — 57, the empty place among them — is added, moved, resized
   and removed by pointer (a click, a drag of its face, a drag of its corner handle, *Remove*) and by keyboard
   (Enter on the tile, the arrows, Ctrl and the arrows, Delete), each measured on the widget's own cell by
   `c4_builder_all.py`: 57 of 57 in English, Turkish and Arabic. The empty place was the one that failed, and step
   105 built it; Arabic's handles, which resized backwards, and a side handle that took a narrow widget's drag were
   fixed in ux round 95.
5. Every string is in the five locales. **DISCHARGED 2026-12-24.** `tools/i18n.py missing` is empty for Turkish,
   German, Spanish, Arabic and Hindi, over a catalogue of 11,595 strings of which `experience.js` holds 1,102,
   `experience-builder.js` 1,056 and `experience-core.js` 98. Because the catalogue only knows what its extractor
   reads, the pages were also read as they draw: five experiences of the fixture, each in the reader and in the
   builder, in Turkish, Arabic and German, every visible text and every `aria-label`, `title` and `placeholder`
   compared with the catalogue's English (`c5_sweep.py`). Arabic and German showed none; Turkish showed one, *Fit*,
   which is the Turkish word for feet in a unit list and not English left over.

## 8. Open points

- ~~INFERRED (jjjjjjjj), (kkkkkkkk), (llllllll) and (mmmmmmmm) (§5.35 step 104: a List card sized in percent is read as 360 by 120 pixels; a row's symbol is the layer's own renderer's), for the owner's confirmation.~~ All four confirmed by the owner 2026-12-25 (also (llllllll), a band function asked for by name alone takes the map viewer's first arguments, and (mmmmmmmm), Directions keeps its own scroll box in a scrolling column).
- **Deliberate exclusions reopened by the owner, 2026-12-25** — to be built, each a step of its own: the builder's
  *lock* and *duplicate* buttons, which the canvas round had marked *Not taken from ArcGIS*; export as a shapefile, a
  file geodatabase and KML; and saving a route, travel modes and a datum transformation. The rest stay excluded until
  the owner says otherwise: Living Atlas (Esri's content, with no copy on this server), Esri's layout items and
  reports, several grounds and volumetric objects, and a native speaker's read.
- **Condition 2's open part, permission given 2026-12-25:** the owner allows the production layers behind the copied
  experiences to be read, read only, and copied into the local fixture, so that the 76 widgets waiting for data are
  drawn with data. Nothing is written to production.
- ~~INFERRED (a)–(z) and (aa)–(yy) above, for the owner's confirmation.~~ All confirmed 2026-12-18 (below). (rr)–(yy) are §5.34's: a mapping fills a new
  response only (rr); a record is opened only from the form's own layer (ss); a 404 for a form is read as "not on this
  server or not shared with you" (tt); a new widget's defaults — since UX review 48 with `offline` hidden too — and
  `selectedSurvey` removed on a change of form (uu); a form's page framable by this origin, and the frame not sandboxed
  (vv); the first of several selected records opened, and named (ww); the frame's scheme read from the background
  behind the widget (xx); "unsent" answers are those the person entered, and the record held back opens once they are
  sent — said first, since UX review 48's second round (yy).
  **(rr)–(yy) confirmed by the owner 2026-12-18, all as written** (*"(vv) onaylandı, INFERRED'lerin hepsini kabul
  ediyorum"*), (vv) by name: a form's own page may be framed by this origin. (a)–(qq) **confirmed by the owner the same day, all as
  written**, in answer to a question that named them. The text that marks them `INFERRED` is kept as the record of how
  each was reached.
- The builder's first version (§5.3): ~~moving a widget inside a `ROW` or `COLUMN` (adding and removing there work since
  §5.16), a `ROW`'s span,~~ *(built 2026-12-21, §5.35 step 1, with adding into a grid, a flow row and an accordion)* and
  ~~a link from a widget drawn as a box to the Developer Edition (ADR-321) is not built~~ *(built 2026-12-23, §5.35
  step 48)*. It is a step of condition 4, not a new decision.
- ~~INFERRED (kkk) and (lll) (§5.35, the Date Filter's calendar) and (mmm) (§5.35, the Feature Report's templates), for
  the owner's confirmation.~~ **Confirmed by the owner 2026-12-22, all as written** (*"tamam"*), in answer to the
  night's report, which asked for the three by letter and said what each decides; the reply after it said the answer
  would be recorded so unless the owner said otherwise.
- ~~INFERRED (nnn), (ooo), (ppp) and (qqq) (§5.35 step 6, the pop-up and the map's selection), (rrr) (step 7, the
  map's area), (sss), (ttt) and (uuu) (step 8, the Select widget's tools) and (vvv) and (www) (step 9, the Edit
  widget's form) and (xxx), (yyy) and (zzz) (step 10, the Query widget), (aaaa), (bbbb) and (cccc) (step 11, the
  Filter widget), (dddd) and (hhhh) (step 12, the Print widget) and (eeee), (ffff) and (gggg) (step 13, the Draw widget) and (iiii) (step 14, the Directions widget) and (jjjj) and (kkkk) (step 15, the Near Me widget) and (llll) (step 20, a controller's order per size) and (mmmm) (step 21, where a widget put back goes, a controller's list included) and (nnnn) and (oooo) (step 22, Near Me's summary) and (qqqq) (step 24, selection by another layer's shapes), for the owner's
  confirmation.~~ **Confirmed by the owner 2026-12-23, all as written** (*"onayla"*), in answer to a list of
  each by letter and what it decides. (pppp), withdrawn by measurement on 2026-12-22, was not among them.
- ~~INFERRED (rrrr) to (iiiii) (§5.35 steps 25 to 41, the Filter, Query and Select asks and the fifteen widgets'
  gaps), for the owner's confirmation. They were not listed here when they were written, which this line repairs.~~ **Confirmed by the owner 2026-12-23, all as
  written** (*"onayla"*), with (nnn)–(qqqq) above, in answer to the same list.
- ~~INFERRED (jjjjj) to (nnnnn) (§5.35 steps 42 to 45: a window's default words and `SPIN_IN`, a section's five
  seconds and its pause for less motion, a `fixed` controller, and a flow layout's widths, heights and floating
  places), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-23, all as written** (*"onaylıyorum"*),
  in answer to the v2.0.19 report, which listed each of the five by letter and what it decides.
- ~~INFERRED (ooooo) to (sssss) (§5.35 step 49: data actions — exporting on by default, the records' groups, the
  colour of records shown and one set per map, rows picked for an action, and records drawn over the map rather
  than added as a layer), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-23, all as written**
  (*"onayladım"*), in answer to the step 49 report, which listed each of the five by letter and what it decides.
- ~~INFERRED (hhhhhhh) (§5.35 step 70: where a screen group's four trigger lines are)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (iiiiiii) (§5.35 step 70: a screen group's panel arrival, stretch, space and sides)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (jjjjjjj) (§5.35 step 75: Add Data's export to an item makes a GeoJSON item)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (kkkkkkk) (§5.35 step 76: Near Me's `urlParametersEnabled` unnamed is off)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (lllllll) (§5.35 step 77: a controller panel's Collapse and Expand are one button)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (uuuuuuu) and (vvvvvvv) (§5.35 step 85: the explorer's filter is a part of the name; Image Change Detection, Suitability Modeler and Image Display Order decided not built), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-24, all as written** (*"Evet onayla"*), in answer to the morning report listing each by letter.
- ~~INFERRED (wwwwwww) (§5.35 step 86: a Search's `enableFiltering`, left unwritten, is off)~~ **Confirmed by the owner 2026-12-25, as written** (*"Onay"*), in answer to the v2.0.20 report that named them by letter and what they decide.
- ~~INFERRED (xxxxxxx) (§5.35 step 87: `print_preview` shows the page as it prints, with a bar that prints it or leaves the preview)~~ **Confirmed by the owner 2026-12-25, as written** (*"Onay"*), in answer to the v2.0.20 report that named them by letter and what they decide.
- ~~INFERRED (sssssss) and (ttttttt) (§5.35 step 84: icon toolboxes and palette fly controllers drawn as named buttons; the rotation and path speeds), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-24, all as written** (*"Evet onayla"*), in answer to the morning report listing each by letter.
- ~~INFERRED (rrrrrrr) (§5.35 step 83: a map widget naming a web map and a web scene draws the first it names), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-24, all as written** (*"Evet onayla"*), in answer to the morning report listing each by letter.
- ~~INFERRED (qqqqqqq) (§5.35 step 82: a Survey123 widget with no `embeds` gets both, an empty list neither), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-24, all as written** (*"Evet onayla"*), in answer to the morning report listing each by letter.
- ~~INFERRED (ppppppp) (§5.35 step 80: Measurement always snaps in a 2D map; the setting that turns it off is not read), for the owner's confirmation.~~ **Confirmed by the owner 2026-12-24, all as written** (*"Evet onayla"*), in answer to the morning report listing each by letter.
- ~~INFERRED (mmmmmmm) (§5.35 step 78: a card's widgets one by one at 450 ms where no pace is named, each half the
  pace after the one before), (nnnnnnn) (step 79: a statistics expression in a List row shows its name, and a List's
  template widgets other than Text are not drawn in its rows) and (ooooooo) (the Esri content, products and services
  recorded as will not be done)~~ **Confirmed by the owner 2026-12-24, all as written** (*"onayla"*), in answer to the
  morning report, which listed each of the three by letter and what it decides.
- ~~INFERRED (ggggggg) (§5.35 step 69: an accordion header's colours of their own start light grey, darker grey and near-black)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (fffffff) (§5.35 step 66: a Share icon with no colour of its own is black or white, whichever reads on its fill)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (eeeeeee) (§5.35 step 65: a navigator's alternate icon for views without one, its active icon for the one shown)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (ddddddd) (§5.35 step 64: Near Me's text styles without the font family and the builder's defaults)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (ccccccc) (§5.35 step 64: Near Me's general highlightColor is the sketch colour)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (bbbbbbb) (§5.35 step 61: saving the track is Save to My content and the item's own publishing)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (aaaaaaa) (§5.35 step 60: Address offered among Coordinate Conversion's notations in the builder)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (zzzzzz) (§5.35 step 59: the custom texts on one line under the title)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (tttttt) to (yyyyyy) (§5.35 step 58: `view` as View elevation profile, Directions on one record and a
  route on several, Edit on several without batch editing, the analysis input's condition, `showAllDataCount` off
  when absent, the targets' actions on every source)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (rrrrrr) and (ssssss) (§5.35 step 55: the grid in the map's units and spacing with the zoom, the two
  guides)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (oooooo) to (qqqqqq) (§5.35 step 54: the reader's drawings always snapped to, no labels on a freehand
  shape, turning and sizing by buttons)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (kkkkkk) to (nnnnnn) (§5.35 step 53: the advanced tools' switches, where a paste goes, a split piece's
  attributes, the feature a merge keeps)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (ffffff) to (jjjjjj) (§5.35 step 52: `liveDataEditing` as runtime data editing, the reshape mode, a selected
  record listed rather than opened, a related record deleted, a batch form requiring nothing)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (aaaaaa) to (eeeeee) (§5.35 step 51: run-time layers in a Select with no map, an output empty until its
  producer runs, what an output holds, a Select with no map ignoring other filters, a Filter reaching an output)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (ttttt) to (zzzzz) (§5.35 step 50: the ceiling of 10,000 records, a pop-up for a layer not on the map,
  Set filter on a map layer, a sheet sent again, `locate` as Set location, saving to My content, and the symbol of
  records shown)~~ **Confirmed by the owner 2026-12-24, as written** (*"onayla"*), in answer to a list of all
  forty-five, each by letter and what it decides.
- ~~INFERRED (zz), (aaa), (bbb), (ccc), (ddd), (eee), (fff), (ggg), (hhh), (iii) and (jjj) (§5.35), for the owner's
  confirmation.~~ **(zz)–(jjj) confirmed by the owner 2026-12-21, all as written** (*"Onayladım"*), in answer to the
  night's report, which listed each of the eleven by letter and what it decides. The text that marks them `INFERRED`
  is kept as the record of how each was reached.
- ~~INFERRED (yyyyyyy) (§5.35 step 93: the page's filters reach a scene's layer as a web map's) and (zzzzzzz) (step 94: a
  placed slice in the SDK's form; only the Building Explorer's solid blocks filter the data)~~ **Confirmed by the owner
  2026-12-24, as written** (*"onayla"*), in answer to the report that named both by letter and what each decides.
- ~~INFERRED (aaaaaaaa) (§5.35 step 97: an image catalog's categories 2 to 4 are its overviews, left out as the list
  opens; the list opens with the name and date and no thumbnail), for the owner's confirmation.~~ **Confirmed by the
  owner 2026-12-24, as written** (*"onayla"*), in answer to the report that named it by letter and what it decides.
- ~~INFERRED (bbbbbbbb) (ux round 89, A8: a Search on a page with no map does not filter the map's own layer, which
  is another data source; Portal assumed to do the same, not measured there)~~ **Confirmed by the owner 2026-12-24, as
  written** (*"Onaylıyorum"*), in answer to the report that named it by letter and what it decides.
- ~~A Date Filter's `INLINE` style as a calendar on the page~~ *(built 2026-12-21, §5.35 step 3)*, ~~and the Feature
  Report widget, whose format is not yet read (§5.35 step 3)~~ *(read and built 2026-12-21, §5.35 step 3)*.
- ~~Header and footer are not in the first set. They are read and kept, and drawn as far as §5.4's widgets need them.~~
  *(Drawn and edited since 2026-12-21, §5.35 step 4.)*
  Windows (`dialogs`) joined it on 2026-12-16 (§5.13), sections and views on 2026-12-17 (§5.15). Messages between
  widgets are §5.10, as far as a selection goes.
- ~~INFERRED (cccccccc) to (iiiiiiii) (§5.35 steps 99 to 103: a grid part's own `expandable` wins over the grid's; Feature
  Info's `styleType` is the text's style; a print preview's opaque fill laid at a quarter; a window's sides are the
  screen's; the pace's three multiples; a MapCentric Search uses its first map's sources; a profile's output in
  metres and degrees)~~ **Confirmed by the owner 2026-12-25, as written** (*"Onay"*), in answer to the v2.0.20 report that named them by letter and what they decide.

## 9. Dependencies

- Amends [ADR-264](ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md) §3.3 for `Web Experience`.
- Amends [ADR-353](ADR-353-studio-has-apps-forms-and-dashboards.md) §5.1 (the launcher).
- Amends [ADR-362](ADR-362-graticula-forms-takes-survey123s-shape.md) §5.3 (§5.34): a form's own page may be framed by
  this origin as well as by the operator's sites.
- Follows [ADR-320](ADR-320-graticula-runs-arcgis-dashboards-items.md)'s method; leaves
  [ADR-321](ADR-321-experience-builder-developer-edition-signs-in-to-this-portal.md) standing.
