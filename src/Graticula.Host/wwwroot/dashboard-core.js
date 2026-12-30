/*
  Studio's dashboards, the part with no page in it — ADR-320, 2026-11-24, by owner decision
  ("Kendi çalıştırıcımız, ArcGIS JSON'unu okur").

  An ArcGIS Dashboards item's JSON, read into one model whichever of the two observed families it is in
  (docs/research/dashboards-item-format.md §1); the queries its widgets ask of their layers; the predicates its
  selectors and actions add to other widgets; its number formats; the sanitising of its HTML; and the edits Studio's
  designer makes to its layout. Nothing here touches the DOM or the network, so tests/studio-js runs all of it in Node.

  Written from the observed JSON and Esri's public pages, never from the Dashboards app's code (CLAUDE.md §5).

  One global, GraticulaDashboard, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  // ------------------------------------------------------------------------------------------------ widget types

  /** The widget types this runtime draws (ADR-320 §5.3), by the JSON's own `type`. */
  const DRAWN = {
    mapWidget: "Map",
    legendWidget: "Map legend",
    indicatorWidget: "Indicator",
    gaugeWidget: "Gauge",
    listWidget: "List",
    tableWidget: "Table",
    serialChartWidget: "Serial chart",
    pieChartWidget: "Pie chart",
    detailsWidget: "Details",
    richTextWidget: "Rich text",
    embeddedContentWidget: "Embedded content",
    categorySelectorWidget: "Category selector",
    numberSelectorWidget: "Number selector",
    // The name the Dashboards app writes (observed 2026-12-09, version 4.33.0: ADR-320 condition 3). The other is the
    // name this runtime inferred before an item with one had been seen (D-500), kept because Studio's designer wrote it.
    numericSelectorWidget: "Number selector",
    dateSelectorWidget: "Date selector",
  };

  /** Names for types this runtime knows of but does not draw, so a placeholder can say what it stands for. */
  const KNOWN_NOT_DRAWN = {
    histogramWidget: "Histogram",
    headerPanel: "Header",
  };

  /** The theme overrides a dashboard may carry (research/dashboards-corpus.md). */
  const THEME_KEYS = new Set(["dashboardBackgroundColor", "elementOutlineColor", "elementBackgroundColor", "textColor",
    "tabBorderColor", "activeTabBorderColor", "inactiveTabBorderColor", "inactiveTabTextColor"]);

  const SELECTORS = new Set(["categorySelectorWidget", "numberSelectorWidget", "numericSelectorWidget", "dateSelectorWidget"]);

  /** Whether a type is a number selector, by either name (D-500). */
  const isNumberSelector = type => type === "numberSelectorWidget" || type === "numericSelectorWidget";

  /** A widget type said in words: the drawn name, a known name, or the type itself. */
  function typeName(type) {
    return DRAWN[type] || KNOWN_NOT_DRAWN[type] || String(type || "unnamed widget");
  }

  const isDrawn = type => Object.prototype.hasOwnProperty.call(DRAWN, type);

  // ------------------------------------------------------------------------------------------------ the reader

  const isObject = value => value !== null && typeof value === "object" && !Array.isArray(value);
  const list = value => (Array.isArray(value) ? value : []);

  /**
   * Reads a dashboard's JSON into one model (§1 of the format note). The family is told by structure — a
   * `desktopView` is the current family — not by the number, so a later version of either is read as far as it goes.
   * The raw object is kept as `raw`, and every widget's own object as `widget.raw`: the designer edits those in place,
   * so whatever the reader does not understand is written back untouched.
   */
  function read(json, options = {}) {
    const raw = isObject(json) ? json : {};
    const current = isObject(raw.desktopView);
    // A phone draws the dashboard's own mobile view when it has one (60 items of the 2026-12-14 corpus): its widgets
    // are its own (no id is shared with the desktop's), its layout its own, and its selectors wait in a drawer. The
    // header — title, links, logo — is the desktop's, which is the only one there is.
    const mobile = current && options.mobile === true && isObject(raw.mobileView);
    const view = mobile ? raw.mobileView : current ? raw.desktopView : raw;
    const notices = [];

    const header = current ? (isObject(raw.desktopView.header) ? raw.desktopView.header : null) : (isObject(raw.headerPanel) ? raw.headerPanel : null);
    // The side panel of selectors: `desktopView.sidebar` in the current family (44 of 283 current items in the
    // corpus of 2026-12-14, research/dashboards-corpus.md), `leftPanel` in the classic one. Before 2026-12-14 only
    // `leftPanel` was read, and a current dashboard's sidebar selectors were dropped without a word.
    const left = mobile ? (isObject(view.drawer) ? view.drawer : null)
      : isObject(view.sidebar) ? view.sidebar : isObject(view.leftPanel) ? view.leftPanel : null;
    const headerSelectors = mobile ? [] : list(header && header.selectors);

    const widgets = new Map();
    const order = [];
    const take = (w, place) => {
      if (!isObject(w) || typeof w.id !== "string" || widgets.has(w.id)) return;
      widgets.set(w.id, normaliseWidget(w, place));
      order.push(w.id);
    };
    for (const w of list(view.widgets)) take(w, "body");
    for (const w of headerSelectors) take(w, "header");
    if (left) for (const w of list(left.selectors)) take(w, "side");

    // A source named by its map widget gets the web map's id, so it is "the same source" as anything else reading it.
    for (const id of order) for (const ds of widgets.get(id).datasets) {
      const src = ds.source;
      if (src && src.type === "layerDataSource" && src.ownerId && !src.itemId) {
        const owner = widgets.get(src.ownerId);
        if (owner && owner.type === "mapWidget" && typeof owner.raw.itemId === "string") ds.source = { ...src, itemId: owner.raw.itemId };
      }
    }

    // A map's operational layers can be sources too: `mapWidget.layers[]` names a layer and the events a selection on
    // it fires (31 items of the corpus). Each becomes a source of its own, `{mapId}|{layerId}`, kept apart from the
    // widgets so nothing draws it; `sourceOf` finds either.
    const layerSources = new Map();
    for (const id of order) {
      const map = widgets.get(id);
      if (map.type !== "mapWidget") continue;
      for (const l of list(map.raw.layers).filter(isObject)) {
        const events = list(l.events).filter(isObject).map(normaliseEvent);
        if (!events.length || typeof l.layerId !== "string") continue;
        const key = `${id}|${l.layerId}`;
        layerSources.set(key, {
          id: key, type: "mapLayer", mapId: id, layerId: l.layerId, name: map.name, caption: map.caption, description: "",
          drawn: false, selector: false, place: "map", multiple: true, raw: l, events,
          datasets: [{ name: "main", type: "service", // The web map's id, as a widget reading the same layer names it, so a selection here is "the same source" there.
          source: { type: "layerDataSource", itemId: map.raw.itemId, layerId: l.layerId },
            groupBy: [], statistics: [], orderBy: [], filter: null, maxFeatures: 0, clientSide: false, refreshInterval: 0 }],
        });
      }
    }

    // URL parameters (13 items of the corpus, `desktopView.urlParameters` in the current family): each is a source whose
    // selection comes from the page's address, `url:{label}`, and whose `parameterChanged` events are its actions.
    const urlSources = new Map();
    const params = current ? list(raw.desktopView.urlParameters) : list(raw.urlParameters);
    for (const p of params.filter(isObject)) {
      // Named by `label` in some items and by `name` in others (7 of the corpus's 17 parameters).
      const label = typeof p.label === "string" && p.label.trim() ? p.label.trim() : typeof p.name === "string" ? p.name.trim() : "";
      if (!label || !/^[A-Za-z0-9_.-]+$/.test(label)) continue;
      const key = `url:${label}`;
      if (urlSources.has(key)) continue;
      const shell = normaliseWidget({ ...p, id: key, type: "urlParameter" }, "url");
      for (const ds of shell.datasets) {
        const owner = ds.source && ds.source.ownerId && !ds.source.itemId ? widgets.get(ds.source.ownerId) : null;
        if (owner && owner.type === "mapWidget" && typeof owner.raw.itemId === "string") ds.source = { ...ds.source, itemId: owner.raw.itemId };
      }
      urlSources.set(key, { ...shell, id: key, type: "urlParameter", label, param: p, name: `${label} (from the page address)`,
        drawn: false, selector: false, place: "url" });
    }

    const layoutRoot = isObject(view.layout) && isObject(view.layout.rootElement) ? view.layout.rootElement : null;
    const layout = layoutRoot ? normaliseLayout(layoutRoot) : null;

    // Widgets the body lists but the layout never places are still drawn, after the rest: a dashboard is not
    // silently shorter than its JSON.
    const placed = new Set(layout ? layoutIds(layout) : []);
    const unplaced = order.filter(id => widgets.get(id).place === "body" && !placed.has(id));
    if (layout && unplaced.length) notices.push(`${unplaced.length} widget(s) are not placed by the layout and are drawn after it.`);

    if (!current && raw.version === undefined) notices.push("This JSON has no version; it is read as the classic family.");
    if (mobile) notices.push("This is its mobile view, drawn because the screen is a phone's.");

    const theme = typeof raw.theme === "string" ? raw.theme : isObject(raw.theme) ? raw.theme.id : null;

    return {
      raw,
      family: current ? "current" : "classic",
      version: raw.version ?? null,
      theme: theme === "dark" ? "dark" : theme === "light" ? "light" : null,
      // A theme kept beside the item as a resource (114 of the 521 corpus items): `{type: "resource", id: "user"}` names
      // `themes/user.json`, which holds the author's colours, corners and spacing (ADR-355).
      themeResource: isObject(raw.theme) && raw.theme.type === "resource" && /^[A-Za-z0-9_-]{1,64}$/.test(String(raw.theme.id || "")) ? String(raw.theme.id) : null,
      header: header ? {
        title: typeof header.title === "string" ? header.title : "",
        subtitle: typeof header.subtitle === "string" ? header.subtitle : "",
        selectors: headerSelectors.map(w => w && w.id).filter(id => widgets.has(id)),
        // `menuLinks` (55 items) and `menuContents` (the name the current family writes; often beside an empty
        // `menuLinks`), each `{ key, link }`: links only of a kind a page may open.
        menuLinks: [...list(header.menuLinks), ...list(header.menuContents)].filter(isObject)
          .map(l => ({ label: String(l.key || l.label || l.link || "").trim(), url: safeUrl(l.link || l.url) }))
          .filter(l => l.label && l.url && /^(https?:|mailto:)/i.test(l.url)),
        logo: header.logoImageURL && safeUrl(header.logoImageURL, true) && /^https?:/i.test(header.logoImageURL.trim())
          ? { src: header.logoImageURL.trim(), href: header.logoURL && /^https?:/i.test(String(header.logoURL).trim()) ? String(header.logoURL).trim() : null }
          : null,
        colours: { background: typeof header.backgroundColor === "string" ? header.backgroundColor : null,
          text: typeof header.textColor === "string" ? header.textColor : null,
          title: typeof header.titleTextColor === "string" ? header.titleTextColor : null },
      } : null,
      mobile,
      // A note shown once as the dashboard opens (9 items): its title, its HTML (sanitised where it is drawn), its button.
      splash: current && isObject(raw.desktopView.splashScreen) && (raw.desktopView.splashScreen.title || raw.desktopView.splashScreen.content) ? {
        title: String(raw.desktopView.splashScreen.title || ""),
        content: String(raw.desktopView.splashScreen.content || ""),
        button: String(raw.desktopView.splashScreen.dismissButtonLabel || "") || "OK",
        dontShowAgain: raw.desktopView.splashScreen.dontShowAgainOption === true,
      } : null,
      // The author's colours over the theme (67 items): only the keys the corpus shows, each a colour string.
      themeOverrides: Object.fromEntries(Object.entries(isObject(raw.themeOverrides) ? raw.themeOverrides : {})
        .filter(([k, v]) => THEME_KEYS.has(k) && typeof v === "string" && /^(#[0-9a-f]{3,8}|rgba?\([0-9.,\s%]+\))$/i.test(v.trim()))
        .map(([k, v]) => [k, v.trim()])),
      side: left ? {
        selectors: list(left.selectors).map(w => w && w.id).filter(id => widgets.has(id)),
        title: typeof left.accessibleName === "string" ? left.accessibleName : "",
        // HTML above the selectors (`topCaption`), sanitised where it is drawn.
        caption: typeof left.topCaption === "string" ? left.topCaption : "",
      } : null,
      layout,
      unplaced,
      widgets,
      order,
      layerSources,
      urlSources,
      arcadeItems: new Map(list(raw.arcadeDataSourceItems).filter(isObject).map(a => [a.itemId, a])),
      prefixes: prefixesOf(raw.numberPrefixOverrides),
      maxPaginationRecords: Number((current ? raw.maxPaginationRecords : (raw.settings || {}).maxPaginationRecords)) || 50000,
      notices,
    };
  }

  /**
   * A layout element as the model holds it: stack (`dir` col | row), tabs, or item. A `groupLayoutElement` is a stack:
   * the Dashboards app writes one where several widgets share a tab or a cell (71 of 521 items, 423 groups; before
   * 2026-12-15 each was drawn as a missing widget). Any element a tab holds may carry the tab's name.
   */
  function normaliseLayout(e) {
    const size = { width: Number(e.width) || 1, height: Number(e.height) || 1 };
    const tabName = typeof e.tabName === "string" ? e.tabName : null;
    if (isStackType(e.type)) {
      return { kind: "stack", dir: e.orientation === "row" ? "row" : "col", tabName, ...size, children: list(e.elements).filter(isObject).map(normaliseLayout), raw: e };
    }
    if (e.type === "tabsLayoutElement") {
      return { kind: "tabs", tabName, ...size, children: list(e.elements).filter(isObject).map(normaliseLayout), raw: e };
    }
    return { kind: "item", id: typeof e.id === "string" ? e.id : null, tabName, ...size, raw: e };
  }

  /** A layout element that lays its children side by side or one under another. */
  function isStackType(type) {
    return type === "stackLayoutElement" || type === "groupLayoutElement";
  }

  /** Every widget id a layout places, in reading order: a column's children left to right, a row's top to bottom. */
  function layoutIds(node) {
    if (!node) return [];
    if (node.kind === "item") return node.id ? [node.id] : [];
    return node.children.flatMap(layoutIds);
  }

  /** A widget as the model holds it; `raw` is the JSON object itself. */
  function normaliseWidget(w, place) {
    return {
      id: w.id,
      type: String(w.type || ""),
      name: typeof w.name === "string" ? w.name : "",
      caption: typeof w.caption === "string" ? w.caption : "",
      description: typeof w.description === "string" ? w.description : "",
      drawn: isDrawn(w.type),
      selector: SELECTORS.has(w.type),
      place,
      datasets: list(w.datasets).filter(isObject).map(normaliseDataset),
      events: list(w.events).filter(isObject).map(normaliseEvent),
      multiple: w.selectionMode === "multiple" || w.actionMode === "multiSelection"
        || (isObject(w.selection) && w.selection.type === "multiple"),
      raw: w,
    };
  }

  /**
   * A dataset's data source. The classic 27 form names a map's layer as `{ id: "{mapWidgetId}#{operationalLayerId}" }`
   * with no type (204 datasets in 24 items of the 2026-12-14 corpus, every one pointing at a map widget); it is read as
   * the `layerDataSource` it means, its map found by `ownerId` and given its web map's id once the widgets are read.
   * Before, it reached the item lookup with no item id, and every such widget failed.
   */
  function sourceFromJson(source) {
    if (!source.type && typeof source.id === "string" && source.id.includes("#")) {
      const at = source.id.indexOf("#");
      return { type: "layerDataSource", ownerId: source.id.slice(0, at), layerId: source.id.slice(at + 1) };
    }
    return source;
  }

  function normaliseDataset(d) {
    return {
      name: typeof d.name === "string" ? d.name : "main",
      type: d.type === "staticDataset" ? "static" : "service",
      data: d.data,
      source: isObject(d.dataSource) ? sourceFromJson(d.dataSource) : null,
      filter: isObject(d.filter) ? d.filter : null,
      outFields: list(d.outFields).filter(f => typeof f === "string"),
      groupBy: list(d.groupByFields).filter(f => typeof f === "string"),
      orderBy: list(d.orderByFields).filter(f => typeof f === "string"),
      statistics: list(d.statisticDefinitions).filter(isObject).filter(s => s.statisticType && s.outStatisticFieldName),
      maxFeatures: Number(d.maxFeatures) || null,
      distinct: d.returnDistinctValues === true,
      clientSide: d.clientSideStatistics === true,
      refreshInterval: Number(d.refreshInterval) || 0,
      raw: d,
    };
  }

  /**
   * An event with each action's targets as `{ widgetId, dataset, by, requiresSelection, fieldMap }`. The classic 27
   * form writes an action flat (`targetId`, `by`, `fieldMap`); later forms write a `targets` list. Both are read here.
   */
  function normaliseEvent(e) {
    return {
      type: String(e.type || ""),
      actions: list(e.actions).filter(isObject).map(a => {
        const targets = Array.isArray(a.targets) ? a.targets : (a.targetId ? [a] : []);
        return {
          type: String(a.type || ""),
          targets: targets.filter(isObject).map(t => {
            const [widgetId, dataset] = String(t.targetId || "").split("#");
            return {
              widgetId,
              dataset: dataset || null,
              by: t.by === "geometry" ? "geometry" : "whereClause",
              requiresSelection: t.requiresSelection === true,
              fieldMap: list(t.fieldMap || a.fieldMap).filter(isObject)
                .map(m => ({ source: String(m.sourceName || ""), target: String(m.targetName || "") })),
            };
          }).filter(t => t.widgetId),
        };
      }),
    };
  }

  /** Who points at whom: for each target key (`widget#dataset`, or `widget` for a map), the sources and actions. */
  function wiring(model) {
    const incoming = new Map();
    const sources = [...model.widgets, ...(model.layerSources || new Map()), ...(model.urlSources || new Map())];
    for (const [sourceId, widget] of sources) {
      for (const event of widget.events) {
        for (const action of event.actions) {
          for (const target of action.targets) {
            const key = target.dataset ? `${target.widgetId}#${target.dataset}` : target.widgetId;
            if (!incoming.has(key)) incoming.set(key, []);
            // `event` tells a map's extent (`extentChanged`) from a selection: an extent filter reads the map's
            // visible area, never a selection, and is never waiting (research/dashboards-corpus.md: 40 items).
            incoming.get(key).push({ sourceId, action: action.type, event: event.type || "selectionChanged", ...target });
          }
        }
      }
    }
    return incoming;
  }

  /** A source by id: a widget, or a map layer's selection source (`{mapId}|{layerId}`). */
  function sourceOf(model, id) {
    return model.widgets.get(id) || (model.layerSources && model.layerSources.get(id)) || (model.urlSources && model.urlSources.get(id)) || null;
  }

  /** Whether an action pointed at a target comes from a map's extent rather than a selection. */
  const isExtentLink = link => link.event === "extentChanged";

  // ------------------------------------------------------------------------------------------------ SQL

  /** A text value as a SQL literal. */
  // Joined with + rather than a template: a quote inside a template's ${} put tools/i18n.py's reader out of step for
  // the hundred lines after it, and their comments were read as page words (2026-12-14).
  const quote = value => "'" + String(value).replace(/'/g, "''") + "'";

  /** A field name as the query takes it: a plain identifier only, so nothing from the JSON reaches the where clause as SQL. */
  function field(name) {
    const text = String(name || "");
    // An enterprise geodatabase names its shape measures with parentheses (`Shape.STLength()`), and ArcGIS sends them.
    // Letters of any script, as the server's own where-clause reader takes them (char.IsLetterOrDigit): a field named
    // `año` or `確定日` (26 filters of the 2026-12-14 corpus) was refused here and its widget left empty.
    if (!/^[\p{L}_][\p{L}\p{N}_.]*(\(\))?$/u.test(text)) throw new Error(`"${text}" is not a field name this dashboard can query.`);
    return text;
  }

  const DATE_TYPES = new Set(["esriFieldTypeDate", "date", "esriFieldTypeTimestampOffset", "esriFieldTypeDateOnly", "timestamp"]);
  const NUMBER_TYPES = new Set(["esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeDouble",
    "esriFieldTypeSingle", "esriFieldTypeOID", "esriFieldTypeBigInteger", "number", "integer", "double"]);

  const pad = (n, w = 2) => String(n).padStart(w, "0");

  /** A moment as a TIMESTAMP literal in UTC, which is what an ArcGIS date holds. */
  function timestamp(moment) {
    const d = moment instanceof Date ? moment : new Date(moment);
    return `TIMESTAMP '${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}'`;
  }

  /** A literal for a value of a field of this type. */
  function literal(value, type) {
    if (value === null || value === undefined) return "NULL";
    if (DATE_TYPES.has(type)) return timestamp(typeof value === "string" && !/^\d+$/.test(value) ? Date.parse(value) : Number(value));
    if (NUMBER_TYPES.has(type) || (typeof value === "number" && !type)) {
      const n = Number(value);
      if (!Number.isFinite(n)) throw new Error(`"${value}" is not a number.`);
      return String(n);
    }
    return quote(value);
  }

  /**
   * A named period as [start, end) in the viewer's time zone (ADR-320 §5.5, INFERRED: the zone; weeks begin on
   * Sunday, as the observed items' locale's do). `now` is passed so a test can fix it.
   */
  function period(name, now = new Date()) {
    const y = now.getFullYear(), m = now.getMonth(), d = now.getDate();
    const day = (dy, dm = m, dd = d) => new Date(dy, dm, dd);
    const weekStart = day(y, m, d - now.getDay());
    switch (name) {
      case "today": return [day(y), day(y, m, d + 1)];
      case "yesterday": return [day(y, m, d - 1), day(y)];
      case "thisWeek": return [weekStart, new Date(weekStart.getFullYear(), weekStart.getMonth(), weekStart.getDate() + 7)];
      case "lastWeek": return [new Date(weekStart.getFullYear(), weekStart.getMonth(), weekStart.getDate() - 7), weekStart];
      case "thisMonth": return [day(y, m, 1), day(y, m + 1, 1)];
      case "lastMonth": return [day(y, m - 1, 1), day(y, m, 1)];
      case "thisQuarter": { const q = Math.floor(m / 3) * 3; return [day(y, q, 1), day(y, q + 3, 1)]; }
      case "lastQuarter": { const q = Math.floor(m / 3) * 3; return [day(y, q - 3, 1), day(y, q, 1)]; }
      case "thisYear": return [day(y, 0, 1), day(y + 1, 0, 1)];
      case "lastYear": return [day(y - 1, 0, 1), day(y, 0, 1)];
      case "tomorrow": return [day(y, m, d + 1), day(y, m, d + 2)];
      // The to-date periods end now, not at the period's end (2 items of the 2026-12-14 corpus write yearToDate).
      case "weekToDate": return [weekStart, now];
      case "monthToDate": return [day(y, m, 1), now];
      case "quarterToDate": return [day(y, Math.floor(m / 3) * 3, 1), now];
      case "yearToDate": return [day(y, 0, 1), now];
      default: return null;
    }
  }

  /**
   * A `date` constraint's moment. The corpus of 2026-12-14 writes it three ways: `value` (epoch or text), `date` as text
   * (`"2020-03-01"`), or the parts — `year`, `month` counted from 0, `date`, `hours`… (`month: 2, date: 26` beside a
   * sibling item's `"2020-03-26"`). Before, only `value` was read, and a rule naming its day the other two ways compared
   * the field with NULL. A day written without a time is the viewer's local day, as the date selector's is.
   */
  function constraintMoment(c) {
    if (c.value !== undefined && c.value !== null && c.value !== "") {
      const n = Number(c.value);
      return new Date(Number.isFinite(n) ? n : Date.parse(c.value));
    }
    if (typeof c.date === "string") {
      const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(c.date.trim());
      return m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : new Date(Date.parse(c.date));
    }
    if (Number.isFinite(Number(c.year)) && Number.isFinite(Number(c.date))) {
      return new Date(Number(c.year), Number(c.month) || 0, Number(c.date), Number(c.hours) || 0, Number(c.minutes) || 0,
        Number(c.seconds) || 0, Number(c.milliSeconds) || 0);
    }
    return null;
  }

  /** `now` moved by a relative constraint's span, back (`sign` -1) or forward: `{ unit: "day" | "d" | "week" …, value }`. */
  function shifted(now, c, sign) {
    const n = Number(c.value);
    if (!Number.isFinite(n)) throw new Error(`"${c.value}" is not a number of ${c.unit || "units"}.`);
    const d = new Date(now.getTime());
    const by = sign * n;
    switch (String(c.unit || "").toLowerCase()) {
      case "s": case "second": case "seconds": d.setSeconds(d.getSeconds() + by); break;
      case "min": case "minute": case "minutes": d.setMinutes(d.getMinutes() + by); break;
      case "h": case "hour": case "hours": d.setHours(d.getHours() + by); break;
      case "d": case "day": case "days": d.setDate(d.getDate() + by); break;
      case "w": case "week": case "weeks": d.setDate(d.getDate() + 7 * by); break;
      case "m": case "month": case "months": d.setMonth(d.getMonth() + by); break;
      case "y": case "year": case "years": d.setFullYear(d.getFullYear() + by); break;
      default: throw new Error(`The unit "${c.unit}" is not one this runtime knows.`);
    }
    return d;
  }

  /** A `date` or `period` constraint as the range of time it names: a period's own, or the day of a date. */
  function constraintRange(c, now) {
    if (c.type === "period") return period(c.value, now);
    const at = constraintMoment(c);
    if (!at || Number.isNaN(at.getTime())) return null;
    if (c.includeTime === true) return [at, at];
    return [new Date(at.getFullYear(), at.getMonth(), at.getDate()), new Date(at.getFullYear(), at.getMonth(), at.getDate() + 1)];
  }

  /** One filter rule as SQL (format note §5). Operators not observed are read by their names' plain meaning. */
  function ruleSql(rule, now) {
    const f = field(rule.field && rule.field.name);
    const type = rule.field && rule.field.type;
    const c = isObject(rule.constraint) ? rule.constraint : {};
    const one = () => literal(c.value, type);
    // A list with nothing in it yet narrows nothing, as a condition that has just been added does (ADR-356).
    if (["is_in", "is_not_in"].includes(rule.operator) && !list(c.values).length) return "1=1";
    const many = () => {
      const values = list(c.values);
      return values.map(v => literal(v, type)).join(", ");
    };
    switch (rule.operator) {
      case "equal": return `${f} = ${one()}`;
      case "not_equal": return `${f} <> ${one()}`;
      case "is_in": return `${f} IN (${many()})`;
      case "is_not_in": return `${f} NOT IN (${many()})`;
      case "is_null": return `${f} IS NULL`;
      case "is_not_null": return `${f} IS NOT NULL`;
      case "greater": case "greater_than": return `${f} > ${one()}`;
      case "greater_or_equal": case "greater_than_or_equal": return `${f} >= ${one()}`;
      case "less": case "less_than": return `${f} < ${one()}`;
      case "less_or_equal": case "less_than_or_equal": return `${f} <= ${one()}`;
      // A range is written `min`/`max`, `values`, or `startValue`/`endValue` (6 rules of the 2026-12-14 corpus, which
      // compared the field with NULL until then).
      case "between": return `${f} BETWEEN ${literal(c.min ?? c.startValue ?? (list(c.values)[0]), type)} AND ${literal(c.max ?? c.endValue ?? (list(c.values)[1]), type)}`;
      case "not_between": return `${f} NOT BETWEEN ${literal(c.min ?? c.startValue ?? (list(c.values)[0]), type)} AND ${literal(c.max ?? c.endValue ?? (list(c.values)[1]), type)}`;
      case "contains": return `${f} LIKE ${quote(`%${c.value}%`)}`;
      case "not_contains": return `${f} NOT LIKE ${quote(`%${c.value}%`)}`;
      case "starts_with": case "begins_with": return `${f} LIKE ${quote(`${c.value}%`)}`;
      case "is_empty": return `(${f} IS NULL OR ${f} = '')`;
      case "is_not_empty": return `(${f} IS NOT NULL AND ${f} <> '')`;
      case "ends_with": return `${f} LIKE ${quote(`%${c.value}`)}`;
      case "is_on": case "is_not_on": {
        const range = constraintRange(c, now);
        if (!range) throw new Error(`The period "${c.value ?? c.date}" is not one this runtime knows.`);
        const inside = `${f} >= ${timestamp(range[0])} AND ${f} < ${timestamp(range[1])}`;
        return rule.operator === "is_on" ? `(${inside})` : `NOT (${inside})`;
      }
      // Before and after a day or a period: outside its whole range. "On or before" and "on or after" take the range in.
      // Before 2026-12-14 these four read only `value`, and `is_on_after` and `is_on_before` (72 rules of the corpus)
      // were refused, which left the widget empty with an error.
      case "is_before": case "is_after": case "is_on_before": case "is_on_after": {
        const range = c.type === "period" || c.type === "date" || c.date !== undefined || c.year !== undefined ? constraintRange(c, now) : null;
        if (!range) return `${f} ${rule.operator === "is_before" ? "<" : rule.operator === "is_after" ? ">" : rule.operator === "is_on_before" ? "<=" : ">="} ${one()}`;
        if (rule.operator === "is_before") return `${f} < ${timestamp(range[0])}`;
        if (rule.operator === "is_after") return `${f} >= ${timestamp(range[1])}`;
        if (rule.operator === "is_on_before") return `${f} < ${timestamp(range[1])}`;
        return `${f} >= ${timestamp(range[0])}`;
      }
      // Relative to now (`relativeDate`, 98 rules of the corpus): the last n units up to now, before them, the next n
      // units, after them.
      case "is_within_last": return `${f} >= ${timestamp(shifted(now, c, -1))} AND ${f} <= ${timestamp(now)}`;
      case "is_before_last": return `${f} < ${timestamp(shifted(now, c, -1))}`;
      case "is_within_next": return `${f} >= ${timestamp(now)} AND ${f} <= ${timestamp(shifted(now, c, 1))}`;
      case "is_after_next": return `${f} > ${timestamp(shifted(now, c, 1))}`;
      default: throw new Error(`The filter operator "${rule.operator}" is not one this runtime knows.`);
    }
  }

  /** A filter group (or rule) as SQL; an empty group is no condition. */
  function filterSql(node, now = new Date()) {
    if (!isObject(node)) return "";
    if (node.type === "filterRule") return ruleSql(node, now);
    const parts = list(node.rules).map(r => filterSql(r, now)).filter(Boolean);
    if (!parts.length) return "";
    if (parts.length === 1) return parts[0];
    const glue = node.condition === "OR" ? " OR " : " AND ";
    return `(${parts.map(p => `(${p})`).join(glue)})`;
  }

  /** Clauses joined with AND, the empty ones left out; `1=1` when there are none, as ArcGIS clients write it. */
  function and(...clauses) {
    const parts = clauses.flat().filter(c => c && String(c).trim());
    if (!parts.length) return "1=1";
    if (parts.length === 1) return String(parts[0]);
    return parts.map(p => `(${p})`).join(" AND ");
  }

  // ------------------------------------------------------------------------------------------------ queries

  /** The parameters of a statistic query for a dataset (ADR-320 §5.4); `where` is the dataset's whole condition. */
  function statisticQuery(dataset, where) {
    const params = {
      f: "json",
      where: where || "1=1",
      returnGeometry: "false",
      outStatistics: JSON.stringify(dataset.statistics.map(s => ({
        statisticType: String(s.statisticType),
        onStatisticField: field(s.onStatisticField),
        outStatisticFieldName: field(s.outStatisticFieldName),
      }))),
    };
    if (dataset.groupBy.length) params.groupByFieldsForStatistics = dataset.groupBy.map(field).join(",");
    if (dataset.orderBy.length) params.orderByFields = dataset.orderBy.map(orderPart).join(",");
    return params;
  }

  /** `field asc` / `value DESC`, checked. */
  function orderPart(text) {
    const [name, way] = String(text).trim().split(/\s+/);
    const dir = /^desc$/i.test(way || "") ? "DESC" : "ASC";
    return `${field(name)} ${dir}`;
  }

  /** The parameters of a feature query for a dataset; `geometry` asks for shapes (a map, a geometry action). */
  function featureQuery(dataset, where, options = {}) {
    const fields = dataset.outFields.length ? dataset.outFields : ["*"];
    const params = {
      f: "json",
      where: where || "1=1",
      outFields: fields.map(f => (f === "*" ? "*" : field(f))).join(","),
      returnGeometry: options.geometry ? "true" : "false",
    };
    if (options.geometry) params.outSR = "4326";
    const limit = Math.min(dataset.maxFeatures || options.limit || 2000, options.ceiling || 50000);
    params.resultRecordCount = String(limit);
    if (dataset.orderBy.length) params.orderByFields = dataset.orderBy.map(orderPart).join(",");
    if (dataset.distinct && !options.geometry) params.returnDistinctValues = "true";
    Object.assign(params, spatialFilter(options.envelope, options.shape));
    return params;
  }

  /** The type name of an Esri JSON geometry, or null. */
  function geometryTypeOf(g) {
    if (!isObject(g)) return null;
    if (Number.isFinite(g.x) && Number.isFinite(g.y)) return "esriGeometryPoint";
    if (Array.isArray(g.points)) return "esriGeometryMultipoint";
    if (Array.isArray(g.paths)) return "esriGeometryPolyline";
    if (Array.isArray(g.rings)) return "esriGeometryPolygon";
    if (["xmin", "ymin", "xmax", "ymax"].every(k => Number.isFinite(g[k]))) return "esriGeometryEnvelope";
    return null;
  }

  /**
   * The shape a geometry filter sends, from the selected features' WGS84 geometries (D-503). Observed (ADR-320, the
   * Dashboards app at 4.33.0, one point selected in a list): the app sent that feature's own geometry — `geometry`
   * `{x, y}`, `geometryType: esriGeometryPoint`, `inSR: 4326`, `spatialRel: esriSpatialRelIntersects`. One geometry is
   * sent as itself and several points as one multipoint; several lines or polygons fall back to their extent, since a
   * query takes one geometry and the page has no union (INFERRED: a selection of several was not observed).
   */
  function selectionShape(geometries) {
    const shapes = list(geometries).filter(g => geometryTypeOf(g));
    if (!shapes.length) return null;
    const strip = g => { const { spatialReference, ...rest } = g; return rest; };
    if (shapes.length === 1) return { geometry: strip(shapes[0]), geometryType: geometryTypeOf(shapes[0]) };
    const types = new Set(shapes.map(geometryTypeOf));
    if ([...types].every(t => t === "esriGeometryPoint" || t === "esriGeometryMultipoint")) {
      return { geometry: { points: shapes.flatMap(g => (g.points ? g.points : [[g.x, g.y]])) }, geometryType: "esriGeometryMultipoint" };
    }
    return null;
  }

  /** The query parameters of a geometry filter: a shape when there is one, else an envelope, in WGS84. */
  function spatialFilter(envelope, shape) {
    if (shape && shape.geometry) {
      return { geometry: JSON.stringify({ ...shape.geometry, spatialReference: { wkid: 4326 } }), geometryType: shape.geometryType, inSR: "4326", spatialRel: "esriSpatialRelIntersects" };
    }
    if (envelope) {
      return { geometry: JSON.stringify({ ...envelope, spatialReference: { wkid: 4326 } }), geometryType: "esriGeometryEnvelope", inSR: "4326", spatialRel: "esriSpatialRelIntersects" };
    }
    return {};
  }

  /** Statistics computed in the page from features, for `clientSideStatistics` (§5.4). Answers rows like the server's. */
  function clientStatistics(features, dataset) {
    const groups = new Map();
    for (const f of features) {
      const a = f.attributes || f;
      const key = JSON.stringify(dataset.groupBy.map(g => a[g] ?? null));
      if (!groups.has(key)) groups.set(key, { by: dataset.groupBy.map(g => a[g] ?? null), rows: [] });
      groups.get(key).rows.push(a);
    }
    if (!groups.size && !dataset.groupBy.length) groups.set("[]", { by: [], rows: [] });
    const out = [];
    for (const { by, rows } of groups.values()) {
      const row = {};
      dataset.groupBy.forEach((g, i) => { row[g] = by[i]; });
      for (const s of dataset.statistics) {
        const values = rows.map(r => r[s.onStatisticField]).filter(v => v !== null && v !== undefined);
        const nums = values.map(Number).filter(Number.isFinite);
        const sum = nums.reduce((t, n) => t + n, 0);
        row[s.outStatisticFieldName] = {
          count: values.length,
          sum,
          avg: nums.length ? sum / nums.length : null,
          min: nums.length ? Math.min(...nums) : null,
          max: nums.length ? Math.max(...nums) : null,
          stddev: nums.length > 1 ? Math.sqrt(nums.reduce((t, n) => t + (n - sum / nums.length) ** 2, 0) / (nums.length - 1)) : null,
          var: nums.length > 1 ? nums.reduce((t, n) => t + (n - sum / nums.length) ** 2, 0) / (nums.length - 1) : null,
        }[String(s.statisticType).toLowerCase()] ?? null;
      }
      out.push(row);
    }
    return out;
  }

  // ------------------------------------------------------------------------------------------------ selections

  /**
   * The field a source's selection is about: a category selector's or a chart's group-by field, a number or date
   * selector's own field, or the object id for a list or a table of features.
   */
  function selectionField(widget) {
    const main = widget.datasets.find(d => d.name === "main") || widget.datasets[0];
    const raw = widget.raw;
    if (isNumberSelector(widget.type) || widget.type === "dateSelectorWidget") return raw.field || "value";
    if (raw.category && typeof raw.category.fieldName === "string" && raw.category.fieldName) return raw.category.fieldName;
    if (main && main.groupBy.length) return main.groupBy[0];
    return null;
  }

  /**
   * The predicate one source's selection puts on one target (ADR-320 §5.5), or null for *no condition*.
   *
   * A selection is `{ values: [...], fieldType }` for categories, `{ min, max, fieldType }` for a number or date range,
   * or `{ objectIds: [...], idField, extent }` for features. The target's field is the `fieldMap`'s target name for the
   * source's field, else the same name.
   */
  function selectionPredicate(selection, target, sourceField) {
    if (!selection) return null;
    // An experience's Filter widget (ADR-361 §5.11): its selection is the SQL of its filters that are on, on the layer
    // its targets read.
    if (typeof selection.where === "string") return selection.where.trim() || null;
    const mapped = name => {
      const hit = (target.fieldMap || []).find(m => m.source === name) || (target.fieldMap || [])[0];
      return hit && hit.target ? hit.target : name;
    };
    if (selection.objectIds) {
      if (!selection.objectIds.length) return null;
      if (target.sameSource === false && !(target.fieldMap || []).length) return null;
      return `${field(mapped(selection.idField || "OBJECTID"))} IN (${selection.objectIds.map(n => literal(n, "esriFieldTypeOID")).join(", ")})`;
    }
    const f = field(mapped(sourceField));
    // A named filter chosen in a date selector, or a URL parameter's operator: its rules are about `filterField`, the
    // name the app writes for "the field this selector filters", which becomes the target's field here.
    if (selection.filter) return filterSql(renamedFilter(selection.filter, f), selection.now || new Date()) || null;
    if (selection.values) {
      if (!selection.values.length) return null;
      const nulls = selection.values.some(v => v === null);
      const rest = selection.values.filter(v => v !== null);
      const parts = [];
      if (rest.length === 1) parts.push(`${f} = ${literal(rest[0], selection.fieldType)}`);
      else if (rest.length > 1) parts.push(`${f} IN (${rest.map(v => literal(v, selection.fieldType)).join(", ")})`);
      if (nulls) parts.push(`${f} IS NULL`);
      return parts.length === 1 ? parts[0] : `(${parts.join(" OR ")})`;
    }
    const has = v => v !== null && v !== undefined && v !== "";
    if (has(selection.min) && has(selection.max)) return `${f} BETWEEN ${literal(selection.min, selection.fieldType)} AND ${literal(selection.max, selection.fieldType)}`;
    if (has(selection.min)) return `${f} >= ${literal(selection.min, selection.fieldType)}`;
    if (has(selection.max)) return `${f} <= ${literal(selection.max, selection.fieldType)}`;
    return null;
  }

  /** A filter tree with every rule's field renamed to `name`, so a selector's rules land on a target's field. */
  function renamedFilter(node, name) {
    if (!isObject(node)) return node;
    if (node.type === "filterRule") return { ...node, field: { ...(isObject(node.field) ? node.field : {}), name } };
    return { ...node, rules: list(node.rules).map(r => renamedFilter(r, name)) };
  }

  /** Whether a selection holds nothing: no values, no features, no range, no filter. */
  function emptySelection(selection) {
    if (selection && typeof selection.where === "string") return !selection.where.trim();
    return !selection || (selection.values && !selection.values.length) || (selection.objectIds && !selection.objectIds.length)
      || (!selection.values && !selection.objectIds && !selection.filter && !selection.extent
        && (selection.min ?? "") === "" && (selection.max ?? "") === "");
  }

  /**
   * The whole condition of a target dataset: its own filter, and every filter action pointed at it whose source has a
   * selection, by attribute. `selections` maps a source widget id to its selection. Answers `{ where, envelope,
   * waiting }`: `waiting` is the name of a source with `requiresSelection` and nothing selected, and the widget shows
   * its *no filter* state rather than querying (§6 of the format note).
   */
  function datasetCondition(model, widgetId, datasetName, selections, options = {}) {
    const widget = model.widgets.get(widgetId);
    const dataset = widget && widget.datasets.find(d => d.name === datasetName);
    const own = dataset ? filterSql(dataset.filter, options.now) : "";
    const incoming = (options.wiring || wiring(model)).get(`${widgetId}#${datasetName}`) || [];
    const parts = [own, options.extraWhere || ""];
    const boxes = [];
    const shapes = [];
    let waiting = null;

    for (const link of incoming) {
      if (link.action !== "filter") continue;
      const source = sourceOf(model, link.sourceId);
      if (!source) continue;
      if (isExtentLink(link)) {
        // The map's visible area, in WGS84, once the map has one; before that, no condition (the map is still loading).
        const extent = options.extents ? options.extents[link.sourceId] : null;
        if (extent) boxes.push(extent);
        continue;
      }
      const selection = selections ? selections[link.sourceId] : null;
      if (emptySelection(selection)) {
        if (link.requiresSelection && !waiting) waiting = source.caption ? stripTags(source.caption) : source.name || typeName(source.type);
        continue;
      }
      if (link.by === "geometry") {
        if (selection.extent) boxes.push(selection.extent);
        shapes.push(selection.geometries ? selectionShape(selection.geometries) : null);
        continue;
      }
      const sameSource = dataset && sameSourceOf(source, dataset);
      const predicate = selectionPredicate(selection, { ...link, sameSource }, selectionField(source) || selection.field);
      if (predicate) parts.push(predicate);
    }

    // One geometry filter with a shape sends the shape; two filters, or one without, keep the extent (D-503).
    const shape = shapes.length === 1 && shapes[0] ? shapes[0] : null;
    return { where: and(parts), envelope: boxes.length ? unionBoxes(boxes) : null, shape, waiting };
  }

  /** Whether a source widget's main dataset reads the same layer as a target dataset. */
  function sameSourceOf(sourceWidget, dataset) {
    const main = sourceWidget.datasets.find(d => d.name === "main") || sourceWidget.datasets[0];
    return !!(main && main.source && dataset.source && sourceKey(main.source) === sourceKey(dataset.source));
  }

  /** A data source as one comparable string. */
  function sourceKey(source) {
    if (!source) return "";
    // The web map's id before the map widget's: the same layer of the same web map is one source, whichever widget names it.
    if (source.type === "layerDataSource") return `map:${source.itemId || source.ownerId || ""}:${source.layerId}`;
    if (source.type === "arcadeDataSource") return `arcade:${source.itemId}`;
    return `item:${source.itemId}:${source.layerId}`;
  }

  function unionBoxes(boxes) {
    return boxes.reduce((a, b) => ({
      xmin: Math.min(a.xmin, b.xmin), ymin: Math.min(a.ymin, b.ymin), xmax: Math.max(a.xmax, b.xmax), ymax: Math.max(a.ymax, b.ymax),
    }));
  }

  /** The map-layer filters pointed at a map widget's layers: `{ layerId: where }`. */
  function mapLayerConditions(model, mapWidgetId, selections, options = {}) {
    const out = {};
    const links = options.wiring || wiring(model);
    for (const [key, incoming] of links) {
      const [wid, layerId] = key.split("#");
      if (wid !== mapWidgetId || !layerId) continue;
      const parts = [];
      for (const link of incoming) {
        if (link.action !== "filter" || link.by === "geometry" || isExtentLink(link)) continue;
        const source = sourceOf(model, link.sourceId);
        const selection = selections ? selections[link.sourceId] : null;
        if (!source || !selection) continue;
        const predicate = selectionPredicate(selection, link, selectionField(source) || selection.field);
        if (predicate) parts.push(predicate);
      }
      if (parts.length) out[layerId] = and(parts);
    }
    return out;
  }

  // ------------------------------------------------------------------------------------------------ what each widget asks

  const STATISTIC_WIDGETS = new Set(["indicatorWidget", "gaugeWidget", "serialChartWidget", "pieChartWidget", "categorySelectorWidget"]);
  const FEATURE_WIDGETS = new Set(["listWidget", "tableWidget", "detailsWidget", "embeddedContentWidget", "richTextWidget"]);

  /**
   * What a widget reads, dataset by dataset: `stat` (a statistic query), `features`, `static` (a number in the JSON),
   * or `arcade` (a data expression, not run — D-499). A table whose dataset has statistics is a statistic table.
   * A dataset with no source and no statistics answers nothing and is left out.
   */
  function plan(widget) {
    return widget.datasets.map(d => {
      if (d.type === "static") return { dataset: d, kind: "static" };
      if (d.source && d.source.type === "arcadeDataSource") return { dataset: d, kind: "arcade" };
      if (!d.source) return null;
      if (STATISTIC_WIDGETS.has(widget.type) || (widget.type === "tableWidget" && d.statistics.length)) {
        return d.statistics.length ? { dataset: d, kind: "stat" } : { dataset: d, kind: "features" };
      }
      if (FEATURE_WIDGETS.has(widget.type)) return { dataset: d, kind: "features" };
      return null;
    }).filter(Boolean);
  }

  /** A symbol's colour (`[r, g, b, a]` on 0–255) as CSS, or null for none. */
  function colourOf(rgba) {
    if (typeof rgba === "string") return rgba;
    if (!Array.isArray(rgba) || rgba.length < 3 || rgba.slice(0, 3).some(c => !(Number(c) >= 0))) return null;
    const a = rgba.length > 3 ? Math.max(0, Math.min(255, Number(rgba[3]))) / 255 : 1;
    return `rgba(${rgba.slice(0, 3).map(Number).join(", ")}, ${Math.round(a * 1000) / 1000})`;
  }

  /** A category value's label: the override, the null or blank label, or the value itself. */
  function categoryLabel(value, category = {}) {
    const hit = list(category.labelOverrides).find(o => isObject(o) && String(o.key) === String(value));
    if (hit && hit.label !== undefined) return String(hit.label);
    if (value === null || value === undefined) return category.nullLabel || "Null";
    if (value === "") return category.blankLabel || "Blank";
    return String(value);
  }

  /**
   * A serial or pie chart as one shape whichever family it came from: the category field, the value field, the split
   * field, whether bars lie flat, the series kind and colours. Classic charts keep these on the widget (`category`,
   * `graphs`, `rotate`); current ones in `chartConfig` (format note §8).
   */
  function chartSpec(widget) {
    const w = widget.raw;
    const main = widget.datasets.find(d => d.name === "main") || widget.datasets[0];
    const cfg = isObject(w.chartConfig) ? w.chartConfig : null;
    const series = cfg ? list(cfg.series).filter(isObject) : [];
    const graphs = list(w.graphs).filter(isObject);
    const first = series[0] || null;
    const categoryField = (first && first.x) || (isObject(w.category) && w.category.fieldName) || (main && main.groupBy[0]) || null;
    const valueField = (first && first.y) || (graphs[0] && graphs[0].valueField)
      || (main && main.statistics[0] && main.statistics[0].outStatisticFieldName) || "value";
    const splitField = isObject(w.splitBy) && typeof w.splitBy.fieldName === "string" && w.splitBy.fieldName ? w.splitBy.fieldName : null;
    const kind = first ? (first.type === "lineSeries" ? "line" : "bar") : (graphs[0] && /line/i.test(graphs[0].type || "") ? "line" : "bar");
    const colours = new Map();
    const renderer = cfg && isObject(cfg.chartRenderer) ? cfg.chartRenderer : null;
    if (renderer && renderer.type === "uniqueValue") {
      for (const info of list(renderer.uniqueValueInfos).filter(isObject)) {
        const c = colourOf(info.symbol && info.symbol.color);
        if (c) colours.set(info.value === null ? null : String(info.value), c);
      }
    }
    const seriesColour = colourOf(first && first.fillSymbol && first.fillSymbol.color) || (graphs[0] && graphs[0].lineColor) || null;
    // Every series, not the first only (research/dashboards-corpus.md: 76 items have several), and for a split chart
    // the statistic's own field: the series' `y` there names a split value ("F", "M"), not a column of the answer.
    const statistic = main && main.statistics[0] && main.statistics[0].outStatisticFieldName;
    const seriesList = chartSeries(w, cfg, series, graphs, splitField);
    const fields = (w.categoryType === "fields" && main) ? main.statistics.map(st => ({ field: st.onStatisticField, out: st.outStatisticFieldName })) : [];
    return {
      categoryField: w.categoryType === "fields" ? "category" : categoryField,
      valueField: splitField && statistic ? statistic : (w.categoryType === "fields" ? "value" : valueField),
      splitField, kind,
      series: seriesList,
      fields,
      stacking: chartStacking(w, cfg),
      guides: chartGuides(w, cfg),
      legend: !!((cfg && isObject(cfg.legend) && cfg.legend.visible) || (isObject(w.legend) && w.legend.enabled)),
      dateAxis: chartDateAxis(w),
      rotate: w.rotate === true || (cfg && cfg.rotated === true),
      colours, seriesColour,
      category: isObject(w.category) ? w.category : {},
      innerRadius: Number(first && first.innerRadius) || Number(w.innerRadius) || 0,
      valueFormat: isObject(w.valueFormat) ? w.valueFormat : {},
      percentageFormat: isObject(w.percentageFormat) ? w.percentageFormat : { style: "percent", maximumFractionDigits: 1 },
      labelsAsPercentage: w.dataLabelsFormat === "percentage",
      categoryType: w.categoryType || "groupByValues",
    };
  }

  /**
   * A current-family series' kind. A `lineSeries` is an area when `showArea` is on and its `areaColor` is not fully
   * transparent, and when `showArea` is not written at all: ArcGIS Dashboards filled the area under such a line
   * (seen 2026-12-14, D-647; every line of the corpus writes `showArea`, the designer before 2026-12-15 did not).
   * `lineSmoothed` makes it a smooth line.
   */
  function currentSeriesKind(x) {
    if (!isObject(x) || x.type !== "lineSeries") return seriesKind(isObject(x) ? x.type : "");
    const clear = Array.isArray(x.areaColor) && x.areaColor.length > 3 && Number(x.areaColor[3]) === 0;
    if (x.showArea === undefined || (x.showArea === true && !clear)) return "area";
    return x.lineSmoothed === true ? "smooth" : "line";
  }

  /** A series kind from either family's type: `bar`, `line`, `smooth` or `area`. */
  function seriesKind(type, fillAlphas) {
    const t = String(type || "");
    if (/smooth/i.test(t)) return Number(fillAlphas) > 0 ? "area" : "smooth";
    if (/line|step/i.test(t)) return Number(fillAlphas) > 0 ? "area" : "line";
    if (/area/i.test(t)) return "area";
    return "bar";
  }

  /**
   * A serial chart's series: `{ key, name, kind, colour, field }`, `field` the answer's column the series reads. A split
   * chart's series are its split values and are found in the data (`key` null here: `chartTable` names them); its
   * kind and colours come from the series written for each value, or from the split template.
   */
  function chartSeries(w, cfg, series, graphs, splitField) {
    if (cfg) {
      const own = series.filter(x => x.id !== "__split-by-template__");
      if (splitField) {
        const template = isObject(w.splitBy) && isObject(w.splitBy.missingSeriesTemplate) ? w.splitBy.missingSeriesTemplate : own[0] || {};
        return [{ key: null, split: true, kind: currentSeriesKind(template),
          colours: new Map(own.map(x => [String(x.y), colourOf((x.fillSymbol || x.lineSymbol || {}).color)]).filter(e => e[1])),
          names: new Map(own.map(x => [String(x.y), x.name || String(x.y)])) }];
      }
      return own.map((x, i) => ({ key: `s${i}`, name: typeof x.name === "string" ? x.name : "", kind: currentSeriesKind(x),
        colour: colourOf(((currentSeriesKind(x) === "bar" ? x.fillSymbol : x.lineSymbol) || x.fillSymbol || x.lineSymbol || {}).color),
        field: x.y || null }));
    }
    if (splitField) {
      const props = isObject(w.splitBy) ? list(w.splitBy.seriesProperties).filter(isObject) : [];
      const common = isObject(w.commonGraphProperties) ? w.commonGraphProperties : {};
      return [{ key: null, split: true, kind: seriesKind(common.type, common.fillAlphas),
        colours: new Map(props.map(x => [String(x.value), x.lineColor || x.fillColors || null]).filter(e => e[1])),
        names: new Map(props.map(x => [String(x.value), x.title || String(x.value)])) }];
    }
    return graphs.map((g, i) => ({ key: `s${i}`, name: typeof g.title === "string" ? g.title : "", kind: seriesKind(g.type || "column", g.fillAlphas),
      colour: typeof g.lineColor === "string" ? g.lineColor : (typeof g.fillColors === "string" ? g.fillColors : null), field: g.valueField || null }));
  }

  /** `side` (side by side), `stacked` or `stacked100`, from either family. */
  function chartStacking(w, cfg) {
    const current = cfg && typeof cfg.stackedType === "string" ? cfg.stackedType : "";
    if (current === "stacked" || current === "stacked100") return current;
    const axis = isObject(w.valueAxis) ? w.valueAxis.stackType : "";
    const common = isObject(w.commonGraphProperties) ? w.commonGraphProperties.stackType : "";
    const classic = String(axis || common || "");
    if (classic === "regular") return "stacked";
    if (classic === "100%") return "stacked100";
    return "side";
  }

  /** A classic guide's `#rrggbb` at its `fillAlpha` or `lineAlpha`, 0 to 1; anything else as it is. */
  function clearer(colour, alpha) {
    const hex = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(colour), a = Number(alpha);
    return hex && alpha !== undefined && alpha !== null && a >= 0 && a < 1 ? `rgba(${hex.slice(1).map(x => parseInt(x, 16)).join(", ")}, ${a})` : colour;
  }

  /**
   * The value axis's guides (reference lines and bands): `{ from, to, label, colour, band }`. The current family keeps
   * them on its second axis as `chartGuide` with `start`/`end`; the classic one as `guides` with `value`/`toValue`.
   */
  function chartGuides(w, cfg) {
    const out = [];
    if (cfg) {
      const axis = list(cfg.axes)[1];
      for (const g of list(axis && axis.guides).filter(isObject)) {
        // A guide without its value yet, or a band without its end, is not drawn: null is not zero (ADR-356).
        if (g.visible === false || g.start === null || g.start === "") continue;
        if ((g.style || {}).type === "esriSFS" && (g.end === null || g.end === "")) continue;
        const from = Number(g.start), to = g.end === undefined || g.end === null ? from : Number(g.end);
        if (!Number.isFinite(from)) continue;
        const colour = colourOf((g.style || {}).color) || "rgba(120, 120, 120, 0.6)";
        // Width and the label's side as ArcGIS writes them (driven 2026-12-16, ADR-356): `style.width`, `label.horizontalAlignment`.
        out.push({ from, to: Number.isFinite(to) ? to : from, label: (isObject(g.label) && g.label.text) || "", colour, band: Number.isFinite(to) && to !== from,
          width: Number((g.style || {}).width) > 0 ? Math.min(10, Number(g.style.width)) : 1.5, right: isObject(g.label) && g.label.horizontalAlignment === "right",
          // `default` is the name ArcGIS gives a guide nobody named (1,517 ranges read, 2026-12-31): not a text to show.
          front: g.above === true, labelColour: isObject(g.label) ? colourOf(g.label.color) : null, hover: typeof g.name === "string" && g.name !== "default" ? g.name : "" });
      }
      return out;
    }
    for (const g of list(w.guides).filter(isObject)) {
      const from = Number(g.value);
      if (g.value === null || g.value === "" || !Number.isFinite(from)) continue;
      const to = g.toValue === undefined || g.toValue === null ? from : Number(g.toValue);
      out.push({ from, to: Number.isFinite(to) ? to : from, label: typeof g.label === "string" ? g.label : "",
        colour: Number.isFinite(to) && to !== from ? clearer(g.fillColor || g.lineColor || g.color || "#787878", g.fillAlpha)
          : clearer(g.lineColor || g.color || g.fillColor || "rgba(120, 120, 120, 0.6)", g.lineAlpha), band: Number.isFinite(to) && to !== from,
        width: Number(g.lineThickness) > 0 ? Math.min(10, Number(g.lineThickness)) : 1.5, right: g.position === "right",
        front: g.above === true, labelColour: null, hover: typeof g.balloonText === "string" ? g.balloonText : "" });
    }
    return out;
  }

  /**
   * A serial chart's two axes as the designer and the renderer use them (ADR-356): `{ category, value }`, each
   * `{ title, titleSize, titleAngle, labels, labelSize, grid, gridColour }`, and on the value axis `minimum`, `maximum`
   * and `integers`. The current family keeps them in `chartConfig.axes` (0 the category axis, 1 the value axis),
   * as ArcGIS Dashboards wrote them when driven on 2026-12-16: a title's text in `title.content.text` and its turn in
   * `angle` (270 up, 90 down), `minimum`, `maximum`, `integerOnlyValues`, `labels.visible`, a `grid` line. The classic
   * one keeps `categoryAxis` and `valueAxis` (281 of 285 corpus charts): `title`, `titleFontSize`, `titleRotation`,
   * `labelsEnabled`, `fontSize`, `gridAlpha`, `gridColor`, `minimum`, `maximum`, `integersOnly`.
   */
  function chartAxes(w) {
    const cfg = isObject(w && w.chartConfig) ? w.chartConfig : null;
    const num = v => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
    const current = a => {
      const title = isObject(a.title) && a.title.visible !== false && isObject(a.title.content) ? a.title.content : {};
      const labels = isObject(a.labels) ? a.labels : {};
      const grid = isObject(a.grid) ? a.grid : null;
      const gridColour = grid ? colourOf(grid.color) : null;
      return {
        title: typeof title.text === "string" ? title.text : "",
        titleSize: num(isObject(title.font) ? title.font.size : null),
        titleAngle: num(title.angle),
        labels: labels.visible !== false && a.visible !== false,
        labelSize: num(isObject(labels.content) && isObject(labels.content.font) ? labels.content.font.size : null),
        // No grid written is ArcGIS's default, which draws one; one written with no width or a clear colour draws none.
        grid: !grid || (grid.visible !== false && Number(grid.width ?? 1) > 0 && !(Array.isArray(grid.color) && Number(grid.color[3]) === 0)),
        gridColour,
        minimum: num(a.minimum), maximum: num(a.maximum), integers: a.integerOnlyValues === true,
      };
    };
    const classic = a => ({
      title: typeof a.title === "string" ? a.title : "",
      titleSize: num(a.titleFontSize),
      titleAngle: num(a.titleRotation),
      labels: a.labelsEnabled !== false,
      labelSize: num(a.fontSize),
      grid: a.gridAlpha === undefined ? true : Number(a.gridAlpha) > 0,
      gridColour: typeof a.gridColor === "string" ? a.gridColor : null,
      minimum: num(a.minimum), maximum: num(a.maximum), integers: a.integersOnly === true,
    });
    const axes = cfg ? list(cfg.axes) : [];
    const pick = (i, legacy) => (cfg && isObject(axes[i]) ? current(axes[i]) : isObject(w && w[legacy]) ? classic(w[legacy]) : current({}));
    const out = { category: pick(0, "categoryAxis"), value: pick(1, "valueAxis") };
    // A minimum above the maximum is no range: both are dropped, and the axis follows the data.
    if (out.value.minimum !== null && out.value.maximum !== null && out.value.minimum >= out.value.maximum) out.value.minimum = out.value.maximum = null;
    return out;
  }

  /**
   * Ticks for a value axis an author may have bounded (ADR-356): the data's own ticks, cut to the bounds, with each
   * bound itself a tick. `{ ticks, lo, hi }`.
   */
  function boundedTicks(min, max, count, integer, axis) {
    const lo = axis && axis.minimum !== null && axis.minimum !== undefined ? axis.minimum : min;
    const hi = axis && axis.maximum !== null && axis.maximum !== undefined ? axis.maximum : max;
    // A bounded axis need not reach zero (8 to 14), so its ticks are stepped over its own range, in whole steps of 1, 2
    // or 5 times a power of ten; an unbounded one keeps the data's ticks, which start at zero.
    const bounded = !!axis && ((axis.minimum !== null && axis.minimum !== undefined) || (axis.maximum !== null && axis.maximum !== undefined));
    let t;
    if (bounded) {
      const a = Math.min(lo, hi), b = Math.max(lo, hi);
      const raw = (b - a || 1) / Math.max(1, count + 1);
      const power = 10 ** Math.floor(Math.log10(raw));
      let step = [1, 2, 5, 10].map(m => m * power).find(x => x >= raw) || raw;
      if (integer || (axis && axis.integers)) step = Math.max(1, Math.round(step));
      t = [];
      for (let v = Math.ceil(a / step) * step; v <= b + step / 1e6; v += step) t.push(Number(v.toPrecision(12)));
    } else {
      t = ticks(Math.min(lo, hi), Math.max(lo, hi), count, integer || !!(axis && axis.integers));
    }
    const fixedLo = axis && axis.minimum !== null && axis.minimum !== undefined;
    const fixedHi = axis && axis.maximum !== null && axis.maximum !== undefined;
    if (fixedLo) t = [lo, ...t.filter(v => v > lo)];
    if (fixedHi) t = [...t.filter(v => v < hi), hi];
    if (axis && axis.integers) t = t.filter(v => Number.isInteger(v));
    if (t.length < 2) t = [lo, hi];
    return { ticks: t, lo: t[0], hi: t[t.length - 1] };
  }

  /** A date category axis: `{ period }` in amCharts' letters (`YYYY`, `MM`, `DD`, `hh`, `mm`, `ss`), or null. */
  function chartDateAxis(w) {
    const axis = isObject(w.categoryAxis) ? w.categoryAxis : {};
    if (!(w.parseDates === true || axis.parseDates === true)) return null;
    const period = String(w.minPeriod || axis.minPeriod || "DD");
    return { period: /^(YYYY|MM|WW|DD|hh|mm|ss|fff)$/.test(period) ? period : "DD" };
  }

  /** A moment's parts in a time zone (the dashboard's, else the viewer's). */
  function zoned(ms, timeZone) {
    const parts = {};
    try {
      for (const p of new Intl.DateTimeFormat("en-US", { timeZone: timeZone || undefined, hourCycle: "h23", year: "numeric",
        month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" }).formatToParts(new Date(ms))) parts[p.type] = Number(p.value);
    } catch { return zoned(ms, undefined); }
    return parts;
  }

  /**
   * The start of the period a moment falls in, as a sortable key: `2026-03`, `2026-03-14`, `2026-03-14 09:00`. A
   * chart grouped by a date field asks the server for each distinct moment and bins them here by its period, as the
   * Dashboards app's chart does (research/dashboards-corpus.md: 94 grouped date charts).
   */
  function periodKey(ms, period, timeZone) {
    const z = zoned(ms, timeZone);
    const p2 = n => String(n).padStart(2, "0");
    if (period === "YYYY") return `${z.year}`;
    if (period === "MM") return `${z.year}-${p2(z.month)}`;
    if (period === "DD" || period === "WW") return `${z.year}-${p2(z.month)}-${p2(z.day)}`;
    if (period === "hh") return `${z.year}-${p2(z.month)}-${p2(z.day)} ${p2(z.hour)}:00`;
    return `${z.year}-${p2(z.month)}-${p2(z.day)} ${p2(z.hour)}:${p2(z.minute)}`;
  }

  /** The UTC moment a wall-clock time in a time zone is. */
  function zonedToUtc(y, m, d, hh, mm, timeZone) {
    const guess = Date.UTC(y, m - 1, d, hh, mm);
    const z = zoned(guess, timeZone);
    const shown = Date.UTC(z.year, z.month - 1, z.day, z.hour, z.minute, z.second || 0);
    return guess - (shown - guess);
  }

  /** A period key's first and last millisecond, in the time zone it was cut in: `[from, to]`. */
  function periodRange(key, period, timeZone) {
    const [date, time] = key.split(" ");
    const [y, m = 1, d = 1] = date.split("-").map(Number);
    const [hh = 0, mm = 0] = (time || "").split(":").map(Number);
    const from = zonedToUtc(y, m, d, hh, mm, timeZone);
    const next = period === "YYYY" ? zonedToUtc(y + 1, 1, 1, 0, 0, timeZone)
      : period === "MM" ? zonedToUtc(m === 12 ? y + 1 : y, m === 12 ? 1 : m + 1, 1, 0, 0, timeZone)
      : period === "DD" || period === "WW" ? zonedToUtc(y, m, d + 1, 0, 0, timeZone)
      : period === "hh" ? from + 3600000 : from + 60000;
    return [from, next - 1];
  }

  /** A period key as the reader reads it, in their language. */
  function periodLabel(key, period, locale) {
    const [date, time] = key.split(" ");
    const [y, m = 1, d = 1] = date.split("-").map(Number);
    const [hh = 0, mm = 0] = (time || "").split(":").map(Number);
    const at = new Date(Date.UTC(y, m - 1, d, hh, mm));
    const opts = period === "YYYY" ? { year: "numeric" }
      : period === "MM" ? { month: "short", year: "numeric" }
      : period === "DD" || period === "WW" ? { day: "numeric", month: "short", year: "numeric" }
      : { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", hourCycle: "h23" };
    try { return new Intl.DateTimeFormat(locale, { ...opts, timeZone: "UTC" }).format(at); } catch { return key; }
  }

  /** A number of the answer by column name, whatever case the server answered it in. */
  function cell(a, name) {
    if (!name) return undefined;
    if (Object.prototype.hasOwnProperty.call(a, name)) return a[name];
    const key = Object.keys(a).find(k => k.toLowerCase() === String(name).toLowerCase());
    return key === undefined ? undefined : a[key];
  }

  /**
   * A serial chart's answer as a table: `{ categories: [{ category, label, values: { seriesKey: number } }], series:
   * [{ key, name, kind, colour }] }`, one row per category in the answer's order (by period for a date axis). A split
   * chart's series are its split values; a field chart's categories are its statistics' fields. `options.statistic`
   * says how values falling in one period are joined (`sum`, `min`, `max`, `avg`), `options.timeZone` and `locale`
   * how periods are cut and named.
   */
  function chartTable(rows, spec, options = {}) {
    const answer = list(rows).map(r => r.attributes || r);
    const series = [];
    let categories = [];
    const order = new Map();
    const at = (category, label) => {
      const k = category === null || category === undefined ? "\u0000null" : String(category);
      if (!order.has(k)) { order.set(k, categories.length); categories.push({ category, label, values: {}, counts: {} }); }
      return categories[order.get(k)];
    };
    const put = (row, key, v) => {
      if (!Number.isFinite(v)) return;
      const how = options.statistic || "sum";
      if (!(key in row.values)) { row.values[key] = v; row.counts[key] = 1; return; }
      row.counts[key]++;
      row.values[key] = how === "min" ? Math.min(row.values[key], v) : how === "max" ? Math.max(row.values[key], v)
        : row.values[key] + v; // sum, count; an average is divided once all are in
    };
    const date = spec.dateAxis;
    const categoryOf = a => {
      const raw = cell(a, spec.categoryField);
      if (date && raw !== null && raw !== undefined && Number.isFinite(Number(raw))) {
        const key = periodKey(Number(raw), date.period, options.timeZone);
        return { category: key, label: periodLabel(key, date.period, options.locale) };
      }
      return { category: raw ?? null, label: categoryLabel(raw ?? null, spec.category) };
    };

    if (spec.fields.length) {
      const a = answer[0] || {};
      const only = spec.series[0] || { key: "s0", name: "", kind: "bar", colour: null };
      series.push({ ...only, key: "s0" });
      for (const f of spec.fields) at(f.field, categoryLabel(f.field, spec.category)).values.s0 = Number(cell(a, f.out)) || 0;
    } else if (spec.splitField) {
      const split = spec.series[0] || { kind: "bar", colours: new Map(), names: new Map() };
      const seen = new Map();
      for (const a of answer) {
        const value = cell(a, spec.splitField);
        const key = `v:${value === null || value === undefined ? "\u0000null" : String(value)}`;
        if (!seen.has(key)) {
          seen.set(key, true);
          const name = split.names && split.names.get(String(value)) || (value === null || value === undefined ? "Null" : String(value));
          series.push({ key, name, kind: split.kind, colour: (split.colours && split.colours.get(String(value))) || null, value });
        }
        const c = categoryOf(a);
        put(at(c.category, c.label), key, Number(cell(a, spec.valueField)));
      }
    } else {
      const own = spec.series.length ? spec.series : [{ key: "s0", name: "", kind: spec.kind || "bar", colour: spec.seriesColour, field: spec.valueField }];
      for (const x of own) series.push({ key: x.key, name: x.name, kind: x.kind, colour: x.colour });
      for (const a of answer) {
        const c = categoryOf(a);
        const row = at(c.category, c.label);
        for (const x of own) put(row, x.key, Number(cell(a, x.field || spec.valueField)));
      }
    }
    if (options.statistic === "avg") for (const row of categories) for (const k of Object.keys(row.values)) row.values[k] /= row.counts[k];
    if (date) categories = categories.slice().sort((a, b) => String(a.category).localeCompare(String(b.category)));
    for (const row of categories) delete row.counts;
    return { categories, series };
  }

  /** Each category's bars stacked: `{ base, top }` per series key, cumulative and, for `stacked100`, as percentages. */
  function stackedSpans(row, keys, mode) {
    const total = keys.reduce((t, k) => t + Math.abs(row.values[k] || 0), 0) || 1;
    let up = 0, down = 0;
    const out = {};
    for (const k of keys) {
      let v = row.values[k] || 0;
      if (mode === "stacked100") v = (v / total) * 100;
      if (v >= 0) { out[k] = { base: up, top: up + v }; up += v; } else { out[k] = { base: down, top: down + v }; down += v; }
    }
    return out;
  }

  /** Rows of a statistic answer as chart points: `{ category, label, value, series }`. */
  function chartPoints(rows, spec) {
    // A pie of fields (19 items of the corpus): one slice a statistic, named by its field's label override.
    if (spec.fields && spec.fields.length) {
      const a = (list(rows)[0] && (list(rows)[0].attributes || list(rows)[0])) || {};
      return spec.fields.map(f => ({ category: f.field, label: categoryLabel(f.field, spec.category), value: Number(cell(a, f.out)) || 0, series: null }));
    }
    return list(rows).map(r => {
      const a = r.attributes || r;
      const category = a[spec.categoryField] ?? a[String(spec.categoryField || "").toLowerCase()] ?? null;
      return {
        category,
        label: categoryLabel(category, spec.category),
        value: Number(a[spec.valueField] ?? a[String(spec.valueField).toLowerCase()]) || 0,
        series: spec.splitField ? (a[spec.splitField] ?? null) : null,
      };
    });
  }

  /**
   * A gauge's bounds and colour: min and max from their datasets (static or statistic) or the classic axis, the value's
   * band colour from `colorThresholds` on the value band or on the widget. `values` maps a dataset name to its number.
   */
  function gaugeSpec(widget, values) {
    const w = widget.raw;
    const cfg = isObject(w.chartConfig) ? w.chartConfig : null;
    const classicAxis = list(w.axes).find(isObject) || null;
    const axis = classicAxis || {};
    const band = list(axis.bands).find(b => isObject(b) && b.id === "value") || {};
    const background = list(axis.bands).find(b => isObject(b) && b.id === "background") || {};
    const num = v => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
    let min = num(values.min);
    let max = num(values.max);
    const value = num(values.main);
    const percent = w.displayAsPercentage === true;
    if (min === null) min = percent ? 0 : num(axis.startValue) ?? 0;
    if (max === null) max = percent ? 1 : num(axis.endValue) ?? 1;
    const shown = value === null ? null : percent && max !== min ? (value - min) / (max - min) : value;
    const fraction = value === null || max === min ? 0 : Math.max(0, Math.min(1, (value - min) / (max - min)));
    const thresholds = list(band.colorThresholds).length ? band.colorThresholds : w.colorThresholds;
    // The current family's axis keeps its two bands as guides named `value` and `background` (observed, 4.33.0).
    const guides = cfg ? list((list(cfg.axes).find(isObject) || {}).guides).filter(isObject) : [];
    const guideColour = name => { const g = guides.find(x => x.name === name); return g && isObject(g.style) ? colourOf(g.style.color) : null; };
    return {
      min, max, value, shown, fraction, percent,
      // ArcGIS colours a gauge by the lowest threshold its value reaches (D-535, measured 2026-12-09; owner decision).
      colour: thresholdColour(percent ? shown : value, thresholds, "lowest") || band.color || guideColour("value") || null,
      track: background.color || guideColour("background") || null,
      style: w.style === "meter" ? "meter" : "progress",
      // The classic axis measures from the top; the current family's chartConfig from three o'clock (-210…30 is the
      // same arc as -120…120), so its angles are turned a quarter to read the same way.
      startAngle: num(axis.startAngle) ?? (cfg && num(cfg.startAngle) !== null ? num(cfg.startAngle) + 90 : -120),
      endAngle: num(axis.endAngle) ?? (cfg && num(cfg.endAngle) !== null ? num(cfg.endAngle) + 90 : 120),
    };
  }

  /**
   * An indicator's numbers and texts: value, reference, difference, percentage and ratio, and the three sections'
   * texts filled with them formatted (format note §8). `values` maps a dataset name to its number.
   */
  const COLOUR_RE = /^(#[0-9a-f]{3,8}|rgba?\([0-9.,\s%]+\))$/i;
  const colourOrNull = v => (typeof v === "string" && COLOUR_RE.test(v.trim()) ? v.trim() : null);

  /**
   * A theme resource (`themes/{id}.json`) as the page uses it: its mode, the CSS variables its colours set, and its
   * corners and spacing. Observed on 30 public items (2026-12-15): `colorScheme` with `mode`, `backgroundColor`,
   * `foregroundColor1..3`, `textColor1..3`, `brandColor`, `textLinkColor`, `borderColor1..3`; `corners` square (27),
   * soft (2), round (1); `spacing` default (26), compact (3), spacious (1). Anything else, or a value that is not a
   * colour, is left out.
   */
  function themeFromResource(json) {
    const t = isObject(json) ? json : {};
    const c = isObject(t.colorScheme) ? t.colorScheme : {};
    const vars = {};
    const put = (name, value) => { const v = colourOrNull(value); if (v) vars[name] = v; };
    put("--db-page", c.backgroundColor);
    put("--db-element", c.foregroundColor1);
    put("--db-outline", c.foregroundColor1);
    put("--db-text", c.textColor1);
    put("--db-muted", c.textColor2);
    put("--db-tab-text", c.textColor2);
    put("--db-tab-active", c.brandColor);
    put("--db-tab-border", c.borderColor2);
    put("--db-link", c.textLinkColor);
    // Status lines are read against the element colour: the theme's danger colour where it reads there, else its ink.
    const ground = colourOrNull(c.foregroundColor1);
    if (ground) {
      const danger = readableColour(colourOrNull(c.statusDangerColor) || "#d83020", ground, colourOrNull(c.textColor1) || "", 4.5);
      if (danger) vars["--db-danger"] = danger;
      const muted = colourOrNull(c.textColor2) && readableColour(c.textColor2.trim(), ground, colourOrNull(c.textColor1) || "", 4.5);
      if (muted) vars["--db-muted"] = muted; else delete vars["--db-muted"];
      // Tabs sit on the element colour too: the brand colour marks the chosen one only where it reads there.
      const ink = colourOrNull(c.textColor1) || "";
      const tabText = colourOrNull(c.textColor2) && readableColour(c.textColor2.trim(), ground, ink, 4.5);
      if (tabText) vars["--db-tab-text"] = tabText; else delete vars["--db-tab-text"];
      const active = colourOrNull(c.brandColor) && readableColour(c.brandColor.trim(), ground, ink, 3);
      if (active) { vars["--db-tab-active"] = active; vars["--db-tab-active-text"] = active; } else delete vars["--db-tab-active"];
    }
    return {
      mode: c.mode === "dark" ? "dark" : c.mode === "light" ? "light" : null,
      vars,
      corners: ["square", "soft", "round"].includes(t.corners) ? t.corners : null,
      spacing: ["compact", "default", "spacious"].includes(t.spacing) ? t.spacing : null,
    };
  }

  /**
   * The settings an indicator draws with. ArcGIS writes `defaultSettings`, and for a comparison with a reference the
   * settings for a value below it (`belowReferenceSettings`, 12 corpus items; one of them turns every card grey or black
   * while the count is 0 and red or orange when it is not). `aboveReferenceSettings` and `equalReferenceSettings` are
   * read in the same way where they are written; the corpus shows none.
   */
  function indicatorSettings(w, value, reference) {
    const has = v => v !== null && v !== undefined && Number.isFinite(Number(v));
    if (has(value) && has(reference)) {
      const a = Number(value), b = Number(reference);
      const key = a < b ? "belowReferenceSettings" : a > b ? "aboveReferenceSettings" : "equalReferenceSettings";
      if (isObject(w[key])) return w[key];
    }
    return isObject(w.defaultSettings) ? w.defaultSettings : {};
  }

  /** An indicator's icon: the SVG its author drew, where it goes beside the value, and its colour. */
  function indicatorIcon(section) {
    const info = isObject(section) && isObject(section.iconInfo) ? section.iconInfo : null;
    if (!info || typeof info.icon !== "string" || !/^\s*<svg[\s>]/i.test(info.icon) || info.icon.length > 100000) return null;
    return { svg: info.icon, align: ["left", "right"].includes(info.align) ? info.align : "left", colour: colourOrNull(info.fillColor) };
  }

  function indicatorSpec(widget, values, prefixes, locale) {
    const w = widget.raw;
    const value = values.main ?? null;
    const reference = values.reference ?? values.ref ?? null;
    const has = v => v !== null && v !== undefined && Number.isFinite(Number(v));
    const numbers = {
      value,
      reference,
      difference: has(value) && has(reference) ? Number(value) - Number(reference) : null,
      percentage: has(value) && has(reference) && Number(reference) !== 0 ? Number(value) / Number(reference) : null,
      ratio: has(value) && has(reference) && Number(reference) !== 0 ? Number(value) / Number(reference) : null,
    };
    const vf = isObject(w.valueFormat) ? w.valueFormat : {};
    const formats = { value: vf, reference: vf, difference: vf,
      percentage: isObject(w.percentageFormat) ? w.percentageFormat : { style: "percent", maximumFractionDigits: 1 },
      ratio: isObject(w.ratioFormat) ? w.ratioFormat : { style: "decimal", maximumFractionDigits: 3 } };
    const formatted = {};
    for (const k of Object.keys(numbers)) formatted[k] = formatNumber(numbers[k], formats[k], prefixes, locale);
    const settings = indicatorSettings(w, value, reference);
    const ink = colourOrNull(settings.textColor);
    const section = name => {
      const s = isObject(settings[name]) ? settings[name] : {};
      const info = isObject(s.textInfo) ? s.textInfo : {};
      const text = typeof info.text === "string" ? info.text : name === "middleSection" ? "{value}" : "";
      return {
        html: fillTemplate(text, formatted),
        colour: colourOrNull(info.fillColor) || ink,
        size: Number(s.fontSize) || (name === "middleSection" ? 160 : 80),
      };
    };
    const middle = section("middleSection");
    const conditional = thresholdColour(value, w.colorThresholds);
    if (conditional) middle.colour = conditional;
    return { numbers, formatted, top: section("topSection"), middle, bottom: section("bottomSection"),
      background: colourOrNull(settings.backgroundColor), icon: indicatorIcon(settings.middleSection) };
  }

  /**
   * A number selector's settings, whichever shape it is in. Observed (ADR-320 condition 3, `numericSelectorWidget`,
   * 4.33.0): `selectionType` (`single` | `range`), `operator`, `displayType` (`spinner` | `slider` | `combination`),
   * `constraint` `{type: "fixed", lowerLimit, upperLimit}` (or `statistic`, limits from a dataset, or none),
   * `firstDefault`/`secondDefault`, `increment`, `precision`, `allowNone`. A range's filter is `BETWEEN` whatever its
   * `operator` says: the app sent `capacity BETWEEN 0 AND 100` for a range saved with `operator: "equal"`. The inferred
   * shape (`selection: {type, min, max, step, operator}`, D-500) is still read.
   */
  function numberSelectorSpec(raw) {
    const w = isObject(raw) ? raw : {};
    const sel = isObject(w.selection) ? w.selection : {};
    const c = isObject(w.constraint) ? w.constraint : {};
    const num = v => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
    const range = (w.selectionType || sel.type) === "range";
    const fixed = c.type === "fixed";
    return {
      range,
      operator: String(w.operator || sel.operator || "equal"),
      display: w.displayType === "slider" || w.displayType === "combination" ? w.displayType : "spinner",
      min: fixed ? num(c.lowerLimit) : num(sel.min),
      max: fixed ? num(c.upperLimit) : num(sel.max),
      step: num(w.increment) ?? num(sel.step) ?? 1,
      precision: num(w.precision),
      first: num(w.firstDefault),
      second: num(w.secondDefault),
      allowNone: w.allowNone !== false,
      placeholder: typeof w.placeholderText === "string" ? w.placeholderText : "",
    };
  }

  /**
   * The selection a number selector's value or values make (ADR-320 §5.5): `{min, max}` with `""` for an open end. A
   * single value takes its operator (`equal`, `greater`, `greater_or_equal`, `less`, `less_or_equal`; the strict ones
   * are written as their inclusive bound, which is what `selectionPredicate` can say — INFERRED, D-500).
   */
  function numberSelection(spec, a, b = "") {
    if (spec.range) return { min: a, max: b };
    const op = spec.operator;
    if (op === "greater_or_equal" || op === "greater") return { min: a, max: "" };
    if (op === "less_or_equal" || op === "less") return { min: "", max: a };
    return { min: a, max: a };
  }

  /** The selection a number selector starts with: its defaults, when it has them (observed: the app filters at once). */
  function numberDefault(spec) {
    if (spec.range) return spec.first !== null || spec.second !== null ? numberSelection(spec, spec.first ?? "", spec.second ?? "") : null;
    return spec.first !== null ? numberSelection(spec, spec.first) : null;
  }

  /**
   * The columns a table shows. Observed (ADR-320 condition 3, version 4.33.0): `columnSettings`, one `{fieldName, title,
   * textAlign, …}` per column in order, beside `dataSettings` — `{type: "features", valueFields}` or `{type:
   * "groupByValues", fieldName}`. Then the `fieldInfos` this runtime inferred before (D-500), which Studio's designer
   * wrote; then the dataset's fields; then the answer's.
   */
  function tableColumns(widget, answerFields = []) {
    const settings = list(widget.raw.columnSettings).filter(c => isObject(c) && typeof c.fieldName === "string" && c.fieldName && c.visible !== false);
    if (settings.length) return settings.map(c => ({ name: c.fieldName, label: typeof c.title === "string" && c.title ? c.title : c.fieldName, format: isObject(c.valueFormat) ? c.valueFormat : null, align: c.textAlign || null }));
    const data = isObject(widget.raw.dataSettings) ? widget.raw.dataSettings : null;
    if (data) {
      const named = data.type === "groupByValues" ? [data.fieldName, ...list(data.valueFields)] : list(data.valueFields);
      const names = named.filter(n => typeof n === "string" && n);
      if (names.length) return [...new Set(names)].map(n => ({ name: n, label: (answerFields.find(f => f.name === n) || {}).alias || n, format: null }));
    }
    const infos = list(widget.raw.fieldInfos).filter(i => isObject(i) && i.visible !== false && typeof i.fieldName === "string");
    if (infos.length) return infos.map(i => ({ name: i.fieldName, label: i.label || i.fieldName, format: isObject(i.format) ? i.format : null }));
    const main = widget.datasets.find(d => d.name === "main") || widget.datasets[0];
    const named = main ? [...main.groupBy, ...main.statistics.map(s => s.outStatisticFieldName), ...main.outFields.filter(f => f !== "*")] : [];
    const names = named.length ? named : answerFields.map(f => f.name || f);
    return [...new Set(names)].map(n => ({ name: n, label: (answerFields.find(f => f.name === n) || {}).alias || n, format: null }));
  }

  // ------------------------------------------------------------------------------------------------ what a reader is told

  /**
   * A closed multi-value selector's summary (UX review R2): "All" with nothing chosen, the names when one or two are,
   * "3 of 7" past that, so the closed control says what it is filtering by.
   */
  function selectionSummary(labels, total) {
    const chosen = list(labels).map(String);
    if (!chosen.length) return "All";
    if (chosen.length <= 2) return chosen.join(", ");
    return `${chosen.length} of ${total}`;
  }

  /**
   * The selections filtering a widget now (UX review R3): `[{ sourceId, source, text }]`, one per source with a selection
   * that a filter action carries to any of the widget's datasets or, for a map, to any of its layers. `text` is the
   * selection said briefly: the values, a range, or how many features. `options.format(value, end, fieldName)` writes a
   * range's bound; `fieldName` is the field the selection filters, as the target names it, or null.
   */
  function activeFilters(model, widgetId, selections, options = {}) {
    const links = options.wiring || wiring(model);
    const out = [];
    const seen = new Set();
    for (const [key, incoming] of links) {
      if (key.split("#")[0] !== widgetId) continue;
      for (const link of incoming) {
        if (link.action !== "filter" || seen.has(link.sourceId) || isExtentLink(link)) continue;
        const selection = selections ? selections[link.sourceId] : null;
        const source = sourceOf(model, link.sourceId);
        // The field the selection filters, as the target names it: a formatter told it writes a year range as
        // 1970 – 2000 rather than 1,970 – 2,000 (UX review of 2026-12-10).
        const own = source ? selectionField(source) : null;
        const mapped = (link.fieldMap || []).find(m => m.source === own) || (link.fieldMap || [])[0];
        const fieldName = mapped && mapped.target ? mapped.target : own;
        const format = options.format ? (v, end) => options.format(v, end, fieldName) : undefined;
        const text = selectionText(selection, options.labels && options.labels[link.sourceId], format);
        if (!text) continue;
        seen.add(link.sourceId);
        // `by` says how: a geometry filter reads as "within" the selection rather than "filtered by" it (UX review, 2026-12-09).
        out.push({ sourceId: link.sourceId, source: source ? (stripTags(source.caption) || source.name || typeName(source.type)) : link.sourceId, text, by: link.by || "whereClause" });
      }
    }
    return out;
  }

  /** A selection in a few words, or "" for none. `labels` maps a value to how it is shown; `format` formats a bound. */
  function selectionText(selection, labels = null, format = v => String(v)) {
    if (!selection) return "";
    // A named date option or a URL parameter's operator, and an address's extent, say what they were called.
    if (selection.filter || selection.extent) return typeof selection.label === "string" ? selection.label : "";
    if (selection.values) {
      if (!selection.values.length) return "";
      const names = selection.values.map(v => (labels && labels[v === null ? "\u0000null" : String(v)]) || (v === null ? "Null" : String(v)));
      return selectionSummary(names, Infinity).replace(/ of Infinity$/, " values");
    }
    if (selection.objectIds) {
      // One feature is named by its label when the source gave one (its display field, or its first column).
      if (selection.objectIds.length === 1 && typeof selection.label === "string" && selection.label) return selection.label;
      return selection.objectIds.length ? (selection.objectIds.length === 1 ? "1 feature" : `${selection.objectIds.length} features`) : "";
    }
    const has = v => v !== null && v !== undefined && v !== "";
    if (has(selection.min) && has(selection.max)) return `${format(selection.min, "min")} – ${format(selection.max, "max")}`;
    if (has(selection.min)) return `from ${format(selection.min, "min")}`;
    if (has(selection.max)) return `up to ${format(selection.max, "max")}`;
    return "";
  }

  /**
   * Axis ticks from zero (UX review R10): about `count` round steps covering [min, max], always including 0, so a chart
   * shows its zero and its scale rather than its largest value alone.
   */
  function ticks(min, max, count = 4, integer = false) {
    let lo = Math.min(0, Number(min) || 0);
    let hi = Math.max(0, Number(max) || 0);
    if (hi === lo) hi = lo + 1;
    const raw = (hi - lo) / Math.max(1, count);
    const power = 10 ** Math.floor(Math.log10(raw));
    // Counts and whole numbers step by whole numbers (second design review): 2.5 of a count is not a tick anybody reads.
    const multiples = integer ? [1, 2, 5, 10] : [1, 2, 2.5, 5, 10];
    let step = multiples.map(m => m * power).find(s => s >= raw) || raw;
    if (integer) step = Math.max(1, Math.round(step));
    lo = Math.floor(lo / step) * step;
    hi = Math.ceil(hi / step) * step;
    const out = [];
    for (let v = lo; v <= hi + step / 1e6; v += step) out.push(Math.round(v / step) * step === 0 ? 0 : Number((Math.round(v / step) * step).toPrecision(12)));
    return out;
  }

  /**
   * Every how many category labels to write along an axis so they do not overlap (UX review D6): labels of up to
   * `chars` characters at about `charWidth` pixels each, in `width` pixels for `count` categories. 1 is every label.
   */
  function labelStep(count, width, chars, charWidth = 6.5) {
    if (count <= 1) return 1;
    const need = Math.max(1, chars) * charWidth + 8;
    const each = width / count;
    return Math.max(1, Math.ceil(need / Math.max(1, each)));
  }

  /**
   * The field a new chart is grouped by (UX review D5): the first of the candidates with between 2 and 25 distinct
   * values, which a bar per value can show; null when none has, and the designer asks for one.
   */
  function chooseGroupField(candidates) {
    // A field whose every value is held by one feature is an identifier, however few features there are (second design
    // review: 8 features gave 8 bars of 1), so a candidate whose largest group is 1 is refused when it says so.
    const hit = list(candidates).find(c => c && Number(c.distinct) >= 2 && Number(c.distinct) <= 25
      && !(c.largest !== undefined && Number(c.largest) <= 1));
    return hit ? hit.name : null;
  }

  /**
   * One tab stop over a set of choices (UX review R9): the chosen one, else the first, takes Tab; Up, Down, Home and End
   * move; Enter, Space and a click choose. `choose(el)` acts; `isOn(el)` says which is chosen; `before(event)` may take a
   * click first and answer true to keep it. <b>The handlers are properties, not listeners</b> (second design review N1):
   * the container outlives every redraw, so a listener added per redraw multiplied, and one click asked the server 4, 8,
   * 16 and 32 times. Assigned, the last drawing's handler is the only one.
   */
  function roving(container, selector, choose, isOn, before = null) {
    const all = () => Array.from(container.querySelectorAll(selector));
    const items = all();
    const current = items.find(isOn) || items[0];
    for (const el of items) el.tabIndex = el === current ? 0 : -1;
    container.onkeydown = e => {
      const el = e.target && e.target.closest ? e.target.closest(selector) : null;
      if (!el || !container.contains(el)) return;
      const choices = all();
      const at = choices.indexOf(el);
      const to = e.key === "ArrowDown" ? Math.min(choices.length - 1, at + 1) : e.key === "ArrowUp" ? Math.max(0, at - 1)
        : e.key === "Home" ? 0 : e.key === "End" ? choices.length - 1 : -1;
      if (to >= 0) {
        e.preventDefault();
        for (const x of choices) x.tabIndex = -1;
        choices[to].tabIndex = 0;
        choices[to].focus();
        return;
      }
      if ((e.key === "Enter" || e.key === " ") && el.tagName !== "BUTTON") { e.preventDefault(); choose(el); }
    };
    container.onclick = e => {
      if (before && before(e)) return;
      const el = e.target && e.target.closest ? e.target.closest(selector) : null;
      if (el && container.contains(el)) choose(el);
    };
  }

  /** A CSS colour as [r, g, b] on 0–255, or null for one this cannot read (a variable, a name). */
  function rgbOf(colour) {
    const text = String(colour || "").trim();
    let m = /^#([0-9a-f]{3,8})$/i.exec(text);
    if (m) {
      let hex = m[1];
      if (hex.length === 3 || hex.length === 4) hex = hex.slice(0, 3).split("").map(c => c + c).join("");
      if (hex.length !== 6 && hex.length !== 8) return null;
      return [0, 2, 4].map(i => parseInt(hex.slice(i, i + 2), 16));
    }
    m = /^rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)/i.exec(text);
    return m ? [m[1], m[2], m[3]].map(Number) : null;
  }

  /** WCAG 2 contrast ratio of two colours, or null when either cannot be read. */
  function contrast(a, b) {
    const x = rgbOf(a), y = rgbOf(b);
    if (!x || !y) return null;
    const lum = c => {
      const [r, g, bl] = c.map(v => { const s = v / 255; return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4; });
      return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
    };
    const [hi, lo] = [lum(x), lum(y)].sort((p, q) => q - p);
    return (hi + 0.05) / (lo + 0.05);
  }

  /**
   * An authored text colour, or `fallback` when it reads below `minimum` against the background it is drawn on (UX
   * review R6): a dashboard's colours were chosen for its own theme, and a large number at 2.6:1 is not readable.
   */
  /**
   * The author's colour moved toward black or white, the least that makes it read at `minimum` on `background`, so a
   * status hue stays a hue instead of becoming black (UX review of ADR-355, finding 3). Null when it cannot be read.
   */
  function nearestReadable(colour, background, minimum = 4.5) {
    const c = rgbOf(colour);
    if (!c || !rgbOf(background)) return null;
    const ratio = contrast(colour, background);
    if (ratio !== null && ratio >= minimum) return colour;
    const hex = v => "#" + v.map(x => Math.round(x).toString(16).padStart(2, "0")).join("");
    let best = null;
    for (const target of [[0, 0, 0], [255, 255, 255]]) {
      for (let step = 1; step <= 20; step++) {
        const t = step / 20;
        const mixed = hex(c.map((x, i) => x + (target[i] - x) * t));
        if (contrast(mixed, background) >= minimum) {
          if (!best || t < best.t) best = { t, colour: mixed };
          break;
        }
      }
    }
    return best ? best.colour : null;
  }

  /**
   * Near-black or white, whichever reads better on `background`: the one ink of a filled card. On a middle grey neither
   * reaches 4.5:1 (#777: 4.08 and 4.48), and pure black does (4.69), so it is the third choice.
   */
  function cardInk(background) {
    const inks = ["#151515", "#ffffff", "#000000"].map(c => [c, contrast(c, background)]);
    if (inks.some(([, r]) => r === null)) return "";
    const [first, second, black] = inks;
    const best = first[1] >= second[1] ? first : second;
    return best[1] >= 4.5 || black[1] <= best[1] ? best[0] : black[0];
  }

  function readableColour(colour, background, fallback, minimum = 3) {
    const ratio = contrast(colour, background);
    return ratio !== null && ratio < minimum ? fallback : colour;
  }

  // ------------------------------------------------------------------------------------------------ Arcade formatting

  /**
   * A widget's formatting expression, run in Studio's one Arcade interpreter (ADR-313; ADR-320 §5.6) — never a second
   * one. `profile` maps a variable (`$datapoint`, `$reference`, `$rows`) to plain JSON; the answer is plain JSON too
   * (a dictionary becomes an object). The expression's property name, `expression` beside `arcadeEnabled: true`, is
   * INFERRED (ADR-320 §7): the observed items carried `arcadeEnabled: false` and no expression.
   */
  function runFormatting(Arcade, script, profile = {}) {
    if (!Arcade || typeof script !== "string" || !script.trim()) return null;
    const given = {};
    for (const [k, v] of Object.entries(profile)) given[k] = Arcade.fromJson(v);
    const value = Arcade.run(script, given).value;
    const plain = v => {
      if (v instanceof Arcade.ArcDict) return Object.fromEntries(v.items().map(([k, x]) => [k, plain(x)]));
      if (Array.isArray(v)) return v.map(plain);
      return v;
    };
    return plain(value);
  }

  /** The expression a widget formats with, or null: only when `arcadeEnabled` is true. */
  function formattingScript(widget) {
    const w = widget.raw || widget;
    if (w.arcadeEnabled !== true) return null;
    const s = typeof w.expression === "string" ? w.expression : isObject(w.expression) && typeof w.expression.script === "string" ? w.expression.script : null;
    return s && s.trim() ? s : null;
  }

  /** The first line of an indicator's colour script that Studio's designer wrote, by which it knows the script is its own. */
  const THRESHOLD_MARK = "// Graticula Studio: colour thresholds";

  /**
   * An indicator's colour thresholds as an Arcade *advanced formatting* script (D-501). ArcGIS Dashboards 4.33 offers no
   * colour thresholds for an indicator, and ignored `colorThresholds` on one (measured 2026-12-09, ADR-320): conditional
   * colour there is a script beside `arcadeEnabled: true`, and the texts it returns replace the widget's own, so the
   * script returns them all. `stat` names the value in `$datapoint`; `texts` are the top and bottom lines, plain.
   * Thresholds are `{threshold, color}`; the value takes the colour of the highest it reaches, as `thresholdColour` does.
   */
  function thresholdScript(stat, thresholds, texts = {}) {
    const q = v => JSON.stringify(String(v ?? ""));
    const rows = list(thresholds).filter(t => isObject(t) && Number.isFinite(Number(t.threshold)) && typeof t.color === "string" && t.color)
      .sort((a, b) => Number(a.threshold) - Number(b.threshold));
    return [THRESHOLD_MARK,
      `var v = $datapoint[${q(stat)}];`,
      "var c = null;",
      ...rows.map(t => `if (v >= ${Number(t.threshold)}) { c = ${q(t.color)}; }`),
      `return { topText: ${q(texts.top)}, middleText: IIf(IsEmpty(v), "", Text(v, "#,##0.##")), middleTextColor: c, bottomText: ${q(texts.bottom)} };`].join("\n");
  }

  /**
   * The designer's colour-band rows checked: `rows` are `{text, bad}` — the box's text and whether the browser could not
   * read it as a number (`validity.badInput`) — and `colours` their colours. Answers per row `{value, error, warning}`:
   * a row must be a number and above the row before it that has one; a colour under 3:1 against the card in either
   * theme is a warning with its ratio, not an error. `cards` are the light and dark card colours.
   */
  function checkBands(rows, colours, cards = { light: "#ffffff", dark: "#0f1828" }, format = v => String(v)) {
    let previous = null;
    return rows.map((r, i) => {
      const out = { value: null, error: "", warning: "" };
      const text = String((r && r.text) ?? "").trim();
      if (r && r.bad) { out.error = "Enter a number."; return out; }
      if (text === "") return out;
      const n = Number(text);
      if (!Number.isFinite(n)) { out.error = "Enter a number."; return out; }
      if (previous !== null && n <= previous) out.error = `Must be above ${format(previous)}, the row before.`;
      else previous = n;
      out.value = n;
      const c = colours[i];
      const ratios = [["light", contrast(c, cards.light)], ["dark", contrast(c, cards.dark)]].filter(([, x]) => x !== null && x < 3);
      if (ratios.length) out.warning = `Hard to see: ${ratios.map(([t, x]) => `${x.toFixed(1)}:1 on the ${t} card`).join(", ")}; 3:1 or more reads well.`;
      return out;
    });
  }

  /**
   * A number selector's settings checked as the designer edits them (UX review, 2026-12-09). Each of `min`, `max`,
   * `step`, `first`, `second` is `{text, bad}`; answers `{min, max, step, first, second}` error sentences, "" when fine.
   */
  function checkNumberSelector(f, format = v => String(v)) {
    const read = r => {
      if (!r) return { n: null, error: "" };
      if (r.bad) return { n: null, error: "Enter a number." };
      const t = String(r.text ?? "").trim();
      if (t === "") return { n: null, error: "" };
      return Number.isFinite(Number(t)) ? { n: Number(t), error: "" } : { n: null, error: "Enter a number." };
    };
    const [min, max, step, first, second] = ["min", "max", "step", "first", "second"].map(k => read(f[k]));
    if (!max.error && min.n !== null && max.n !== null && max.n <= min.n) max.error = `Must be above the lowest, ${format(min.n)}.`;
    if (!step.error && step.n !== null && step.n <= 0) step.error = "Must be above 0.";
    const inside = (v, label) => {
      if (v.error || v.n === null) return;
      if (min.n !== null && v.n < min.n) v.error = `Must be at least the lowest, ${format(min.n)}${label}.`;
      else if (max.n !== null && v.n > max.n) v.error = `Must be at most the highest, ${format(max.n)}${label}.`;
    };
    inside(first, "");
    inside(second, "");
    if (!second.error && second.n !== null && first.n !== null && second.n < first.n) second.error = `Must not be below where it starts from, ${format(first.n)}.`;
    return { min: min.error, max: max.error, step: step.error, first: first.error, second: second.error };
  }

  /** A number typed into one end of a range, held inside the range and the other end (UX review, 2026-12-09). */
  function clampEnd(value, part, spec, other) {
    if (value === "" || value === null || !Number.isFinite(Number(value))) return value;
    let v = Number(value);
    const has = x => x !== "" && x !== null && x !== undefined && Number.isFinite(Number(x));
    const lo = part === "max" && has(other) ? Number(other) : spec.min;
    const hi = part === "min" && has(other) ? Number(other) : spec.max;
    if (lo !== null && lo !== undefined && v < lo) v = lo;
    if (hi !== null && hi !== undefined && v > hi) v = hi;
    return v;
  }

  /** Whether an expression is one `thresholdScript` wrote (and the designer may rewrite), or the author's own. */
  const isThresholdScript = expression => typeof expression === "string" && expression.startsWith(THRESHOLD_MARK);

  // ------------------------------------------------------------------------------------------------ numbers

  const PREFIX_POWERS = { yotta: 24, zeta: 21, zetta: 21, exa: 18, peta: 15, tera: 12, giga: 9, mega: 6, kilo: 3, base: 0,
    deci: -1, centi: -2, milli: -3, micro: -6, nano: -9 };
  const DEFAULT_PREFIXES = [["yotta", "Y", true], ["zeta", "Z", true], ["exa", "E", true], ["peta", "P", true], ["tera", "T", true],
    ["giga", "G", true], ["mega", "M", true], ["kilo", "k", true], ["base", "", true], ["deci", "d", false], ["centi", "c", false],
    ["milli", "m", false], ["micro", "µ", false], ["nano", "n", false]];

  /** The enabled SI prefixes, largest first, as `{power, symbol}`. */
  function prefixesOf(overrides) {
    const given = list(overrides).filter(o => isObject(o) && o.key in PREFIX_POWERS);
    const rows = given.length ? given.map(o => [o.key, String(o.symbol ?? ""), o.enabled !== false]) : DEFAULT_PREFIXES;
    return rows.filter(r => r[2]).map(([key, symbol]) => ({ power: PREFIX_POWERS[key], symbol })).sort((a, b) => b.power - a.power);
  }

  /**
   * A number as a widget's format says (ADR-320 §5.7; format note §7): `Intl.NumberFormat`'s own arguments, the SI
   * prefix when `prefix` is true, and `valuePrefix`/`valueSuffix` around it. `null` is an empty string.
   */
  /**
   * Whether a field holds years, so its whole numbers are written 1970 and not 1,970 (UX review of 2026-12-10). The
   * rule is the field's name, its alias or the label a widget gives it (a table column's) containing "year", without
   * regard to case — YEAR, YearBuilt, BUILD_YEAR, "Year it was built". It is the simplest rule that says why: a
   * value-range test (1000–2999) would ungroup a population of 2,500 too, and a name is what the reader sees in the
   * column heading. A year field called something else
   * (`Built`, `Yil`) is still grouped; that is INFERRED and accepted rather than guessed at.
   */
  function isYearField(field) {
    if (!isObject(field)) return false;
    return [field.name, field.alias, field.label].some(t => /year/i.test(String(t || "")));
  }

  function formatNumber(value, format = {}, prefixes = prefixesOf(null), locale = undefined) {
    if (value === null || value === undefined || value === "") return "";
    const n = Number(value);
    if (!Number.isFinite(n)) return String(value);
    const fmt = isObject(format) ? format : {};
    let max = Number.isFinite(Number(fmt.maximumFractionDigits)) ? Math.max(0, Math.min(20, Number(fmt.maximumFractionDigits))) : undefined;
    let min = Number.isFinite(Number(fmt.minimumFractionDigits)) ? Math.max(0, Math.min(20, Number(fmt.minimumFractionDigits))) : undefined;
    if (min !== undefined && max !== undefined && min > max) min = max;
    const options = { useGrouping: fmt.useGrouping !== false };
    if (max !== undefined) options.maximumFractionDigits = max;
    if (min !== undefined) options.minimumFractionDigits = min;
    let text;
    if (fmt.style === "percent") {
      text = new Intl.NumberFormat(locale, { ...options, style: "percent" }).format(n);
    } else if (fmt.prefix === true && n !== 0) {
      const magnitude = Math.abs(n);
      const pick = prefixes.find(p => magnitude >= 10 ** p.power) || prefixes[prefixes.length - 1] || { power: 0, symbol: "" };
      text = new Intl.NumberFormat(locale, options).format(n / 10 ** pick.power) + pick.symbol;
    } else {
      text = new Intl.NumberFormat(locale, options).format(n);
    }
    return `${fmt.valuePrefix || ""}${text}${fmt.valueSuffix || ""}`;
  }

  /**
   * The colour a value takes from `colorThresholds` (`{threshold, color}`), or null. By default the highest threshold the
   * value reaches, which is what the indicator script the designer writes does and ArcGIS runs as written; `"lowest"` is
   * the lowest threshold it reaches, which is how ArcGIS Dashboards colours a gauge (D-535).
   */
  function thresholdColour(value, thresholds, rule) {
    const n = Number(value);
    if (!Number.isFinite(n)) return null;
    let colour = null;
    for (const t of list(thresholds).filter(isObject).sort((a, b) => Number(a.threshold) - Number(b.threshold))) {
      if (n >= Number(t.threshold)) {
        colour = t.color;
        if (rule === "lowest") break;
      }
    }
    return colour;
  }

  // ------------------------------------------------------------------------------------------------ HTML

  const ALLOWED_TAGS = new Set(["a", "b", "strong", "i", "em", "u", "s", "strike", "sub", "sup", "p", "br", "div", "span",
    "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "code", "hr", "small", "font",
    "table", "thead", "tbody", "tr", "td", "th", "img", "figure", "figcaption"]);
  const DROP_WITH_CONTENT = new Set(["script", "style", "iframe", "object", "embed", "noscript", "template", "svg", "math", "frame", "frameset", "applet", "form", "textarea", "select"]);
  const VOID = new Set(["br", "hr", "img"]);
  const ALLOWED_ATTRS = new Set(["href", "title", "style", "align", "colspan", "rowspan", "src", "alt", "width", "height", "color", "size", "target"]);
  // What rich text in the corpus sizes and sets its type with (2026-12-15, documents): font-family 40, width 40, height 35,
  // float 14, letter-spacing 11, white-space 8, display 7, and the text and border properties below. Nothing that can
  // place an element over the page (position, z-index, transform) and nothing that loads an address (url() is refused).
  const ALLOWED_STYLE = new Set(["color", "background-color", "text-align", "font-size", "font-weight", "font-style",
    "text-decoration", "line-height", "vertical-align", "margin", "margin-top", "margin-bottom", "padding",
    "font-family", "width", "height", "max-width", "max-height", "min-width", "min-height", "float", "clear",
    "letter-spacing", "word-spacing", "white-space", "display", "text-transform", "text-indent", "direction",
    "text-decoration-color", "text-decoration-style", "text-decoration-line", "text-decoration-thickness",
    "font-variant", "font-variant-caps", "font-variant-numeric", "margin-left", "margin-right",
    "padding-top", "padding-bottom", "padding-left", "padding-right",
    "border", "border-top", "border-right", "border-bottom", "border-left", "border-color", "border-width", "border-style",
    "border-collapse", "border-radius", "justify-content", "align-items", "flex-direction", "gap", "aspect-ratio"]);

  const escapeHtml = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  /** A URL the sanitiser lets through: http, https, mailto, or relative to this page. */
  /**
   * Whether a page or a picture of another site may be shown here: its site is on the administrator's list (ADR-384
   * §5.4), by the rule the browser's policy reads the list by. This server's own always may.
   */
  /** Two documents that say the same, whatever order their keys came back in. */
  function same(a, b) {
    if (a === b) return true;
    if (!a || !b || typeof a !== "object" || typeof b !== "object" || Array.isArray(a) !== Array.isArray(b)) return false;
    const x = Object.keys(a).filter(k => a[k] !== undefined), y = Object.keys(b).filter(k => b[k] !== undefined);
    return x.length === y.length && x.every(k => Object.prototype.hasOwnProperty.call(b, k) && same(a[k], b[k]));
  }
  function siteAllowed(sites, url, here) {
    let u;
    try { u = new URL(url, here); } catch { return false; }
    if (u.origin === new URL(here).origin) return true;
    return (sites || []).some(s => {
      const m = /^https:\/\/(\*\.)?([^/:]+)(?::(\d+))?$/.exec(s);
      return !!m && u.protocol === "https:" && (u.port || "443") === (m[3] || "443") && (m[1] ? u.hostname.endsWith("." + m[2]) : u.hostname === m[2]);
    });
  }

  function safeUrl(url, forImage = false) {
    const text = String(url || "").trim().replace(/[\u0000-\u001f\s]+/g, "");
    if (!text) return null;
    if (/^(https?:|mailto:)/i.test(text) && !(forImage && /^mailto:/i.test(text))) return url.trim();
    if (/^[a-z][a-z0-9+.-]*:/i.test(text)) return null;
    return url.trim();
  }

  function safeStyle(css) {
    return String(css || "").split(";").map(rule => {
      const at = rule.indexOf(":");
      if (at < 0) return null;
      const name = rule.slice(0, at).trim().toLowerCase();
      const value = rule.slice(at + 1).trim();
      if (!ALLOWED_STYLE.has(name) || /url\s*\(|expression|javascript|[<>\\]/i.test(value)) return null;
      return `${name}: ${value}`;
    }).filter(Boolean).join("; ");
  }

  /**
   * HTML from a dashboard, kept to formatting (ADR-320 §5.3): an allow-list of elements and attributes, no script, no
   * handler, no frame, links only http, https, mailto or relative. Written as a tokenizer rather than with the DOM so
   * that it runs, and is tested, in Node. `classes`, where a page has any use for them (a site's text, ADR-386), turns an
   * author's class into one of the page's own, or into nothing.
   */
  function sanitizeHtml(html, { classes = null } = {}) {
    const source = String(html ?? "");
    let out = "";
    let at = 0;
    let dropping = null;
    const tag = /<!--[\s\S]*?-->|<(\/?)([A-Za-z][A-Za-z0-9-]*)((?:\s+[^\s"'>\/=]+(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'>]+))?)*)\s*(\/?)>/g;
    let m;
    while ((m = tag.exec(source))) {
      const text = source.slice(at, m.index);
      if (!dropping) out += text.replace(/</g, "&lt;").replace(/>/g, "&gt;");
      at = tag.lastIndex;
      if (m[0].startsWith("<!--")) continue;
      const closing = m[1] === "/";
      const name = m[2].toLowerCase();
      if (dropping) {
        if (closing && name === dropping) dropping = null;
        continue;
      }
      if (DROP_WITH_CONTENT.has(name)) {
        if (!closing && m[4] !== "/") dropping = name;
        continue;
      }
      if (!ALLOWED_TAGS.has(name)) continue;
      if (closing) { if (!VOID.has(name)) out += `</${name}>`; continue; }
      const attrs = [];
      const attr = /([^\s"'>\/=]+)(?:\s*=\s*("[^"]*"|'[^']*'|[^\s"'>]+))?/g;
      let a;
      while ((a = attr.exec(m[3]))) {
        const key = a[1].toLowerCase();
        let value = a[2] === undefined ? "" : a[2].replace(/^["']|["']$/g, "");
        value = value.replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, "&");
        if (key === "class" && classes) { const own = classes(value); if (own) attrs.push(`class="${escapeHtml(own)}"`); continue; }
        if (!ALLOWED_ATTRS.has(key)) continue;
        if (key === "href") { const u = safeUrl(value); if (!u) continue; value = u; }
        if (key === "src") { if (name !== "img") continue; const u = safeUrl(value, true); if (!u) continue; value = u; }
        if (key === "style") { value = safeStyle(value); if (!value) continue; }
        if (key === "target") value = "_blank";
        attrs.push(`${key}="${escapeHtml(value)}"`);
      }
      if (name === "a" && attrs.some(x => x.startsWith("target="))) attrs.push('rel="noopener noreferrer"');
      out += `<${name}${attrs.length ? " " + attrs.join(" ") : ""}>`;
    }
    if (!dropping) out += source.slice(at).replace(/</g, "&lt;").replace(/>/g, "&gt;");
    return out;
  }

  /** Text without tags, for a name said in a sentence. */
  function stripTags(html) {
    return String(html || "").replace(/<[^>]*>/g, " ").replace(/&nbsp;/g, " ").replace(/&amp;/g, "&").replace(/&lt;/g, "<")
      .replace(/&gt;/g, ">").replace(/\s+/g, " ").trim();
  }

  /**
   * A template with `{name}` placeholders filled from `values` — escaped, then sanitised as a whole, so a value can
   * neither open a tag nor smuggle a script address into a link. `formatValue(name, value)` formats each one.
   */
  function fillTemplate(template, values, formatValue = (name, value) => value, context = {}) {
    const has = (o, k) => Object.prototype.hasOwnProperty.call(o || {}, k);
    const filled = String(template ?? "").replace(/\{([^{}\s][^{}]*)\}/g, (whole, name) => {
      let key = name.trim();
      // The current family names its placeholders by kind (observed, 4.33.0): `{field/site}` in a list, `{calculated/value}`
      // in an indicator, `{expression/x}` from a formatting expression, `{item/title}` and `{app/locale}` from the item
      // and the page. A plain `{site}` is the older spelling of the first two.
      if (!has(values, key)) {
        const m = /^(field|calculated)\/(.+)$/.exec(key);
        if (m && has(values, m[2])) key = m[2];
        else if (has(context, key)) return escapeHtml(context[key] ?? "");
        else return whole;
      }
      const v = formatValue(key, values[key]);
      return escapeHtml(v === null || v === undefined ? "" : v);
    });
    return sanitizeHtml(filled);
  }

  /** The `{item/…}` and `{app/…}` placeholders of an item, for `fillTemplate`'s context. */
  function itemContext(item, locale, timeZone) {
    const it = isObject(item) ? item : {};
    const date = v => (Number.isFinite(Number(v)) && v ? new Date(Number(v)).toLocaleDateString(locale) : "");
    return {
      "item/title": it.title || "", "item/snippet": it.snippet || "", "item/description": stripTags(it.description || ""),
      "item/owner": it.owner || "", "item/created": date(it.created), "item/modified": date(it.modified),
      "item/numViews": it.numViews ?? "", "item/licenseInfo": stripTags(it.licenseInfo || ""),
      "app/locale": locale || "", "app/timezone": timeZone || "",
    };
  }

  // ------------------------------------------------------------------------------------------------ the designer's edits

  /** A new id in the GUID shape the observed items use. */
  function newId(random = Math.random) {
    const hex = n => Array.from({ length: n }, () => Math.floor(random() * 16).toString(16)).join("");
    return `${hex(8)}-${hex(4)}-4${hex(3)}-${(8 + Math.floor(random() * 4)).toString(16)}${hex(3)}-${hex(12)}`;
  }

  /** The current family's empty dashboard (ADR-320 §5.12), as the designer saves it. */
  function blankDashboard(title, options = {}) {
    return {
      version: "4.30.0",
      authoringApp: "Graticula Studio",
      authoringAppVersion: String(options.appVersion || "1"),
      maxPaginationRecords: 50000,
      maxChartRecords: 10000,
      timeZone: "system",
      theme: { type: "defined", id: options.theme === "dark" ? "dark" : "light" },
      numberPrefixOverrides: DEFAULT_PREFIXES.map(([key, symbol, enabled]) => ({ key, symbol, enabled })),
      desktopView: {
        type: "desktop",
        header: { type: "header", title: String(title || "Untitled dashboard"), logoSize: "small", showSignOutMenu: false, selectors: [] },
        widgets: [],
        layout: { type: "dockingLayout", rootElement: { type: "stackLayoutElement", id: newId(options.random), orientation: "col", width: 1, height: 1, elements: [] } },
        settings: { allowElementResizing: false, allowElementExpansion: true, allowReset: false },
      },
    };
  }

  /** Where a dashboard's layout root and widget list are, in either family. */
  function containers(raw) {
    const view = isObject(raw.desktopView) ? raw.desktopView : raw;
    if (!Array.isArray(view.widgets)) view.widgets = [];
    if (!isObject(view.layout)) view.layout = {};
    if (!isObject(view.layout.rootElement)) view.layout.rootElement = { type: "stackLayoutElement", orientation: "col", width: 1, height: 1, elements: [] };
    return { view, root: view.layout.rootElement, widgets: view.widgets };
  }

  /** The raw layout element holding `id`, and its parent and index there. */
  function findElement(node, id, parent = null) {
    if (!isObject(node)) return null;
    if (node.type === "itemLayoutElement" && node.id === id) return { node, parent, index: parent ? parent.elements.indexOf(node) : -1 };
    for (const child of list(node.elements)) {
      const hit = findElement(child, id, node);
      if (hit) return hit;
    }
    return null;
  }

  /** Spreads a stack's children evenly along its direction. */
  function rebalance(stack) {
    const kids = list(stack.elements);
    if (!kids.length) return;
    const along = stack.orientation === "row" ? "height" : "width";
    const across = along === "height" ? "width" : "height";
    for (const k of kids) { k[along] = 1 / kids.length; k[across] = 1; }
  }

  /** Sets the fractions of a stack's children so they sum to 1, keeping their ratios. */
  function normaliseFractions(stack) {
    const kids = list(stack.elements);
    const along = stack.orientation === "row" ? "height" : "width";
    const total = kids.reduce((t, k) => t + (Number(k[along]) > 0 ? Number(k[along]) : 0), 0);
    if (!(total > 0)) { rebalance(stack); return; }
    for (const k of kids) k[along] = (Number(k[along]) > 0 ? Number(k[along]) : 0) / total;
  }

  /**
   * Adds a widget to a dashboard: into the widget list, and into the layout — beside `nextTo` on `side` (left, right,
   * above, below), or at the end of the root when there is none. A side across the parent stack's direction wraps the
   * neighbour and the new widget in a stack of their own. Answers the widget.
   */
  function addWidget(raw, widget, nextTo = null, side = "right", random = Math.random) {
    const { root, widgets } = containers(raw);
    widgets.push(widget);
    insertItem(root, { type: "itemLayoutElement", id: widget.id, width: 1, height: 1 }, nextTo, side, random);
    return widget;
  }

  /**
   * Puts a layout item beside the widget `nextTo` — `left`, `right`, `above` or `below` it — or at the end of the layout
   * when there is none. Beside a widget in tabs, it goes beside the tab set: a tab is made with *Show as tabs* (ADR-320
   * §13), not by dropping.
   */
  function insertItem(root, item, nextTo, side, random = Math.random) {
    const hit = nextTo ? findElement(root, nextTo) : null;
    if (!hit || !hit.parent) {
      if (!Array.isArray(root.elements)) root.elements = [];
      root.elements.push(item);
      rebalance(root);
      return item;
    }
    const dir = side === "above" || side === "below" ? "row" : "col";
    const after = side === "right" || side === "below";
    const parent = hit.parent;
    if (isStackType(parent.type) && parent.orientation === dir) {
      const along = dir === "row" ? "height" : "width";
      const half = (Number(hit.node[along]) || 1 / parent.elements.length) / 2;
      hit.node[along] = half;
      item[along] = half;
      item[dir === "row" ? "width" : "height"] = 1;
      parent.elements.splice(after ? hit.index + 1 : hit.index, 0, item);
      normaliseFractions(parent);
      return item;
    }
    const holder = parent.type === "tabsLayoutElement" ? findParentOf(root, parent) : null;
    const target = holder ? holder : hit;
    const wrapNode = holder ? parent : hit.node;
    const wrapParent = holder ? holder.parent : parent;
    const wrapIndex = wrapParent.elements.indexOf(wrapNode);
    const stack = { type: "stackLayoutElement", id: newId(random), orientation: dir, width: wrapNode.width, height: wrapNode.height, elements: [] };
    wrapNode.width = 1; wrapNode.height = 1;
    stack.elements = after ? [wrapNode, item] : [item, wrapNode];
    rebalance(stack);
    wrapParent.elements.splice(wrapIndex, 1, stack);
    void target;
    return item;
  }

  /**
   * Moves a widget of the layout beside another (ADR-354): out of its place, which closes up behind it, and in at
   * `side` of `nextTo`. The widget and every link to it stay as they are — removing it would drop the actions that
   * target it. A false answer changed nothing: the widget is not in the layout, or is the one it would go beside.
   */
  /**
   * The side the layout tree means for a + drawn on a side of the screen. The tree's left and right are before and
   * after, which a right-to-left page draws the other way round; above and below do not turn (ADR-354 §5.7).
   */
  function treeSide(screenSide, rtl) {
    if (rtl && screenSide === "left") return "right";
    if (rtl && screenSide === "right") return "left";
    return screenSide;
  }

  /**
   * The screen side of a widget whose + is not drawn because the widget before it in the same stack already has one
   * for that gap: below the one before, in a stack of rows; beside it, in a stack of columns — on its left, or on its
   * right on a right-to-left page. Null when nothing is shared.
   */
  function sharedGapSide(stackOrientation, hasPrevious, rtl) {
    if (!hasPrevious) return null;
    if (stackOrientation === "row") return "above";
    if (stackOrientation === "col") return rtl ? "right" : "left";
    return null;
  }

  function placeWidget(raw, id, nextTo, side, random = Math.random) {
    const { root } = containers(raw);
    if (!id || id === nextTo || !findElement(root, id) || (nextTo && !findElement(root, nextTo))) return false;
    if (!["left", "right", "above", "below"].includes(side)) return false;
    pruneLayout(root, id);
    collapseLoneTabs(root);
    insertItem(root, { type: "itemLayoutElement", id, width: 1, height: 1 }, nextTo, side, random);
    return true;
  }

  /** A tab set left with one tab, after its other widget moved out, becomes that widget alone. */
  function collapseLoneTabs(node) {
    if (!isObject(node) || !Array.isArray(node.elements)) return;
    node.elements = node.elements.map(e => {
      if (isObject(e) && e.type === "tabsLayoutElement" && list(e.elements).length === 1) {
        const only = e.elements[0];
        only.width = e.width; only.height = e.height;
        delete only.tabName;
        return only;
      }
      return e;
    });
    for (const child of node.elements) collapseLoneTabs(child);
  }

  /**
   * A copy of a widget beside it (ADR-354), named "… (copy)" (INFERRED: ArcGIS's own name for a copy was not read), with
   * an id of its own. A selector of the header or the side panel is copied after itself there.
   */
  function duplicateWidget(raw, id, random = Math.random) {
    const { view, root, widgets } = containers(raw);
    const header = view.header || raw.headerPanel;
    const side = isObject(view.sidebar) ? view.sidebar : isObject(view.leftPanel) ? view.leftPanel : null;
    const lists = [widgets, isObject(header) ? header.selectors : null, side ? side.selectors : null].filter(Array.isArray);
    for (const at of lists) {
      const index = at.findIndex(w => w && w.id === id);
      if (index < 0) continue;
      const copy = JSON.parse(JSON.stringify(at[index]));
      copy.id = newId(random);
      copy.name = `${at[index].name || typeName(at[index].type)} (copy)`;
      if (at === widgets) {
        widgets.push(copy);
        if (findElement(root, id)) insertItem(root, { type: "itemLayoutElement", id: copy.id, width: 1, height: 1 }, id, "right", random);
        else insertItem(root, { type: "itemLayoutElement", id: copy.id, width: 1, height: 1 }, null, "right", random);
      } else at.splice(index + 1, 0, copy);
      return copy;
    }
    return null;
  }

  function findParentOf(node, child, parent = null) {
    if (node === child) return { node, parent, index: parent ? parent.elements.indexOf(node) : -1 };
    for (const c of list(node.elements)) {
      const hit = findParentOf(c, child, node);
      if (hit) return hit;
    }
    return null;
  }

  /** Removes a widget from the list, from the header's selectors, from the layout, and from every action's targets. */
  function removeWidget(raw, id) {
    const { view, root, widgets } = containers(raw);
    const at = widgets.findIndex(w => w && w.id === id);
    if (at >= 0) widgets.splice(at, 1);
    const header = view.header || raw.headerPanel;
    if (isObject(header) && Array.isArray(header.selectors)) header.selectors = header.selectors.filter(w => w && w.id !== id);
    // The side panel's selectors too (`sidebar`, `leftPanel`): before 2026-12-14 one was neither removed nor pruned.
    const side = isObject(view.sidebar) ? view.sidebar : isObject(view.leftPanel) ? view.leftPanel : null;
    if (side && Array.isArray(side.selectors)) side.selectors = side.selectors.filter(w => w && w.id !== id);
    pruneLayout(root, id);
    const all = [...widgets, ...(isObject(header) ? list(header.selectors) : []), ...(side ? list(side.selectors) : [])];
    for (const w of all) {
      for (const e of list(w.events)) {
        for (const a of list(e.actions)) {
          if (Array.isArray(a.targets)) a.targets = a.targets.filter(t => String(t.targetId || "").split("#")[0] !== id);
        }
        e.actions = list(e.actions).filter(a => !Array.isArray(a.targets) ? String(a.targetId || "").split("#")[0] !== id : a.targets.length);
      }
      if (Array.isArray(w.events)) w.events = w.events.filter(e => list(e.actions).length);
    }
  }

  /** Takes an item out of the layout tree, collapsing a container left with one child or none. */
  function pruneLayout(node, id) {
    if (!isObject(node) || !Array.isArray(node.elements)) return;
    node.elements = node.elements.filter(e => !(e.type === "itemLayoutElement" && e.id === id));
    for (const child of node.elements) pruneLayout(child, id);
    node.elements = node.elements.filter(e => e.type === "itemLayoutElement" || list(e.elements).length);
    node.elements = node.elements.map(e => {
      if (isStackType(e.type) && e.elements.length === 1) {
        const only = e.elements[0];
        only.width = e.width; only.height = e.height;
        if (typeof e.tabName === "string" && typeof only.tabName !== "string") only.tabName = e.tabName;
        return only;
      }
      return e;
    });
    if (isStackType(node.type)) normaliseFractions(node);
  }

  /** Moves a widget one place earlier (-1) or later (+1) among its siblings. */
  function moveWidget(raw, id, by) {
    const { root } = containers(raw);
    const hit = findElement(root, id);
    if (!hit || !hit.parent) return false;
    const to = hit.index + by;
    if (to < 0 || to >= hit.parent.elements.length) return false;
    const [node] = hit.parent.elements.splice(hit.index, 1);
    hit.parent.elements.splice(to, 0, node);
    return true;
  }

  /**
   * Grows (+) or shrinks (-) a widget along its parent stack by `step` of the parent, taking the space from (or giving
   * it to) its siblings in proportion. Nothing goes below 5 %.
   */
  function resizeWidget(raw, id, step) {
    const { root } = containers(raw);
    let hit = findElement(root, id);
    if (hit && hit.parent && hit.parent.type === "tabsLayoutElement") hit = findParentOf(root, hit.parent);
    if (!hit || !hit.parent || !isStackType(hit.parent.type) || hit.parent.elements.length < 2) return false;
    const along = hit.parent.orientation === "row" ? "height" : "width";
    normaliseFractions(hit.parent);
    const others = hit.parent.elements.filter(e => e !== hit.node);
    const room = others.reduce((t, e) => t + e[along], 0);
    const next = Math.max(0.05, Math.min(1 - 0.05 * others.length, hit.node[along] + step));
    const change = next - hit.node[along];
    if (Math.abs(change) < 1e-9) return false;
    hit.node[along] = next;
    for (const e of others) e[along] = Math.max(0.05, e[along] - change * (room > 0 ? e[along] / room : 1 / others.length));
    normaliseFractions(hit.parent);
    return true;
  }

  // ------------------------------------------------------------------------------------------------ chart series (designer)

  /** Colours for series in turn; the designer's own, chosen to stay apart for colour-blind readers. */
  const SERIES_COLOURS = [[31, 95, 168], [184, 66, 46], [47, 122, 85], [146, 98, 13], [107, 63, 160], [11, 97, 87], [196, 110, 20], [90, 90, 90]];
  /** The most series the designer writes for a split: ArcGIS draws the rest from the template, in one colour. */
  const MAX_SPLIT_SERIES = 12;
  const SPLIT_TEMPLATE = "__split-by-template__";

  function mainDataset(w) {
    if (!Array.isArray(w.datasets)) w.datasets = [];
    let main = w.datasets.find(d => isObject(d) && d.name === "main");
    if (!main) { main = { type: "serviceDataset", name: "main", groupByFields: [], orderByFields: [], statisticDefinitions: [], outFields: ["*"] }; w.datasets.push(main); }
    return main;
  }

  function chartConfigOf(w) {
    if (!isObject(w.chartConfig)) w.chartConfig = { version: "9.7.0", type: "chart", series: [] };
    if (!Array.isArray(w.chartConfig.series)) w.chartConfig.series = [];
    return w.chartConfig;
  }

  /**
   * How a serial chart's series are made, as the designer edits it: `grouped` (one statistic per category value),
   * `split` (one series per value of a second field), `features` (each feature a category, each series a numeric
   * field) or `fields` (each field a category; read, not edited). Measured 2026-12-15: every current-family chart with
   * several series and no split is a `features` chart.
   */
  function chartMode(w) {
    if (w.categoryType === "features") return "features";
    if (w.categoryType === "fields") return "fields";
    return isObject(w.splitBy) && w.splitBy.fieldName ? "split" : "grouped";
  }

  /** `bar` or `line`, from a series the chart has. */
  function seriesDrawnAs(x) {
    return isObject(x) && x.type === "lineSeries" ? "line" : "bar";
  }

  /**
   * A current-family series as the designer writes it. A line writes `showArea: false`, because ArcGIS fills under a
   * line that does not say (D-647), and `lineSmoothed: false`; the corpus writes both on every line.
   */
  function seriesJson(kind, id, name, x, y, rgb) {
    const color = [...rgb.slice(0, 3), 255];
    const out = { type: kind === "line" ? "lineSeries" : "barSeries", id: String(id), name: String(name), x: String(x || ""), y: String(y || ""),
      dataTooltipVisible: true, dataTooltipReverseColor: true };
    if (kind === "line") Object.assign(out, { lineSymbol: { type: "esriSLS", style: "esriSLSSolid", width: 2, color }, showArea: false, lineSmoothed: false, markerVisible: false });
    else out.fillSymbol = { type: "esriSFS", style: "esriSFSSolid", color, outline: { type: "esriSLS", style: "esriSLSSolid", color, width: 1 } };
    return out;
  }

  function seriesColour(i) {
    return SERIES_COLOURS[i % SERIES_COLOURS.length];
  }

  /** The statistic's output name a grouped or split chart draws. */
  function statisticOut(w) {
    const stat = list(mainDataset(w).statisticDefinitions)[0];
    return stat && stat.outStatisticFieldName ? stat.outStatisticFieldName : "value";
  }

  /**
   * Splits a grouped chart into one series per value of `field` (`values` the field's values, as the layer answered),
   * or, with no field, makes it one series again. The dataset groups by the category and then the field, the series
   * are named and keyed by the value, and `splitBy.missingSeriesTemplate` draws a value the list does not have — the
   * shape all 74 split charts of the corpus write.
   */
  function splitChart(w, field, values = []) {
    const main = mainDataset(w);
    const cfg = chartConfigOf(w);
    const category = list(main.groupByFields)[0] || "";
    const y = statisticOut(w);
    const before = cfg.series.find(x => isObject(x) && x.id !== SPLIT_TEMPLATE) || (isObject(w.splitBy) ? w.splitBy.missingSeriesTemplate : null);
    const kind = seriesDrawnAs(before);
    w.categoryType = "groupByValues";
    if (!field) {
      delete w.splitBy;
      main.groupByFields = category ? [category] : [];
      main.orderByFields = category ? [`${y} DESC`] : [];
      cfg.series = [seriesJson(kind, "main", "main", category, y, seriesColour(0))];
      return settleStacking(w);
    }
    main.groupByFields = category ? [category, field] : [field];
    main.orderByFields = category ? [`${category} asc`] : [];
    w.splitBy = { fieldName: field, missingSeriesTemplate: seriesJson(kind, SPLIT_TEMPLATE, SPLIT_TEMPLATE, category, y, [140, 140, 140]) };
    cfg.series = list(values).filter(v => v !== null && v !== undefined && v !== "").slice(0, MAX_SPLIT_SERIES)
      .map((v, i) => seriesJson(kind, String(v), String(v), category, String(v), seriesColour(i)));
    return settleStacking(w);
  }

  /**
   * A date category is read as dates: `parseDates`, binned by `minPeriod` (a day unless the chart says otherwise), as
   * the corpus's 94 grouped date charts and its features charts over a date write it. Another field is not.
   */
  function dateCategory(w, isDate) {
    if (isDate) { w.parseDates = true; if (!w.minPeriod) w.minPeriod = "DD"; }
    else w.parseDates = false;
  }

  /** A grouped or split chart's category field, in the dataset, every series and the split template. */
  function setChartCategory(w, field, isDate = false) {
    dateCategory(w, isDate);
    const main = mainDataset(w);
    const split = chartMode(w) === "split" ? w.splitBy.fieldName : null;
    main.groupByFields = field ? (split ? [field, split] : [field]) : (split ? [split] : []);
    main.orderByFields = field ? (split ? [`${field} asc`] : [`${statisticOut(w)} DESC`]) : [];
    for (const x of chartConfigOf(w).series) if (isObject(x)) x.x = field || "";
    if (split && isObject(w.splitBy.missingSeriesTemplate)) w.splitBy.missingSeriesTemplate.x = field || "";
    return w;
  }

  /**
   * After the statistic is renamed: a grouped chart's one series reads it; a split chart's series read their values,
   * so only the template does.
   */
  function renameChartStatistic(w, before, after) {
    const cfg = chartConfigOf(w);
    if (chartMode(w) === "split") {
      if (isObject(w.splitBy.missingSeriesTemplate)) w.splitBy.missingSeriesTemplate.y = after;
    } else if (cfg.series[0]) cfg.series[0].y = after;
    const main = mainDataset(w);
    main.orderByFields = list(main.orderByFields).map(o => String(o).split(" ")[0] === before ? String(o).replace(before, after) : o);
    return w;
  }

  /**
   * Makes a chart of features: each feature a category on `category`, each of `series` (`{ field, name, kind }`) a
   * numeric field drawn as bars or a line. The dataset asks for the features, ordered by the category, as the
   * corpus's 25 such charts do.
   */
  function featureSeries(w, category, series, isDate = false) {
    const main = mainDataset(w);
    const cfg = chartConfigOf(w);
    w.categoryType = "features";
    dateCategory(w, isDate);
    delete w.splitBy;
    main.groupByFields = [];
    main.statisticDefinitions = [];
    main.outFields = ["*"];
    main.orderByFields = category ? [`${category} asc`] : [];
    // Each series keeps an id of its own: two series may read one field (a bar and a line of it).
    const ids = new Set();
    const idFor = field => { let id = field; for (let n = 2; ids.has(id); n++) id = `${field}_${n}`; ids.add(id); return id; };
    cfg.series = list(series).filter(x => isObject(x) && x.field)
      .map((x, i) => seriesJson(x.kind === "line" ? "line" : "bar", idFor(x.field), x.name || x.field, category, x.field, seriesColour(i)));
    return settleStacking(w);
  }

  /** A features chart's series as the designer lists them: `{ field, name, kind }`. */
  function featureSeriesOf(w) {
    return list(chartConfigOf(w).series).filter(isObject).map(x => ({ field: x.y || "", name: typeof x.name === "string" ? x.name : "", kind: seriesDrawnAs(x) }));
  }

  /** Makes a chart grouped again: one statistic per value of `category`. */
  function groupedChart(w, category, statistic, isDate = false) {
    const main = mainDataset(w);
    const cfg = chartConfigOf(w);
    const kind = seriesDrawnAs(cfg.series[0]);
    w.categoryType = "groupByValues";
    dateCategory(w, isDate);
    delete w.splitBy;
    main.statisticDefinitions = [statistic];
    main.groupByFields = category ? [category] : [];
    main.orderByFields = category ? [`${statistic.outStatisticFieldName} DESC`] : [];
    cfg.series = [seriesJson(kind, "main", "main", category, statistic.outStatisticFieldName, seriesColour(0))];
    return settleStacking(w);
  }

  /** Draws every series (and the split template) as bars or as a line, keeping each one's colour. */
  function setSeriesKind(w, kind) {
    const all = [...chartConfigOf(w).series, ...(isObject(w.splitBy) && isObject(w.splitBy.missingSeriesTemplate) ? [w.splitBy.missingSeriesTemplate] : [])];
    for (const x of all) {
      if (!isObject(x) || x.type === "pieSeries") continue;
      const colour = (x.fillSymbol && x.fillSymbol.color) || (x.lineSymbol && x.lineSymbol.color) || [...seriesColour(0), 255];
      const fresh = seriesJson(kind, x.id, x.name, x.x, x.y, colour);
      for (const k of ["fillSymbol", "lineSymbol", "showArea", "lineSmoothed", "markerVisible", "areaColor", "markerSymbol"]) delete x[k];
      Object.assign(x, fresh, { id: x.id, name: x.name });
    }
    return settleStacking(w);
  }

  /**
   * `sideBySide`, `stacked` or `stacked100`, on the chart, on every series and on the split template. ArcGIS
   * Dashboards was measured on 2026-12-15 to stack a split chart only when its series carry it too — written on the
   * chart alone, the bars stayed side by side — so it goes everywhere.
   */
  function setStacking(w, value) {
    const v = value === "stacked" || value === "stacked100" ? value : "sideBySide";
    const cfg = chartConfigOf(w);
    cfg.stackedType = v;
    for (const x of [...cfg.series, ...(isObject(w.splitBy) ? [w.splitBy.missingSeriesTemplate] : [])]) if (isObject(x) && x.type !== "pieSeries") x.stackedType = v;
    return w;
  }

  /**
   * Whether stacking is worth offering: two bar series or more. Stacking stacks bars, and lines are drawn over them —
   * 38 of the corpus's 40 stacked charts are bars (INFERRED for the other two, both in one item, which stack lines).
   */
  function stackable(w) {
    const mode = chartMode(w);
    const all = list(chartConfigOf(w).series).filter(x => isObject(x) && x.id !== SPLIT_TEMPLATE);
    if (mode === "split") return seriesDrawnAs(all[0] || w.splitBy.missingSeriesTemplate) === "bar";
    return mode === "features" && all.filter(x => seriesDrawnAs(x) === "bar").length > 1;
  }

  /**
   * After the series change: the chart's stacking written again on every series, or put back to side by side when the
   * chart can no longer be stacked — a choice the form no longer shows must not go on drawing (a split at 100 %
   * turned into lines stayed at 100 %, found in review 2026-12-15).
   */
  function settleStacking(w) {
    return setStacking(w, stackable(w) ? chartConfigOf(w).stackedType : "sideBySide");
  }

  /** The chart's stacking as the designer shows it. */
  function stackingOf(w) {
    const v = isObject(w.chartConfig) ? w.chartConfig.stackedType : "";
    return v === "stacked" || v === "stacked100" ? v : "sideBySide";
  }

  // ------------------------------------------------------------------------------------------------ tabs (designer)

  /** The elements from the root to the item holding `id`, or null. */
  function pathTo(node, id, trail = []) {
    if (!isObject(node)) return null;
    const here = [...trail, node];
    if (node.type === "itemLayoutElement" && node.id === id) return here;
    for (const child of list(node.elements)) {
      const hit = pathTo(child, id, here);
      if (hit) return hit;
    }
    return null;
  }

  /** The tabs a widget is in: `{ tabs, tab, index }`, `tab` the element the tabs hold (the item or its group), or null. */
  function tabOf(raw, id) {
    const path = pathTo(containers(raw).root, id);
    if (!path) return null;
    for (let i = path.length - 2; i >= 0; i--) {
      if (path[i].type === "tabsLayoutElement") return { tabs: path[i], tab: path[i + 1], index: path[i].elements.indexOf(path[i + 1]) };
    }
    return null;
  }

  /**
   * Shows `otherId` as a tab beside `id`: as the last tab of the tabs `id` is in, or in new tabs at `id`'s place that
   * hold the two. The other widget leaves its place. `names` gives each new tab its name (a widget's own name, by the
   * designer). Answers false when either is not in the layout or they are already in the same tabs.
   */
  function tabWith(raw, id, otherId, names = {}, random = Math.random) {
    if (!id || !otherId || id === otherId) return false;
    const { root } = containers(raw);
    if (!findElement(root, id) || !findElement(root, otherId)) return false;
    const mine = tabOf(raw, id);
    const theirs = tabOf(raw, otherId);
    if (mine && theirs && mine.tabs === theirs.tabs) return false;
    pruneLayout(root, otherId);
    const item = { type: "itemLayoutElement", id: otherId, width: 1, height: 1, tabName: String(names[otherId] || "") };
    const now = tabOf(raw, id);
    if (now) { now.tabs.elements.push(item); return true; }
    const hit = findElement(root, id);
    if (!hit || !hit.parent) return false;
    const tabs = { type: "tabsLayoutElement", id: newId(random), width: hit.node.width, height: hit.node.height, elements: [hit.node, item] };
    hit.node.width = 1; hit.node.height = 1;
    if (typeof hit.node.tabName !== "string" || !hit.node.tabName) hit.node.tabName = String(names[id] || "");
    hit.parent.elements.splice(hit.index, 1, tabs);
    return true;
  }

  /** Names the tab a widget is in. */
  function renameTab(raw, id, name) {
    const t = tabOf(raw, id);
    if (!t) return false;
    t.tab.tabName = String(name || "");
    return true;
  }

  /** Moves the tab a widget is in one place earlier (-1) or later (+1). */
  function moveTab(raw, id, by) {
    const t = tabOf(raw, id);
    if (!t) return false;
    const to = t.index + by;
    if (to < 0 || to >= t.tabs.elements.length) return false;
    t.tabs.elements.splice(t.index, 1);
    t.tabs.elements.splice(to, 0, t.tab);
    return true;
  }

  /**
   * Takes a widget out of its tabs and places it right after them, in the tabs' own parent. Tabs left with one tab
   * become that tab's content; tabs left with none are removed.
   */
  function untab(raw, id) {
    const t = tabOf(raw, id);
    if (!t) return false;
    const { root } = containers(raw);
    const tabs = t.tabs;
    pruneLayout(root, id);
    let holder = findParentOf(root, tabs);
    const item = { type: "itemLayoutElement", id, width: 1, height: 1 };
    if (!holder || !holder.parent) {
      // The tabs were the root's only content and are gone, or never had a parent: the widget goes to the root.
      if (!Array.isArray(root.elements)) root.elements = [];
      root.elements.push(item);
      rebalance(root);
      return true;
    }
    const parent = holder.parent;
    let at = holder.index;
    if (tabs.elements.length === 1) {
      const only = tabs.elements[0];
      delete only.tabName;
      only.width = tabs.width; only.height = tabs.height;
      parent.elements.splice(at, 1, only);
    }
    const along = parent.orientation === "row" ? "height" : "width";
    item[along] = 1 / (parent.elements.length + 1);
    item[along === "height" ? "width" : "height"] = 1;
    parent.elements.splice(at + 1, 0, item);
    if (isStackType(parent.type)) normaliseFractions(parent);
    return true;
  }

  // ------------------------------------------------------------------------------------------------ exports


  // ------------------------------------------------------------------------------------------------ URL parameters

  /**
   * The `name=value` pairs of a page address, the fragment's over the query's: the app reads its parameters after `#`
   * (ArcGIS Dashboards documentation, *URL parameters*), and a query string is read too so a link that used one still
   * works (INFERRED). Values are percent-decoded; a pair that does not decode is left out.
   */
  function addressValues(href) {
    const out = {};
    let url;
    try { url = new URL(String(href || ""), "https://x.invalid/"); } catch { return out; }
    const take = text => {
      for (const pair of String(text || "").replace(/^[?#]/, "").split("&")) {
        if (!pair) continue;
        const at = pair.indexOf("=");
        if (at <= 0) continue;
        try { out[decodeURIComponent(pair.slice(0, at))] = decodeURIComponent(pair.slice(at + 1).replace(/\+/g, " ")); } catch { /* not decodable */ }
      }
    };
    take(url.search);
    take(url.hash);
    return out;
  }

  const WEB_MERCATOR = new Set([102100, 102113, 3857, 900913]);

  /** A parameter's text as a selection, or null when it does not read as one of its kind. */
  function urlSelection(param, text) {
    const t = String(text ?? "").trim();
    if (!t) return null;
    const parts = t.split(",").map(x => x.trim()).filter(x => x !== "");
    if (!parts.length) return null;
    const numbers = parts.map(Number);
    const allNumbers = numbers.every(Number.isFinite);
    switch (param.type) {
      case "category": {
        const numeric = /^(number|numeric|integer|double)$/i.test(String(param.dataType || ""));
        if (numeric && !allNumbers) return null;
        return { values: numeric ? numbers : parts, field: "filterField", fieldType: numeric ? "esriFieldTypeDouble" : "esriFieldTypeString", label: parts.join(", ") };
      }
      case "numeric": {
        if (!allNumbers) return null;
        if (param.valueType === "range" || parts.length === 2) return { min: numbers[0], max: numbers[1] ?? "", field: "filterField", fieldType: "esriFieldTypeDouble", label: parts.join(" – ") };
        const operator = String(param.operator || "equal");
        return { filter: { type: "filterRule", field: { name: "filterField", type: "esriFieldTypeDouble" }, operator, constraint: { value: numbers[0] } }, label: t };
      }
      case "date": {
        const moment = x => (/^-?\d+$/.test(x) ? new Date(Number(x)) : /^\d{4}-\d{2}-\d{2}$/.test(x)
          ? (([y, m, d]) => new Date(y, m - 1, d))(x.split("-").map(Number)) : new Date(Date.parse(x)));
        const days = parts.map(moment);
        if (days.some(d => Number.isNaN(d.getTime()))) return null;
        const dayOnly = x => /^\d{4}-\d{2}-\d{2}$/.test(x);
        const endOf = (d, x) => (dayOnly(x) ? new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1).getTime() - 1000 : d.getTime());
        const min = days[0].getTime();
        const max = days.length > 1 ? endOf(days[1], parts[1]) : endOf(days[0], parts[0]);
        return { min, max, fieldType: "esriFieldTypeDate", field: "filterField", label: parts.join(" – ") };
      }
      case "geometry": {
        if (!allNumbers || numbers.length < 4) return null;
        let [xmin, ymin, xmax, ymax] = numbers;
        const wkid = numbers[4] || 4326;
        if (WEB_MERCATOR.has(wkid)) {
          const lon = x => (x / 6378137) * (180 / Math.PI);
          const lat = y => (Math.atan(Math.exp(y / 6378137)) * 2 - Math.PI / 2) * (180 / Math.PI);
          [xmin, ymin, xmax, ymax] = [lon(xmin), lat(ymin), lon(xmax), lat(ymax)];
        } else if (wkid !== 4326) return null;
        if (xmin > xmax) [xmin, xmax] = [xmax, xmin];
        if (ymin > ymax) [ymin, ymax] = [ymax, ymin];
        const extent = { xmin, ymin, xmax, ymax };
        return { extent, geometries: [{ rings: [[[xmin, ymin], [xmin, ymax], [xmax, ymax], [xmax, ymin], [xmin, ymin]]], spatialReference: { wkid: 4326 } }], label: t };
      }
      case "feature": {
        const idField = typeof param.idFieldName === "string" && param.idFieldName ? param.idFieldName : null;
        if (!idField) return null;
        return { values: parts, field: idField, idField, feature: true, label: parts.join(", ") };
      }
      default: return null;
    }
  }

  /** The selections a page address gives a dashboard's URL parameters: `{ "url:{label}": selection }`. */
  function urlSelections(model, href) {
    const values = addressValues(href);
    const lower = Object.fromEntries(Object.entries(values).map(([k, v]) => [k.toLowerCase(), v]));
    const out = {};
    for (const [id, source] of model.urlSources || new Map()) {
      const text = Object.prototype.hasOwnProperty.call(values, source.label) ? values[source.label] : lower[source.label.toLowerCase()];
      const selection = urlSelection(source.param, text);
      if (selection) out[id] = selection;
    }
    return out;
  }

  // ------------------------------------------------------------------------------------------------ date shortcuts

  /**
   * A date selector's named options (`definedOptions`, 17 items of the corpus): `{ options: [{ label, filter }], none,
   * noneLabel, nonePlacement, first, display }`, or null for a picker. Each option's filter is about `filterField`.
   */
  function dateOptions(raw) {
    const d = isObject(raw) && isObject(raw.definedOptions) ? raw.definedOptions : null;
    if (!d) return null;
    const options = list(d.namedFilters).filter(n => isObject(n) && isObject(n.filter))
      .map(n => ({ label: String(n.displayName || "").trim() || "Option", filter: n.filter }));
    if (!options.length) return null;
    return {
      options,
      none: d.allowNone === true && d.requiredSelection !== true,
      noneLabel: typeof d.noneLabel === "string" && d.noneLabel.trim() ? d.noneLabel.trim() : "All",
      nonePlacement: d.noneLabelPlacement === "last" ? "last" : "first",
      first: d.defaultSelection === "first",
      display: d.displayType === "button_bar" ? "button_bar" : d.displayType === "list" ? "list" : "dropdown",
    };
  }

  // ------------------------------------------------------------------------------------------------ downloads

  /** Which downloads a widget's main dataset allows (the dataset's `allowSourceDownload`, `allowSummaryDownload`). */
  function downloads(widget) {
    const main = list(widget && widget.raw && widget.raw.datasets).find(d => isObject(d) && d.name === "main")
      || list(widget && widget.raw && widget.raw.datasets).find(isObject) || {};
    return { source: main.allowSourceDownload === true, summary: main.allowSummaryDownload === true };
  }

  /**
   * Rows as CSV text (RFC 4180): every value quoted when it holds a comma, a quote or a line break. A text value that
   * begins with `=`, `+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe, so a spreadsheet does not run
   * it as a formula (OWASP, *CSV Injection*); a number is written as it is.
   */
  function csv(columns, rows) {
    const cellText = v => {
      if (v === null || v === undefined) return "";
      if (typeof v === "number") return Number.isFinite(v) ? String(v) : "";
      let t = String(v);
      if (/^[=+\-@\t\r]/.test(t)) t = `'${t}`;
      return /[",\r\n]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t;
    };
    const lines = [columns.map(c => cellText(c.label)).join(",")];
    for (const row of list(rows)) lines.push(columns.map(c => cellText(row[c.name])).join(","));
    return `${lines.join("\r\n")}\r\n`;
  }

  /**
   * A widget's own colours, where its author set them (2026-12-15 corpus count, widgets): backgroundColor and textColor
   * on rich text (127, 87), lists (66, 53), maps, embedded content and tables; headerBackgroundColor and headerTextColor,
   * the band its caption sits in (146 indicators, 37 rich texts, 19 maps, 17 lists). Indicators keep
   * their background in their settings, read by indicatorSpec.
   */
  function widgetColours(raw) {
    const w = isObject(raw) ? raw : {};
    return {
      background: colourOrNull(w.backgroundColor), text: colourOrNull(w.textColor),
      headerBackground: colourOrNull(w.headerBackgroundColor), headerText: colourOrNull(w.headerTextColor),
    };
  }

  /**
   * The units a measurement is said in (web-experience-format §5.13): each a symbol, how many metres (or square
   * metres) one is, and the decimals shown. `metric` and `imperial` choose the smaller or the larger of a pair by
   * the size measured.
   */
  const LENGTH_UNITS = {
    meters: ["m", 1, 0], kilometers: ["km", 1000, 2], feet: ["ft", 0.3048, 0], "us-feet": ["US ft", 1200 / 3937, 0],
    yards: ["yd", 0.9144, 0], miles: ["mi", 1609.344, 2], "nautical-miles": ["nmi", 1852, 2],
  };
  const AREA_UNITS = {
    "square-meters": ["m²", 1, 0], "square-kilometers": ["km²", 1e6, 2], hectares: ["ha", 1e4, 2],
    acres: ["ac", 4046.8564224, 2], "square-feet": ["ft²", 0.09290304, 0], "square-us-feet": ["US ft²", (1200 / 3937) ** 2, 0],
    "square-yards": ["yd²", 0.83612736, 0], "square-miles": ["mi²", 2589988.110336, 2],
  };

  /**
   * A length in metres or an area in square metres, said in a unit, as 1.25 km. An unknown unit is `metric`.
   * `decimals`, where a widget chose them, is the most shown; else the unit's own.
   */
  function measureText(kind, value, unit, locale, decimals) {
    const area = kind === "area";
    const table = area ? AREA_UNITS : LENGTH_UNITS;
    let u = table[unit] ? unit : null;
    if (!u) {
      const imperial = unit === "imperial";
      if (area) u = imperial ? (value >= AREA_UNITS["square-miles"][1] ? "square-miles" : "square-feet") : value >= 1e6 ? "square-kilometers" : "square-meters";
      else u = imperial ? (value >= LENGTH_UNITS.miles[1] ? "miles" : "feet") : value >= 1000 ? "kilometers" : "meters";
    }
    const [symbol, size, digits] = table[u];
    const n = Number(value) / size;
    const chosen = Number.isInteger(decimals) && decimals >= 0 && decimals <= 10;
    const options = chosen ? { maximumFractionDigits: decimals } : { maximumFractionDigits: digits, minimumFractionDigits: digits && n < 100 ? digits : 0 };
    const v = Number.isFinite(n) ? n : 0;
    // The language's own unit where Intl names it (25 م in Arabic, not 25 m: ux round 91, B11); the symbol otherwise.
    const intl = INTL_UNITS[u];
    if (intl) {
      try { return v.toLocaleString(locale, { ...options, style: "unit", unit: intl, unitDisplay: "short" }); } catch (e) { /* an old engine: the symbol */ }
    }
    // A metric square unit in the language's own letters, as 2 كم² in Arabic: Intl names no square unit, so the
    // length's narrow symbol is squared inside the short form's own order (ux round 91, left).
    const squared = SQUARE_UNITS[u];
    if (squared) {
      try {
        const own = new Intl.NumberFormat(locale, { style: "unit", unit: squared, unitDisplay: "narrow" }).formatToParts(1).find((p) => p.type === "unit");
        if (own && own.value && own.value.length <= 4) {
          return new Intl.NumberFormat(locale, { ...options, style: "unit", unit: squared, unitDisplay: "short" }).formatToParts(v)
            .map((p) => (p.type === "unit" ? `${own.value}²` : p.value)).join("");
        }
      } catch (e) { /* an old engine: the symbol */ }
    }
    return `${v.toLocaleString(locale, options)} ${symbol}`;
  }
  const SQUARE_UNITS = { "square-meters": "meter", "square-kilometers": "kilometer" };
  const INTL_UNITS = { meters: "meter", kilometers: "kilometer", feet: "foot", yards: "yard", miles: "mile", hectares: "hectare", acres: "acre" };

  /** A file name from a widget's name: letters, digits, spaces, dashes and underscores, never empty. */
  function fileName(text, extension) {
    const base = String(text || "").replace(/<[^>]*>/g, "").replace(/[^\p{L}\p{N} _-]+/gu, "").trim().slice(0, 80) || "data";
    return `${base}.${extension}`;
  }

  const api = {
    DRAWN, KNOWN_NOT_DRAWN, typeName, isDrawn,
    read, layoutIds, wiring, sourceKey, sourceOf, normaliseEvent,
    filterSql, ruleSql, period, timestamp, literal, and, field,
    statisticQuery, featureQuery, clientStatistics,
    selectionField, selectionPredicate, datasetCondition, mapLayerConditions,
    runFormatting, formattingScript,
    selectionSummary, activeFilters, selectionText, ticks, labelStep, chooseGroupField, rgbOf, contrast, readableColour, nearestReadable, cardInk, chartAxes, boundedTicks, roving,
    plan, colourOf, categoryLabel, chartSpec, chartPoints, chartTable, stackedSpans, periodKey, periodLabel, periodRange, seriesKind, gaugeSpec, indicatorSpec, indicatorSettings, indicatorIcon, themeFromResource, widgetColours, tableColumns,
    isNumberSelector, numberSelectorSpec, checkBands, checkNumberSelector, clampEnd, thresholdScript, isThresholdScript, selectionShape, spatialFilter, geometryTypeOf, numberSelection, numberDefault, itemContext,
    prefixesOf, formatNumber, isYearField, thresholdColour,
    sanitizeHtml, stripTags, fillTemplate, escapeHtml, safeUrl, siteAllowed, same,
    emptySelection, renamedFilter, constraintMoment, shifted, addressValues, urlSelection, urlSelections, dateOptions, downloads, csv, fileName,
    newId, blankDashboard, containers, addWidget, removeWidget, moveWidget, resizeWidget, findElement, placeWidget, duplicateWidget, treeSide, sharedGapSide,
    isStackType, currentSeriesKind, chartMode, seriesDrawnAs, seriesJson, splitChart, setChartCategory, renameChartStatistic,
    featureSeries, featureSeriesOf, groupedChart, setSeriesKind, setStacking, stackingOf, stackable, MAX_SPLIT_SERIES,
    tabOf, tabWith, renameTab, moveTab, untab, findParentOf, measureText, LENGTH_UNITS, AREA_UNITS,
  };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaDashboard = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
