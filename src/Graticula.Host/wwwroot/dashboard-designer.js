/*
  Studio's dashboard designer — ADR-320 §5.11. Smaller than the runtime by decision: it creates the widgets the runtime
  draws, places, moves, resizes and removes them, picks each one's layer, fields and statistic, sets which widgets a
  selector or a chart filters, and saves the dashboard's JSON — in the shape observed of ArcGIS's own (format note) —
  through the item's `update`. What it does not edit (conditional formatting, Arcade, tabs, menu links, URL parameters,
  a mobile view) is kept as it was (D-501).

  One global, GraticulaDashboardDesigner, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const D = window.GraticulaDashboard;
  const $ = id => document.getElementById(id);
  const h = D.escapeHtml;

  /**
   * The widget types the designer makes, in the order offered. The table and the number selector came back on
   * 2026-12-09, written in the shapes the Dashboards app wrote at 4.33.0 (ADR-320 condition 3): the inferred shapes of
   * 2026-11-24 were answered "No data" and "Unsupported visualization" there (D-500). An item's older
   * `numberSelectorWidget` is still drawn, and kept as it is here.
   */
  const MAKES = ["indicatorWidget", "serialChartWidget", "pieChartWidget", "gaugeWidget", "listWidget", "tableWidget", "detailsWidget",
    "mapWidget", "legendWidget", "richTextWidget", "embeddedContentWidget", "categorySelectorWidget", "numericSelectorWidget", "dateSelectorWidget"];
  const SELECTOR = new Set(["categorySelectorWidget", "numberSelectorWidget", "numericSelectorWidget", "dateSelectorWidget"]);
  const DATA = new Set(["indicatorWidget", "serialChartWidget", "pieChartWidget", "gaugeWidget", "listWidget", "tableWidget", "detailsWidget", "categorySelectorWidget"]);
  const SOURCE_CAPABLE = new Set(["serialChartWidget", "pieChartWidget", "listWidget", "tableWidget", "categorySelectorWidget", "numberSelectorWidget", "numericSelectorWidget", "dateSelectorWidget"]);

  /**
   * A statistic's output name as the Dashboards app writes it: the statistic and the field, upper case — `COUNT_OBJECTID`,
   * `COUNT_KIND` (observed, 4.33.0). The designer wrote `value` before, which ArcGIS drew as no value (ADR-320
   * condition 2); the other statistics' names follow the same rule (INFERRED: only counts were observed).
   */
  const statName = (type, field) => `${String(type || "count").toUpperCase()}_${String(field || "OBJECTID").toUpperCase()}`;
  /** The map tools a map widget can show, as ArcGIS writes them in `mapTools`; measure and locate are flags of their own. */
  const MAP_TOOLS = [["legendTool", "Legend"], ["mapContentsTool", "Layers"], ["bookmarksTool", "Bookmarks"], ["basemapGalleryTool", "Basemap gallery"], ["searchTool", "Search"]];

  /**
   * The named periods a date selector offers when "Named periods" is chosen (INFERRED: the set; the shape is the
   * corpus's `definedOptions`, 17 items, each option a filter on `filterField`).
   */
  const DATE_PRESETS = [["Today", "is_on", { type: "period", value: "today" }], ["Yesterday", "is_on", { type: "period", value: "yesterday" }],
    ["Last 7 days", "is_within_last", { type: "relativeDate", unit: "day", value: 7 }], ["This week", "is_on", { type: "period", value: "thisWeek" }],
    ["This month", "is_on", { type: "period", value: "thisMonth" }], ["Last 30 days", "is_within_last", { type: "relativeDate", unit: "day", value: 30 }],
    ["This year", "is_on", { type: "period", value: "thisYear" }]];

  const STATISTICS = [["count", "Count"], ["sum", "Sum"], ["avg", "Average"], ["min", "Minimum"], ["max", "Maximum"]];

  let page = null;
  let chosen = null;      // the selected widget's id
  let dirty = false;
  let typed = false;      // a field was typed in since the last commit or save
  let services = null;    // portal search: feature services the author can read
  let webmapItems = null; // portal search: web maps
  const fieldCache = new Map();

  const stateSaid = { text: "", bad: false };

  // --------------------------------------------------------------------------------------------- templates

  const STATE = { verticalAlignment: "middle", showCaption: true, showDescription: true };
  const TEXT = weight => ({ type: "chartText", visible: true, content: { type: "esriTS", angle: 0, font: { family: "inherit", style: "normal", weight } } });
  const FORMAT = (name, style = "decimal") => ({ name, prefix: false, style, useGrouping: true, minimumFractionDigits: 0, maximumFractionDigits: style === "percent" ? 1 : 2, valuePrefix: "", valueSuffix: "" });

  /** A new widget of a type, in the current family's shape (ADR-320 §5.12). */
  function template(type, raw) {
    // The next number no widget of the dashboard already carries (UX review, 2026-12-09: removing one made two alike).
    const names = new Set(allWidgets(raw).map(w => w.name));
    let count = allWidgets(raw).filter(w => w && w.type === type).length + 1;
    while (names.has(`${D.typeName(type)} (${count})`)) count++;
    const base = { id: D.newId(), type, name: `${D.typeName(type)} (${count})`, showLastUpdate: false, noDataState: { ...STATE }, noFilterState: { ...STATE } };
    switch (type) {
      case "indicatorWidget": return { ...base, valueType: "statistic", comparison: "none", datasets: [],
        defaultSettings: { topSection: { fontSize: 80, textInfo: {} }, middleSection: { fontSize: 160, textInfo: { text: "{calculated/value}" } }, bottomSection: { fontSize: 80, textInfo: {} } },
        valueFormat: FORMAT("value"), percentageFormat: FORMAT("percentage", "percent"), ratioFormat: FORMAT("ratio"), noValueState: { ...STATE } };
      // The current family keeps a gauge's arc in `chartConfig` (format note §8); ArcGIS Dashboards stops with a fatal
      // error on a gauge without one (measured 2026-11-24, ADR-320 condition 2), so it is written whole.
      case "gaugeWidget": return { ...base, valueType: "statistic", style: "progress", displayAsPercentage: false,
        datasets: [{ type: "staticDataset", name: "min", data: 0 }, { type: "staticDataset", name: "max", data: 100 }], valueFormat: FORMAT("value"),
        chartConfig: { version: "9.7.0", type: "chart", subType: "statisticGauge", innerRadius: 75, startAngle: -210, endAngle: 30,
          axes: [{ type: "chartAxis", visible: true, title: TEXT("bold"),
            valueFormat: { type: "number", intlOptions: { style: "decimal", notation: "standard", minimumFractionDigits: 0, maximumFractionDigits: 1 } },
            lineSymbol: { type: "esriSLS", style: "esriSLSSolid", color: [200, 200, 200, 255], width: 0 },
            labels: TEXT("normal"),
            // The arc's two bands, which ArcGIS draws the value with (observed, 4.33.0); written empty, it drew none.
            guides: [{ type: "chartGuide", name: "background", visible: true, above: false, start: "0%", end: "100%", tooltipReverseColor: true, style: { type: "esriSFS", style: "esriSFSSolid", color: [214, 214, 214, 255] } },
              { type: "chartGuide", name: "value", visible: true, above: false, start: "0%", tooltipReverseColor: true, style: { type: "esriSFS", style: "esriSFSSolid", color: [20, 158, 206, 255] } }],
            innerLabel: { ...TEXT("normal"), content: { ...TEXT("normal").content, verticalAlignment: "middle" } },
            needle: { type: "gaugeNeedle", visible: false, startWidth: 8, endWidth: 1, innerRadius: 0, symbol: { type: "esriSFS", style: "esriSFSSolid", color: [80, 80, 80, 255] } },
            ticks: { type: "gaugeAxisTick", visible: false }, onlyShowFirstAndLastLabels: true }],
          series: [{ type: "gaugeSeries", id: "main", name: "main", x: statName("count", "OBJECTID"), dataLabels: TEXT("normal"), dataTooltipVisible: true, dataTooltipReverseColor: true }] },
        colorThresholds: [] };
      case "serialChartWidget": return { ...base, categoryType: "groupByValues", actionMode: "monoSelection", datasets: [],
        category: { nullLabel: "null", blankLabel: "blank", labelOverrides: [] },
        chartConfig: { version: "9.7.0", type: "chart", series: [{ type: "barSeries", id: "main", name: "main", x: "", y: statName("count", "OBJECTID"), stackedType: "sideBySide" }] },
        valueFormat: { ...FORMAT("value"), prefix: true }, labelFormat: { ...FORMAT("label"), prefix: true } };
      case "pieChartWidget": return { ...base, categoryType: "groupByValues", actionMode: "monoSelection", datasets: [],
        category: { nullLabel: "null", blankLabel: "blank", labelOverrides: [] },
        // A pie's slices take their colours from a unique-value renderer, which ArcGIS Dashboards reads unguarded (a pie
        // without one is a fatal error there, measured 2026-11-24); empty, it gives every slice the default colour.
        chartConfig: { version: "9.7.0", type: "chart", sortLabelsBy: "originalValue", colorMatch: true,
          chartRenderer: { type: "uniqueValue", field1: "", uniqueValueInfos: [] },
          series: [{ type: "pieSeries", id: "main", name: "main", x: "", y: statName("count", "OBJECTID"), innerRadius: 0, startAngle: 270 }] },
        dataLabelsFormat: "percentage", valueFormat: { ...FORMAT("value"), prefix: true }, percentageFormat: FORMAT("percentage", "percent") };
      // A list's fields are `{field/name}` (observed, 4.33.0); the plain `{name}` drew empty rows in ArcGIS (condition 2).
      case "listWidget": return { ...base, selectionMode: "single", iconType: "none", datasets: [], text: "<p>{field/OBJECTID}</p>", showFilter: false };
      // A table as the app writes one (observed, 4.33.0): the fields in `dataSettings`, each column's look in `columnSettings`.
      case "tableWidget": return { ...base, datasets: [], dataSettings: { type: "features", valueFields: [] }, columnSettings: [],
        tableSettings: { layout: "fit-columns", scale: "medium", hoverText: false, rowStriping: false, selectionMode: "single",
          verticalGrid: { thickness: 1 }, horizontalGrid: { thickness: 1 }, headerSettings: { rule: { thickness: 3 } } },
        editingEnabled: false, editColumnPlacement: "end" };
      case "detailsWidget": return { ...base, datasets: [], showTitle: true, showContents: true, showMedia: true, showAttachments: true };
      case "mapWidget": return { ...base, itemId: "", mapTools: [{ type: "legendTool" }], showNavigation: true, showPopup: true, scalebarStyle: "none", flashRepeats: 3 };
      case "legendWidget": return { ...base, mapWidgetId: "" };
      case "richTextWidget": return { ...base, text: "<p>Text</p>" };
      case "embeddedContentWidget": return { ...base, url: "", contentType: "image", imageRefreshInterval: 0 };
      case "categorySelectorWidget": return { ...base, category: { type: "groupByValues", nullLabel: "Null", blankLabel: "Blank", labelOverrides: [] },
        selection: { type: "single", operator: "equal", allowNone: true, noneLabelPlacement: "first" }, displayType: "dropdown", datasets: [], events: [] };
      // The number selector as the app writes one (observed, 4.33.0): no dataset, fixed limits, the defaults it filters with.
      case "numericSelectorWidget": return { ...base, datasets: [], events: [], displayType: "spinner", selectionType: "range", operator: "equal",
        allowNone: true, firstDefault: null, secondDefault: null, increment: 1, precision: 0, valueFormat: { name: "value", prefix: false, style: "decimal", useGrouping: true },
        constraint: { type: "fixed", lowerLimit: 0, upperLimit: 100 }, presentationMode: "dropdown" };
      case "dateSelectorWidget": return { ...base, optionType: "datePicker",
        datePickerOption: { type: "datePicker", selectionType: "range", operator: "between", minDefaultValue: null, maxDefaultValue: null }, events: [] };
      default: return base;
    }
  }

  /** A service dataset named `main` (format note §4). */
  function dataset(source, extra = {}) {
    return { type: "serviceDataset", name: "main", dataSource: source, outFields: ["*"], groupByFields: [], orderByFields: [],
      statisticDefinitions: [], clientSideStatistics: false, returnDistinctValues: false, allowSourceDownload: false, allowSummaryDownload: false, ...extra };
  }

  // --------------------------------------------------------------------------------------------- reading the portal

  async function loadChoices() {
    const search = q => page.api("/sharing/rest/search", { f: "json", q, num: 100, sortField: "title", sortOrder: "asc" }).then(r => r.results || []).catch(() => []);
    if (!services) services = await search('type:"Feature Service"');
    if (!webmapItems) webmapItems = await search('type:"Web Map"');
  }

  /** The layers a feature service item offers: `[{ id, name }]`. */
  async function layersOfItem(itemId) {
    const item = (services || []).find(s => s.id === itemId) || await page.itemOf(itemId);
    if (!item || !item.url) return [];
    const service = await page.api(item.url.replace(/\/\d+$/, ""), { f: "json" }).catch(() => null);
    const layers = [...((service && service.layers) || []), ...((service && service.tables) || [])];
    return layers.length ? layers.map(l => ({ id: l.id, name: l.name })) : /\/\d+$/.test(item.url) ? [{ id: Number(item.url.match(/(\d+)$/)[1]), name: item.title }] : [];
  }

  /** A data source's fields, by asking its layer. */
  async function fieldsOf(source) {
    if (!source) return [];
    const key = D.sourceKey(source);
    if (!fieldCache.has(key)) fieldCache.set(key, page.layerFor(source).then(l => (l.info && l.info.fields) || []).catch(() => []));
    return fieldCache.get(key);
  }

  /** Every map layer the dashboard's maps draw: `[{ mapId, webmapId, opId, title }]`. */
  async function mapLayers(raw) {
    const out = [];
    for (const w of D.containers(raw).widgets) {
      if (!w || w.type !== "mapWidget" || !w.itemId) continue;
      try {
        const wm = await page.webmapOf(w.itemId);
        for (const op of page.operationalLayers(wm)) if (op.url) out.push({ mapId: w.id, webmapId: w.itemId, opId: op.id, title: `${w.name}: ${op.title || op.id}` });
      } catch { /* a map that cannot be read offers no layers */ }
    }
    return out;
  }

  // --------------------------------------------------------------------------------------------- the shell (ADR-354)

  const phone = () => window.matchMedia("(max-width: 760px)").matches;

  /** The rail's icons: 20 px, drawn in the current colour. */
  const svg = d => `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${d}</svg>`;
  const ICON = {
    add: svg('<circle cx="12" cy="12" r="9"/><path d="M12 8v8M8 12h8"/>'),
    layout: svg('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M3 10h18M10 10v10"/>'),
    theme: svg('<path d="M12 3a9 9 0 1 0 0 18c1.1 0 1.6-.8 1.6-1.6 0-1.3-1-1.6-1-2.6 0-.9.7-1.5 1.6-1.5H17a4 4 0 0 0 4-4C21 6.6 17 3 12 3z"/><circle cx="7.5" cy="11" r="1"/><circle cx="10" cy="7" r="1"/><circle cx="15" cy="7" r="1"/>'),
    settings: svg('<path d="M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0"/><circle cx="16" cy="6" r="2"/><circle cx="10" cy="12" r="2"/><circle cx="18" cy="18" r="2"/>'),
    save: svg('<path d="M5 3h11l3 3v15H5z"/><path d="M8 3v5h7V3M8 21v-7h8v7"/>'),
    done: svg('<path d="M14 4h5v16h-5"/><path d="M10 8l-4 4 4 4M6 12h10"/>'),
    move: svg('<path d="M12 3v18M3 12h18M12 3l-3 3M12 3l3 3M12 21l-3-3M12 21l3-3M3 12l3-3M3 12l3 3M21 12l-3-3M21 12l-3 3"/>'),
    gear: svg('<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9 7 7M17 17l2.1 2.1M4.9 19.1 7 17M17 7l2.1-2.1"/>'),
    copy: svg('<rect x="8" y="8" width="12" height="12" rx="1.5"/><path d="M16 8V5a1 1 0 0 0-1-1H5a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h3"/>'),
    trash: svg('<path d="M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3"/>'),
  };

  // One line drawing per kind for the Add picker (ADR-355): written for this page, 24 × 24, the stroke of the rail's.
  const KIND_ICON = {
    indicatorWidget: svg('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M10 8.5 9 15.5M15 8.5l-1 7M7.5 10.5h9M7 13.5h9"/>'),
    serialChartWidget: svg('<path d="M3 20h18M6 20v-6M10 20V8M14 20v-9M18 20V5"/>'),
    pieChartWidget: svg('<path d="M12 3a9 9 0 1 0 9 9h-9z"/><path d="M15 3.5A9 9 0 0 1 20.5 9H15z"/>'),
    gaugeWidget: svg('<path d="M2.5 17.5a9.5 9.5 0 1 1 19 0"/><path d="M12 17.5l4.5-6"/><circle cx="12" cy="17.5" r="1.4"/><path d="M2.5 17.5h3M18.5 17.5h3"/>'),
    listWidget: svg('<path d="M9 6h12M9 12h12M9 18h12"/><circle cx="4.5" cy="6" r="1"/><circle cx="4.5" cy="12" r="1"/><circle cx="4.5" cy="18" r="1"/>'),
    tableWidget: svg('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M3 9h18M3 14.5h18M9 9v11M15 9v11"/>'),
    detailsWidget: svg('<rect x="4" y="3" width="16" height="18" rx="1.5"/><path d="M8 8h8M8 12h8M8 16h5"/>'),
    mapWidget: svg('<path d="M3 6l6-2 6 2 6-2v14l-6 2-6-2-6 2z"/><path d="M9 4v14M15 6v14"/>'),
    legendWidget: svg('<rect x="4" y="5" width="4" height="4" rx=".8"/><rect x="4" y="15" width="4" height="4" rx=".8"/><path d="M11 7h9M11 17h9"/>'),
    richTextWidget: svg('<path d="M5 6V4h14v2M12 4v16M9 20h6"/>'),
    embeddedContentWidget: svg('<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M3 8h18M9.5 12.5 7 15l2.5 2.5M14.5 12.5 17 15l-2.5 2.5"/>'),
    categorySelectorWidget: svg('<path d="M4 5h16l-6 7v6l-4 2v-8z"/>'),
    numericSelectorWidget: svg('<path d="M3 8h18M3 16h18"/><circle cx="8" cy="8" r="2.6"/><circle cx="16" cy="16" r="2.6"/>'),
    dateSelectorWidget: svg('<rect x="3" y="5" width="18" height="16" rx="1.5"/><path d="M3 10h18M8 3v4M16 3v4M7.5 14h2M11 14h2M14.5 14h2M7.5 17.5h2"/>'),
  };

  /** The rail's panes, in ArcGIS's order (INFERRED: its *Time and Region* has no setting here, so *Dashboard* takes its place). */
  const PANES = [["add", "Add element", ICON.add], ["layout", "Layout", ICON.layout], ["theme", "Theme", ICON.theme], ["settings", "Dashboard", ICON.settings]];
  // Whole sentences for each side, never a side word glued between names: a translation needs the sentence.
  const SAY_SIDE = {
    addLabel: (side, ref) => ({ above: `Add an element above “${ref}”`, below: `Add an element below “${ref}”`, left: `Add an element left of “${ref}”`, right: `Add an element right of “${ref}”` })[side],
    moveLabel: (side, it, ref) => ({ above: `Move “${it}” above “${ref}”`, below: `Move “${it}” below “${ref}”`, left: `Move “${it}” left of “${ref}”`, right: `Move “${it}” right of “${ref}”` })[side],
    moved: (side, it, ref) => ({ above: `“${it}” moved above “${ref}”. Not saved yet.`, below: `“${it}” moved below “${ref}”. Not saved yet.`, left: `“${it}” moved left of “${ref}”. Not saved yet.`, right: `“${it}” moved right of “${ref}”. Not saved yet.` })[side],
  };

  /** One line on what each kind is for, in the element picker. */
  const KIND_HINTS = {
    indicatorWidget: "One number: a count, a sum or an average", serialChartWidget: "Bars or lines over categories or dates",
    pieChartWidget: "Parts of a whole", gaugeWidget: "A value against a range", listWidget: "Features as rows of text",
    tableWidget: "Features in columns", detailsWidget: "One feature's attributes and media", mapWidget: "A web map",
    legendWidget: "The legend of a map on this dashboard", richTextWidget: "Text and images you write",
    embeddedContentWidget: "A web page, an image or a video", categorySelectorWidget: "Filters by the values of a field",
    numericSelectorWidget: "Filters by a number or a range", dateSelectorWidget: "Filters by dates",
  };

  let pane = null;          // the open pane of the rail, or none
  let layoutTab = "body";   // the Layout pane's tab
  let moving = null;        // the widget being moved, while the places it can go are shown
  let sourceOpen = false;  // the layer pickers are shown in place of the "Layer: name" line until a layer is chosen
  let config = null;        // the open configuration: { id, json, dirty, opener, isNew } — what Cancel goes back to

  function open(p) {
    page = p;
    page.state.onSelectWidget = id => {
      chosen = id;
      markChosen();
      if (pane === "layout") draw();
    };
    page.state.onRendered = decorate;
    page.state.onAddFirst = () => openPicker({ where: "end" });
    $("dbDesign").hidden = false;
    document.addEventListener("keydown", onKey);
    loadChoices().then(draw);
    draw();
    window.addEventListener("beforeunload", warnUnsaved);
  }

  function close() {
    $("dbDesign").hidden = true;
    $("dbDesign").innerHTML = "";
    for (const id of ["ddConfig", "ddPicker"]) { const d = $(id); if (d) { if (d.open) d.close(); d.remove(); } }
    config = null;
    moving = null;
    pane = null;
    document.body.classList.remove("ddPaneOpen");
    document.removeEventListener("keydown", onKey);
    if (page) { page.state.onSelectWidget = null; page.state.onRendered = null; page.state.onAddFirst = null; }
    // Never dropped while something is unsaved (UX review D1): the page asks before it closes the designer that way.
    if (!dirty) window.removeEventListener("beforeunload", warnUnsaved);
  }

  function warnUnsaved(e) {
    if (!dirty) return;
    e.preventDefault();
    e.returnValue = "";
  }

  /** Escape leaves a move; the dialogs handle their own. */
  function onKey(e) {
    if (e.key === "Escape" && moving && !$("ddConfig")?.open && !$("ddPicker")?.open) {
      const id = moving;
      moving = null;
      showTargets();
      tell("Not moved.");
      frameButton("ddMove", id)?.focus();
    }
  }

  function markChosen() {
    for (const f of document.querySelectorAll(".dbWidget.selected-in-designer")) f.classList.remove("selected-in-designer");
    const frame = chosen ? document.querySelector(`.dbWidget[data-widget="${CSS.escape(chosen)}"]`) : null;
    if (!frame) return;
    frame.classList.add("selected-in-designer");
    // A widget in a tab that is not shown: its tab is opened, outer tabs first, so the author sees what they chose.
    for (let hidden = frame.closest(".dbTabPanel[hidden]"), guard = 0; hidden && guard < 8; hidden = frame.closest(".dbTabPanel[hidden]"), guard++) {
      let outer = hidden;
      for (let up = hidden.parentElement && hidden.parentElement.closest(".dbTabPanel[hidden]"); up; up = up.parentElement && up.parentElement.closest(".dbTabPanel[hidden]")) outer = up;
      const tab = document.getElementById(outer.getAttribute("aria-labelledby"));
      if (!tab) break;
      tab.click();
    }
  }

  /** Save shows whether there is something to save: a dot, and "Not saved" in its name. */
  function showSaveState() {
    showDoneState();
    const save = $("ddSave");
    if (!save) return;
    if (dirty || typed) save.removeAttribute("aria-disabled"); else save.setAttribute("aria-disabled", "true");
    const dot = save.querySelector(".ddDot");
    if (dot) dot.hidden = !(dirty || typed);
  }

  /** Something changed: the dashboard is drawn again, the open preview with it, and the designer says it is unsaved. */
  function changed(text = "Changed. Not saved yet.", keepUndo = false) {
    dirty = true;
    typed = false;
    page.render();
    markChosen();
    if (config && $("ddPreview")) { page.preview(config.id, $("ddPreview")); showTable(); }
    tell(text);
    showSaveState();
    if ($("ddSaved")) $("ddSaved").textContent = "Not saved";
    if (!keepUndo) { undoable = null; if ($("ddUndo")) $("ddUndo").hidden = true; }
    window.addEventListener("beforeunload", warnUnsaved);
  }

  /** What Delete took away, until the next change: the whole JSON before it, and the widget's name and id. */
  let undoable = null;

  function undo() {
    if (!undoable) return;
    page.state.raw = JSON.parse(undoable.json);
    chosen = undoable.id;
    const name = undoable.name;
    changed(undoable.back || `“${name}” is back. Not saved yet.`);
    draw().then(() => frameButton("ddCfg", chosen)?.focus());
  }

  /** Said once per browser, the first time the designer is open on a layout with two widgets or more. */
  function sayHowOnce() {
    try {
      if (localStorage.getItem("graticula-dd-how")) return;
      if (document.querySelectorAll("#dbLayout .dbWidget[data-widget]").length < 2) return;
      localStorage.setItem("graticula-dd-how", "1");
    } catch (e) { return; }
    tell("Drag a widget to move it. Drag the line between two widgets to resize them.");
  }

  function tell(text, bad = false) {
    stateSaid.text = text;
    stateSaid.bad = bad;
    const p = $("dbDesignSays");
    if (p) { p.textContent = text; p.classList.toggle("bad", bad); }
    // The page behind an open dialog is inert, so its live region is heard by nobody: the dialog says it itself.
    const inside = config && $("ddConfigSays");
    if (inside) { inside.textContent = text; inside.classList.toggle("ddBad", bad); }
  }

  /** The side panel of selectors, when the dashboard has one (`sidebar` in the current family, `leftPanel` in the classic). */
  function sideOf(raw) {
    const { view } = D.containers(raw);
    return view.sidebar || view.leftPanel || null;
  }

  function allWidgets(raw) {
    const { view, widgets } = D.containers(raw);
    const header = view.header || raw.headerPanel;
    const side = sideOf(raw);
    return [...widgets, ...((header && header.selectors) || []), ...((side && side.selectors) || [])].filter(w => w && w.id);
  }

  const widgetById = (raw, id) => allWidgets(raw).find(w => w.id === id) || null;
  const nameOf = w => (w && (w.name || D.typeName(w.type))) || "";
  /**
   * A widget as the canvas titles it — its caption, else its name — with its kind when another widget is titled alike:
   * what moving and resizing say, so a reader who cannot see the canvas chooses by what it shows (ux review, 2026-12-16).
   */
  function shownName(w) {
    if (!w) return "";
    const title = x => (D.stripTags(x.caption || "").trim() || nameOf(x));
    const mine = title(w);
    const alike = allWidgets(page.state.raw).filter(o => o && o.id !== w.id && title(o) === mine).length;
    return alike ? `${mine} (${D.typeName(w.type)})` : mine;
  }
  /** A control the canvas drew on a widget's frame: Move, Configure, Duplicate or Delete. */
  const frameButton = (kind, id) => (id ? document.getElementById(`${kind}-${id}`) : null);

  /**
   * Draws the rail, the open pane and the open configuration. The control that had focus gets it back (the first of
   * the two faults every new screen has), and every sentence after an action is said in a live region that already
   * existed (the second).
   */
  async function draw() {
    if (!page) return;
    const active = document.activeElement;
    const inDesigner = active && ($("dbDesign").contains(active) || ($("ddConfig") && $("ddConfig").contains(active)));
    const had = inDesigner ? active.id : null;
    const raw = page.state.raw;
    const widgets = allWidgets(raw);
    if (chosen && !widgets.some(w => w.id === chosen)) chosen = null;
    if (config && !widgetById(raw, config.id)) closeConfig();
    if (!$("ddRail")) {
      buildShell();
      const rail = $("ddRail");
      // On the document: a label opened by the mouse is put away with the focus anywhere (WCAG 1.4.13).
      document.addEventListener("keydown", e => { if (e.key === "Escape") rail.classList.add("ddTipOff"); });
      for (const ev of ["focusin", "mouseover"]) rail.addEventListener(ev, e => { if (!rail.contains(e.relatedTarget) || ev === "focusin") rail.classList.remove("ddTipOff"); });
    }
    for (const [k] of PANES) $(`ddRail-${k}`).setAttribute("aria-expanded", String(pane === k));
    $("ddPane").hidden = !pane;
    document.body.classList.toggle("ddPaneOpen", !!pane);
    $("ddPaneTitle").textContent = pane ? PANES.find(x => x[0] === pane)[1] : "";
    $("ddBody").innerHTML = pane ? paneHtml(raw) : "";
    if (config) await drawConfig(raw);
    if (had && $(had)) $(had).focus({ preventScroll: true });
    wire(document.body);
    wirePane(raw);
    decorate();
  }

  function buildShell() {
    $("dbDesign").innerHTML = `
      <nav id="ddRail" aria-label="Designer">
        ${PANES.map(([k, label, icon]) => `<button type="button" id="ddRail-${k}" class="ddRailBtn" aria-expanded="false" aria-controls="ddPane">${icon}<span class="ddRailLbl">${label}</span></button>`).join("")}
        <span class="ddRailGap"></span>
        <button type="button" id="ddSave" class="ddRailBtn" aria-disabled="true">${ICON.save}<span class="ddRailLbl">Save</span><span class="ddDot" hidden></span><span id="ddSaved" class="vh"></span></button>
        <button type="button" id="ddDone" class="ddRailBtn">${ICON.done}<span class="ddRailLbl">Done</span></button>
      </nav>
      <section id="ddPane" aria-labelledby="ddPaneTitle" hidden>
        <div class="ddPaneHead"><h2 id="ddPaneTitle"></h2><button type="button" id="ddPaneClose" class="ddIcon" aria-label="Close the panel">×</button></div>
        <div id="ddBody"></div>
      </section>
      <div class="ddStatus"><p id="dbDesignSays" role="status" aria-live="polite" class="${stateSaid.bad ? "bad" : ""}">${h(stateSaid.text)}</p><button type="button" id="ddUndo" hidden>Undo</button></div>`;
    for (const [k] of PANES) {
      $(`ddRail-${k}`).addEventListener("click", () => {
        pane = pane === k ? null : k;
        moving = null;
        if (pane === "add") tell("Choose a + on the dashboard where the new element goes.");
        draw();
      });
    }
    $("ddPaneClose").addEventListener("click", () => {
      const was = pane;
      pane = null;
      draw().then(() => $(`ddRail-${was}`)?.focus());
    });
    $("ddSave").addEventListener("click", save);
    // A press on Save keeps focus where it was, so the field being typed in does not blur — and redraw the page —
    // between the press and the click, which lost the click (UX review, 2026-12-09); save() reads that field itself.
    $("ddSave").addEventListener("mousedown", e => e.preventDefault());
    $("ddDone").addEventListener("click", done);
    $("ddUndo").addEventListener("click", undo);
    // Typing makes the dashboard unsaved at once, not only when the field is left (UX review, 2026-12-09).
    $("dbDesign").addEventListener("input", e => { if (e.target.closest("#ddBody")) { typed = true; showSaveState(); } });
    showSaveState();
  }

  /** The open pane's content. */
  function paneHtml(raw) {
    const { view } = D.containers(raw);
    const header = view.header || raw.headerPanel || null;
    if (pane === "add") {
      return `<p class="hint">Choose a + on the dashboard where the new element goes: beside a widget, in the header, or in the side panel. The header and the side panel take selectors.</p>
        <div class="row"><button type="button" id="ddAddEnd">Add at the end of the layout</button>
        <button type="button" id="ddAddHeader">Selector in the header</button>
        <button type="button" id="ddAddSide">Selector in the side panel</button></div>`;
    }
    if (pane === "theme") {
      const theme = typeof raw.theme === "string" ? raw.theme : (raw.theme && raw.theme.id) || "light";
      return `<fieldset class="ddThemes"><legend class="vh">Theme</legend>
        ${[["light", "Light"], ["dark", "Dark"]].map(([k, l]) => `<label class="ddThemeTile"><input type="radio" name="ddThemeR" id="ddTheme-${k}" value="${k}"${theme === k ? " checked" : ""}><span class="ddSwatch ${k}" aria-hidden="true"><i></i><i></i><i></i></span><span>${l}</span></label>`).join("")}
        </fieldset><p class="hint">Viewers see the dashboard in the theme chosen here, whatever their own.</p>`;
    }
    if (pane === "settings") {
      return `<div class="field"><label for="ddTitle">Title</label><input id="ddTitle" type="text" maxlength="200" value="${h(header && header.title ? header.title : page.state.item.title || "")}"></div>
        <div class="field"><label for="ddLinks">Links in the header</label><textarea id="ddLinks" rows="4" aria-describedby="ddLinksHint">${h(linksText(header))}</textarea>
          <p class="hint" id="ddLinksHint">One a line: its name, a bar, its address, as <span translate="no">Help | https://example.com/help</span>. Only https, http and mailto addresses are kept.</p></div>
        ${raw.mobileView ? `<p class="hint">This dashboard has its own phone layout, which a phone shows. The designer edits the desktop layout; the phone layout is kept as it is.</p>` : ""}
        ${urlNames(raw).length ? `<p class="hint">Its page address can filter it: ${urlNames(raw).map(n => `<span translate="no">#${h(n)}=…</span>`).join(", ")}. The designer keeps these as they are.</p>` : ""}`;
    }
    if (pane === "layout") {
      const side = sideOf(raw);
      const tabs = [["body", "Body"], ["header", "Header"], ...(raw.desktopView || side ? [["side", "Side panel"]] : [])];
      if (!tabs.some(([k]) => k === layoutTab)) layoutTab = "body";
      // The outline names a widget as the designer does and shows the title the dashboard draws when it differs, so the
      // entry and the widget on the page can be matched (second UX round of ADR-354).
      const shown = w => { const t = D.stripTags(w.caption || "").trim(); return t && t !== nameOf(w) ? t : ""; };
      const entry = w => `<li><div class="ddOutItem"><button type="button" id="ddPick-${h(w.id)}" data-pick="${h(w.id)}" aria-current="${w.id === chosen}"><span class="ddOutName"><span${w.name ? ' translate="no"' : ""}>${h(nameOf(w))}</span> <span class="hint">${h(D.typeName(w.type))}</span></span>${shown(w) ? `<span class="hint ddOutTitle" translate="no">${h(shown(w))}</span>` : ""}</button>
        <button type="button" class="ddIcon" id="ddOutCfg-${h(w.id)}" data-configure="${h(w.id)}" aria-label="Configure “${h(nameOf(w))}”" title="Configure “${h(nameOf(w))}”">${ICON.gear}</button></div></li>`;
      const selectors = list => (list || []).filter(w => w && w.id);
      let body = "";
      if (layoutTab === "body") {
        const root = D.containers(raw).root;
        const node = n => {
          if (!n) return "";
          if (n.type === "itemLayoutElement") { const w = widgetById(raw, n.id); return w ? entry(w) : ""; }
          const kids = (n.elements || []).map(node).join("");
          const label = n.type === "tabsLayoutElement" ? "Tabs" : n.orientation === "row" ? "Column" : "Row";
          return kids ? `<li><span class="ddOutGroup">${label}</span><ul>${kids}</ul></li>` : "";
        };
        // The root is drawn as what it is (a Row or a Column), as ArcGIS's outline starts from it.
        const tree = root ? ((root.elements || []).length > 1 ? node(root) : (root.elements || []).map(node).join("")) : "";
        body = tree ? `<ul class="ddOutline">${tree}</ul>` : `<p class="hint">The layout is empty. Add an element to start.</p>`;
      } else {
        const list = selectors(layoutTab === "header" ? header && header.selectors : side && side.selectors);
        body = list.length ? `<ul class="ddOutline">${list.map(entry).join("")}</ul>` : `<p class="hint">${layoutTab === "header" ? "The header has no selectors." : "The side panel has no selectors."}</p>`;
      }
      return `<div role="tablist" aria-label="Parts of the dashboard" class="ddTabs">${tabs.map(([k, l]) => `<button type="button" role="tab" id="ddLT-${k}" aria-selected="${k === layoutTab}" aria-controls="ddLTPanel" tabindex="${k === layoutTab ? 0 : -1}">${l}</button>`).join("")}</div>
        <div role="tabpanel" id="ddLTPanel" aria-labelledby="ddLT-${layoutTab}">${body}</div>
        <button type="button" class="primary" id="ddLayoutAdd">Add element</button>`;
    }
    return "";
  }

  /** The pane's own controls; the dashboard-wide fields (title, links) are wired with the rest in wire(). */
  function wirePane(raw) {
    $("ddAddEnd")?.addEventListener("click", e => openPicker({ where: "end" }, e.currentTarget.id));
    $("ddAddHeader")?.addEventListener("click", e => openPicker({ where: "header" }, e.currentTarget.id));
    $("ddAddSide")?.addEventListener("click", e => openPicker({ where: "side" }, e.currentTarget.id));
    $("ddLayoutAdd")?.addEventListener("click", e => openPicker({ where: layoutTab === "header" ? "header" : layoutTab === "side" ? "side" : "end" }, e.currentTarget.id));
    for (const r of document.querySelectorAll("input[name=ddThemeR]")) {
      r.addEventListener("change", () => {
        if (typeof raw.theme === "string" || !raw.desktopView) raw.theme = r.value; else raw.theme = { type: "defined", id: r.value };
        document.documentElement.dataset.theme = r.value;
        changed(r.value === "dark" ? "Dashboard: dark theme. Not saved yet." : "Dashboard: light theme. Not saved yet.");
      });
    }
    const tabs = [...document.querySelectorAll(".ddTabs [role=tab]")];
    tabs.forEach((t, i) => {
      t.addEventListener("click", () => { layoutTab = t.id.replace("ddLT-", ""); draw().then(() => $(t.id)?.focus()); });
      t.addEventListener("keydown", e => {
        const step = e.key === "ArrowRight" ? 1 : e.key === "ArrowLeft" ? -1 : 0;
        if (!step) return;
        e.preventDefault();
        const next = tabs[(i + step + tabs.length) % tabs.length];
        layoutTab = next.id.replace("ddLT-", "");
        draw().then(() => $(next.id)?.focus());
      });
    });
    for (const b of document.querySelectorAll("#ddBody [data-configure]")) b.addEventListener("click", () => openConfig(b.dataset.configure, b.id));
  }

  // ----------------------------------------------------------------------------- the canvas: each widget's controls

  /**
   * Puts the designer's controls on the canvas after every drawing: on each widget a strip with Move, Configure,
   * Duplicate and Delete (ArcGIS's four), and — while adding or moving — the places a widget can go.
   */
  function decorate() {
    if (!page || !page.state.designing) return;
    const raw = page.state.raw;
    for (const n of document.querySelectorAll(".ddStrip")) n.remove();
    for (const frame of document.querySelectorAll("#dbLayout .dbWidget[data-widget], #dbHeaderSelectors .dbWidget[data-widget], #dbSide .dbWidget[data-widget]")) {
      const id = frame.dataset.widget;
      const w = widgetById(raw, id);
      if (!w) continue;
      const inLayout = !!frame.closest("#dbLayout");
      const name = h(nameOf(w));
      frame.classList.add("ddFrame");
      const strip = document.createElement("div");
      strip.className = "ddStrip";
      strip.setAttribute("role", "toolbar");
      strip.setAttribute("aria-label", nameOf(w));
      strip.innerHTML = `${inLayout ? `<button type="button" class="ddIcon ddMoveHandle" id="ddMove-${h(id)}" aria-label="Move “${name}”" title="Move “${name}”">${ICON.move}</button>` : ""}
        <button type="button" class="ddIcon" id="ddCfg-${h(id)}" aria-label="Configure “${name}”" title="Configure “${name}”">${ICON.gear}</button>
        <button type="button" class="ddIcon" id="ddDup-${h(id)}" aria-label="Duplicate “${name}”" title="Duplicate “${name}”">${ICON.copy}</button>
        <button type="button" class="ddIcon" id="ddDel-${h(id)}" aria-label="Delete “${name}”" title="Delete “${name}”">${ICON.trash}</button>`;
      frame.prepend(strip);
      frameButton("ddCfg", id).addEventListener("click", e => openConfig(id, e.currentTarget.id));
      frameButton("ddDup", id).addEventListener("click", () => duplicate(id));
      frameButton("ddDel", id).addEventListener("click", () => remove(id));
      const mover = frameButton("ddMove", id);
      if (mover) {
        // Move by keyboard or a tap asks where in a dialog; a drag, from Move or from the widget itself, shows where it
        // docks as it goes (owner, 2026-12-16: "kartları drag drop yapmak, resize etmek istiyorum. o + işi ... anlaşılmıyor").
        let afterDrag = false;
        mover.addEventListener("click", () => { if (afterDrag) { afterDrag = false; return; } startMove(id); });
        mover.addEventListener("pointerdown", e => beginDrag(e, id, frame, () => { afterDrag = true; setTimeout(() => { afterDrag = false; }, 500); }));
        frame.addEventListener("pointerdown", e => {
          // A finger on a widget scrolls the page; a mouse or a pen on anything that is not a control picks it up.
          if (e.pointerType === "touch" || e.target.closest(".ddStrip, .ddSplit, .ddTarget, a, button, input, select, textarea, label, [contenteditable], .ol-viewport, [role=tab]")) return;
          const t = e.target;
          if (t.clientWidth && (e.offsetX > t.clientWidth || e.offsetY > t.clientHeight)) return;   // its scroll bar
          beginDrag(e, id, frame, null);
        });
      }
      frame.addEventListener("dblclick", e => { if (!e.target.closest(".ddStrip, .ddTarget, a, input, select, textarea, button")) openConfig(id, frameButton("ddCfg", id)?.id); });
    }
    markChosen();
    showTargets();
    addSplitters();
    sayHowOnce();
  }

  /** The + targets: where a new element goes while adding, or where the moving widget goes while moving. */
  function showTargets() {
    for (const n of document.querySelectorAll(".ddTarget")) n.remove();
    const raw = page.state.raw;
    // Moving shows no targets since 2026-12-16: a drag shows where it docks, and Move by keyboard asks in a dialog.
    const kind = pane === "add" ? "add" : null;
    document.body.classList.toggle("ddPlacing", !!kind);
    if (!kind) return;
    const movingName = moving ? nameOf(widgetById(raw, moving)) : "";
    const movingFrame = moving ? document.querySelector(`#dbLayout .dbWidget[data-widget="${CSS.escape(moving)}"]`) : null;
    const boxes = new Map();
    for (const frame of document.querySelectorAll("#dbLayout .dbWidget[data-widget]")) {
      const id = frame.dataset.widget;
      if (kind === "move" && id === moving) continue;
      // Beside a widget in tabs is beside its tab set (D.addWidget); the tab shown stands for it.
      const tabs = frame.closest(".dbTabs");
      if (tabs && frame.closest(".dbTabPanel[hidden]")) continue;
      if (tabs && movingFrame && tabs.contains(movingFrame)) continue;
      const box = tabs || frame;
      if (!boxes.has(box)) boxes.set(box, id);
    }
    for (const [box, ref] of boxes) {
      box.classList.add("ddDropBox");
      const refName = nameOf(widgetById(raw, ref));
      const cell = box.parentElement && box.parentElement.classList.contains("dbCell") ? box.parentElement : null;
      const prev = cell && cell.previousElementSibling && cell.previousElementSibling.classList.contains("dbCell") ? cell.previousElementSibling : null;
      const stack = cell && cell.parentElement;
      const rtl = getComputedStyle(box).direction === "rtl";
      const logical = side => D.treeSide(side, rtl);
      const orientation = stack && stack.classList.contains("row") ? "row" : stack && stack.classList.contains("col") ? "col" : null;
      const shared = D.sharedGapSide(orientation, !!prev && !(movingFrame && prev.contains(movingFrame)), rtl);
      for (const side of ["above", "below", "left", "right"]) {
        if (side === shared) continue;
        const b = document.createElement("button");
        b.type = "button";
        b.id = `ddT-${ref}-${side}`;
        b.className = `ddTarget ${side}`;
        b.innerHTML = `<span aria-hidden="true">+</span>`;
        b.setAttribute("aria-label", kind === "add" ? SAY_SIDE.addLabel(side, refName) : SAY_SIDE.moveLabel(side, movingName, refName));
        b.addEventListener("click", () => (kind === "add" ? openPicker({ where: side, ref, core: logical(side) }, b.id) : place(moving, ref, side, logical(side))));
        // On a phone the sheet covers the bottom of the page: a + reached by keyboard is scrolled clear of it.
        b.addEventListener("focus", () => b.scrollIntoView({ block: "nearest", inline: "nearest" }));
        box.appendChild(b);
      }
    }
    if (kind === "add") {
      const bar = $("dbHeaderSelectors");
      const inline = (where, text) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "ddTarget inline";
        b.id = `ddT-${where}`;
        b.innerHTML = `<span aria-hidden="true">+</span>${h(text)}`;
        b.addEventListener("click", () => openPicker({ where }, b.id));
        return b;
      };
      if (bar) bar.appendChild(inline("header", "Selector in the header"));
      const sidePanel = $("dbSide");
      if (sidePanel && !sidePanel.hidden) sidePanel.appendChild(inline("side", "Selector in the side panel"));
      else if (bar && raw.desktopView) bar.appendChild(inline("side", "Selector in a side panel"));
    }
  }

  /** Move without dragging: which side of which widget, asked in one small dialog. */
  function startMove(id) {
    const raw = page.state.raw;
    const name = shownName(widgetById(raw, id));
    const others = [...document.querySelectorAll("#dbLayout .dbWidget[data-widget]")]
      .map(f => f.dataset.widget).filter(o => o !== id && !document.querySelector(`#dbLayout .dbWidget[data-widget="${CSS.escape(o)}"]`)?.contains(
        document.querySelector(`#dbLayout .dbWidget[data-widget="${CSS.escape(id)}"]`)));
    if (!others.length) { tell("There is nowhere else to put it: it is the only widget in the layout."); return; }
    let dlg = $("ddMoveDlg");
    if (!dlg) {
      dlg = document.createElement("dialog");
      dlg.id = "ddMoveDlg";
      dlg.setAttribute("aria-labelledby", "ddMoveTitle");
      document.body.appendChild(dlg);
    }
    dlg.innerHTML = `<div class="ddConfigHead"><h2 id="ddMoveTitle">${h(`Move “${name}”`)}</h2><button type="button" class="ddIcon" id="ddMoveClose" aria-label="Close">×</button></div>
      <div class="ddMoveForm">
        <label for="ddMoveSide">Position</label>
        <select id="ddMoveSide"><option value="above">Above</option><option value="below">Below</option><option value="left">Left of</option><option value="right">Right of</option></select>
        <label for="ddMoveRef">Widget</label>
        <select id="ddMoveRef">${others.map(o => `<option value="${h(o)}" translate="no">${h(shownName(widgetById(raw, o)))}</option>`).join("")}</select>
      </div>
      <div class="ddMoveActs"><button type="button" class="primary" id="ddMoveGo">Move</button><button type="button" id="ddMoveCancel">Cancel</button></div>`;
    const back = () => { dlg.close(); frameButton("ddMove", id)?.focus(); };
    $("ddMoveClose").addEventListener("click", back);
    $("ddMoveCancel").addEventListener("click", back);
    dlg.oncancel = e => { e.preventDefault(); back(); };
    $("ddMoveGo").addEventListener("click", () => {
      const side = $("ddMoveSide").value, ref = $("ddMoveRef").value;
      const box = document.querySelector(`#dbLayout .dbWidget[data-widget="${CSS.escape(ref)}"]`);
      const rtl = box ? getComputedStyle(box).direction === "rtl" : false;
      dlg.close();
      place(id, ref, side, D.treeSide(side, rtl));
    });
    $("ddMoveSide").setAttribute("autofocus", "");
    dlg.showModal();
  }

  /**
   * Where a widget dragged to (x, y) docks: the widget (or the tab set) under the pointer, and the side of it the pointer
   * is nearest, as ArcGIS Dashboards docks a dragged element. Null over the widget itself or nothing.
   */
  function dockAt(x, y, id, held) {
    const under = document.elementFromPoint(x, y);
    const tabs = under && under.closest("#dbLayout .dbTabs");
    let box = tabs || (under && under.closest("#dbLayout .dbWidget[data-widget]"));
    if (!box) return null;
    const own = document.querySelector(`#dbLayout .dbWidget[data-widget="${CSS.escape(id)}"]`);
    if (!own || box === own || box.contains(own) || own.contains(box)) return null;
    const ref = (tabs ? tabs.querySelector(".dbTabPanel:not([hidden]) .dbWidget[data-widget]") : box)?.dataset.widget;
    if (!ref) return null;
    const r = box.getBoundingClientRect();
    const fx = (x - r.left) / r.width, fy = (y - r.top) / r.height;
    const near = { left: fx, right: 1 - fx, above: fy, below: 1 - fy };
    let side = Object.keys(near).reduce((m, k) => (near[k] < near[m] ? k : m), "left");
    // Near a corner two sides are almost as near: the one shown stays until another is nearer by a clear margin
    // (ux review: ±3 px of a hand flipped it 13 times in 30).
    if (held && held.ref === ref && held.side !== side && near[held.side] - near[side] < 0.08) side = held.side;
    // Where it already is is no place to drop it.
    if (wouldStay(id, ref, side, getComputedStyle(box).direction === "rtl")) return null;
    const rect = side === "left" ? [r.left, r.top, r.width / 2, r.height] : side === "right" ? [r.left + r.width / 2, r.top, r.width / 2, r.height]
      : side === "above" ? [r.left, r.top, r.width, r.height / 2] : [r.left, r.top + r.height / 2, r.width, r.height / 2];
    return { ref, side, rect, rtl: getComputedStyle(box).direction === "rtl" };
  }

  /**
   * The layout's arrangement, without the new ids and the sizes a placement writes: which widgets stand side by side or one
   * under another, a stack of one being its element and a stack in a stack of its own direction being part of it.
   */
  function layoutShape(raw) {
    const walk = e => {
      if (!e || typeof e !== "object") return "";
      if (e.type === "stackLayoutElement" || e.type === "groupLayoutElement") {
        const parts = [];
        for (const c of e.elements || []) {
          const inner = walk(c);
          if (!inner) continue;
          const same = inner.startsWith(`${e.orientation}(`) ? inner.slice(e.orientation.length + 1, -1) : null;
          parts.push(same !== null ? same : inner);
        }
        return parts.length === 1 ? parts[0] : `${e.orientation}(${parts.join(",")})`;
      }
      if (e.type === "tabsLayoutElement") return `tabs(${(e.elements || []).map(walk).join(",")})`;
      return String(e.id || "");
    };
    return walk(D.containers(raw).root);
  }

  /** Whether placing a widget on a side of another leaves the layout as it is. */
  function wouldStay(id, ref, side, rtl) {
    const raw = page.state.raw;
    const copy = JSON.parse(JSON.stringify(raw));
    return !D.placeWidget(copy, id, ref, D.treeSide(side, rtl)) || layoutShape(copy) === layoutShape(raw);
  }

  /** A widget picked up by a mouse, a pen or a finger on Move: it follows the pointer, and drops where the shade says. */
  function beginDrag(e, id, frame, onDragged) {
    if (e.button !== 0) return;
    const pid = e.pointerId, x0 = e.clientX, y0 = e.clientY;
    const name = shownName(widgetById(page.state.raw, id));
    let dragging = false, drop = null, lastX = x0, lastY = y0, edge = 0, timer = 0, shade = null;
    const scroller = (() => { for (let n = frame.parentElement; n; n = n.parentElement) { const o = getComputedStyle(n).overflowY; if ((o === "auto" || o === "scroll") && n.scrollHeight > n.clientHeight) return n; } return document.scrollingElement; })();
    const show = () => {
      drop = dockAt(lastX, lastY, id, drop);
      if (!shade) return;
      shade.hidden = !drop;
      if (!drop) return;
      const [l, t, w, hh] = drop.rect;
      Object.assign(shade.style, { left: `${l}px`, top: `${t}px`, width: `${w}px`, height: `${hh}px` });
      shade.querySelector("span").textContent = SAY_SIDE.moveLabel(drop.side, name, shownName(widgetById(page.state.raw, drop.ref)));
    };
    const tick = () => { if (!edge) { timer = 0; return; } scroller.scrollBy(0, edge); show(); timer = requestAnimationFrame(tick); };
    const end = () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onUp);
      window.removeEventListener("keydown", onKey, true);
      edge = 0;
      shade?.remove();
      frame.classList.remove("ddLifted");
      document.body.classList.remove("ddDragging");
    };
    const onMove = ev => {
      if (ev.pointerId !== pid) return;
      if (!dragging && Math.hypot(ev.clientX - x0, ev.clientY - y0) > 6) {
        dragging = true;
        frame.classList.add("ddLifted");
        document.body.classList.add("ddDragging");
        shade = document.createElement("div");
        shade.className = "ddDock";
        shade.hidden = true;
        shade.innerHTML = "<span></span>";
        document.body.appendChild(shade);
        window.getSelection()?.removeAllRanges();
      }
      if (!dragging) return;
      ev.preventDefault();
      lastX = ev.clientX; lastY = ev.clientY;
      const bar = $("dbDesign")?.getBoundingClientRect();
      const bottom = bar && bar.top > window.innerHeight / 2 ? bar.top : window.innerHeight;
      edge = lastY < 56 ? -12 : lastY > bottom - 56 ? 12 : 0;
      if (edge && !timer) timer = requestAnimationFrame(tick);
      show();
    };
    const onUp = ev => {
      if (ev.pointerId !== pid) return;
      end();
      if (!dragging) return;
      onDragged?.();
      if (drop && ev.type === "pointerup") place(id, drop.ref, drop.side, D.treeSide(drop.side, drop.rtl));
      else tell("Not moved.");
    };
    const onKey = ev => { if (ev.key === "Escape" && dragging) { ev.stopPropagation(); drop = null; end(); tell("Not moved."); } };
    window.addEventListener("pointermove", onMove, { passive: false });
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
    window.addEventListener("keydown", onKey, true);
  }

  /**
   * The line between two widgets side by side or one above the other: dragged, it gives one what it takes from the
   * other, as ArcGIS Dashboards' splitters do; with the arrow keys, two hundredths at a time. Drawn after the layout.
   */
  function addSplitters() {
    for (const n of document.querySelectorAll(".ddSplit")) n.remove();
    if (!page || !page.state.designing) return;
    const raw = page.state.raw;
    const nameIn = cell => { const f = cell.querySelector(".dbWidget[data-widget]"); return f ? shownName(widgetById(raw, f.dataset.widget)) : ""; };
    for (const stack of document.querySelectorAll("#dbLayout .dbStack")) {
      const cells = [...stack.children].filter(c => c.classList.contains("dbCell") && c.dbElement);
      if (cells.length < 2) continue;
      const along = stack.classList.contains("col") ? "width" : "height";
      cells.slice(0, -1).forEach((cellA, i) => {
        const cellB = cells[i + 1];
        const a = cellA.dbElement, b = cellB.dbElement;
        const share = el => Math.max(0.01, Number(el[along]) || 1);
        const s = document.createElement("div");
        s.className = `ddSplit ${along === "width" ? "v" : "h"}`;
        s.tabIndex = 0;
        s.setAttribute("role", "separator");
        s.setAttribute("aria-orientation", along === "width" ? "vertical" : "horizontal");
        s.setAttribute("aria-label", `Resize “${nameIn(cellA)}” and “${nameIn(cellB)}”`);
        s.setAttribute("aria-valuemin", "5");
        s.setAttribute("aria-valuemax", "95");
        const say = () => {
          const pct = Math.round(share(a) / (share(a) + share(b)) * 100);
          s.setAttribute("aria-valuenow", String(pct));
          s.setAttribute("aria-valuetext", `${nameIn(cellA)} ${pct}%, ${nameIn(cellB)} ${100 - pct}%`);
        };
        say();
        const total = () => cells.reduce((t, c) => t + share(c.dbElement), 0);
        const apply = (a0, b0, d) => {
          const pair = a0 + b0, least = 0.05 * total();
          const next = Math.max(least, Math.min(pair - least, a0 + d));
          a[along] = next; b[along] = pair - next;
          cellA.style.flex = `${a[along]} 1 0px`; cellB.style.flex = `${b[along]} 1 0px`;
          say();
        };
        let before = null;
        const keep = () => { if (before === null) before = JSON.stringify(raw); };
        const done = () => {
          undoable = { json: before, id: null, back: `“${nameIn(cellA)}” and “${nameIn(cellB)}” are their size again. Not saved yet.` };
          before = null;
          const label = s.getAttribute("aria-label"), focused = document.activeElement === s;
          changed(`“${nameIn(cellA)}” and “${nameIn(cellB)}” resized. Not saved yet.`, true);
          $("ddUndo").hidden = false;
          // The page is drawn again; the line the keys were on takes the focus back.
          if (focused) requestAnimationFrame(() => [...document.querySelectorAll(".ddSplit")].find(n => n.getAttribute("aria-label") === label)?.focus());
        };
        s.addEventListener("pointerdown", e => {
          if (e.button !== 0) return;
          e.preventDefault();
          s.setPointerCapture(e.pointerId);
          keep();
          const a0 = share(a), b0 = share(b), start = along === "width" ? e.clientX : e.clientY;
          const rtl = along === "width" && getComputedStyle(stack).direction === "rtl";
          const gaps = (cells.length - 1) * (parseFloat(getComputedStyle(stack).gap) || 0);
          const px = (along === "width" ? stack.clientWidth : stack.clientHeight) - gaps;
          let moved = false;
          s.classList.add("on");
          const move = ev => {
            const dpx = ((along === "width" ? ev.clientX : ev.clientY) - start) * (rtl ? -1 : 1);
            if (Math.abs(dpx) > 1) moved = true;
            apply(a0, b0, dpx / Math.max(1, px) * total());
          };
          const up = () => {
            s.removeEventListener("pointermove", move);
            s.removeEventListener("pointerup", up);
            s.removeEventListener("pointercancel", up);
            s.classList.remove("on");
            if (moved) done(); else before = null;
          };
          s.addEventListener("pointermove", move);
          s.addEventListener("pointerup", up);
          s.addEventListener("pointercancel", up);
        });
        // Keys move the line in place, as a drag does; the dashboard is drawn again once they are let go.
        s.addEventListener("keydown", e => {
          const rtl = along === "width" && getComputedStyle(stack).direction === "rtl";
          const back = along === "width" ? (rtl ? "ArrowRight" : "ArrowLeft") : "ArrowUp";
          const fore = along === "width" ? (rtl ? "ArrowLeft" : "ArrowRight") : "ArrowDown";
          const pair = share(a) + share(b);
          let d = null;
          if (e.key === back) d = -0.02 * total();
          else if (e.key === fore) d = 0.02 * total();
          else if (e.key === "Home") d = -pair;
          else if (e.key === "End") d = pair;
          if (d === null) return;
          e.preventDefault();
          keep();
          apply(share(a), share(b), d);
        });
        s.addEventListener("keyup", e => {
          if (before !== null && ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(e.key)) done();
        });
        cellA.appendChild(s);
      });
    }
  }

  function place(id, ref, side, coreSide = side) {
    const raw = page.state.raw;
    const w = widgetById(raw, id);
    moving = null;
    const before = JSON.stringify(raw), shape = layoutShape(raw);
    if (!D.placeWidget(raw, id, ref, coreSide)) { showTargets(); tell("It cannot go there.", true); return; }
    chosen = id;
    if (layoutShape(raw) === shape) {
      // Nothing moved: the layout goes back to the very object it was, new ids and all, and stays saved if it was.
      page.state.raw = JSON.parse(before);
      page.render(); markChosen();
      tell("It is already there.");
      frameButton("ddMove", id)?.focus();
      return;
    }
    undoable = { json: before, id, back: `“${shownName(w)}” is where it was. Not saved yet.` };
    changed(SAY_SIDE.moved(side, shownName(w), shownName(widgetById(raw, ref))), true);
    $("ddUndo").hidden = false;
    frameButton("ddMove", id)?.focus();
  }

  function duplicate(id) {
    const raw = page.state.raw;
    const copy = D.duplicateWidget(raw, id);
    if (!copy) return;
    chosen = copy.id;
    changed(`“${nameOf(widgetById(raw, id))}” duplicated as “${copy.name}”. Not saved yet.`);
    if (pane) draw();
    frameButton("ddCfg", copy.id)?.focus();
  }

  /** Deleted at once, with Undo beside the sentence until the next change (UX review D11). */
  function remove(id) {
    const raw = page.state.raw;
    const w = widgetById(raw, id);
    if (!w) return;
    undoable = { json: JSON.stringify(raw), id, name: nameOf(w) };
    D.removeWidget(raw, id);
    if (chosen === id) chosen = null;
    if (config && config.id === id) closeConfig();
    changed(`“${nameOf(w)}” deleted. Not saved yet.`, true);
    $("ddUndo").hidden = false;
    draw().then(() => $("ddUndo")?.focus());
  }

  // ----------------------------------------------------------------------------- adding: the element picker

  /** Where a new element goes, as the picker says it. */
  function goesSentence(where, ref) {
    const n = ref ? nameOf(widgetById(page.state.raw, ref)) : "";
    if (where === "side") return "It goes in the side panel.";
    if (where === "header") return "It goes in the header.";
    if (ref && where === "above") return `It goes above “${n}”.`;
    if (ref && where === "below") return `It goes below “${n}”.`;
    if (ref && where === "left") return `It goes left of “${n}”.`;
    if (ref && where === "right") return `It goes right of “${n}”.`;
    return "It goes at the end of the layout.";
  }

  /** What was added where, as the status line says it. */
  function addedSentence(name, where, ref) {
    const n = ref ? nameOf(widgetById(page.state.raw, ref)) : "";
    if (where === "side") return `“${name}” added to the side panel. Not saved yet.`;
    if (where === "header") return `“${name}” added to the header. Not saved yet.`;
    if (ref && where === "above") return `“${name}” added above “${n}”. Not saved yet.`;
    if (ref && where === "below") return `“${name}” added below “${n}”. Not saved yet.`;
    if (ref && where === "left") return `“${name}” added left of “${n}”. Not saved yet.`;
    if (ref && where === "right") return `“${name}” added right of “${n}”. Not saved yet.`;
    return `“${name}” added at the end of the layout. Not saved yet.`;
  }

  /** The kinds of element, for a place: the header and the side panel take selectors. */
  function openPicker(where, openerId) {
    const kinds = where.where === "header" || where.where === "side" ? MAKES.filter(t => SELECTOR.has(t)) : MAKES;
    let dlg = $("ddPicker");
    if (!dlg) {
      dlg = document.createElement("dialog");
      dlg.id = "ddPicker";
      dlg.setAttribute("aria-labelledby", "ddPickerTitle");
      document.body.appendChild(dlg);
    }
    dlg.innerHTML = `<div class="ddConfigHead"><h2 id="ddPickerTitle">Add an element</h2><button type="button" class="ddIcon" id="ddPickerClose" aria-label="Close">×</button></div>
      <p class="hint ddPickerWhere">${h(goesSentence(where.where, where.ref))}</p>
      <div class="ddKinds">${kinds.map(t => `<button type="button" id="ddKind-${t}" data-kind="${t}"><span class="ddKindIcon">${KIND_ICON[t] || ""}</span><span class="ddKindText"><strong>${h(D.typeName(t))}</strong><span class="hint">${h(KIND_HINTS[t] || "")}</span></span></button>`).join("")}</div>`;
    const back = () => { dlg.close(); (openerId && $(openerId) ? $(openerId) : document.querySelector(".ddTarget"))?.focus(); };
    $("ddPickerClose").addEventListener("click", back);
    dlg.oncancel = e => { e.preventDefault(); back(); };
    for (const b of dlg.querySelectorAll("[data-kind]")) b.addEventListener("click", () => { dlg.close(); addAt(b.dataset.kind, where); });
    // autofocus, so showModal puts focus on the first kind and nowhere before it (NVDA pass, ADR-354)
    dlg.querySelector("[data-kind]")?.setAttribute("autofocus", "");
    dlg.showModal();
    const list = dlg.querySelector(".ddKinds");
    const more = () => list.classList.toggle("ddMore", list.scrollTop + list.clientHeight < list.scrollHeight - 4);
    list.addEventListener("scroll", more, { passive: true });
    more();
  }

  /** A new element at a place; its configuration opens at once, and Cancel there takes it away again (INFERRED, ArcGIS's). */
  function addAt(type, where) {
    const raw = page.state.raw;
    const before = JSON.stringify(raw);
    const wasDirty = dirty;
    const made = template(type, raw);
    const { view } = D.containers(raw);
    if (where.where === "side") {
      view.sidebar = view.sidebar || { type: "sidebar", accessibleName: "Filters", selectors: [] };
      view.sidebar.selectors = view.sidebar.selectors || [];
      view.sidebar.selectors.push(made);
    } else if (where.where === "header") {
      const header = raw.desktopView ? (view.header = view.header || { type: "header", title: page.state.item.title, selectors: [] }) : (raw.headerPanel = raw.headerPanel || { type: "headerPanel", selectors: [] });
      header.selectors = header.selectors || [];
      header.selectors.push(made);
    } else {
      D.addWidget(raw, made, where.ref || null, where.ref ? (where.core || where.where) : "end");
    }
    chosen = made.id;
    if (pane === "add") pane = null;
    changed(addedSentence(made.name, where.where, where.ref));
    openConfig(made.id, null, { json: before, dirty: wasDirty, isNew: true });
  }

  // ----------------------------------------------------------------------------- configuring: the dialog

  /**
   * A widget's configuration, as ArcGIS opens it: a dialog with its sections at the side, their settings, and the
   * widget drawn as it will look. Done keeps the changes; Cancel and Escape put the dashboard back as it was.
   */
  function openConfig(id, openerId, from = null) {
    const raw = page.state.raw;
    if (!widgetById(raw, id)) return;
    sourceOpen = false;
    config = { id, json: from ? from.json : JSON.stringify(raw), dirty: from ? from.dirty : dirty, opener: openerId || null, isNew: !!(from && from.isNew), section: null };
    chosen = id;
    markChosen();
    let dlg = $("ddConfig");
    if (!dlg) {
      dlg = document.createElement("dialog");
      dlg.id = "ddConfig";
      dlg.setAttribute("aria-labelledby", "ddConfigTitle");
      document.body.appendChild(dlg);
      dlg.addEventListener("cancel", e => { e.preventDefault(); cancelConfig(); });
      dlg.addEventListener("input", e => {
        if (!e.target.closest("#ddWidget")) return;
        typed = true;
        showSaveState();
        checkForm(dlg);
      });
    }
    dlg.innerHTML = `<div class="ddConfigHead"><h2 id="ddConfigTitle"></h2><button type="button" class="ddIcon" id="ddConfigClose" aria-label="Cancel and close">×</button></div>
      <div class="ddConfigMain">
        <nav id="ddConfigNav" aria-label="Sections"></nav>
        <div id="ddWidget" class="ddConfigForm"></div>
        <div class="ddConfigPreview" aria-label="Preview" role="region">
          <button type="button" id="ddPreviewToggle" class="ddPhoneOnly" aria-expanded="false" aria-controls="ddPreviewBody">Preview</button>
          <div id="ddPreviewBody"><div id="ddPreview"></div>
          <details id="ddDataTable"><summary>Data table</summary><div id="ddTable" class="ddTable" tabindex="0" role="region" aria-label="Data table"></div></details></div></div>
      </div>
      <div class="ddConfigFoot"><button type="button" class="danger" id="ddRemove">Delete widget</button><span class="ddGrow"></span><p id="ddConfigSays" class="hint" role="status" aria-live="polite"></p>
        <button type="button" id="ddConfigCancel">Cancel</button><button type="button" class="primary" id="ddConfigDone">Done</button></div>`;
    $("ddConfigClose").addEventListener("click", cancelConfig);
    $("ddConfigCancel").addEventListener("click", cancelConfig);
    $("ddConfigDone").addEventListener("click", () => {
      if ($("ddConfigDone").getAttribute("aria-disabled") === "true") { $("ddConfigSays").textContent = NOTHING_YET; return; }
      finishConfig();
    });
    $("ddDataTable").addEventListener("toggle", showTable);
    $("ddPreviewToggle").addEventListener("click", () => {
      const open = $("ddPreviewToggle").getAttribute("aria-expanded") !== "true";
      $("ddPreviewToggle").setAttribute("aria-expanded", String(open));
      dlg.classList.toggle("ddPreviewOpen", open);
    });
    $("ddWidget").addEventListener("scroll", followSection, { passive: true });
    $("ddWidget").addEventListener("focusin", e => {
      const sec = e.target.closest(".ddSec");
      if (!sec || !config) return;
      config.section = sec.id.replace("ddSec-", "");
      for (const o of document.querySelectorAll("#ddConfigNav [data-sec]")) o.setAttribute("aria-current", String(o.dataset.sec === config.section));
    });
    // The dialog is named before it opens and takes the focus itself, so a screen reader hears its name once and then
    // the first field; showModal used to land on the close button first (NVDA pass, ADR-354).
    const opened = widgetById(raw, id);
    titleConfig(opened);
    dlg.tabIndex = -1;
    dlg.setAttribute("autofocus", "");
    dlg.showModal();
    draw().then(() => {
      const form = $("ddWidget");
      const first = form && form.querySelector(".ddSec input:not([type=hidden]), .ddSec select, .ddSec textarea, .ddSec button");
      (first || $("ddName") || $("ddConfigNav")?.querySelector("button"))?.focus({ preventScroll: true });
      if (form) form.scrollTop = 0;
      followSection();
    });
  }

  /** The dialog's title: the kind in the reader's language, the name as its author wrote it. */
  function titleConfig(w) {
    $("ddConfigTitle").innerHTML = w.name ? `<span>${h(D.typeName(w.type))}</span>: <span translate="no">${h(w.name)}</span>` : h(D.typeName(w.type));
  }

  async function drawConfig(raw) {
    const w = widgetById(raw, config.id);
    if (!w) return;
    titleConfig(w);
    const sections = await widgetForm(raw, w);
    const keep = $("ddWidget").scrollTop;
    $("ddWidget").innerHTML = sections.map(x => `<section class="ddSec" id="ddSec-${x.key}" aria-labelledby="ddSecT-${x.key}"><h3 id="ddSecT-${x.key}" tabindex="-1">${h(x.title)}</h3>${x.html}</section>`).join("");
    $("ddWidget").scrollTop = keep;
    const current = config.section && sections.some(x => x.key === config.section) ? config.section : sections[0] && sections[0].key;
    $("ddConfigNav").innerHTML = sections.map(x => `<button type="button" id="ddNav-${x.key}" data-sec="${x.key}" aria-controls="ddSec-${x.key}" aria-current="${x.key === current}">${h(x.title)}</button>`).join("");
    for (const b of $("ddConfigNav").querySelectorAll("[data-sec]")) {
      b.addEventListener("click", () => {
        config.section = b.dataset.sec;
        for (const o of $("ddConfigNav").querySelectorAll("[data-sec]")) o.setAttribute("aria-current", String(o === b));
        const head = $(`ddSecT-${b.dataset.sec}`);
        head?.scrollIntoView({ block: "start" });
        head?.focus({ preventScroll: true });
      });
    }
    page.preview(config.id, $("ddPreview"));
    showTable();
    showDoneState();
  }

  const NOTHING_YET = "Nothing has changed yet. Cancel closes without changes.";

  /** Done can be pressed once the widget differs from what it was when the dialog opened, or when it is new (ADR-356). */
  function showDoneState() {
    const done = $("ddConfigDone");
    if (!done || !config) return;
    const any = config.isNew || typed || JSON.stringify(page.state.raw) !== config.json;
    if (any) {
      done.removeAttribute("aria-disabled");
      done.removeAttribute("aria-describedby");
      if ($("ddConfigSays") && $("ddConfigSays").textContent === NOTHING_YET) $("ddConfigSays").textContent = "";
    } else {
      done.setAttribute("aria-disabled", "true");
      done.setAttribute("aria-describedby", "ddConfigSays");
    }
  }

  /** The data table under the preview is read only while it is open: it queries what the widget draws. */
  function showTable() {
    const box = $("ddDataTable");
    if (!box || !config || !box.open || !page.dataTable) return;
    page.dataTable(config.id, $("ddTable"));
  }

  /** The section in view is the one marked in the list. */
  function followSection() {
    const form = $("ddWidget");
    if (!form || !config) return;
    const top = form.getBoundingClientRect().top + 24;
    let current = null;
    for (const sec of form.querySelectorAll(".ddSec")) if (sec.getBoundingClientRect().top <= top) current = sec.id.replace("ddSec-", "");
    if (!current) current = form.querySelector(".ddSec")?.id.replace("ddSec-", "");
    config.section = current;
    for (const o of document.querySelectorAll("#ddConfigNav [data-sec]")) o.setAttribute("aria-current", String(o.dataset.sec === current));
    document.querySelector('#ddConfigNav [aria-current="true"]')?.scrollIntoView({ block: "nearest", inline: "nearest" });
  }

  function finishConfig() {
    const dlg = $("ddConfig");
    const active = document.activeElement;
    if (active && dlg.contains(active) && /^(INPUT|SELECT|TEXTAREA)$/.test(active.tagName)) active.blur();
    const wrong = checkForm(dlg);
    if (wrong.length) {
      tell(wrong.length === 1 ? `One setting needs fixing — ${wrong[0].label}: ${wrong[0].message}` : `${wrong.length} settings need fixing — ${wrong[0].label}: ${wrong[0].message}`, true);
      wrong[0].el.focus();
      return;
    }
    const id = config.id;
    const any = JSON.stringify(page.state.raw) !== config.json;
    const opener = config.opener, isNew = config.isNew;
    closeConfig();
    page.render();
    const name = nameOf(widgetById(page.state.raw, id));
    const outcome = isNew ? `“${name}” added. Not saved yet.` : any ? `${name}: configured. Not saved yet.` : `${name}: nothing changed.`;
    tell("");
    draw().then(() => { ((opener && $(opener)) || frameButton("ddCfg", id))?.focus(); afterClose(outcome); });
  }

  function cancelConfig() {
    if (!config) return;
    const { id, json, opener, isNew } = config;
    const wasDirty = config.dirty;
    const name = nameOf(widgetById(page.state.raw, id));
    const any = JSON.stringify(page.state.raw) !== json;
    closeConfig();
    if (any) {
      page.state.raw = JSON.parse(json);
      dirty = wasDirty;
      typed = false;
      page.render();
      showSaveState();
      if ($("ddSaved")) $("ddSaved").textContent = dirty ? "Not saved" : "";
    } else {
      page.render();
    }
    const outcome = any ? (isNew ? `“${name}” was not added.` : `Changes to “${name}” were cancelled.`) : "";
    tell("");
    if (isNew) chosen = null;
    draw().then(() => { ((opener && $(opener)) || frameButton("ddCfg", id) || document.querySelector(".ddTarget") || $("ddRail-add"))?.focus(); afterClose(outcome); });
  }

  /**
   * The status line is outside the modal dialog, so it is hidden from a screen reader while the dialog is open, and a
   * change made in the moment the dialog closes was dropped by NVDA while it rebuilt its copy of the page. The outcome is
   * said once the focus is back and the page has settled.
   */
  function afterClose(text) {
    if (text) setTimeout(() => tell(text), 250);
  }

  function closeConfig() {
    const dlg = $("ddConfig");
    config = null;
    if (dlg && dlg.open) dlg.close();
  }

  /** The header's links as the text box shows them: "name | address", one a line. */
  function linksText(header) {
    if (!header) return "";
    return [...(header.menuLinks || []), ...(header.menuContents || [])].filter(l => l && (l.key || l.link)).map(l => `${l.key || ""} | ${l.link || ""}`).join("\n");
  }

  /** What a date selector's named periods offer a viewer, in the order the page shows them, and what is chosen first. */
  function dateHint(defined) {
    const named = D.dateOptions({ definedOptions: defined });
    if (!named) return "This selector names no periods the page can use.";
    const names = named.options.map(o => o.label);
    if (named.none) names[named.nonePlacement === "last" ? "push" : "unshift"](named.noneLabel);
    const first = named.first ? named.options[0].label : named.none ? named.noneLabel : null;
    return `Viewers choose from: ${names.join(", ")}.${first ? ` ${first} is chosen when the dashboard opens.` : ""} The periods are kept as they are; choose another kind to replace them.`;
  }

  /** The names of a dashboard's URL parameters. */
  function urlNames(raw) {
    const list = (raw.desktopView ? raw.desktopView.urlParameters : raw.urlParameters) || [];
    return list.map(p => p && (p.label || p.name)).filter(n => typeof n === "string" && n.trim());
  }

  /** Whether a widget is one of the header's selectors, which the layout does not place. */
  function isHeaderWidget(id) {
    const raw = page.state.raw;
    const header = D.containers(raw).view.header || raw.headerPanel;
    const side = sideOf(raw);
    return !!(header && (header.selectors || []).some(x => x && x.id === id)) || !!(side && (side.selectors || []).some(x => x && x.id === id));
  }

  /**
   * The chosen widget's settings, by its type, in sections as ArcGIS's configuration has them (ADR-354): an array of
   * `{ key, title, html }`, empty sections left out.
   */
  async function widgetForm(raw, w) {
    const known = MAKES.includes(w.type);
    const main = (w.datasets || []).find(d => d.name === "main") || null;
    const source = main ? main.dataSource : null;
    const fields = await fieldsOf(source);
    // An identifier is one value per feature, never a category (third design review): the object id and global id
    // fields, by type and by the names ArcGIS gives them, are left out of the category list.
    const identifier = f => /OID|GlobalID/.test(f.type) || /^(objectid|globalid|fid)$/i.test(f.name);
    const fieldOptions = (pick, numeric = false, chosenName = "") => fields.filter(f => !numeric || /Integer|Double|Single|OID/.test(f.type))
      .filter(f => pick !== "group" || !identifier(f))
      .map(f => `<option value="${h(f.name)}"${f.name === chosenName ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("");
    const stat = main && main.statisticDefinitions && main.statisticDefinitions[0];
    const sec = { data: "", series: "", look: "", catAxis: "", valAxis: "", guides: "", general: "", actions: "", access: "", layout: "" };
    sec.general = `<div class="field"><label for="ddName">Name</label><input id="ddName" type="text" maxlength="120" value="${h(w.name || "")}"></div>
      ${SELECTOR.has(w.type) || w.type === "richTextWidget" ? "" : `<div class="field"><label for="ddCaption">Title shown on the widget</label><input id="ddCaption" type="text" maxlength="200" value="${h(D.stripTags(w.caption || ""))}"></div>`}
      ${!known ? `<p class="hint">This designer does not edit a ${h(D.typeName(w.type))}; it is kept as it is.</p>` : ""}`;
    let html = "";

    if (DATA.has(w.type)) html += await sourceField(raw, source);
    // The filter follows the layer, as in ArcGIS's Data options.
    if (DATA.has(w.type) && main && source && fields.length) html += filterField(main, fields);

    if (["indicatorWidget", "gaugeWidget", "pieChartWidget"].includes(w.type) && source) {
      html += `<div class="field"><label for="ddStat">Statistic</label><select id="ddStat">${STATISTICS.map(([k, l]) => `<option value="${k}"${stat && stat.statisticType === k ? " selected" : ""}>${l}</option>`).join("")}</select></div>
        <div class="field"><label for="ddStatField">Of the field</label><select id="ddStatField">${fieldOptions("stat", !(stat && stat.statisticType === "count") && !!stat, stat ? stat.onStatisticField : "")}</select></div>`;
    }
    if (["pieChartWidget", "categorySelectorWidget"].includes(w.type) && source) {
      html += `<div class="field"><label for="ddGroup">Category field</label><select id="ddGroup"><option value="">Choose a field</option>${fieldOptions("group", false, (main.groupByFields || [])[0] || "")}</select></div>`;
    }
    if (w.type === "serialChartWidget" && source) {
      const parts = chartForm(w, fields, fieldOptions, identifier, stat);
      html += parts.data;
      sec.series = parts.series;
      sec.look += parts.chart;
    }
    if (w.type === "categorySelectorWidget") {
      const shown = w.displayType === "button_bar" ? "button_bar" : w.presentationMode === "dropdown" || !w.displayType ? "dropdown" : "list";
      sec.look += `<div class="field">${segmented("ddCatShow", "Shown as", [["dropdown", "Drop-down"], ["list", "List"], ["button_bar", "Buttons"]], shown)}</div>`;
    }
    if ((w.type === "categorySelectorWidget" || w.type === "listWidget") && source) {
      html += `<div class="field">${toggle("ddSearch", "Show a search box", w.showFilter === true)}</div>`;
    }
    if (["indicatorWidget", "gaugeWidget"].includes(w.type) && source) sec.look += thresholdsField(w);
    if (w.type === "gaugeWidget") {
      const max = (w.datasets || []).find(d => d.name === "max");
      sec.look += `<div class="field"><label for="ddGaugeMax">Maximum</label><input id="ddGaugeMax" type="number" value="${h(max && max.type === "staticDataset" ? max.data : 100)}"></div>`;
    }
    if (w.type === "listWidget" && source) {
      html += `<div class="field"><label for="ddText">Each row shows</label><textarea id="ddText" rows="3" aria-describedby="ddTextHint">${h(w.text || "")}</textarea>
        <p class="hint" id="ddTextHint">HTML with a field in braces, as {field/${h((fields[1] || fields[0] || { name: "field" }).name)}}.</p></div>`;
    }
    if (["listWidget", "tableWidget", "detailsWidget"].includes(w.type) && source) {
      const [orderField, orderDir] = String((main.orderByFields || [])[0] || "").split(" ");
      html += `<div class="field"><label for="ddOrder">Sort by</label><select id="ddOrder"><option value="">The layer's order</option>${fieldOptions("order", false, orderField)}</select></div>
        ${orderField ? `<div class="field">${segmented("ddOrderDir", "Order", [["asc", "Ascending"], ["desc", "Descending"]], /^desc$/i.test(orderDir || "") ? "desc" : "asc")}</div>` : ""}
        <div class="field"><label for="ddMax">At most this many</label><input id="ddMax" type="number" min="1" max="50000" value="${h(main.maxFeatures || (w.type === "detailsWidget" ? 10 : 100))}"></div>`;
    }
    if (w.type === "tableWidget" && source) {
      const shown = new Set(((w.dataSettings && w.dataSettings.valueFields) || (w.fieldInfos || []).map(f => f.fieldName)));
      html += `<fieldset><legend>Columns</legend>${fields.map((f, i) => `<label><input type="checkbox" id="ddCol-${i}" data-col="${h(f.name)}"${shown.has(f.name) ? " checked" : ""}> ${h(f.alias || f.name)}</label>`).join("<br>")}</fieldset>`;
    }
    if (w.type === "richTextWidget") {
      html += `<div class="field"><label for="ddText">Text (HTML; scripts are removed)</label><textarea id="ddText" rows="6">${h(w.text || "")}</textarea></div>`;
    }
    if (w.type === "embeddedContentWidget") {
      html += `<div class="field"><label for="ddUrl">Address</label><input id="ddUrl" type="url" value="${h(w.url || "")}"></div>
        <div class="field">${segmented("ddContent", "Content", [["image", "Image"], ["document", "Document"], ["video", "Video"]], w.contentType || "image")}</div>`;
    }
    if (w.type === "mapWidget") {
      html += `<div class="field"><label for="ddWebmap">Web map</label><select id="ddWebmap"><option value="">Choose a web map</option>${(webmapItems || []).map(m => `<option value="${h(m.id)}"${m.id === w.itemId ? " selected" : ""} translate="no">${h(m.title)}</option>`).join("")}</select></div>`;
      const tools = new Set((w.mapTools || []).filter(t => t && t.type).map(t => t.type));
      sec.look += `<fieldset class="ddSwitches"><legend>Tools on the map</legend>${MAP_TOOLS.map(([k, l]) => toggle(`ddTool-${k}`, l, tools.has(k), `data-tool="${k}"`)).join("")}
        ${toggle("ddToolMeasure", "Measure", w.showMeasureTool === true)}
        ${toggle("ddToolLocate", "My location", w.showLocate === true)}</fieldset>`;
    }
    if (w.type === "legendWidget") {
      const maps = allWidgets(raw).filter(x => x.type === "mapWidget");
      html += `<div class="field"><label for="ddLegendMap">Map</label><select id="ddLegendMap"><option value="">Choose a map widget</option>${maps.map(m => `<option value="${h(m.id)}"${m.id === w.mapWidgetId ? " selected" : ""} translate="no">${h(m.name)}</option>`).join("")}</select></div>`;
    }
    if (w.type === "categorySelectorWidget" || ["serialChartWidget", "pieChartWidget", "listWidget", "tableWidget"].includes(w.type)) {
      const multiple = w.type === "categorySelectorWidget" ? (w.selection || {}).type === "multiple" : w.actionMode === "multiSelection" || w.selectionMode === "multiple";
      sec.actions += `<div class="field">${segmented("ddMultiple", "Selection", [["single", "One at a time"], ["multiple", "Several"]], multiple ? "multiple" : "single")}</div>`;
    }
    if (w.type === "numericSelectorWidget") {
      const c = w.constraint || {};
      const single = w.selectionType === "single";
      html += `<div class="field">${segmented("ddNumKind", "Choose", [["range", "A range"], ["single", "One value"]], single ? "single" : "range")}</div>
        ${single ? `<div class="field">${segmented("ddNumOp", "Matches", [["equal", "Equal to"], ["greater_or_equal", "At least"], ["less_or_equal", "At most"]], w.operator || "equal")}</div>` : ""}
        <div class="field">${segmented("ddNumShow", "Shown as", [["spinner", "Number boxes"], ["slider", "Slider"], ["combination", "Both"]], w.displayType || "spinner")}</div>
        <div class="row"><div class="field"><label for="ddNumMin">Lowest</label><input id="ddNumMin" type="number" value="${h(c.lowerLimit ?? "")}" aria-describedby="ddNumMinErr"><p class="ddErr" id="ddNumMinErr" hidden></p></div>
        <div class="field"><label for="ddNumMax">Highest</label><input id="ddNumMax" type="number" value="${h(c.upperLimit ?? "")}" aria-describedby="ddNumMaxErr"><p class="ddErr" id="ddNumMaxErr" hidden></p></div>
        <div class="field"><label for="ddNumStep">Step</label><input id="ddNumStep" type="number" min="0" value="${h(w.increment ?? 1)}" aria-describedby="ddNumStepErr"><p class="ddErr" id="ddNumStepErr" hidden></p></div></div>
        <div class="row"><div class="field"><label for="ddNumFirst">${single ? "Starts at" : "Starts from"}</label><input id="ddNumFirst" type="number" value="${h(w.firstDefault ?? "")}" aria-describedby="ddNumHint ddNumFirstErr"><p class="ddErr" id="ddNumFirstErr" hidden></p></div>
        ${single ? "" : `<div class="field"><label for="ddNumSecond">Starts up to</label><input id="ddNumSecond" type="number" value="${h(w.secondDefault ?? "")}" aria-describedby="ddNumHint ddNumSecondErr"><p class="ddErr" id="ddNumSecondErr" hidden></p></div>`}</div>
        <p class="hint" id="ddNumHint">Leave empty to start with no filter. A starting value filters as soon as the dashboard opens.</p>`;
    }
    if (w.type === "dateSelectorWidget") {
      const s = w.datePickerOption || {};
      const named = !!w.definedOptions;
      html += `<div class="field">${segmented("ddDateKind", "Choose", [["range", "A range"], ["single", "One day"], ["named", "Named period"]], named ? "named" : s.selectionType === "single" ? "single" : "range", 'aria-describedby="ddDateHint"')}
        <p class="hint" id="ddDateHint">${named ? h(dateHint(w.definedOptions)) : "Viewers pick the days on a calendar."}</p></div>`;
    }
    if (DATA.has(w.type) && w.type !== "categorySelectorWidget" && main && source) {
      const summary = ["serialChartWidget", "pieChartWidget", "indicatorWidget", "gaugeWidget"].includes(w.type);
      sec.general += `<fieldset class="ddSwitches"><legend>Downloads</legend>
        ${toggle("ddDlData", "Viewers may download its data as CSV", main.allowSourceDownload === true)}
        ${summary ? toggle("ddDlSummary", "Viewers may download its summary as CSV", main.allowSummaryDownload === true) : ""}</fieldset>`;
    }
    if (["listWidget", "tableWidget"].includes(w.type) && source) sec.look += formattingField(w);
    if (SOURCE_CAPABLE.has(w.type)) sec.actions += await targetsField(raw, w);
    if (w.type === "serialChartWidget" && source) {
      const axes = D.chartAxes(w);
      sec.catAxis = axisFields(0, axes.category);
      sec.valAxis = axisFields(1, axes.value);
      sec.guides = guidesField(w);
    }
    // What a screen reader calls the widget (ArcGIS's Accessibility, `accessibleName`); empty, it is the title.
    if (known && !SELECTOR.has(w.type)) {
      sec.access = `<div class="field"><label for="ddAccName">Accessible name</label><input id="ddAccName" type="text" maxlength="200" value="${h(typeof w.accessibleName === "string" ? w.accessibleName : "")}" placeholder="${h(D.stripTags(w.caption || "") || w.name || D.typeName(w.type))}" aria-describedby="ddAccHint">
        <p class="hint" id="ddAccHint">What a screen reader says for this widget. Left empty, it says the title.</p></div>`;
    }
    sec.data = html;

    const headerOne = isHeaderWidget(w.id);
    const { root } = D.containers(raw);
    const holder = headerOne ? null : D.findElement(root, w.id);
    const tab = headerOne ? null : D.tabOf(raw, w.id);
    // Sizes are the tabs' own when the widget is a tab of its own; in a tab with others, its place among them.
    const sized = holder && holder.parent && holder.parent.type === "tabsLayoutElement" ? D.findParentOf(root, holder.parent) : holder;
    const across = sized && sized.parent && D.isStackType(sized.parent.type) ? sized.parent.orientation : null;
    const [grow, shrink] = across === "row" ? ["Taller", "Shorter"] : ["Wider", "Narrower"];
    const layoutIds = new Set(D.layoutIds(D.read(raw).layout));
    const sameTabs = id => { const t = D.tabOf(raw, id); return !!(tab && t && t.tabs === tab.tabs); };
    const tabChoices = allWidgets(raw).filter(x => x.id !== w.id && layoutIds.has(x.id) && !sameTabs(x.id));
    sec.layout = `
        ${headerOne ? `<p class="hint">It is in the dashboard's header or side panel, which keep their selectors in order. A wide screen shows the side panel at the side; a phone shows both behind Filters.</p>` : `
        ${tab ? `<div class="field"><label for="ddTabName">Tab name</label><input id="ddTabName" type="text" maxlength="120" value="${h(tab.tab.tabName || "")}" placeholder="${h(w.name || D.typeName(w.type))}" aria-describedby="ddTabHint">
          <p class="hint" id="ddTabHint">It is tab ${tab.index + 1} of ${tab.tabs.elements.length}. Viewers see one tab at a time. Left empty, the tab shows the widget's name.</p></div>` : ""}
        <div class="row">
          <button type="button" id="ddEarlier"${tab && tab.index === 0 ? ` aria-disabled="true"` : ""}>${tab ? "Move tab left" : `Move ${across === "row" ? "up" : "left"}`}</button><button type="button" id="ddLater"${tab && tab.index === tab.tabs.elements.length - 1 ? ` aria-disabled="true"` : ""}>${tab ? "Move tab right" : `Move ${across === "row" ? "down" : "right"}`}</button>
          ${across ? `<button type="button" id="ddWider">${tab ? (across === "row" ? "Tabs taller" : "Tabs wider") : grow}</button><button type="button" id="ddNarrower">${tab ? (across === "row" ? "Tabs shorter" : "Tabs narrower") : shrink}</button>` : ""}
          ${tab ? `<button type="button" id="ddUntab">Take out of the tabs</button>` : ""}
        </div>
        ${tabChoices.length ? `<div class="field"><label for="ddTabOther">${tab ? "Add a tab with" : "Show as tabs with"}</label>
          <div class="row"><select id="ddTabOther" aria-describedby="ddTabOtherHint"><option value="">Choose a widget</option>${tabChoices.map(x => `<option value="${h(x.id)}"${x.name ? ' translate="no"' : ""}>${h(x.name || D.typeName(x.type))}</option>`).join("")}</select>
          <button type="button" id="ddTabAdd">${tab ? "Add the tab" : "Make tabs"}</button></div>
          <p class="hint" id="ddTabOtherHint">The widget you choose leaves its place and becomes a tab here.</p></div>` : ""}
        <p class="hint">Sizes apply on a wide screen; a phone stacks the widgets one under another.</p>`}`;
    const charts = ["serialChartWidget", "pieChartWidget"].includes(w.type);
    // ArcGIS's order (driven 2026-12-16): Data, Chart, Category axis, Value axis, Guides, Series, General, Actions, Accessibility.
    return [["data", "Data"], ["look", charts ? "Chart" : "Appearance"], ["catAxis", "Category axis"], ["valAxis", "Value axis"], ["guides", "Guides"],
      ["series", "Series"], ["general", "General"], ["actions", "Actions"], ["access", "Accessibility"], ["layout", "Layout"]]
      .filter(([k]) => sec[k].trim()).map(([key, title]) => ({ key, title, html: sec[key] }));
  }


  /** Bars or a line, as a select's options. */
  const KINDS = [["bar", "Bars"], ["line", "Line"]];

  /**
   * A serial chart's data and series (ADR-320 §13). Bars or lines: the two series types the current family writes.
   * Smoothed lines and areas exist only in the classic family's graphs, so the designer does not write them (INFERRED,
   * §12). Categories come from grouped values — split into a series per value of a second field, or not — or from
   * each feature, with a series per number field: the two ways the corpus's charts with several series are made.
   */
  /**
   * A choice of a few, drawn as one row of buttons as ArcGIS draws it (a radio group to a screen reader): `options` is
   * `[value, label]`. Each input carries `data-*` from `attrs`, so one listener reads any of them.
   */
  function segmented(id, legend, options, value, attrs = "") {
    return `<fieldset class="ddSeg" id="${id}"><legend>${h(legend)}</legend><div class="ddSegRow">${options.map(([v, l], i) =>
      `<label><input type="radio" name="${id}" id="${id}-${i}" value="${h(v)}"${String(v) === String(value) ? " checked" : ""} ${attrs}><span>${h(l)}</span></label>`).join("")}</div></fieldset>`;
  }

  /** An on/off setting, drawn as a switch (a checkbox with role switch). */
  function toggle(id, label, checked, attrs = "") {
    return `<label class="ddSwitch" for="${id}"><span>${h(label)}</span><input type="checkbox" role="switch" id="${id}"${checked ? " checked" : ""} ${attrs}></label>`;
  }

  const given = v => v !== null && v !== undefined && v !== "";
  const outOfOrder = (lo, hi) => given(lo) && given(hi) && Number(lo) >= Number(hi);

  /** A serial chart axis's settings (ADR-356), as ArcGIS's Category axis and Value axis sections list them. */
  function axisFields(index, a) {
    const k = index === 0 ? "Cat" : "Val";
    const at = prop => `data-axis="${index}" data-prop="${prop}"`;
    const number = (prop, label, value, placeholder, hint = "") => `<div class="field"><label for="dd${k}${prop}">${h(label)}</label><input id="dd${k}${prop}" type="number" ${at(prop)} value="${value === null || value === undefined ? "" : h(value)}" placeholder="${h(placeholder)}"${hint ? ` aria-describedby="dd${k}${prop}Hint"` : ""}>${hint ? `<p class="hint" id="dd${k}${prop}Hint">${h(hint)}</p>` : ""}</div>`;
    return `<div class="field"><label for="dd${k}title">Title</label><input id="dd${k}title" type="text" maxlength="120" ${at("title")} value="${h(a.title)}"></div>
      ${index === 1 ? segmented(`dd${k}angle`, "Title orientation", [["270", "Upward"], ["90", "Downward"]], a.titleAngle === 90 ? "90" : "270", at("angle")) : ""}
      ${number("titleSize", "Title size (px)", a.titleSize, "Default")}
      ${index === 1 ? `${number("minimum", "Minimum value", a.minimum, "Automatic")}${number("maximum", "Maximum value", a.maximum, "Automatic", "Leave empty for the data to set it. A bar past a bound is cut at the edge.")}
        <p class="ddBad" id="dd${k}rangeErr"${outOfOrder(a.minimum, a.maximum) ? "" : " hidden"}>The minimum must be below the maximum.</p>
        ${toggle(`dd${k}integers`, "Integers only", a.integers, at("integers"))}` : ""}
      ${toggle(`dd${k}labels`, "Labels", a.labels, `${at("labels")} aria-label="${index === 0 ? "Category axis labels" : "Value axis labels"}"`)}
      ${toggle(`dd${k}grid`, "Grid lines", a.grid, `${at("grid")} aria-label="${index === 0 ? "Category axis grid lines" : "Value axis grid lines"}"`)}`;
  }

  /** A classic guide's colour as the current family writes one: a range's fill at its `fillAlpha`, a line's own. */
  function rgbaOf(g) {
    const range = g.toValue !== undefined && g.toValue !== null, hex = (range && g.fillColor) || g.lineColor;
    return /^#[0-9a-f]{6}$/i.test(hex || "") ? [1, 3, 5].map(o => parseInt(hex.slice(o, o + 2), 16)).concat(((range ? g.fillAlpha : g.lineAlpha) ?? 1) * 255) : hex;
  }

  /**
   * The value axis's guides (ADR-356): each a line at a value or a band between two, as ArcGIS writes them in the current
   * family (driven 2026-12-16): `start`, `end` for a range, `label.text` and its side, `name` (the hover text),
   * `above`, and the line's colour and width in `style`.
   */
  // A range whose end was cleared is still a range, and what a change of type replaced comes back with the type, for as
  // long as the page is open.
  const openRanges = new WeakSet(), replacedGuide = new WeakMap();

  function guidesField(w) {
    // Read without writing: opening the dialog must not give the chart axes it did not have.
    const cfgAxes = w.chartConfig && typeof w.chartConfig === "object" ? w.chartConfig.axes : null;
    const list = w.chartConfig && typeof w.chartConfig === "object"
      ? ((Array.isArray(cfgAxes) && cfgAxes[1] && Array.isArray(cfgAxes[1].guides)) ? cfgAxes[1].guides : [])
      : (Array.isArray(w.guides) ? w.guides : []).map(g => ({ start: g.value, end: g.toValue, label: { text: g.label || "" },
        style: { color: rgbaOf(g) }, above: g.above, name: g.balloonText || "" }));
    const own = w.chartConfig && typeof w.chartConfig === "object" ? list : (w.guides || []);
    const rows = list.map((g, i) => {
      const range = given(g.end) || openRanges.has(own[i]) || (g.style || {}).type === "esriSFS";
      const colour = Array.isArray(g.style && g.style.color) ? "#" + g.style.color.slice(0, 3).map(x => Number(x).toString(16).padStart(2, "0")).join("") : "#d6d6d6";
      const at = prop => `data-guide="${i}" data-prop="${prop}"`;
      return `<fieldset class="ddGuide"><legend>Guide ${i + 1}</legend>
        ${segmented(`ddGuideType-${i}`, "Type", [["single", "Single value"], ["range", "Range"]], range ? "range" : "single", at("type"))}
        <div class="row"><div class="field"><label for="ddGuideStart-${i}">${range ? "From" : "Value"}</label><input id="ddGuideStart-${i}" type="number" ${at("start")} value="${h(g.start ?? "")}"></div>
        ${range ? `<div class="field"><label for="ddGuideEnd-${i}">To</label><input id="ddGuideEnd-${i}" type="number" ${at("end")} value="${h(g.end ?? "")}"></div>` : ""}</div>
        <p class="ddBad" id="ddGuideErr-${i}"${given(g.start) && (!range || given(g.end)) ? " hidden" : ""}>${range ? "A range is drawn when it has both values." : "The guide is drawn when it has a value."}</p>
        <div class="field"><label for="ddGuideLabel-${i}">Label</label><input id="ddGuideLabel-${i}" type="text" maxlength="120" ${at("label")} value="${h((g.label && g.label.text) || "")}"></div>
        <div class="field"><label for="ddGuideHover-${i}">Hover text</label><input id="ddGuideHover-${i}" type="text" maxlength="120" ${at("name")} value="${h(g.name === "default" ? "" : g.name || "")}"></div>
        ${segmented(`ddGuideSide-${i}`, "Position", [["left", "Left"], ["right", "Right"]], g.label && g.label.horizontalAlignment === "right" ? "right" : "left", at("side"))}
        ${segmented(`ddGuideAbove-${i}`, "Display", [["back", "Behind the data"], ["front", "In front of the data"]], g.above === true ? "front" : "back", at("above"))}
        <div class="row"><div class="field"><label for="ddGuideColour-${i}">${range ? "Fill colour" : "Line colour"}</label><input id="ddGuideColour-${i}" type="color" ${at("colour")} value="${colour}"></div>
        ${range ? `<div class="field"><label for="ddGuideOpacity-${i}">Opacity, per cent</label><input id="ddGuideOpacity-${i}" type="number" min="0" max="100" ${at("opacity")} value="${Math.round(((g.style && g.style.color && g.style.color[3]) ?? 255) / 2.55)}"></div>`
          : `<div class="field"><label for="ddGuideWidth-${i}">Line thickness</label><input id="ddGuideWidth-${i}" type="number" min="1" max="10" ${at("width")} value="${h((g.style && g.style.width) || 2)}"></div>`}</div>
        <button type="button" class="danger" data-guide-remove="${i}">Remove guide ${i + 1}</button></fieldset>`;
    }).join("");
    return `${rows || `<p class="hint">No guides. A guide marks a value, such as a target, across the chart.</p>`}
      <button type="button" id="ddGuideAdd">Add a value guide</button>`;
  }

  // The dataset's filter (ADR-356). ArcGIS writes it as alternatives (an OR group) of conditions that must all hold
  // (AND groups) — every one of the 1,659 dataset filters of the 2026-12-16 corpus has that shape, 1,172 of them one
  // group of one rule. The operators offered are the ones the corpus uses, by the field's kind.
  const FILTER_OPS = {
    text: [["equal", "is equal to"], ["not_equal", "is not equal to"], ["is_in", "is one of"], ["contains", "contains"], ["not_contains", "does not contain"],
      ["begins_with", "starts with"], ["is_not_null", "has a value"], ["is_null", "has no value"]],
    number: [["equal", "="], ["not_equal", "≠"], ["greater", ">"], ["greater_or_equal", "≥"], ["less", "<"], ["less_or_equal", "≤"],
      ["is_not_null", "has a value"], ["is_null", "has no value"]],
    date: [["is_on", "is in"], ["is_within_last", "in the last"], ["is_not_null", "has a value"], ["is_null", "has no value"]],
  };
  const FILTER_PERIODS = [["today", "Today"], ["yesterday", "Yesterday"], ["thisWeek", "This week"], ["lastWeek", "Last week"],
    ["thisMonth", "This month"], ["lastMonth", "Last month"], ["thisYear", "This year"], ["lastYear", "Last year"]];
  const FILTER_UNITS = [["hour", "hours"], ["day", "days"], ["week", "weeks"], ["month", "months"], ["year", "years"]];
  const fieldKind = type => /Date|Timestamp/.test(type || "") ? "date" : /Integer|Double|Single|OID|Float|Long|Small|Big/i.test(type || "") ? "number" : "text";

  /** The filter's groups, read without writing: a rule found outside the two levels is kept and shown as written. */
  function filterGroups(ds) {
    const f = ds && ds.filter;
    if (!f || f.type !== "filterGroup" || !Array.isArray(f.rules)) return [];
    if (f.condition === "AND" && f.rules.every(r => r && r.type === "filterRule")) return [f.rules];
    return f.rules.map(g => g && g.type === "filterGroup" && Array.isArray(g.rules) ? g.rules : [g]);
  }

  function filterField(main, fields) {
    const groups = filterGroups(main);
    const usable = fields.filter(f => !/Geometry|Blob|Raster|Xml/.test(f.type));
    const ruleRow = (r, gi, ri) => {
      const id = `ddFlt-${gi}-${ri}`;
      const at = prop => `data-flt="${gi}.${ri}" data-prop="${prop}"`;
      const remove = `<button type="button" class="ddIcon" data-flt-remove="${gi}.${ri}" aria-label="${groups.length > 1 ? `Remove condition ${ri + 1} of alternative ${gi + 1}` : `Remove condition ${ri + 1}`}">×</button>`;
      const name = r && r.field && r.field.name;
      const f = usable.find(x => x.name === name);
      const kind = fieldKind((f && f.type) || (r && r.field && r.field.type));
      const ops = FILTER_OPS[kind];
      const c = (r && r.constraint) || {};
      if (!r || r.type !== "filterRule" || !f || !ops.some(([k]) => k === r.operator) || (kind === "date" && r.operator === "is_on" && c.type !== "period")) {
        let said = "";
        try { said = D.filterSql(r); } catch (e) { said = "a condition this designer cannot show"; }
        return `<div class="ddFltRow ddFltKept"><span>${h(said)}</span><span class="hint">Kept as written.</span>${remove}</div>`;
      }
      // Whole sentences, one with the alternative and one without, so each is translated whole.
      const many = groups.length > 1, n = ri + 1, m = gi + 1;
      const LABEL = {
        period: many ? `Period, condition ${n} of alternative ${m}` : `Period, condition ${n}`,
        count: many ? `How many, condition ${n} of alternative ${m}` : `How many, condition ${n}`,
        unit: many ? `Unit, condition ${n} of alternative ${m}` : `Unit, condition ${n}`,
        values: many ? `Values separated by commas, condition ${n} of alternative ${m}` : `Values separated by commas, condition ${n}`,
        value: many ? `Value, condition ${n} of alternative ${m}` : `Value, condition ${n}`,
        field: many ? `Field, condition ${n} of alternative ${m}` : `Field, condition ${n}`,
        operator: many ? `Operator, condition ${n} of alternative ${m}` : `Operator, condition ${n}`,
      };
      let value = "";
      if (r.operator === "is_on") {
        value = `<select id="${id}-value" ${at("period")} aria-label="${LABEL.period}">${FILTER_PERIODS.map(([k, l]) => `<option value="${k}"${c.value === k ? " selected" : ""}>${l}</option>`).join("")}</select>`;
      } else if (r.operator === "is_within_last") {
        value = `<input id="${id}-value" type="number" min="1" ${at("count")} value="${h(c.value ?? 7)}" aria-label="${LABEL.count}">
          <select id="${id}-unit" ${at("unit")} aria-label="${LABEL.unit}">${FILTER_UNITS.map(([k, l]) => `<option value="${k}"${(c.unit === k || (c.unit === "d" && k === "day")) ? " selected" : ""}>${l}</option>`).join("")}</select>`;
      } else if (r.operator === "is_in") {
        value = `<input id="${id}-value" type="text" ${at("values")} value="${h((Array.isArray(c.values) ? c.values : []).join(", "))}" aria-label="${LABEL.values}" placeholder="a, b, c">${Array.isArray(c.values) && c.values.length ? "" : `<p class="hint">Every feature passes until it has a value.</p>`}`;
      } else if (!/null$/.test(r.operator)) {
        value = `<input id="${id}-value" type="${kind === "number" ? "number" : "text"}" ${at("value")} value="${h(c.value ?? "")}" aria-label="${LABEL.value}">`;
      }
      return `<div class="ddFltRow">
        <select id="${id}-field" ${at("field")} aria-label="${LABEL.field}">${usable.map(x => `<option value="${h(x.name)}"${x.name === name ? " selected" : ""} translate="no">${h(x.alias || x.name)}</option>`).join("")}</select>
        <select id="${id}-op" ${at("operator")} aria-label="${LABEL.operator}">${ops.map(([k, l]) => `<option value="${k}"${r.operator === k ? " selected" : ""}>${h(l)}</option>`).join("")}</select>
        ${value}${remove}</div>`;
    };
    const body = groups.map((rules, gi) => `<fieldset class="ddClause"><legend>${gi === 0 ? "Features where all of these hold" : "Or where all of these hold"}</legend>
      ${rules.map((r, ri) => ruleRow(r, gi, ri)).join("")}
      <button type="button" data-flt-add="${gi}"${groups.length > 1 ? ` aria-label="Add a condition to alternative ${gi + 1}"` : ""}>Add a condition</button></fieldset>`).join("");
    if (!groups.length) return `<div class="ddRowLine ddFilter"><span id="ddFilterT">Filter</span><button type="button" id="ddFltAdd" aria-label="Add a filter">+ Filter</button></div>`;
    return `<div class="ddFilter" role="group" aria-labelledby="ddFilterT"><div class="ddRowLine"><span id="ddFilterT">Filter</span><button type="button" id="ddFltAdd" aria-label="Add an alternative (or)">+ Or</button></div>
      ${body}</div>`;
  }

  /** The filter written back in ArcGIS's shape: an OR group of AND groups; no groups, no filter. */
  function writeFilter(main, groups) {
    const kept = groups.map(rules => rules.filter(Boolean)).filter(rules => rules.length);
    if (!kept.length) { delete main.filter; return; }
    main.filter = { type: "filterGroup", condition: "OR", rules: kept.map(rules => ({ type: "filterGroup", condition: "AND", rules })) };
  }

  /** A new condition: the first field's, holding for every feature until it is given a value. */
  function newRule(fields) {
    const f = fields.find(x => !/OID|GlobalID|GUID/.test(x.type) && !/^(objectid|globalid|fid)$/i.test(x.name)) || fields[0];
    return { type: "filterRule", field: { name: f.name, type: f.type }, operator: "is_not_null", constraint: { type: "nil" } };
  }

  /** The constraint an operator takes, with what can be kept from the one before. */
  function constraintFor(op, kind, old) {
    if (/null$/.test(op)) return { type: "nil" };
    if (op === "is_on") return { type: "period", value: old && old.type === "period" ? old.value : "today" };
    if (op === "is_within_last") return { type: "relativeDate", unit: old && old.type === "relativeDate" ? old.unit : "day", value: old && old.type === "relativeDate" ? old.value : 7 };
    if (op === "is_in") return { type: "values", values: old && old.type === "value" && old.value !== undefined && old.value !== "" ? [old.value] : old && Array.isArray(old.values) ? old.values : [] };
    return { type: "value", value: old && old.type === "value" ? old.value : old && Array.isArray(old.values) && old.values.length ? old.values[0] : (kind === "number" ? 0 : "") };
  }

  function wireFilter(panel, w, edit) {
    const main = (w && w.datasets || []).find(d => d.name === "main");
    if (!main || !panel.querySelector(".ddFilter")) return;
    const groups = () => filterGroups(main).map(rules => rules.slice());
    $("ddFltAdd")?.addEventListener("click", async () => {
      const fields = (await fieldsOf(main.dataSource)).filter(f => !/Geometry|Blob|Raster|Xml/.test(f.type));
      if (!fields.length) return;
      const g = groups();
      g.push([newRule(fields)]);
      writeFilter(main, g);
      edit(g.length === 1 ? "filter added" : "alternative added");
      draw().then(() => $(`ddFlt-${g.length - 1}-0-field`)?.focus());
    });
    for (const b of panel.querySelectorAll("[data-flt-add]")) b.addEventListener("click", async () => {
      const fields = (await fieldsOf(main.dataSource)).filter(f => !/Geometry|Blob|Raster|Xml/.test(f.type));
      const gi = Number(b.dataset.fltAdd);
      const g = groups();
      g[gi].push(newRule(fields));
      writeFilter(main, g);
      edit("condition added");
      draw().then(() => $(`ddFlt-${gi}-${g[gi].length - 1}-field`)?.focus());
    });
    for (const b of panel.querySelectorAll("[data-flt-remove]")) b.addEventListener("click", () => {
      const [gi, ri] = b.dataset.fltRemove.split(".").map(Number);
      const g = groups();
      g[gi].splice(ri, 1);
      writeFilter(main, g);
      edit("condition removed");
      draw().then(() => ($(`ddFlt-${gi}-${Math.max(0, ri - 1)}-field`) || $("ddFltAdd"))?.focus());
    });
    // One listener on each control: wire() runs on every draw, so a listener on the panel would pile up.
    for (const el of panel.querySelectorAll("[data-flt]")) el.addEventListener("change", async () => {
      const [gi, ri] = el.dataset.flt.split(".").map(Number);
      const g = groups();
      const r = JSON.parse(JSON.stringify(g[gi][ri]));
      const prop = el.dataset.prop;
      const v = el.value;
      let redraw = false;
      if (prop === "field") {
        const f = (await fieldsOf(main.dataSource)).find(x => x.name === v);
        const before = fieldKind(r.field && r.field.type);
        r.field = { name: v, type: f ? f.type : (r.field && r.field.type) };
        if (fieldKind(r.field.type) !== before) { r.operator = "is_not_null"; r.constraint = { type: "nil" }; }
        redraw = true;
      } else if (prop === "operator") {
        r.operator = v;
        r.constraint = constraintFor(v, fieldKind(r.field && r.field.type), r.constraint);
        redraw = true;
      } else if (prop === "value") {
        r.constraint = { type: "value", value: fieldKind(r.field && r.field.type) === "number" ? (v === "" ? null : Number(v)) : v };
      } else if (prop === "values") {
        const kind = fieldKind(r.field && r.field.type);
        r.constraint = { type: "values", values: v.split(",").map(x => x.trim()).filter(x => x !== "").map(x => kind === "number" ? Number(x) : x) };
      } else if (prop === "period") {
        r.constraint = { type: "period", value: v };
      } else if (prop === "count") {
        r.constraint = { ...(r.constraint || {}), type: "relativeDate", value: Math.max(1, Number(v) || 1) };
      } else if (prop === "unit") {
        r.constraint = { ...(r.constraint || {}), type: "relativeDate", unit: v };
      }
      g[gi][ri] = r;
      writeFilter(main, g);
      edit("filter changed");
      if (redraw) draw();
    });
  }

  /** The axis a setting writes to, made in ArcGIS's shape when the chart has none yet (ADR-356). */
  function axisOf(w, index) {
    if (!w.chartConfig || typeof w.chartConfig !== "object") {
      const key = index === 0 ? "categoryAxis" : "valueAxis";
      return { classic: true, axis: (w[key] = w[key] && typeof w[key] === "object" ? w[key] : {}) };
    }
    const axes = w.chartConfig.axes = Array.isArray(w.chartConfig.axes) ? w.chartConfig.axes : [];
    for (let i = axes.length; i < 2; i++) {
      axes.push({ type: "chartAxis", visible: true, title: { ...TEXT("bold"), content: { ...TEXT("bold").content, angle: i === 1 ? 270 : 0, text: "" } },
        valueFormat: i === 0 ? { type: "category", characterLimit: 11 } : { type: "number", intlOptions: { style: "decimal", notation: "standard", minimumFractionDigits: 0, maximumFractionDigits: 1 } },
        lineSymbol: { type: "esriSLS", style: "esriSLSSolid", width: 1 }, labels: TEXT("normal"),
        grid: { type: "esriSLS", style: "esriSLSSolid", width: 1 }, guides: [] });
    }
    return { classic: false, axis: axes[index] };
  }

  /** The value axis's guides, in the current family's shape; a classic chart's are read as such too. */
  function guidesOf(w) {
    if (w.chartConfig && typeof w.chartConfig === "object") {
      const { axis } = axisOf(w, 1);
      return (axis.guides = Array.isArray(axis.guides) ? axis.guides : []);
    }
    return (w.guides = Array.isArray(w.guides) ? w.guides : []).map(g => ({ start: g.value, end: g.toValue, label: { text: g.label || "" },
      style: { color: rgbaOf(g) }, above: g.above, name: g.balloonText || "" }));
  }

  /** One axis setting written (ADR-356): `prop` from the form, both families. */
  function setAxis(w, index, prop, value) {
    const { classic, axis } = axisOf(w, index);
    const num = v => (v === "" || v === null || !Number.isFinite(Number(v)) ? null : Number(v));
    if (classic) {
      const map = { title: "title", titleSize: "titleFontSize", angle: "titleRotation", minimum: "minimum", maximum: "maximum", integers: "integersOnly", labels: "labelsEnabled" };
      if (prop === "grid") { axis.gridAlpha = value ? 0.15 : 0; return; }
      const key = map[prop];
      if (!key) return;
      const v = ["titleSize", "angle", "minimum", "maximum"].includes(prop) ? num(value) : value;
      if (v === null) delete axis[key]; else axis[key] = v;
      return;
    }
    const title = axis.title = axis.title && typeof axis.title === "object" ? axis.title : { ...TEXT("bold") };
    title.content = title.content && typeof title.content === "object" ? title.content : { ...TEXT("bold").content };
    title.content.font = title.content.font && typeof title.content.font === "object" ? title.content.font : { family: "inherit", style: "normal", weight: "bold" };
    if (prop === "title") { title.visible = true; title.content.text = value; }
    else if (prop === "titleSize") { if (num(value) === null) delete title.content.font.size; else title.content.font.size = num(value); }
    else if (prop === "angle") title.content.angle = Number(value) === 90 ? 90 : 270;
    else if (prop === "minimum" || prop === "maximum") { if (num(value) === null) delete axis[prop]; else axis[prop] = num(value); }
    else if (prop === "integers") axis.integerOnlyValues = !!value;
    else if (prop === "labels") { axis.labels = axis.labels && typeof axis.labels === "object" ? axis.labels : TEXT("normal"); axis.labels.visible = !!value; }
    else if (prop === "grid") axis.grid = value ? { type: "esriSLS", style: "esriSLSSolid", width: 1 } : { type: "esriSLS", style: "esriSLSSolid", width: 0 };
  }

  /** One guide setting written (ADR-356). A classic chart's guides are kept in its own keys. */
  function setGuide(w, i, prop, value) {
    const current = !!(w.chartConfig && typeof w.chartConfig === "object");
    const list = current ? guidesOf(w) : (w.guides = Array.isArray(w.guides) ? w.guides : []);
    const g = list[i];
    if (!g) return;
    const num = v => (v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
    const rgb = hex => [1, 3, 5].map(o => parseInt(String(hex).slice(o, o + 2), 16) || 0);
    const was = replacedGuide.get(g);
    if (!current) {
      if (prop === "start") g.value = num(value);
      else if (prop === "end") g.toValue = num(value);
      else if (prop === "type") { 
        if (value === "range") { g.toValue = g.toValue ?? was ?? g.value; g.fillAlpha = g.fillAlpha || 0.3; openRanges.add(g); }
        else { replacedGuide.set(g, g.toValue ?? was); delete g.toValue; openRanges.delete(g); g.lineAlpha = g.lineAlpha || 1; }
      }
      else if (prop === "label") g.label = value;
      else if (prop === "name") g.balloonText = value;
      else if (prop === "side") g.position = value;
      else if (prop === "above") g.above = value === "front";
      else if (prop === "colour") { g.lineColor = value; g.color = value; g.fillColor = value; }
      else if (prop === "opacity") g.fillAlpha = Math.round(Math.max(0, Math.min(100, num(value) ?? 100))) / 100;
      else if (prop === "width") g.lineThickness = Math.max(1, Math.min(10, num(value) || 1));
      return;
    }
    g.style = g.style && typeof g.style === "object" ? g.style : { type: "esriSLS", style: "esriSLSSolid", color: [214, 214, 214, 255], width: 3 };
    g.label = g.label && typeof g.label === "object" ? g.label : { type: "esriTS", angle: 0, font: { family: "inherit", style: "normal", weight: "normal" }, text: "" };
    if (prop === "start") g.start = num(value);
    else if (prop === "end") g.end = num(value);
    // A range is a band: its style a fill, with the opacity in its colour, as ArcGIS keeps it (ADR-356 condition 3).
    else if (prop === "type") {
      const before = was || {};
      replacedGuide.set(g, { end: g.end ?? before.end, width: g.style.width ?? before.width, alpha: g.style.type === "esriSFS" ? g.style.color?.[3] : before.alpha });
      if (value === "range") { g.end = g.end ?? before.end ?? g.start; g.style = { type: "esriSFS", style: "esriSFSSolid", color: [...(g.style.color || [214, 214, 214]).slice(0, 3), before.alpha ?? g.style.color?.[3] ?? 255] }; }
      else { delete g.end; g.style = { type: "esriSLS", style: "esriSLSSolid", color: [...(g.style.color || [214, 214, 214]).slice(0, 3), 255], width: before.width ?? 3 }; }
    }
    else if (prop === "label") g.label.text = value;
    else if (prop === "name") g.name = value;
    else if (prop === "side") g.label.horizontalAlignment = value === "right" ? "right" : "left";
    else if (prop === "above") g.above = value === "front";
    else if (prop === "colour") g.style.color = [...rgb(value), g.style.color?.[3] ?? 255];
    else if (prop === "opacity") g.style.color = [...(g.style.color || [214, 214, 214]).slice(0, 3), Math.round(Math.max(0, Math.min(100, num(value) ?? 100)) * 2.55)];
    else if (prop === "width") g.style.width = Math.max(1, Math.min(10, num(value) || 1));
  }

  /** A field's error shown or put away, and the field marked and described by it. */
  function sayWrong(el, line, bad, mark = bad) {
    if (line) line.hidden = !bad;
    if (!el || !line) return;
    const by = (el.getAttribute("aria-describedby") || "").split(" ").filter(x => x && x !== line.id);
    if (bad) by.push(line.id);
    if (by.length) el.setAttribute("aria-describedby", by.join(" ")); else el.removeAttribute("aria-describedby");
    if (mark) el.setAttribute("aria-invalid", "true"); else el.removeAttribute("aria-invalid");
  }

  function chartForm(w, fields, fieldOptions, identifier, stat) {
    const mode = D.chartMode(w);
    if (mode === "fields") {
      return { data: `<p class="hint">Its categories are fields of the layer, as ArcGIS writes them. This designer keeps them as they are.</p>`, series: "", chart: "" };
    }
    const features = mode === "features";
    const main = (w.datasets || []).find(d => d.name === "main") || {};
    const series = (w.chartConfig && w.chartConfig.series) || [];
    let series_ = "";
    let chart = "";
    let html = `<div class="field">${segmented("ddChartMode", "Categories from", [["grouped", "Grouped values"], ["features", "Features"]], features ? "features" : "grouped", 'aria-describedby="ddChartModeHint"')}
      <p class="hint" id="ddChartModeHint">${features ? "Each feature is a category; each series draws one of its number fields." : "Each value of a field is a category, with a statistic of its features."}</p></div>`;
    if (!features) {
      const category = (main.groupByFields || [])[0] || "";
      const split = mode === "split" ? w.splitBy.fieldName : "";
      const splitChoices = fields.filter(f => /String|SmallInteger|Integer/.test(f.type) && !identifier(f) && f.name !== category);
      const kind = D.seriesDrawnAs(series.find(x => x && x.id !== "__split-by-template__") || (w.splitBy && w.splitBy.missingSeriesTemplate));
      html += `<div class="field"><label for="ddStat">Statistic</label><select id="ddStat">${STATISTICS.map(([k, l]) => `<option value="${k}"${stat && stat.statisticType === k ? " selected" : ""}>${l}</option>`).join("")}</select></div>
        <div class="field"><label for="ddStatField">Of the field</label><select id="ddStatField">${fieldOptions("stat", !(stat && stat.statisticType === "count") && !!stat, stat ? stat.onStatisticField : "")}</select></div>
        <div class="field"><label for="ddGroup">Category field</label><select id="ddGroup"><option value="">Choose a field</option>${fieldOptions("group", false, category)}</select></div>
        <div class="field"><label for="ddSplit">Split into series by</label><select id="ddSplit" aria-describedby="ddSplitHint"><option value="">No split: one series</option>${splitChoices.map(f => `<option value="${h(f.name)}"${f.name === split ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("")}</select>
          <p class="hint" id="ddSplitHint">${split ? `A series for each value of this field, up to ${D.MAX_SPLIT_SERIES}. A value added to the layer later is drawn in grey.` : "Each value of the field you choose becomes a series of its own, in its own colour."}</p></div>`;
      series_ = `<div class="field">${segmented("ddSeriesKind", "Drawn as", KINDS, kind === "line" ? "line" : "bar")}</div>`;
    } else {
      const category = (series[0] && series[0].x) || String((main.orderByFields || [])[0] || "").split(" ")[0];
      const numeric = fields.filter(f => /Integer|Double|Single/.test(f.type) && !identifier(f));
      const plain = fields.filter(f => !/Geometry|Blob|Raster|GlobalID|GUID|OID/.test(f.type) && !identifier(f));
      html += `<div class="field"><label for="ddFeatCat">Category field</label><select id="ddFeatCat"><option value="">Choose a field</option>${plain.map(f => `<option value="${h(f.name)}"${f.name === category ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("")}</select></div>`;
      const drawn = D.featureSeriesOf(w);
      const count = drawn.length;
      const full = numeric.length > 0 && numeric.every(f => drawn.some(x => x.field === f.name));
      drawn.forEach((x, i) => {
        const label = x.name || x.field || `${i + 1}`;
        series_ += `<div class="ddSeries" role="group" aria-labelledby="ddSerHead-${i}"><p class="ddSeriesHead" id="ddSerHead-${i}">Series ${i + 1}</p>
          <div class="row"><div class="field"><label for="ddSerField-${i}">Field</label><select id="ddSerField-${i}" data-ser-field="${i}">${numeric.map(f => `<option value="${h(f.name)}"${f.name === x.field ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("")}</select></div>
          <div class="field"><label for="ddSerName-${i}">Name</label><input id="ddSerName-${i}" data-ser-name="${i}" type="text" maxlength="120" value="${h(x.name)}"></div>
          <div class="field">${segmented(`ddSerKind-${i}`, "Drawn as", KINDS, x.kind === "line" ? "line" : "bar", `data-ser-kind="${i}"`)}</div></div>
          ${count > 1 ? `<button type="button" id="ddSerRemove-${i}" data-ser-remove="${i}" aria-label="Remove series ${i + 1}, ${h(label)}">Remove</button>` : ""}</div>`;
      });
      series_ += `<button type="button" id="ddSerAdd"${numeric.length && !full ? "" : " disabled"}${full ? ` aria-describedby="ddSerFull"` : ""}>Add a series</button>
        ${numeric.length ? "" : `<p class="hint">This layer has no number field to draw.</p>`}${full ? `<p class="hint" id="ddSerFull">Every number field of the layer is drawn. A series' Field can still be changed.</p>` : ""}`;
    }
    if (D.stackable(w)) {
      const stacking = D.stackingOf(w);
      chart = `<div class="field">${segmented("ddStack", "Series are drawn", [["sideBySide", "Side by side"], ["stacked", "Stacked"], ["stacked100", "Stacked 100%"]], stacking)}</div>`;
    }
    return { data: html, series: series_, chart };
  }

  /** The distinct values of a field, most frequent first, as the layer answers; empty when it does not. */
  async function valuesOf(source, field) {
    try {
      const layer = await page.layerFor(source);
      const body = await page.api(`${layer.url}/query`, { f: "json", where: "1=1", returnGeometry: "false", groupByFieldsForStatistics: field,
        outStatistics: JSON.stringify([{ statisticType: "count", onStatisticField: field, outStatisticFieldName: "N" }]), orderByFields: "N DESC" });
      return (body.features || []).map(x => {
        const a = x.attributes || {};
        return a[field] ?? a[Object.keys(a).find(k => k.toLowerCase() === field.toLowerCase())];
      }).filter(v => v !== null && v !== undefined && v !== "");
    } catch {
      return [];
    }
  }

  /** The widget's statistic's name, as ArcGIS writes it, after its kind and field. */
  function countOf(fields) {
    const oid = (fields.find(f => f.type === "esriFieldTypeOID") || { name: "OBJECTID" }).name;
    return { statisticType: "count", onStatisticField: oid, outStatisticFieldName: statName("count", oid) };
  }

  /**
   * Colour by value (D-501): up to three thresholds, each a lowest value and a colour. A gauge keeps them in
   * `colorThresholds`, which ArcGIS Dashboards draws (measured 2026-12-09); an indicator also as a formatting script,
   * because ArcGIS ignored `colorThresholds` on an indicator. An indicator whose script is the author's own is left alone.
   */
  function thresholdsField(w) {
    if (w.type === "indicatorWidget" && D.formattingScript(w) && !D.isThresholdScript(D.formattingScript(w))) {
      return `<fieldset><legend>Colour by value</legend><p class="hint">This indicator is coloured by its own Arcade expression, which the designer keeps as it is.</p></fieldset>`;
    }
    const rows = (Array.isArray(w.colorThresholds) ? w.colorThresholds : []).filter(t => t && Number.isFinite(Number(t.threshold)))
      .sort((a, b) => Number(a.threshold) - Number(b.threshold)).slice(0, 3);
    const hex = c => (/^#[0-9a-f]{6}$/i.test(String(c || "")) ? c : null);
    const fallback = i => `#${SLICES[(i + 1) % SLICES.length].slice(0, 3).map(n => n.toString(16).padStart(2, "0")).join("")}`;
    // Each band is numbered where it is seen and in its controls' names (UX review, 2026-12-09).
    return `<fieldset><legend>Colour by value</legend><p class="hint" id="ddThrHint">From each value up, the ${w.type === "gaugeWidget" ? "arc" : "number"} takes that band's colour. Each band starts above the one before; leave a band empty to not use it.</p>
      ${[0, 1, 2].map(i => {
        const t = rows[i] || {};
        const empty = t.threshold === undefined;
        return `<div class="row ddBand"><div class="field"><label for="ddThr-${i}">Band ${i + 1}, from</label><input id="ddThr-${i}" type="number" data-thr="${i}" aria-describedby="ddThrHint ddThrErr-${i}" value="${h(t.threshold ?? "")}"></div>
          <div class="field"><label for="ddThrC-${i}">Band ${i + 1}, colour</label><input id="ddThrC-${i}" type="color" data-thr-colour="${i}" aria-describedby="ddThrWarn-${i}"${empty ? ' class="ddEmptyBand"' : ""} value="${h(hex(t.color) || fallback(i))}"></div>
          <p class="ddErr" id="ddThrErr-${i}" hidden></p><p class="hint ddWarn" id="ddThrWarn-${i}" hidden></p></div>`;
      }).join("")}</fieldset>`;
  }

  /**
   * Advanced formatting (Arcade) for a list or a table: the script ArcGIS keeps in `expression` beside `arcadeEnabled`
   * (32 lists and 17 tables of the corpus), with Check, which runs it on an empty row and says whether it runs.
   */
  function formattingField(w) {
    const script = D.formattingScript(w) || "";
    return `<fieldset><legend>Advanced formatting</legend>
      <div class="field"><label for="ddArcade">Arcade expression</label><textarea id="ddArcade" rows="6" spellcheck="false" translate="no" aria-describedby="ddArcadeHint ddArcadeSaid">${h(script)}</textarea>
      <p class="hint" id="ddArcadeHint">It reads a row as <span translate="no">$datapoint</span> and returns a dictionary, as <span translate="no">return { textColor: '', backgroundColor: '', attributes: {} }</span>. Leave it empty for none.</p></div>
      <button type="button" id="ddArcadeCheck">Check</button> <span id="ddArcadeSaid" class="hint" role="status" aria-live="polite"></span></fieldset>`;
  }

  /** The bands as typed, checked; marks each wrong box and says why beside it. Answers the wrong ones. */
  function checkBandsForm(panel) {
    const boxes = [0, 1, 2].map(i => panel.querySelector(`[data-thr="${i}"]`));
    if (!boxes[0]) return [];
    const colours = [0, 1, 2].map(i => panel.querySelector(`[data-thr-colour="${i}"]`));
    const checked = D.checkBands(boxes.map(b => ({ text: b.value, bad: b.validity && b.validity.badInput })), colours.map(c => c.value),
      undefined, v => v.toLocaleString());
    const wrong = [];
    checked.forEach((c, i) => {
      say(boxes[i], $(`ddThrErr-${i}`), c.error);
      colours[i].classList.toggle("ddEmptyBand", boxes[i].value === "" && !c.error);
      const warn = $(`ddThrWarn-${i}`);
      warn.textContent = c.value !== null ? c.warning : "";
      warn.hidden = !warn.textContent;
      if (c.error) wrong.push({ el: boxes[i], label: `Band ${i + 1}`, message: c.error });
    });
    return wrong;
  }

  /** An error sentence beside a box: aria-invalid on it, the sentence in the paragraph it is described by. */
  function say(box, line, error) {
    if (!box || !line) return;
    line.textContent = error || "";
    line.hidden = !error;
    if (error) box.setAttribute("aria-invalid", "true"); else box.removeAttribute("aria-invalid");
  }

  /** The number selector's settings as typed, checked (UX review, 2026-12-09). Answers the wrong ones. */
  function checkNumberForm(panel) {
    const ids = { min: "ddNumMin", max: "ddNumMax", step: "ddNumStep", first: "ddNumFirst", second: "ddNumSecond" };
    if (!panel.querySelector("#ddNumMin")) return [];
    const read = id => { const el = panel.querySelector(`#${id}`); return el ? { text: el.value, bad: el.validity && el.validity.badInput } : null; };
    const errors = D.checkNumberSelector(Object.fromEntries(Object.entries(ids).map(([k, id]) => [k, read(id)])), v => v.toLocaleString());
    const names = { min: "Lowest", max: "Highest", step: "Step", first: "Starts from", second: "Starts up to" };
    const wrong = [];
    for (const [k, id] of Object.entries(ids)) {
      const el = panel.querySelector(`#${id}`);
      if (!el) continue;
      say(el, panel.querySelector(`#${id}Err`), errors[k]);
      if (errors[k]) wrong.push({ el, label: names[k], message: errors[k] });
    }
    return wrong;
  }

  /** Every check of the open form; Save is refused while any fails. */
  function checkForm(panel) {
    if (!panel) return [];
    return [...checkBandsForm(panel), ...checkNumberForm(panel)];
  }

  /** The bands from the form, written where each kind keeps them — only when every band is right. */
  function writeThresholds(w, panel) {
    if (checkBandsForm(panel).length) return false;
    const rows = [0, 1, 2].map(i => ({ v: panel.querySelector(`[data-thr="${i}"]`), c: panel.querySelector(`[data-thr-colour="${i}"]`) }))
      .filter(r => r.v && r.v.value !== "" && Number.isFinite(Number(r.v.value)))
      .map(r => ({ threshold: Number(r.v.value), color: r.c.value }));
    w.colorThresholds = rows;
    if (w.type === "indicatorWidget") thresholdExpression(w);
    return true;
  }

  /** An indicator's own colour script, rewritten from its thresholds and its statistic; removed when it has none. */
  function thresholdExpression(w) {
    if (w.type !== "indicatorWidget") return;
    const own = D.formattingScript(w);
    if (own && !D.isThresholdScript(own)) return;
    const rows = Array.isArray(w.colorThresholds) ? w.colorThresholds : [];
    if (!rows.length) { if (own) { delete w.expression; delete w.arcadeEnabled; } return; }
    const main = (w.datasets || []).find(d => d.name === "main");
    const stat = main && main.statisticDefinitions && main.statisticDefinitions[0];
    const text = name => D.stripTags((((w.defaultSettings || {})[name] || {}).textInfo || {}).text || "");
    w.arcadeEnabled = true;
    w.expression = D.thresholdScript(stat ? stat.outStatisticFieldName : statName("count", "OBJECTID"), rows, { top: text("topSection"), bottom: text("bottomSection") });
  }

  /** The layer picker: a map layer of the dashboard's maps, or a layer of a feature service item. */
  async function sourceField(raw, source) {
    const maps = await mapLayers(raw);
    const current = source ? D.sourceKey(source) : "";
    const itemId = source && source.type !== "layerDataSource" ? source.itemId : "";
    let layerSelect = "";
    let named = "";
    if (itemId) {
      const layers = await layersOfItem(itemId).catch(() => []);
      const svc = (services || []).find(x => x.id === itemId);
      const lyr = layers.find(l => Number(l.id) === Number(source.layerId));
      named = svc ? (layers.length > 1 && lyr ? `${svc.title} — ${lyr.name}` : svc.title) : (lyr ? lyr.name : "");
      layerSelect = `<div class="field"><label for="ddLayer">Layer</label><select id="ddLayer">${layers.map(l => `<option value="${l.id}"${Number(source.layerId) === Number(l.id) ? " selected" : ""} translate="no">${h(l.name)}</option>`).join("")}</select></div>`;
    }
    if (!itemId && source) {
      const m = maps.find(x => current === `map:${x.webmapId}:${x.opId}` || current === `map:${x.mapId}:${x.opId}`);
      named = m ? m.title : "";
    }
    const pick = `<div class="field"><label for="ddSource">Data</label><select id="ddSource"><option value="">Choose a layer</option>
      ${maps.length ? `<optgroup label="Layers of this dashboard's maps">${maps.map(m => {
        const key = `map:${m.webmapId}:${m.opId}`;
        const on = current === key || current === `map:${m.mapId}:${m.opId}`;
        return `<option value="${h(`map|${m.webmapId}|${m.opId}`)}"${on ? " selected" : ""} translate="no">${h(m.title)}</option>`;
      }).join("")}</optgroup>` : ""}
      <optgroup label="Feature layers">${(services || []).map(s => `<option value="${h(`item|${s.id}`)}"${s.id === itemId ? " selected" : ""} translate="no">${h(s.title)}</option>`).join("")}</optgroup>
      </select></div>${layerSelect}`;
    if (!named || sourceOpen) return pick;
    return `<div class="ddRowLine"><span>Layer: <strong>${h(named)}</strong></span><button type="button" id="ddSourceChange" aria-label="Change the layer, ${h(named)}">Change</button></div>`;
  }

  /** What a selection here filters: the other widgets' datasets and the maps' layers, with a field for number and date selectors. */
  async function targetsField(raw, w) {
    const candidates = [];
    for (const x of allWidgets(raw)) {
      if (x.id === w.id) continue;
      for (const d of x.datasets || []) if (d.type === "serviceDataset" && d.dataSource && d.dataSource.type !== "arcadeDataSource") candidates.push({ key: `${x.id}#${d.name}`, label: `${x.name}${d.name !== "main" ? ` (${d.name})` : ""}`, source: d.dataSource });
    }
    for (const m of await mapLayers(raw)) candidates.push({ key: `${m.mapId}#${m.opId}`, label: m.title, source: { type: "layerDataSource", itemId: m.webmapId, layerId: m.opId } });
    const filter = ((w.events || [])[0] || { actions: [] }).actions.find(a => a.type === "filter");
    const targets = new Map(((filter && filter.targets) || []).map(t => [t.targetId, t]));
    const needsField = D.isNumberSelector(w.type) || w.type === "dateSelectorWidget";
    const rows = [];
    for (const [i, c] of candidates.entries()) {
      const t = targets.get(c.key);
      let fieldPick = "";
      if (needsField && t) {
        const fields = (await fieldsOf(c.source)).filter(f => w.type === "dateSelectorWidget" ? /Date|Timestamp/.test(f.type) : /Integer|Double|Single|OID/.test(f.type));
        const now = ((t.fieldMap || [])[0] || {}).targetName || "";
        fieldPick = ` <label class="vh" for="ddTargetField-${i}">Field of ${h(c.label)}</label><select id="ddTargetField-${i}" data-target-field="${h(c.key)}"><option value="">Field…</option>${fields.map(f => `<option value="${h(f.name)}"${f.name === now ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("")}</select>`;
      }
      rows.push(`<div><label><input type="checkbox" id="ddTarget-${i}" data-target="${h(c.key)}"${t ? " checked" : ""}> <span translate="no">${h(c.label)}</span></label>${fieldPick}</div>`);
    }
    const mapActs = ["listWidget", "tableWidget"].includes(w.type) ? allWidgets(raw).filter(x => x.type === "mapWidget") : [];
    const acts = (w.events || []).flatMap(e => e.actions || []);
    const has = (type, mapId) => acts.some(a => a.type === type && (a.targets || []).some(t => t.targetId === mapId));
    return `<fieldset><legend>A selection here filters</legend>${rows.length ? rows.join("") : `<p class="hint">Nothing else on this dashboard reads data yet.</p>`}
      ${needsField ? `<p class="hint">Choose which field of each widget the ${w.type === "dateSelectorWidget" ? "dates" : "numbers"} are compared with.</p>` : ""}</fieldset>
      ${mapActs.map((m, i) => `<fieldset><legend>On the map “${h(m.name)}”</legend>
        <label><input type="checkbox" id="ddZoom-${i}" data-act="zoom" data-map="${h(m.id)}"${has("zoom", m.id) ? " checked" : ""}> Zoom to the selection</label><br>
        <label><input type="checkbox" id="ddFlash-${i}" data-act="flashGeometry" data-map="${h(m.id)}"${has("flashGeometry", m.id) ? " checked" : ""}> Flash it</label></fieldset>`).join("")}`;
  }

  // --------------------------------------------------------------------------------------------- edits

  function wire(panel) {
    const raw = page.state.raw;
    const w = chosen ? widgetById(raw, chosen) : null;
    const on = (id, event, fn) => {
      const el = $(id);
      if (!el) return;
      if (event === "change" && el.tagName === "SELECT" && SETTLING.has(id)) onSettled(el, fn);
      else el.addEventListener(event, fn);
    };

    on("ddTitle", "change", e => {
      const { view } = D.containers(raw);
      if (raw.desktopView) { view.header = view.header || { type: "header", selectors: [] }; view.header.title = e.target.value; }
      else { raw.headerPanel = raw.headerPanel || { type: "headerPanel", selectors: [] }; raw.headerPanel.title = e.target.value; }
      changed("Dashboard: title changed. Not saved yet.");
    });
    on("ddLinks", "change", e => {
      const lines = e.target.value.split(/\r?\n/).map(x => x.trim()).filter(Boolean);
      const links = [];
      const dropped = [];
      for (const line of lines) {
        const at = line.lastIndexOf("|");
        const key = at < 0 ? "" : line.slice(0, at).trim();
        const link = (at < 0 ? line : line.slice(at + 1)).trim();
        if (/^(https?:\/\/|mailto:)\S+$/i.test(link)) links.push({ key: key || link, link }); else dropped.push(line);
      }
      const { view } = D.containers(raw);
      const header = raw.desktopView ? (view.header = view.header || { type: "header", title: page.state.item.title, selectors: [] })
        : (raw.headerPanel = raw.headerPanel || { type: "headerPanel", selectors: [] });
      // The current family writes `menuContents`, the classic `menuLinks` (the corpus); the other is emptied so a link is not shown twice.
      if (raw.desktopView) { header.menuContents = links; if (header.menuLinks) header.menuLinks = []; } else { header.menuLinks = links; if (header.menuContents) header.menuContents = []; }
      // Counts after a colon, so no plural is built from pieces a translation cannot follow.
      changed(dropped.length ? `Dashboard: links in the header: ${links.length}. Lines left out, with no https, http or mailto address: ${dropped.length}. Not saved yet.`
        : `Dashboard: links in the header: ${links.length}. Not saved yet.`);
    });
    panel.querySelectorAll("[data-pick]").forEach(b => b.addEventListener("click", () => {
      if (b.dataset.pick !== chosen && stateSaid.bad) { stateSaid.text = ""; stateSaid.bad = false; }
      chosen = b.dataset.pick;
      markChosen();
      document.querySelector(`.dbWidget[data-widget="${CSS.escape(chosen)}"]`)?.scrollIntoView({ block: "nearest" });
      draw();
    }));
    if (!w) return;
    const stackedBefore = w.type === "serialChartWidget" && D.stackingOf(w) !== "sideBySide";
    const edit = what => changed(stackedBefore && D.stackingOf(w) === "sideBySide" && !D.stackable(w)
      ? `${w.name}: ${what}. Fewer than two series are drawn as bars, so they are no longer stacked. Not saved yet.` : `${w.name}: ${what}. Not saved yet.`);

    on("ddName", "change", e => { w.name = e.target.value.trim() || w.name; edit("changed"); draw(); });
    on("ddCaption", "change", e => { const t = e.target.value.trim(); w.caption = t ? `<h3>${h(t)}</h3>` : ""; edit("changed"); });
    on("ddSourceChange", "click", () => { sourceOpen = true; draw().then(() => $("ddSource")?.focus()); });
    on("ddSource", "change", async e => {
      const v = e.target.value;
      if (!v) return;
      sourceOpen = false;
      const [kind, a, b] = v.split("|");
      let source;
      if (kind === "map") source = { type: "layerDataSource", itemId: a, layerId: b };
      else {
        const layers = await layersOfItem(a);
        source = { type: "itemDataSource", itemId: a, layerId: layers.length ? layers[0].id : 0 };
      }
      await setSource(w, source);
      const main = w.datasets.find(d => d.name === "main");
      changed(["serialChartWidget", "pieChartWidget"].includes(w.type) && !main.groupByFields.length
        ? `${w.name}: data changed. Choose a category field: no text field of this layer has between 2 and 25 values. Not saved yet.`
        : `${w.name}: data changed. Not saved yet.`);
      draw().then(() => $("ddSourceChange")?.focus());
    });
    on("ddLayer", "change", async e => {
      const main = w.datasets.find(d => d.name === "main");
      await setSource(w, { ...main.dataSource, layerId: Number(e.target.value) });
      sourceOpen = false;
      edit("layer changed");
      draw().then(() => $("ddSourceChange")?.focus());
    });
    on("ddStat", "change", e => { statOf(w).statisticType = e.target.value; if (e.target.value === "count") statOf(w).onStatisticField = statOf(w).onStatisticField || "OBJECTID"; nameStat(w); edit("changed"); draw(); });
    on("ddStatField", "change", e => { statOf(w).onStatisticField = e.target.value; nameStat(w); edit("changed"); });
    on("ddGroup", "change", e => {
      const main = w.datasets.find(d => d.name === "main");
      const f = e.target.value;
      if (w.type === "serialChartWidget") {
        fieldsOf(main.dataSource).then(fields => {
          D.setChartCategory(w, f, /Date/.test((fields.find(x => x.name === f) || {}).type || ""));
          if (w.category) w.category.fieldName = f;
          edit("changed");
          draw();
        });
        return;
      }
      main.groupByFields = f ? [f] : [];
      main.orderByFields = f ? (w.type === "categorySelectorWidget" ? [`${f} asc`] : [`${statOf(w).outStatisticFieldName} DESC`]) : [];
      if (w.chartConfig && w.chartConfig.series && w.chartConfig.series[0]) w.chartConfig.series[0].x = f;
      if (w.chartConfig && w.chartConfig.chartRenderer) { w.chartConfig.chartRenderer.field1 = f; w.chartConfig.chartRenderer.uniqueValueInfos = []; colourSlices(w, main.dataSource, f).then(() => edit("slice colours read")); }
      if (w.category && w.type !== "categorySelectorWidget") w.category.fieldName = f;
      if (w.type === "categorySelectorWidget") { main.statisticDefinitions = [{ statisticType: "count", onStatisticField: f, outStatisticFieldName: statName("count", f) }]; main.maxFeatures = 100; }
      edit("changed");
    });
    on("ddGaugeMax", "change", e => {
      const max = w.datasets.find(d => d.name === "max");
      if (max) { max.type = "staticDataset"; max.data = Number(e.target.value) || 0; delete max.dataSource; }
      edit("changed");
    });
    on("ddText", "change", e => { w.text = e.target.value; edit("changed"); });
    on("ddOrder", "change", e => {
      const main = w.datasets.find(d => d.name === "main");
      const dir = String((main.orderByFields || [])[0] || "").split(" ")[1] || "asc";
      main.orderByFields = e.target.value ? [`${e.target.value} ${dir}`] : [];
      edit("changed");
      draw();
    });
    on("ddOrderDir", "change", e => {
      const main = w.datasets.find(d => d.name === "main");
      const name = String((main.orderByFields || [])[0] || "").split(" ")[0];
      if (name) main.orderByFields = [`${name} ${e.target.value}`];
      edit(e.target.value === "desc" ? "sorted descending" : "sorted ascending");
    });
    wireFilter(panel, w, edit);
    on("ddMax", "change", e => { const main = w.datasets.find(d => d.name === "main"); main.maxFeatures = Math.max(1, Math.min(50000, Number(e.target.value) || 100)); edit("changed"); });
    panel.querySelectorAll("[data-col]").forEach(c => c.addEventListener("change", () => {
      const cols = [...panel.querySelectorAll("[data-col]:checked")].map(x => x.dataset.col);
      setColumns(w, cols);
      const main = w.datasets.find(d => d.name === "main");
      if (main) main.outFields = cols.length ? cols : ["*"];
      edit("changed");
    }));
    on("ddUrl", "change", e => { w.url = e.target.value.trim(); edit("changed"); });
    on("ddContent", "change", e => { w.contentType = e.target.value; edit("changed"); });
    on("ddWebmap", "change", e => { w.itemId = e.target.value; edit("web map changed"); draw(); });
    on("ddLegendMap", "change", e => { w.mapWidgetId = e.target.value; edit("changed"); });
    on("ddMultiple", "change", e => {
      if (w.type === "categorySelectorWidget") { w.selection = { ...(w.selection || {}), type: e.target.value, operator: e.target.value === "multiple" ? "is_in" : "equal" }; }
      else if (w.type === "listWidget" || w.type === "tableWidget") {
        if (w.type === "listWidget") w.selectionMode = e.target.value; else w.tableSettings = { ...(w.tableSettings || {}), selectionMode: e.target.value };
        delete w.actionMode;
      } else w.actionMode = e.target.value === "multiple" ? "multiSelection" : "monoSelection";
      edit("changed");
    });
    on("ddNumKind", "change", e => {
      const stash = config ? (config.stash = config.stash || {}) : {};
      if (!stash.num) stash.num = { selectionType: w.selectionType, operator: w.operator, secondDefault: w.secondDefault };
      w.selectionType = e.target.value;
      const back = (stash.num.selectionType || "range") === e.target.value;
      w.operator = back ? stash.num.operator || "equal" : "equal";
      w.secondDefault = back ? stash.num.secondDefault ?? null : (e.target.value === "single" ? null : w.secondDefault);
      edit("changed");
      draw();
    });
    on("ddNumOp", "change", e => { w.operator = e.target.value; edit("changed"); });
    on("ddNumShow", "change", e => { w.displayType = e.target.value; edit("changed"); });
    const num = v => (v === "" ? null : Number(v));
    on("ddNumMin", "change", e => { w.constraint = { ...(w.constraint || {}), type: "fixed", lowerLimit: num(e.target.value) }; edit("changed"); });
    on("ddNumMax", "change", e => { w.constraint = { ...(w.constraint || {}), type: "fixed", upperLimit: num(e.target.value) }; edit("changed"); });
    on("ddNumStep", "change", e => { w.increment = num(e.target.value) ?? 1; edit("changed"); });
    on("ddNumFirst", "change", e => { w.firstDefault = num(e.target.value); edit("changed"); });
    on("ddNumSecond", "change", e => { w.secondDefault = num(e.target.value); edit("changed"); });
    on("ddDateKind", "change", e => {
      const stash = config ? (config.stash = config.stash || {}) : {};
      if (w.definedOptions && !stash.named) stash.named = w.definedOptions;
      if (e.target.value === "named" && stash.named) {
        w.definedOptions = stash.named;
      } else if (e.target.value === "named") {
        w.definedOptions = { type: "definedOptions", defaultSelection: "first", allowNone: true, noneLabel: "Any time", noneLabelPlacement: "last", displayType: "dropdown",
          namedFilters: DATE_PRESETS.map(([displayName, operator, constraint]) => ({ displayName,
            filter: { type: "filterGroup", condition: "OR", rules: [{ type: "filterGroup", condition: "AND", rules: [{ type: "filterRule", field: { name: "filterField", type: "date" }, operator, constraint }] }] } })) };
      } else {
        delete w.definedOptions;
        w.datePickerOption = { ...(w.datePickerOption || {}), selectionType: e.target.value, operator: e.target.value === "single" ? "is_on" : "between" };
      }
      edit("changed");
      draw();
    });
    on("ddSeriesKind", "change", e => {
      D.setSeriesKind(w, e.target.value);
      edit(e.target.value === "line" ? "drawn as a line" : "drawn as bars");
      // Stacking is offered with bars only, so the form is drawn again.
      draw();
    });
    on("ddChartMode", "change", async e => {
      const main = w.datasets.find(d => d.name === "main");
      const fields = await fieldsOf(main && main.dataSource);
      if (e.target.value === "features") {
        const numeric = fields.filter(f => /Integer|Double|Single/.test(f.type) && !/^(objectid|fid)$/i.test(f.name));
        const date = fields.find(f => /Date/.test(f.type));
        const category = (date || fields.find(f => /String/.test(f.type)) || fields.find(f => !/Geometry|OID/.test(f.type)) || { name: "" }).name;
        const kind = D.seriesDrawnAs(((w.chartConfig && w.chartConfig.series) || [])[0]);
        D.featureSeries(w, category, numeric.slice(0, 1).map(f => ({ field: f.name, name: f.alias || f.name, kind })), !!date && date.name === category);
        edit(numeric.length ? "each feature is a category" : "each feature is a category. This layer has no number field to draw");
      } else {
        const group = main && main.dataSource ? await groupFieldOf(main.dataSource, fields) : null;
        D.groupedChart(w, group || "", countOf(fields), false);
        edit(group ? "categories are grouped values" : "categories are grouped values. Choose a category field");
      }
      draw().then(() => $("ddChartMode")?.querySelector("input:checked")?.focus());
    });
    on("ddSplit", "change", async e => {
      const main = w.datasets.find(d => d.name === "main");
      const field = e.target.value;
      const values = field ? await valuesOf(main.dataSource, field) : [];
      D.splitChart(w, field, values);
      // Counts after a colon, so no plural is built from pieces a translation cannot follow.
      edit(!field ? "one series" : values.length > D.MAX_SPLIT_SERIES
        ? `series for each value: ${D.MAX_SPLIT_SERIES} drawn in colour, the other ${values.length - D.MAX_SPLIT_SERIES} in grey`
        : `series for each value: ${values.length}`);
      draw().then(() => $("ddSplit")?.focus());
    });
    on("ddStack", "change", e => {
      D.setStacking(w, e.target.value);
      edit(e.target.value === "stacked" ? "series stacked" : e.target.value === "stacked100" ? "series stacked to 100%" : "series side by side");
    });
    const featureCategory = () => { const s0 = ((w.chartConfig && w.chartConfig.series) || [])[0]; return (s0 && s0.x) || ""; };
    // The category's kind does not change with a series, so a series edit keeps the chart's own parseDates.
    const writeFeatures = (list, category = featureCategory(), isDate = w.parseDates === true) => D.featureSeries(w, category, list, isDate);
    on("ddFeatCat", "change", async e => {
      const main = w.datasets.find(d => d.name === "main");
      const fields = await fieldsOf(main && main.dataSource);
      writeFeatures(D.featureSeriesOf(w), e.target.value, /Date/.test((fields.find(x => x.name === e.target.value) || {}).type || ""));
      edit("category changed");
    });
    panel.querySelectorAll("[data-ser-field]").forEach(sel => sel.addEventListener("change", async () => {
      const i = Number(sel.dataset.serField);
      const list = D.featureSeriesOf(w);
      const main = w.datasets.find(d => d.name === "main");
      const fields = await fieldsOf(main && main.dataSource);
      const was = fields.find(f => f.name === list[i].field);
      const now = fields.find(f => f.name === sel.value);
      // A name that was the old field's own follows the field; a name the author wrote stays.
      if (!list[i].name || list[i].name === list[i].field || (was && list[i].name === was.alias)) list[i].name = now ? (now.alias || now.name) : sel.value;
      list[i].field = sel.value;
      writeFeatures(list);
      edit(`series ${i + 1} now reads ${list[i].name}`);
      draw();
    }));
    panel.querySelectorAll("[data-ser-name]").forEach(box => box.addEventListener("change", () => {
      const i = Number(box.dataset.serName);
      const list = D.featureSeriesOf(w);
      list[i].name = box.value.trim() || list[i].field;
      writeFeatures(list);
      edit(`series ${i + 1} renamed`);
    }));
    panel.querySelectorAll("[data-ser-kind]").forEach(sel => sel.addEventListener("change", () => {
      const i = Number(sel.dataset.serKind);
      const list = D.featureSeriesOf(w);
      list[i].kind = sel.value;
      writeFeatures(list);
      edit(sel.value === "line" ? `series ${i + 1} drawn as a line` : `series ${i + 1} drawn as bars`);
      draw();
    }));
    panel.querySelectorAll("[data-ser-remove]").forEach(b => b.addEventListener("click", () => {
      const i = Number(b.dataset.serRemove);
      const list = D.featureSeriesOf(w);
      if (list.length < 2) { tell(`${w.name}: a chart draws at least one series. Choose another field instead.`, true); return; }
      const [gone] = list.splice(i, 1);
      writeFeatures(list);
      edit(`series “${gone.name || gone.field}” removed`);
      draw().then(() => $("ddSerAdd")?.focus());
    }));
    on("ddSerAdd", "click", async () => {
      const list = D.featureSeriesOf(w);
      const main = w.datasets.find(d => d.name === "main");
      const fields = await fieldsOf(main && main.dataSource);
      const numeric = fields.filter(f => /Integer|Double|Single/.test(f.type) && !/^(objectid|fid)$/i.test(f.name));
      const used = new Set(list.map(x => x.field));
      const next = numeric.find(f => !used.has(f.name));
      if (!next) { tell(`${w.name}: every number field of the layer is drawn already.`); return; }
      list.push({ field: next.name, name: next.alias || next.name, kind: list.length ? list[list.length - 1].kind : "bar" });
      writeFeatures(list);
      edit(`series ${list.length} added: ${next.alias || next.name}`);
      draw().then(() => $(`ddSerField-${list.length - 1}`)?.focus());
    });
    // Axes and guides (ADR-356): one listener for every field that names its axis or guide and its property.
    panel.querySelectorAll("[data-axis]").forEach(el => el.addEventListener("change", () => {
      const value = el.type === "checkbox" ? el.checked : el.value;
      setAxis(w, Number(el.dataset.axis), el.dataset.prop, value);
      if (["minimum", "maximum"].includes(el.dataset.prop)) {
        const bad = outOfOrder($("ddValminimum").value, $("ddValmaximum").value);
        for (const id of ["ddValminimum", "ddValmaximum"]) sayWrong($(id), $("ddValrangeErr"), bad);
      }
      edit(Number(el.dataset.axis) === 0 ? "category axis changed" : "value axis changed");
    }));
    panel.querySelectorAll("[data-guide]").forEach(el => el.addEventListener("change", () => {
      setGuide(w, Number(el.dataset.guide), el.dataset.prop, el.value);
      edit(`guide ${Number(el.dataset.guide) + 1} changed`);
      // The type changes which fields a guide has, so the form is drawn again around it; the focus stays on the choice.
      if (el.dataset.prop === "type") { draw(); return; }
      if (["start", "end"].includes(el.dataset.prop)) {
        const i = el.dataset.guide, both = [$(`ddGuideStart-${i}`), $(`ddGuideEnd-${i}`)].filter(Boolean);
        const bad = both.some(x => x.value === "");
        for (const x of both) sayWrong(x, $(`ddGuideErr-${i}`), bad, x.value === "");
      }
      // Kept within its bounds: the box shows what was kept, not what was typed.
      if (el.dataset.prop === "opacity") el.value = String(Math.max(0, Math.min(100, el.value === "" ? 100 : Math.round(Number(el.value)))));
      if (el.dataset.prop === "width") el.value = String(Math.max(1, Math.min(10, Number(el.value) || 1)));
    }));
    on("ddGuideAdd", "click", () => {
      const current = !!(w.chartConfig && typeof w.chartConfig === "object");
      const list = current ? guidesOf(w) : (w.guides = Array.isArray(w.guides) ? w.guides : []);
      if (current) list.push({ type: "chartGuide", tooltipReverseColor: true, above: false, start: null, style: { type: "esriSLS", style: "esriSLSSolid", color: [118, 118, 118, 255], width: 3 },
        label: { type: "esriTS", angle: 0, font: { family: "inherit", style: "normal", weight: "normal" }, text: "", horizontalAlignment: "left" }, name: "", visible: true });
      else list.push({ value: null, label: "", lineColor: "#767676", lineThickness: 3, lineAlpha: 1, above: false, position: "left" });
      edit(`guide ${list.length} added; give it a value`);
      draw().then(() => $(`ddGuideStart-${list.length - 1}`)?.focus());
    });
    panel.querySelectorAll("[data-guide-remove]").forEach(b => b.addEventListener("click", () => {
      const i = Number(b.dataset.guideRemove);
      const current = !!(w.chartConfig && typeof w.chartConfig === "object");
      const list = current ? guidesOf(w) : w.guides;
      list.splice(i, 1);
      edit(`guide ${i + 1} removed`);
      draw().then(() => ($(`ddGuideStart-${Math.min(i, list.length - 1)}`) || $("ddGuideAdd"))?.focus());
    }));
    on("ddAccName", "change", e => {
      const v = e.target.value.trim();
      if (v) w.accessibleName = v; else delete w.accessibleName;
      edit("accessible name changed");
    });
    on("ddCatShow", "change", e => {
      const v = e.target.value;
      w.displayType = v === "button_bar" ? "button_bar" : "list";
      w.presentationMode = v === "dropdown" ? "dropdown" : "inline";
      edit("changed");
    });
    on("ddSearch", "change", e => { w.showFilter = e.target.checked; edit(e.target.checked ? "search box shown" : "search box hidden"); });
    const mainOf = () => (w.datasets || []).find(d => d.name === "main");
    on("ddDlData", "change", e => { const m = mainOf(); if (m) m.allowSourceDownload = e.target.checked; edit("downloads changed"); });
    on("ddDlSummary", "change", e => { const m = mainOf(); if (m) m.allowSummaryDownload = e.target.checked; edit("downloads changed"); });
    panel.querySelectorAll("[data-tool]").forEach(c => c.addEventListener("change", () => {
      w.mapTools = [...panel.querySelectorAll("[data-tool]:checked")].map(x => ({ type: x.dataset.tool }));
      edit("map tools changed");
    }));
    on("ddToolMeasure", "change", e => { w.showMeasureTool = e.target.checked; edit("map tools changed"); });
    on("ddToolLocate", "change", e => { w.showLocate = e.target.checked; edit("map tools changed"); });
    on("ddArcade", "change", e => {
      const text = e.target.value;
      if (text.trim()) { w.arcadeEnabled = true; w.expression = text; } else { delete w.arcadeEnabled; delete w.expression; }
      edit(text.trim() ? "formatting changed" : "formatting removed");
    });
    on("ddArcadeCheck", "click", async () => {
      const said = $("ddArcadeSaid");
      const box = $("ddArcade");
      const text = box.value;
      const Arcade = window.GraticulaArcade;
      const bad = message => { said.textContent = message; said.classList.toggle("ddBad", true); box.setAttribute("aria-invalid", "true"); };
      said.classList.remove("ddBad");
      box.removeAttribute("aria-invalid");
      if (!text.trim()) { said.textContent = "There is no expression to check."; return; }
      if (!Arcade) { bad("The Arcade runner did not load; reload the page to check."); return; }
      // A row of the widget's layer with every field empty: a field reference runs, as it will on a real row.
      const main = (w.datasets || []).find(d => d.name === "main");
      const fields = main ? await fieldsOf(main.dataSource).catch(() => []) : [];
      const row = Object.fromEntries(fields.map(f => [f.name, null]));
      try {
        const out = D.runFormatting(Arcade, text, { $datapoint: row });
        said.textContent = out && typeof out === "object" ? "It runs on a row of this layer and returns a dictionary." : "It runs, but returns no dictionary, so nothing is formatted.";
      } catch (err) {
        bad(`It does not run: ${String((err && err.message) || err).replace(/\.+$/, "")}.`);
      }
    });
    panel.querySelectorAll("[data-target], [data-target-field]").forEach(c => c.addEventListener("change", () => { writeTargets(w, panel); edit("what it filters changed"); draw(); }));
    panel.querySelectorAll("[data-act]").forEach(c => c.addEventListener("change", () => { writeMapActions(w, panel); edit("changed"); }));
    panel.querySelectorAll("[data-thr], [data-thr-colour]").forEach(c => c.addEventListener("change", () => {
      if (writeThresholds(w, panel)) edit("colours changed");
      else tell(`${w.name}: a colour band needs fixing before it is used.`, true);
    }));

    on("ddEarlier", "click", e => {
      if (D.tabOf(raw, w.id)) { if (D.moveTab(raw, w.id, -1)) { edit("tab moved left"); draw(); } else tell("It is already the first tab."); return; }
      if (D.moveWidget(raw, w.id, -1)) edit(e.target.textContent.replace("Move ", "moved ")); else tell("It is already first where it is.");
    });
    on("ddLater", "click", e => {
      if (D.tabOf(raw, w.id)) { if (D.moveTab(raw, w.id, 1)) { edit("tab moved right"); draw(); } else tell("It is already the last tab."); return; }
      if (D.moveWidget(raw, w.id, 1)) edit(e.target.textContent.replace("Move ", "moved ")); else tell("It is already last where it is.");
    });
    on("ddTabName", "change", e => { D.renameTab(raw, w.id, e.target.value.trim()); edit("tab renamed"); });
    on("ddTabAdd", "click", () => {
      const other = $("ddTabOther").value;
      if (!other) { tell("Choose the widget to show as a tab.", true); $("ddTabOther").focus(); return; }
      const them = widgetById(raw, other);
      const hadTabs = !!D.tabOf(raw, w.id);
      if (!D.tabWith(raw, w.id, other, { [w.id]: w.name, [other]: them ? them.name : "" })) { tell("These two cannot be shown as tabs together.", true); return; }
      edit(hadTabs ? `tab added: ${them ? them.name : other}` : `shown as tabs with ${them ? them.name : other}`);
      draw().then(() => $("ddTabName")?.focus());
    });
    on("ddUntab", "click", () => {
      if (!D.untab(raw, w.id)) return;
      edit("taken out of the tabs, and placed after them");
      draw().then(() => $("ddEarlier")?.focus());
    });
    on("ddWider", "click", e => { if (D.resizeWidget(raw, w.id, 0.1)) edit(`made ${e.target.textContent.toLowerCase()}`); else tell(`It cannot be made ${e.target.textContent.toLowerCase()} where it is.`); });
    on("ddNarrower", "click", e => { if (D.resizeWidget(raw, w.id, -0.1)) edit(`made ${e.target.textContent.toLowerCase()}`); else tell(`It cannot be made ${e.target.textContent.toLowerCase()} where it is.`); });
    on("ddRemove", "click", () => remove(w.id));
  }

  /** The selects whose choice re-asks the server or resets other settings, which commit only once settled. */
  const SETTLING = new Set(["ddSource", "ddLayer", "ddGroup", "ddStat", "ddStatField", "ddWebmap", "ddLegendMap", "ddOrder", "ddSplit", "ddChartMode", "ddFeatCat"]);

  /**
   * A choice made with a pointer commits at once; one made with the keyboard on a closed select, where every arrow key
   * changes the value, commits on Enter or when focus leaves it (UX review D2).
   */
  function onSettled(el, fn) {
    let keyed = false;
    let committed = el.value;
    const commit = () => {
      keyed = false;
      if (el.value === committed) return;
      committed = el.value;
      fn({ target: el });
    };
    el.addEventListener("keydown", e => {
      if (e.key === "Enter") { e.preventDefault(); commit(); return; }
      if (["ArrowUp", "ArrowDown", "Home", "End", "PageUp", "PageDown"].includes(e.key) || e.key.length === 1) keyed = true;
    });
    el.addEventListener("change", () => { if (!keyed) commit(); });
    el.addEventListener("blur", () => { if (keyed) commit(); });
  }

  /** Done: back to reading the dashboard; unsaved changes are asked about and, if left, thrown away by reloading. */
  function done(e) {
    e.preventDefault();
    if (dirty && !window.confirm("Leave the designer without saving? Your changes are lost.")) return;
    if (dirty) { dirty = false; history.replaceState(null, "", location.pathname + location.search); location.reload(); return; }
    history.replaceState(null, "", location.pathname + location.search);
    window.dispatchEvent(new HashChangeEvent("hashchange"));
  }

  function statOf(w) {
    const main = w.datasets.find(d => d.name === "main");
    if (!main.statisticDefinitions.length) main.statisticDefinitions.push({ statisticType: "count", onStatisticField: "OBJECTID", outStatisticFieldName: statName("count", "OBJECTID") });
    return main.statisticDefinitions[0];
  }

  /** Renames a widget's statistic after its kind and field, and every place that names it: the series, the order. */
  function nameStat(w) {
    const stat = statOf(w);
    const before = stat.outStatisticFieldName;
    stat.outStatisticFieldName = statName(stat.statisticType, stat.onStatisticField);
    if (w.type === "serialChartWidget") {
      D.renameChartStatistic(w, before, stat.outStatisticFieldName);
      thresholdExpression(w);
      return;
    }
    const series = w.chartConfig && Array.isArray(w.chartConfig.series) ? w.chartConfig.series[0] : null;
    if (series) { if (w.type === "gaugeWidget") series.x = stat.outStatisticFieldName; else series.y = stat.outStatisticFieldName; }
    const main = w.datasets.find(d => d.name === "main");
    main.orderByFields = (main.orderByFields || []).map(o => o.split(" ")[0] === before ? o.replace(before, stat.outStatisticFieldName) : o);
    thresholdExpression(w);
  }

  /** A table's columns, in the two places the app keeps them (observed, 4.33.0). */
  function setColumns(w, names, fields = []) {
    const byName = new Map(((w.columnSettings) || []).map(c => [c.fieldName, c]));
    const numeric = n => /Integer|Double|Single|OID/.test((fields.find(f => f.name === n) || {}).type || "");
    w.dataSettings = { type: "features", valueFields: names.slice() };
    w.columnSettings = names.map(n => byName.get(n) || { title: (fields.find(f => f.name === n) || {}).alias || n, fieldName: n,
      textAlign: numeric(n) ? "right" : "left", isBold: false, isItalic: false, isUnderlined: false });
    delete w.fieldInfos;
  }

  /**
   * The first text field with between 2 and 25 distinct values, asked of the layer (UX review D5), or null: a field of
   * unique names gives a bar of 1 per feature, and one value gives one bar.
   */
  async function groupFieldOf(source, fields) {
    const texts = fields.filter(f => /String|SmallInteger/.test(f.type)).slice(0, 8);
    let layer;
    try { layer = await page.layerFor(source); } catch { return null; }
    const candidates = await Promise.all(texts.map(async f => {
      try {
        const body = await page.api(`${layer.url}/query`, { f: "json", where: "1=1", returnGeometry: "false", groupByFieldsForStatistics: f.name,
          outStatistics: JSON.stringify([{ statisticType: "count", onStatisticField: f.name, outStatisticFieldName: "n" }]) });
        const counts = (body.features || []).map(x => Number((x.attributes || {}).n) || 0);
        return { name: f.name, distinct: counts.length, largest: counts.length ? Math.max(...counts) : 0 };
      } catch { return { name: f.name, distinct: 0, largest: 0 }; }
    }));
    return D.chooseGroupField(candidates);
  }

  /** Points a widget's main dataset at a layer, with the statistics or fields its kind reads. */
  async function setSource(w, source) {
    const fields = await fieldsOf(source);
    const oid = (fields.find(f => f.type === "esriFieldTypeOID") || { name: "OBJECTID" }).name;
    const text = fields.find(f => /String/.test(f.type));
    const grouped = ["serialChartWidget", "pieChartWidget", "categorySelectorWidget"].includes(w.type) ? await groupFieldOf(source, fields) : null;
    let layerTitle = "";
    try { layerTitle = (await page.layerFor(source)).title || ""; } catch { /* untitled */ }
    if (["indicatorWidget", "gaugeWidget"].includes(w.type) && !w.caption && layerTitle) {
      // A second widget given the same default title gets a number, so two cards never read alike.
      const taken = new Set(allWidgets(page.state.raw).filter(x => x !== w).map(x => D.stripTags(x.caption || "")));
      let title = `Count of ${layerTitle}`;
      for (let n = 2; taken.has(title); n++) title = `Count of ${layerTitle} (${n})`;
      w.caption = `<h3>${h(title)}</h3>`;
    }
    const rest = (w.datasets || []).filter(d => d.name !== "main");
    let main;
    const count = statName("count", oid);
    if (["indicatorWidget", "gaugeWidget"].includes(w.type)) {
      main = dataset(source, { statisticDefinitions: [{ statisticType: "count", onStatisticField: oid, outStatisticFieldName: count }] });
      if (w.type === "gaugeWidget" && w.chartConfig && w.chartConfig.series && w.chartConfig.series[0]) w.chartConfig.series[0].x = count;
    } else if (["serialChartWidget", "pieChartWidget"].includes(w.type)) {
      const g = grouped || "";
      main = dataset(source, { groupByFields: g ? [g] : [], orderByFields: g ? [`${count} DESC`] : [], statisticDefinitions: [{ statisticType: "count", onStatisticField: oid, outStatisticFieldName: count }] });
      if (w.chartConfig && w.chartConfig.series && w.chartConfig.series[0]) { w.chartConfig.series[0].x = g; w.chartConfig.series[0].y = count; }
      if (w.chartConfig && w.chartConfig.chartRenderer) { w.chartConfig.chartRenderer.field1 = g; w.chartConfig.chartRenderer.uniqueValueInfos = []; await colourSlices(w, source, g); }
      if (w.category) w.category.fieldName = g;
    } else if (w.type === "categorySelectorWidget") {
      const g = grouped || (text ? text.name : oid);
      main = dataset(source, { groupByFields: [g], orderByFields: [`${g} asc`], maxFeatures: 100, statisticDefinitions: [{ statisticType: "count", onStatisticField: g, outStatisticFieldName: statName("count", g) }] });
    } else {
      main = dataset(source, { maxFeatures: w.type === "detailsWidget" ? 10 : 100 });
      if (w.type === "listWidget") w.text = `<p><b>{field/${(text || { name: oid }).name}}</b></p>`;
      if (w.type === "tableWidget") setColumns(w, fields.filter(f => !/Geometry|OID|GlobalID/.test(f.type)).slice(0, 6).map(f => f.name), fields);
    }
    w.datasets = [...rest, main];
    if (w.type === "serialChartWidget") {
      const g = (main.groupByFields || [])[0] || "";
      D.groupedChart(w, g, main.statisticDefinitions[0], /Date/.test((fields.find(x => x.name === g) || {}).type || ""));
    }
  }

  /** Colours for a pie's slices, in turn; the designer's own, chosen to stay apart for colour-blind readers. */
  const SLICES = [[31, 95, 168], [184, 66, 46], [47, 122, 85], [146, 98, 13], [107, 63, 160], [11, 97, 87], [196, 110, 20], [90, 90, 90]];

  /**
   * A pie's unique-value renderer filled with the group field's values, each its own colour. ArcGIS Dashboards draws a
   * pie whose renderer lists no values in one grey (condition 2, 2026-12-09); the app writes one entry per value it
   * found, and a grey one for null and for blank (observed, 4.33.0).
   */
  async function colourSlices(w, source, field) {
    const renderer = w.chartConfig && w.chartConfig.chartRenderer;
    if (!renderer || !field) return;
    let values = [];
    try {
      const layer = await page.layerFor(source);
      const body = await page.api(`${layer.url}/query`, { f: "json", where: "1=1", returnGeometry: "false", groupByFieldsForStatistics: field,
        outStatistics: JSON.stringify([{ statisticType: "count", onStatisticField: field, outStatisticFieldName: "n" }]) });
      values = (body.features || []).map(x => (x.attributes || {})[field] ?? (x.attributes || {})[Object.keys(x.attributes || {}).find(k => k.toLowerCase() === field.toLowerCase())])
        .filter(v => v !== null && v !== undefined && v !== "").slice(0, 50);
    } catch { /* left grey: the layer did not answer */ }
    const fill = color => ({ type: "esriSFS", style: "esriSFSSolid", color, outline: { type: "esriSLS", style: "esriSLSSolid", width: 0 } });
    renderer.uniqueValueInfos = [...values.map((v, i) => ({ label: String(v), value: v, symbol: fill([...SLICES[i % SLICES.length], 255]) })),
      { label: "null", value: null, symbol: fill([214, 214, 214, 255]) }, { label: "blank", value: "", symbol: fill([214, 214, 214, 255]) }];
  }

  /** The filter action's targets, from the checkboxes (format note §6), keeping the widget's other actions. */
  function writeTargets(w, panel) {
    const targets = [...panel.querySelectorAll("[data-target]:checked")].map(c => {
      const key = c.dataset.target;
      const t = { targetId: key, by: "whereClause", requiresSelection: false };
      const pick = panel.querySelector(`[data-target-field="${CSS.escape(key)}"]`);
      // Both selectors' source name is `filterField`: the number selector's observed at 4.33.0, the date selector's
      // when ArcGIS Dashboards 5.0.0 wrote it (2026-12-26); the `value` written before filtered nothing there.
      if (pick && pick.value) t.fieldMap = [{ sourceName: "filterField", targetName: pick.value }];
      return t;
    });
    setAction(w, "filter", targets);
  }

  function writeMapActions(w, panel) {
    for (const type of ["zoom", "flashGeometry"]) {
      const targets = [...panel.querySelectorAll(`[data-act="${type}"]:checked`)].map(c => ({ targetId: c.dataset.map, by: "geometry", requiresSelection: false }));
      setAction(w, type, targets);
    }
  }

  function setAction(w, type, targets) {
    w.events = Array.isArray(w.events) ? w.events : [];
    let event = w.events.find(e => e.type === "selectionChanged");
    if (!event) { event = { type: "selectionChanged", actions: [] }; w.events.push(event); }
    event.actions = (event.actions || []).filter(a => a.type !== type);
    if (targets.length) event.actions.push({ type, targets });
    w.events = w.events.filter(e => (e.actions || []).length);
  }

  // --------------------------------------------------------------------------------------------- saving

  /** Saves the JSON through the item's own `update`, as ArcGIS's designer does (ADR-320 §5.11). */
  let over = false;       // whether the author was told somebody else changed it, and may write over that
  async function save() {
    const button = $("ddSave");
    if (button && button.getAttribute("aria-busy") === "true") return;
    // The field still being typed in is committed first, whatever kind it is: its change, and the commit a select
    // chosen with the keyboard makes when it is left (onSettled).
    // Leaving it is what commits it (the browser's own change, once, and onSettled's blur); focus goes back after.
    const active = document.activeElement;
    const field = active && active.closest && active.closest("#dbDesign, #ddConfig") && /^(INPUT|SELECT|TEXTAREA)$/.test(active.tagName) ? active : null;
    if (field) field.blur();
    const back = () => { if (field && field.isConnected) field.focus({ preventScroll: true }); };
    const wrong = checkForm(document);
    if (wrong.length) {
      tell(`Not saved: ${wrong.length === 1 ? "one setting needs" : `${wrong.length} settings need`} fixing — ${wrong[0].label}: ${wrong[0].message}`, true);
      wrong[0].el.focus();
      return;
    }
    if (!dirty) { typed = false; tell("Nothing to save."); back(); return; }
    button.setAttribute("aria-busy", "true");
    tell("Saving…");
    const raw = page.state.raw;
    if (raw.desktopView) {
      raw.authoringApp = raw.authoringApp || "Graticula Studio";
    }
    try {
      const owner = page.state.item.owner;
      // Two people, or two tabs: the second to save is told before the first one's work is written over.
      if (!over && page.state.read) {
        const now = await page.api(`/sharing/rest/content/items/${encodeURIComponent(page.itemId)}/data`, { f: "json" });
        if (now && typeof now === "object" && !page.same(now, page.state.read)) {
          over = true;
          tell("Not saved: this dashboard was changed in another tab or by someone else since you opened it. Press Save again to put yours in its place, or reload the page to go on from theirs.", true);
          return;
        }
      }
      await page.api(`/sharing/rest/content/users/${encodeURIComponent(owner)}/items/${encodeURIComponent(page.itemId)}/update`,
        { f: "json", text: JSON.stringify(raw) }, { method: "POST" });
      over = false;
      page.state.read = JSON.parse(JSON.stringify(raw));
      dirty = false;
      typed = false;
      showSaveState();
      if ($("ddSaved")) $("ddSaved").textContent = "Saved";
      window.removeEventListener("beforeunload", warnUnsaved);
      tell("Saved.");
    } catch (e) {
      tell(`Not saved: ${e.message}. Your changes are still here; try Save again.`, true);
    } finally {
      button.removeAttribute("aria-busy");
      back();
    }
  }

  window.GraticulaDashboardDesigner = {
    open, close, template, dataset,
    isDirty: () => dirty,
    discard: () => { dirty = false; window.removeEventListener("beforeunload", warnUnsaved); },
  };
})();
