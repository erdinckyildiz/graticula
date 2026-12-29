/*
  Instant Apps — ADR-384 §5.7. The pure half: what an Instant Apps item says (a Web Mapping Application whose data is
  `{ source, folderId, values }`, docs/research/storymap-format.md §7), what each template asks its author, and the
  experience an app is, written as the Experience Builder configuration experience.js already draws (ADR-361). An app is
  not a second runtime: a map, a legend, a layer list are the same widgets here as in an experience. What ArcGIS's
  experiences have no widget for is in instant-widgets.js, under `widgets/graticula/…`.

  One global, GraticulaInstant, or a module for the tests.
*/
(function (root) {
  "use strict";

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);
  const text = v => (typeof v === "string" ? v : "");
  const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
  const colour = v => (/^#[0-9a-f]{3,8}$|^rgba?\([\d\s.,%]+\)$/i.test(text(v).trim()) ? text(v).trim() : "");

  // ------------------------------------------------------------------------------------------------------ templates

  /**
   * The templates, keyed by the name in an item's address (`/apps/instant/<key>/index.html`). `of` is what one is made
   * from — a web map, a web scene, or several items — `shape` how its page is laid out, and `on` what is on where the
   * item says nothing, as the public templates' settings have it.
   */
  const TEMPLATES = {
    basic: { name: "Basic", says: "The map, with the tools you choose in its corners.", of: ["map", "scene"], shape: "map",
      on: { header: false, legend: true, bookmarks: true, mapZoom: true, home: true, search: true } },
    media: { name: "Media map", says: "The map as large as it can be, for a wall screen or inside a web page. Two sides of it can be compared with a slider.", of: ["map"], shape: "map",
      on: { header: false, mapZoom: true, home: true, share: true } },
    sidebar: { name: "Sidebar", says: "The map beside a panel of tabs: about it, the legend, the layers, filters and the feature chosen.", of: ["map"], shape: "side",
      on: { header: true, mapZoom: true, home: true, search: true, legendPanel: true, layerListPanel: true, popupPanel: true, details: true } },
    minimalist: { name: "Minimalist", says: "The map with one quiet panel beside it.", of: ["map"], shape: "side",
      on: { header: true, legendPanel: true, details: true, home: true, mapZoom: true, scalebar: true, share: true, search: true } },
    "3dviewer": { name: "3D viewer", says: "A scene with its slides and 3D tools: daylight, slice, line of sight, weather.", of: ["scene"], shape: "map",
      on: { header: false, mapZoom: true, home: true, compassWidget: true, navigationToggle: true, slides: true } },
    observer: { name: "Observer", says: "A scene seen on its own, with an overview map of where it looks.", of: ["scene"], shape: "map",
      on: { header: false, mapZoom: true, compassWidget: true, navigationToggle: true, insetOverviewMap: true } },
    nearby: { name: "Nearby", says: "People enter an address or tap the map and see what is around it, with distances and directions.", of: ["map"], shape: "nearby",
      on: { header: true, showIntroduction: true, enableBufferSearch: true, mapPin: true, groupResultsByLayer: true, includeDistance: true, share: true, mapZoom: true, home: true, showAll: true } },
    lookup: { name: "Zone lookup", says: "People enter an address and see which zones it is in: a district, a school, a flood area.", of: ["map"], shape: "lookup",
      on: { header: true, showIntroduction: true, mapPin: true, groupResultsByLayer: true, share: true, mapZoom: true, home: true } },
    slider: { name: "Slider", says: "The map changes as a slider moves through time or through the numbers of a field.", of: ["map"], shape: "slider",
      on: { header: true, mapZoom: true, share: true, search: true } },
    charts: { name: "Chart viewer", says: "The map with the charts saved in it, side by side.", of: ["map"], shape: "charts",
      on: { header: true, home: true, mapZoom: true } },
    interactivelegend: { name: "Interactive legend", says: "People filter the map by choosing classes in its legend.", of: ["map"], shape: "legend",
      on: { header: true, home: true, mapZoom: true, share: true, search: true, featureCount: true } },
    countdown: { name: "Countdown", says: "A layer's features in order, from last to first: the ten largest, the five newest.", of: ["map"], shape: "countdown",
      on: { header: true, mapZoom: true } },
    attachmentviewer: { name: "Attachment viewer", says: "The pictures and files attached to a layer's features, beside the map.", of: ["map"], shape: "attachments",
      on: { header: true, mapZoom: true, home: true, legend: true } },
    manager: { name: "Manager", says: "A table of a layer's features with the map, for people who review and correct them.", of: ["map"], shape: "manager",
      on: { header: true, mapZoom: true, home: true, legend: true, layerList: true } },
    reporter: { name: "Reporter", says: "People add a report on the map and see the ones already sent.", of: ["map"], shape: "reporter",
      on: { header: true, mapZoom: true, home: true, locateWidget: true, search: true } },
    imageryviewer: { name: "Imagery viewer", says: "The pictures of an imagery layer, by date, over the map.", of: ["map"], shape: "imagery",
      on: { header: true, mapZoom: true, home: true, layerList: true, search: true } },
    insets: { name: "Insets", says: "A main map with smaller maps of other places around it, such as islands far from the mainland.", of: ["map"], shape: "insets",
      on: { header: true, home: true, mapZoom: true } },
    compare: { name: "Compare", says: "Two or more maps side by side that move together.", of: ["maps"], shape: "compare",
      on: { header: true, home: true, mapZoom: true, legend: true } },
    exhibit: { name: "Exhibit", says: "Slides over the map, each showing a place, some layers and a few words, one after another.", of: ["map"], shape: "exhibit",
      on: { header: true, legend: true, mapZoom: true, tableOfContents: true, splashOnStart: true } },
    portfolio: { name: "Portfolio", says: "Maps, scenes, apps and pictures one after another, as tabs, a list or a carousel.", of: ["items"], shape: "items",
      on: { header: true, splash: false, navigationBarOpenAtStart: true, home: true, mapZoom: true, legend: true, search: true } },
    categorygallery: { name: "Category gallery", says: "A group's items as cards people search and filter.", of: ["items"], shape: "items",
      on: { header: true } },
    atlas: { name: "Atlas", says: "People choose among several maps and look at each with the same tools.", of: ["items"], shape: "items",
      on: { header: true, showMapLayers: true, home: true, mapZoom: true, legend: true, layerList: true, search: true } },
  };

  /** The template an item's address or keywords name, or "" where neither does. */
  function templateOf(item) {
    const m = /\/apps\/instant\/([a-z0-9-]+)(?:\/|$)/i.exec(text(item && item.url)) || /[?&]template=([a-z0-9-]+)/i.exec(text(item && item.url));
    if (m) return m[1].toLowerCase();
    const k = list(item && item.typeKeywords).map(x => /^sourceId#instant_app_([a-z0-9_-]+)$/i.exec(x) || /^graticulaInstant:([a-z0-9-]+)$/i.exec(x)).find(Boolean);
    return k ? k[1].toLowerCase().replace(/_/g, "") : "";
  }

  const isInstant = item => !!item && item.type === "Web Mapping Application"
    && (list(item.typeKeywords).some(k => /^instantApp$/i.test(k)) || /\/apps\/instant\//i.test(text(item.url)));

  /**
   * What an item's data says: `{ values, draft, draftTemplate }`, the published answers and the ones not published, or
   * null. Published, an app's template is its address's; one chosen since is the draft's (`graticulaTemplate`).
   */
  function read(data) {
    const v = isObject(data) && isObject(data.values) ? data.values : {};
    const { draft, ...values } = v;
    const d = isObject(draft) ? draft : isObject(data && data.draft) ? data.draft : null;
    if (!d) return { values, draft: null, draftTemplate: "" };
    const { graticulaTemplate, ...answers } = d;
    return { values, draft: answers, draftTemplate: TEMPLATES[graticulaTemplate] ? graticulaTemplate : "" };
  }

  /** An item's data with new answers, published or kept as its draft; whatever else it holds stays. */
  function write(data, { template, values, publish, at = Date.now() }) {
    const out = isObject(data) ? { ...data } : { folderId: null };
    if (!out.source || (publish && /^graticula-instant-/.test(out.source))) out.source = `graticula-instant-${template}`;
    const had = read(data);
    if (publish) out.values = { ...values, datePublished: at };
    else out.values = { ...had.values, draft: { ...values, graticulaTemplate: template } };
    delete out.draft;
    return out;
  }

  const templateDef = key => TEMPLATES[key] || { name: key || "App", says: "", of: ["map", "scene"], shape: "map", on: { mapZoom: true, home: true } };

  /** An answer, or what the template has where the item gives none. */
  function valueOf(template, values, key) {
    if (values && values[key] !== undefined && values[key] !== null) return values[key];
    return templateDef(template).on[key];
  }

  /** Whether an app shows a scene rather than a map. */
  const sceneOf = (template, values) => {
    const of = templateDef(template).of;
    if (!of.includes("map") && of.includes("scene")) return true;
    return !!values && !!text(values.webscene) && of.includes("scene") && (values.type === "webscene" || !text(values.webmap));
  };
  /** The map or the scene an app shows. A map kept from another template is no scene: a scene's template then has none. */
  const sourceOf = (template, values) => (sceneOf(template, values) ? { type: "WEB_SCENE", id: text(values && values.webscene) } : { type: "WEB_MAP", id: text(values && values.webmap) });

  /** The layers an answer names: `{layers: [{id, fields}]}`, a list of them, or nothing. */
  function layersNamed(v) {
    const from = isObject(v) ? list(v.layers) : list(v);
    return from.map(l => (typeof l === "string" ? { id: l, fields: [] } : isObject(l) && l.id !== undefined ? { ...l, id: String(l.id), fields: list(l.fields).map(f => (isObject(f) ? text(f.name) : text(f))).filter(Boolean) } : null)).filter(Boolean);
  }

  /** The items an answer names, in order: ids with the title and words its author gave them. */
  function itemsNamed(values) {
    const from = [values.itemCollection, values.mapItemCollection, values.atlasMapIds].find(v => list(v).length) || [];
    return list(from).map(i => (typeof i === "string" ? { id: i } : isObject(i) ? { id: text(i.itemId || i.id), title: text(i.title), description: i.hideDescription === true ? "" : text(i.description), url: text(i.url), type: text(i.type), hidden: i.visible === false } : null))
      .filter(i => i && !i.hidden && (i.id || i.url));
  }

  // --------------------------------------------------------------------------------------------- what an author is asked

  const on = (key, label, more = {}) => ({ key, kind: "switch", label, ...more });
  const line = (key, label, more = {}) => ({ key, kind: "line", label, ...more });
  const rich = (key, label, more = {}) => ({ key, kind: "rich", label, ...more });
  const pick = (key, label, options, more = {}) => ({ key, kind: "choice", label, options, ...more });
  const layers = (key, label, more = {}) => ({ key, kind: "layers", label, ...more });
  const amount = (key, label, more = {}) => ({ key, kind: "number", label, ...more });
  const SIZES = [["s", "Narrow"], ["m", "Medium"], ["l", "Wide"]];
  /** How a template shows its items where its author does not say. */
  const listLook = template => (template === "atlas" ? "accordion" : template === "categorygallery" ? "gallery" : "tabbed");
  const SIDES = [["start", "Start"], ["end", "End"]];
  const UNITS = [["kilometers", "Kilometres"], ["meters", "Metres"], ["miles", "Miles"], ["feet", "Feet"]];

  /**
   * What a template asks its author, in sections: each setting one answer of `values`, a switch, words, a choice, layers
   * of the map, a number. `when` names a switch it belongs to. Nothing is asked that the app does not draw.
   */
  function settingsOf(template, scene) {
    const def = templateDef(template), shape = def.shape;
    const out = [];
    const section = (key, title, items) => { const kept = items.filter(Boolean); if (kept.length) out.push({ key, title, items: kept }); };

    if (shape === "side") section("panel", "Panel", [
      on("details", "About"), rich("detailsContent", "About: words", { when: "details" }), line("detailsText", "About: tab name", { when: "details", hint: "About" }),
      on("legendPanel", "Legend"), on("layerListPanel", "Layers"), on("popupPanel", "Feature chosen on the map"), on("filterPanel", "Filters"),
      { key: "filterConfig", kind: "filters", label: "Filters", when: "filterPanel" }, on("bookmarksPanel", "Bookmarks"), on("layerEditPanel", "Edit features"),
      pick("activePanel", "Opens on", [["details", "About"], ["legendPanel", "Legend"], ["layerListPanel", "Layers"], ["filterPanel", "Filters"], ["popupPanel", "Feature chosen on the map"], ["bookmarksPanel", "Bookmarks"]]),
      pick("sidebarPosition", "Side", SIDES), pick("panelSize", "Width", SIZES, { default: "m" }), on("sidebarExpanded", "Open at the start", { default: true })]);
    if (shape === "nearby") section("search", "What is nearby", [
      layers("lookupLayers", "Layers to search", { hint: "With none chosen, every layer of the map is searched." }),
      { key: "sliderRange", kind: "range", label: "Distance" }, pick("searchUnits", "Unit", UNITS),
      on("showDirections", "Directions to a result"), on("inputsEnabled", "Draw a line or an area to search from"),
      line("noResultsMessage", "When nothing is found"), rich("resultsPanelPreText", "Words above the results")]);
    if (shape === "lookup") section("search", "Zones", [
      layers("lookupLayers", "Zone layers", { hint: "With none chosen, every layer of the map is searched." }),
      line("noResultsMessage", "When nothing is found"), rich("resultsPanelPreText", "Words above the results")]);
    if (shape === "nearby" || shape === "lookup") section("intro", "Introduction", [on("showIntroduction", "Show an introduction"),
      line("introductionTitle", "Title", { when: "showIntroduction", hint: "Welcome!" }), rich("introductionContent", "Words", { when: "showIntroduction" }), pick("panelSize", "Panel width", SIZES, { default: "m" })]);
    if (shape === "slider") section("slider", "Slider", [
      pick("sliderBy", "Moves through", [["time", "Time"], ["numeric", "Numbers of a field"]]),
      { key: "numericFieldSelector", kind: "layerfield", label: "Layer and field", numbers: true, when: "sliderBy", is: "numeric" },
      { key: "dataSliderRange", kind: "range", label: "From, to and start", when: "sliderBy", is: "numeric" },
      pick("dataSliderNumericModes", "Shows", [["cumulative-from-start", "Everything up to the value"], ["instant", "Only the value"], ["cumulative-from-end", "Everything from the value on"]], { when: "sliderBy", is: "numeric" }),
      on("timeAutoplay", "Play when it opens"), on("timeLoop", "Start again at the end")]);
    if (shape === "charts") section("charts", "Charts", [
      { key: "chartsConfig", kind: "charts", label: "Charts to show", hint: "With none chosen, every chart saved in the map is shown." },
      pick("chartsLayout", "Side", SIDES, { default: "end" }), pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "legend") section("legend", "Legend", [
      layers("filterLayers", "Layers", { hint: "With none chosen, every layer with classes is listed." }),
      on("featureCount", "Number of features in each class"), pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "countdown") section("order", "Order", [
      { key: "countdownField", kind: "layerfield", label: "Layer and field to order by" },
      pick("countdownOrder", "Last comes", [["descending", "The largest"], ["ascending", "The smallest"]]),
      amount("countdownNumber", "How many", { min: 2, max: 50, default: 10 }), on("countdownDown", "Count down to the first", { default: true }), pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "attachments") section("attachments", "Attachments", [
      layers("attachmentLayer", "Layer", { single: true, hint: "With none chosen, the first layer that has attachments." }), pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "manager") section("table", "Table", [
      layers("managerLayers", "Layers", { hint: "With none chosen, every layer of the map." }), on("editing", "People who may edit can change a feature", { default: true })]);
    if (shape === "reporter") section("report", "Report", [
      layers("reportLayer", "Layer the reports go to", { single: true, hint: "With none chosen, the first layer people may add to." }), pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "imagery") section("imagery", "Imagery", [on("timeAutoplay", "Play when it opens")]);
    if (shape === "insets") section("insets", "Smaller maps", [{ key: "insetsConfig", kind: "places", label: "Places" }, pick("panelSize", "Width", SIZES, { default: "m" })]);
    if (shape === "compare") section("maps", "Maps", [{ key: "mapItemCollection", kind: "items", label: "Maps", types: ["Web Map"] }, on("syncMaps", "The maps move together", { default: true })]);
    if (shape === "exhibit") section("slides", "Slides", [{ key: "exhibitConfig", kind: "slides", label: "Slides" }, on("autoPlay", "Go on by itself"),
      amount("autoPlayDuration", "Seconds on each slide", { when: "autoPlay", min: 2, max: 120, default: 5 }), on("tableOfContents", "List of the slides")]);
    if (shape === "items") section("items", "Items", [{ key: "itemCollection", kind: "items", label: "Items", types: template === "atlas" ? ["Web Map", "Web Scene"] : null },
      { key: "groupId", kind: "group", label: "Or everything in a group", hint: "What is shared with the group later appears by itself." },
      pick("portfolioLayout", "Shown as", [["tabbed", "Tabs"], ["accordion", "A list beside the item"], ["carousel", "One at a time, with arrows"], ["gallery", "Cards"]], { default: listLook(template) })]);

    const many = shape === "items" || shape === "compare";
    if (!many) section("map", "Map", [on("mapZoom", "Zoom buttons"), on("home", "Back to the start view"), on("locateWidget", "My location"),
      on("compassWidget", "Compass"), on("fullScreen", "Full screen"), !scene && on("scalebar", "Scale bar"),
      on("insetOverviewMap", "Overview map"), on("disableScroll", "The mouse wheel scrolls the page, not the map"), !scene && on("popupHover", "Show a feature's name when it is pointed at")]);
    if (!many) section("tools", "Tools", [
      on("search", "Search"), on("searchOpenAtStart", "Search box open at the start", { when: "search" }),
      shape !== "side" && on("legend", "Legend"), shape !== "side" && on("legendOpenAtStart", "Legend open at the start", { when: "legend" }),
      shape !== "side" && on("layerList", "Layers"), shape !== "side" && on("layerListOpenAtStart", "Layers open at the start", { when: "layerList" }),
      on("basemapGallery", "Basemaps"), !scene && shape !== "side" && on("bookmarks", "Bookmarks"), scene && on("slides", "Slides"), on("measure", "Measure"),
      on("floorFilter", "Floors", { hint: "For a map whose floors were set in ArcGIS." }), on("magnifier", "Magnifier"), on("orientedImagery", "Pictures of a place"),
      on("buffer", "Ring around a place"), { key: "bufferColor", kind: "colour", label: "Colour of the ring", start: "#b3261e", when: "buffer" },
      scene && on("viewshed", "Viewshed"), scene && on("spinGlobe", "Turning globe"), scene && on("buildingExplorer", "Building explorer"),
      !scene && on("sketchTools", "Draw on the map"), on("elevationProfile", "Elevation profile"), !scene && on("exportToPDF", "Save as PDF or picture"),
      !scene && shape === "map" && on("filter", "Filters"), !scene && shape === "map" && { key: "filterConfig", kind: "filters", label: "Filters", when: "filter" },
      !scene && shape === "map" && on("time", "Time slider"), !scene && template === "media" && on("swipe", "Compare two sides"),
      !scene && template === "media" && layers("swipeLeadingLayers", "Layers on the first side", { when: "swipe" }),
      !scene && template === "media" && layers("swipeTrailingLayers", "Layers on the other side", { when: "swipe" }),
      scene && on("daylight", "Daylight"), scene && on("slice", "Slice"), scene && on("lineOfSight", "Line of sight"), scene && on("weather", "Weather"), scene && on("shadowCast", "Shadows over a day")]);

    section("about", "Header and welcome", [on("header", "Header"), line("title", "Title", { when: "header", item: "title" }), line("subtitle", "Subtitle", { when: "header" }),
      line("titleLink", "The title opens this address", { when: "header", address: true }), on("share", "Share"),
      shape === "map" && on("info", "About"), shape === "map" && rich("detailsContent", "About: words", { when: "info" }), shape === "map" && on("detailsOpenAtStart", "About open at the start", { when: "info" }),
      on("splash", "Welcome window"), line("splashTitle", "Welcome: title", { when: "splash", hint: "Welcome!" }), rich("splashContent", "Welcome: words", { when: "splash" }), line("splashButtonText", "Welcome: button", { when: "splash", hint: "Enter the app" }),
      on("coverPage", "Cover page"), { key: "coverPageConfig", kind: "cover", label: "Cover page", when: "coverPage" }]);
    section("languages", "Languages", [on("languageSwitcher", "Offer the app in other languages"), { key: "languageSwitcherConfig", kind: "languages", label: "Languages", when: "languageSwitcher" }]);
    section("theme", "Look", [pick("theme", "Theme", [["light", "Light"], ["dark", "Dark"]]), { key: "customTheme", kind: "colours", label: "Header colours" }]);
    return out;
  }

  // ------------------------------------------------------------------------------------------------- the experience

  const leading = v => { const p = text(isObject(v) ? v.position : v); return /left|leading|start/i.test(p); };
  const low = v => /bottom/i.test(text(isObject(v) ? v.position : v));
  const WIDTHS = { s: "280px", m: "360px", l: "480px" };

  /** An experience's configuration written widget by widget. */
  function builder() {
    const raw = { pages: {}, layouts: {}, widgets: {}, dataSources: {}, views: {}, sections: {}, dialogs: {}, messageConfigs: {}, widgetsManifest: {},
      exbVersion: "1.17.0", mainSizeMode: "LARGE", theme: "themes/default/", forBuilderAttributes: { lockLayout: false }, template: "instant", pageStructure: [{ page_0: [] }] };
    let n = 0, m = 0;
    const widget = (uri, label, config = {}, more = {}) => {
      const id = `widget_${++n}`;
      raw.widgets[id] = { id, uri: `widgets/${uri}/`, version: "1.17.0", label, config, ...more };
      return id;
    };
    /** A FIXED layout of `[widget, box]`, each box the edges it holds and its size. */
    const fixed = els => {
      const id = `layout_${m++}`, content = {}, order = [];
      els.filter(Boolean).forEach(([wid, box], i) => {
        const key = String(i);
        content[key] = { type: "WIDGET", widgetId: wid, bbox: { ...box }, setting: { autoProps: { left: "left" in box, right: "right" in box, top: "top" in box, bottom: "bottom" in box } } };
        order.push(key);
      });
      raw.layouts[id] = { type: "FIXED", content, order };
      return id;
    };
    /** A GRID layout: one widget, or tabs of them opening on `at`. */
    const tabs = (ids, at = 0) => {
      const id = `layout_${m++}`;
      const content = {};
      if (ids.length === 1) content[0] = { gridType: 3, type: "WIDGET", widgetId: ids[0], bbox: { width: 100 } };
      else {
        content[0] = { gridType: 2, bbox: { width: 100 }, children: ids.map((w, i) => String(i + 1)), activeTab: Math.max(0, at) };
        ids.forEach((w, i) => { content[i + 1] = { gridType: 3, type: "WIDGET", widgetId: w, parent: "0", bbox: { width: 100 / ids.length } }; });
      }
      raw.layouts[id] = { type: "GRID", content, setting: { rootItem: "0", splitSize: 0 } };
      return id;
    };
    return { raw, widget, fixed, tabs };
  }

  const FULL = { left: "0px", right: "0px", top: "0px", bottom: "0px" };

  /**
   * The experience an app is. `ctx`: `title` (the item's), `small` for a phone, `layers` the map's layers
   * (`{id, title, geometryType}`), `t` which puts a word in the reader's language, `print` whether this server prints,
   * `noBar` that the map has no time for its slider, which a reader is then not shown.
   * Answers `{ raw, theme, colours }`.
   */
  function toExperience(template, values, ctx = {}) {
    const def = templateDef(template);
    const v = key => valueOf(template, values, key);
    const say = ctx.t || (s => s);
    const small = !!ctx.small;
    const scene = sceneOf(template, values);
    const src = sourceOf(template, values);
    const b = builder(), { raw, widget, fixed, tabs } = b;
    const DS = "dataSource_1";
    if (src.id) raw.dataSources[DS] = { id: DS, type: src.type, itemId: src.id };
    const useLayer = id => ({ dataSourceId: `${DS}-${id}`, mainDataSourceId: `${DS}-${id}`, rootDataSourceId: DS });
    const words = html => (text(html).trim() ? (/<\w/.test(html) ? html : `<p>${esc(html)}</p>`) : "");
    const wordsWidget = (html, label) => widget("common/text", label, { text: words(html), style: { wrap: true, padding: { number: [12, 16, 12, 16], unit: "px" } } }, { instant: { words: true, icon: "arcgis/feature-info" } });

    /** The map or the scene, with the buttons that are its own. */
    const mapWidget = (over = {}, ds = DS, label = say("Map")) => widget("arcgis/arcgis-map", label, {
      toolConfig: { canZoom: v("mapZoom") !== false, canHome: v("home") === true, canLocate: v("locateWidget") === true, canCompass: v("compassWidget") === true,
        canFullScreen: v("fullScreen") === true, canScaleBar: v("scalebar") === true, canNavigation: scene && v("navigationToggle") === true, canOverviewMap: v("insetOverviewMap") === true, ...(over.toolConfig || {}) },
      disableScroll: v("disableScroll") === true, disablePopUp: over.disablePopUp === true, showPopupUponSelection: false,
      ...(isObject(v("mapAreaConfig")) && v("mapArea") === true && ds === DS ? areaState(v("mapAreaConfig"), scene) : {}),
    }, { useDataSources: ds ? [{ dataSourceId: ds, mainDataSourceId: ds }] : [], ...(v("popupHover") === true && !scene ? { instant: { hover: true } } : {}) });

    const chosenLayers = key => {
      const named = layersNamed(v(key)).map(l => l.id);
      const have = list(ctx.layers);
      const kept = named.filter(id => !have.length || have.some(l => String(l.id) === id));
      return kept.length ? kept : have.map(l => String(l.id));
    };
    const shownFields = id => { const l = list(ctx.layers).find(x => String(x.id) === String(id)); return l ? tableFieldsOf(l.info, l.op && l.op.popupInfo) : []; };
    const layerTitle = id => (list(ctx.layers).find(l => String(l.id) === String(id)) || {}).title || "";

    /** The tools an author turned on, each in the corner the item puts it. */
    function toolsOver(map, { skip = [] } = {}) {
      const follow = { useMapWidgetIds: [map] };
      const corners = { "top-left": [], "top-right": [], "bottom-left": [], "bottom-right": [] };
      const starts = new Set();
      const add = (key, uri, label, config, open, position) => {
        if (skip.includes(key)) return;
        const id = widget(uri, label, config, follow);
        const pos = position !== undefined ? position : v(`${key}Position`);
        const corner = `${low(pos) ? "bottom" : "top"}-${leading(pos) ? "left" : "right"}`;
        corners[corner].push({ id, at: isObject(pos) && Number.isFinite(pos.index) ? pos.index : 99 });
        if (open === true && !small) starts.add(id);
      };
      // A scene's search is a panel with its answers in it, not a box over the map.
      if (scene && v("search") === true) add("search", "common/search", say("Search"), { sourceType: "MapCentric", maxSuggestions: 6, resultMaxNumber: 6, searchResultView: "ResultPanel", datasourceConfig: [] }, v("searchOpenAtStart"));
      if (v("legend") === true) add("legend", "arcgis/legend", say("Legend"), {}, v("legendOpenAtStart"));
      if (v("layerList") === true) add("layerList", "arcgis/map-layers", say("Layers"), { useMapWidget: true }, v("layerListOpenAtStart"));
      if (v("basemapGallery") === true || v("basemapToggle") === true) add("basemapGallery", "arcgis/basemap-gallery", say("Basemaps"), {}, false, v("basemapGallery") === true ? v("basemapGalleryPosition") : v("basemapTogglePosition"));
      if (scene ? v("slides") === true : v("bookmarks") === true) add(scene ? "slides" : "bookmarks", "arcgis/bookmark", scene ? say("Slides") : say("Bookmarks"), { displayFromWeb: true, bookmarks: [] }, v(scene ? "slidesOpenAtStart" : "bookmarksOpenAtStart"));
      if (!scene && v("filter") === true) add("filter", "graticula/filter", text(isObject(v("filterConfig")) ? v("filterConfig").filterToolLabel : "") || say("Filters"), { filters: v("filterConfig") }, v("filterOpenAtStart"));
      if (v("measure") === true) add("measure", "arcgis/measurement", say("Measure"), {}, v("measureOpenAtStart"));
      if (v("sketchTools") === true && !scene) add("sketchTools", "arcgis/draw", say("Draw"), { drawMode: "continuous", drawingTools: ["point", "polyline", "polygon", "rectangle", "circle", "text"], measurementsInfo: { enableMeasurements: false } }, false);
      if (v("elevationProfile") === true) add("elevationProfile", "arcgis/elevation-profile", say("Elevation profile"), { configInfo: {}, generalSettings: { allowExport: true, showGridAxis: true, showAxisTitles: true, showLegend: true }, useMapWidget: true }, v("elevationProfileOpenAtStart"));
      if (!scene && (v("exportToPDF") === true || v("print") === true || v("screenshot") === true)) add("exportToPDF", "common/print", say("Save as PDF or picture"), { formatList: ["pdf", "png32", "jpg"], defaultFormat: "pdf", commonSetting: { layoutOptions: { titleText: "" }, exportOptions: { dpi: 96 } } }, false,
        v("exportToPDFPosition") || v("printPosition") || v("screenshotPosition"));
      const boxed = scene ? [["daylight", "daylight"], ["shadowCast", "shadowcast"], ["lineOfSight", "lineofsight"], ["weather", "weather"], ["showWeather", "weather"], ["slice", "slice"]].filter(([k]) => v(k) === true) : [];
      if (boxed.length) {
        const ids = [...new Set(boxed.map(([, x]) => x))];
        const open = boxed.find(([k]) => v(`${k}OpenAtStart`) === true);
        add("daylight", "arcgis/3d-toolbox", say("3D tools"), { tools: ["daylight", "shadowcast", "lineofsight", "weather", "slice"].map(id => ({ id, enable: ids.includes(id), activedOnLoad: !!open && open[1] === id, config: {} })), arrangement: { style: "list", direction: "horizontal" } }, !!open, v(`${boxed[0][0]}Position`));
      }
      if (v("coordinates") === true) add("coordinates", "arcgis/coordinates", say("Coordinates"), { coordinateSystem: [{ id: "cs1", name: "WGS 1984", wkid: 4326, displayUnit: "DECIMAL_DEGREES" }] }, false);
      const about = words(v("detailsContent")) || words(v("introContent"));
      if (about && !skip.includes("info") && (v("info") === true || v("details") === true || v("introPanel") === true)) {
        const id = wordsWidget(about, text(v("detailsTitle") || v("introTitle") || v("detailsText")) || say("About"));
        corners["top-right"].unshift({ id, at: -1 });
        if (v("detailsOpenAtStart") === true && !small) starts.add(id);
      }
      if (v("floorFilter") === true) add("floorFilter", "graticula/floors", say("Floors"), {}, v("floorFilterOpenAtStart"));
      if (v("magnifier") === true) add("magnifier", "graticula/magnifier", say("Magnifier"), { magnifier: isObject(v("magnifierConfig")) ? v("magnifierConfig") : {} }, false);
      if (v("orientedImagery") === true) add("orientedImagery", "graticula/pictures", say("Pictures of a place"), {}, v("orientedImageryOpenAtStart"));
      if (v("buffer") === true) add("buffer", "graticula/buffer", say("Ring around a place"), { buffer: bufferOf(values) }, false);
      if (scene && v("viewshed") === true) add("viewshed", "graticula/viewshed", say("Viewshed"), {}, false);
      if (scene && v("spinGlobe") === true) add("spinGlobe", "graticula/spin", say("Turning globe"), {}, false);
      if (scene && v("buildingExplorer") === true) add("buildingExplorer", "arcgis/building-explorer", say("Building explorer"), {}, v("buildingExplorerOpenAtStart"));
      if (v("languageSwitcher") === true && languagesOf(values).length > 1) add("languageSwitcher", "graticula/languages", say("Language"), {}, false);

      const placed = [];
      const search = v("search") === true && !scene && !skip.includes("search");
      const searchLeft = search && !small && leading(v("searchPosition"));
      if (search) {
        const id = widget("common/search", say("Search"), { sourceType: "MapCentric", maxSuggestions: 6, resultMaxNumber: 6, searchResultView: "ResultPanel", datasourceConfig: [], hint: text(isObject(v("searchConfiguration")) ? v("searchConfiguration").allPlaceholder : "") || say("Find in this map") }, follow);
        placed.push([id, small ? { left: "60px", right: "12px", top: "12px", height: "44px" } : searchLeft ? { left: "60px", top: "12px", width: "300px", height: "44px" } : { right: "12px", top: "12px", width: "300px", height: "44px" }]);
      }
      const controller = (corner, box, vertical) => {
        const ids = corners[corner].sort((x, y) => x.at - y.at).map(x => x.id);
        if (!ids.length) return;
        const open = ids.filter(id => starts.has(id));
        const id = widget("common/controller", say("Tools"), { behavior: { onlyOpenOne: open.length < 2, openStarts: open, displayType: "STACK", vertical, size: Object.fromEntries(ids.filter(x => /graticula\/pictures/.test(raw.widgets[x].uri)).map(x => [x, { width: "460px", height: "620px" }])), alignment: "start" },
          appearance: { space: 4, advanced: false, card: { showLabel: false, showTooltip: true, avatar: { type: "primary", size: "default", shape: "rectangle" } } } }, { instant: { tools: true } });
        const lid = fixed(ids.map(w => [w, { left: "0px", top: "0px", width: "44px", height: "44px" }]));
        raw.widgets[id].layouts = { controller: { LARGE: lid } };
        const along = `${ids.length * 48 + 8}px`;
        placed.push([id, vertical ? { ...box, width: "48px", height: along } : { ...box, width: along, height: "48px" }]);
      };
      // A scene's own full screen and overview buttons are the first in this corner.
      const under = scene ? ["fullScreen", "insetOverviewMap"].filter(k => v(k) === true).length * (small ? 50 : 38) : 0;
      if (small) {
        // One row on a phone, under the search box.
        corners["top-right"].unshift(...corners["top-left"].splice(0));
        corners["top-right"].push(...corners["bottom-left"].splice(0), ...corners["bottom-right"].splice(0));
        controller("top-right", { right: "8px", top: search ? "64px" : `${8 + under}px` }, true);
      } else {
        controller("top-left", { left: "60px", top: searchLeft ? "64px" : "10px" }, false);
        controller("top-right", { right: "8px", top: search && !searchLeft ? "64px" : `${8 + under}px` }, true);
        controller("bottom-left", { left: "8px", bottom: v("scalebar") === true ? "44px" : "24px" }, false);
        controller("bottom-right", { right: "8px", bottom: v("locateWidget") === true ? "76px" : "32px" }, false);
      }
      if (v("time") === true && !scene && def.shape === "map" && !ctx.noBar) placed.push([timeline(map), { left: small ? "8px" : "15%", right: small ? "8px" : "15%", bottom: "32px", height: "108px" }]);
      if (v("swipe") === true && !scene) {
        const side = key => layersNamed(v(key)).map(l => `${map}-${DS}-${l.id}`);
        placed.push([widget("arcgis/swipe", say("Compare"), { swipeMode: "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP", swipeStyle: v("swipeDirection") === "vertical" ? "SIMPLE_VERTICAL" : "SIMPLE_HORIZONTAL",
          swipeMapViewList: { [`${map}-${DS}`]: { leadingLayersId: side("swipeLeadingLayers"), trailingLayersId: side("swipeTrailingLayers") } },
          styleConfig: { defaultActivation: true, detailsVisibility: false, sliderPosition: { distance: Number.isFinite(v("swipePercentage")) ? v("swipePercentage") : 50, unit: "%" } } }, follow), { left: "8px", bottom: "72px", width: "220px", height: "48px" }]);
      }
      return placed;
    }
    const timeline = map => widget("common/timeline", say("Time slider"), { dataSourceType: "WEB_MAP", honorTimeSettings: true, timeStyle: "CLASSIC", enablePlayControl: true, autoPlay: v("timeAutoplay") === true, LoopContinuously: v("timeLoop") === true, applyFilteringByDefault: true, timeSettings: null }, { useMapWidgetIds: [map] });

    /** A panel beside the map, under it on a phone. */
    function beside(panelLayout, mapLayout, { size, start, open = true, fold = true } = {}) {
      const id = widget("layout/sidebar", say("Panel"), { direction: small ? "VERTICAL" : "HORIZONTAL", collapseSide: small ? "SECOND" : start ? "FIRST" : "SECOND", size: small ? (/%$/.test(size) ? size : "50%") : size || "360px",
        overlay: false, resizable: false, divider: { visible: true, lineStyle: { type: "solid", color: "var(--light-500)", width: "1px" } }, toggleBtn: { visible: fold && !small }, defaultState: 1 }, { instant: { closed: !open } });
      const first = !small && start;
      raw.widgets[id].layouts = { FIRST: { LARGE: first ? panelLayout : mapLayout }, SECOND: { LARGE: first ? mapLayout : panelLayout } };
      return id;
    }
    const panelSide = key => { const p = text(v(key)); return p !== "end" && p !== "right"; };
    const width = WIDTHS[text(v("panelSize"))] || WIDTHS.m;

    let body;
    if (def.shape === "side") {
      const panels = [], keys = [];
      const put = (key, id) => { panels.push(id); keys.push(key); };
      const map = mapWidget();
      const follow = { useMapWidgetIds: [map] };
      const about = words(v("detailsContent"));
      if (v("details") === true && about) put("details", wordsWidget(about, text(v("detailsText")) || say("About")));
      if (v("legendPanel") === true) put("legendPanel", widget("arcgis/legend", text(v("legendPanelText")) || say("Legend"), {}, follow));
      if (v("layerListPanel") === true) put("layerListPanel", widget("arcgis/map-layers", text(v("layerListPanelText")) || say("Layers"), { useMapWidget: true }, follow));
      if (v("filterPanel") === true) put("filterPanel", widget("graticula/filter", text(v("filterPanelText")) || say("Filters"), { filters: v("filterConfig") }, follow));
      if (v("popupPanel") === true) put("popupPanel", widget("graticula/feature", text(v("popupPanelText")) || say("Feature"), {}, follow));
      if (v("bookmarksPanel") === true) put("bookmarksPanel", widget("arcgis/bookmark", text(v("bookmarksPanelText")) || say("Bookmarks"), { displayFromWeb: true, bookmarks: [] }, follow));
      if (v("layerEditPanel") === true) put("layerEditPanel", editor(map, chosenLayers("editLayers"), { adds: true }));
      const inner = fixed([[map, FULL], ...toolsOver(map, { skip: ["legend", "layerList", "bookmarks", "filter", "info"] })]);
      body = panels.length ? beside(tabs(panels, keys.indexOf(text(v("activePanel")))), inner, { size: width, start: panelSide("sidebarPosition"), open: v("sidebarExpanded") !== false }) : null;
      if (!body) return finish(inner);
    } else if (def.shape === "nearby" || def.shape === "lookup") {
      const map = mapWidget();
      const near = def.shape === "nearby";
      const range = isObject(v("sliderRange")) ? v("sliderRange") : {};
      const units = { metric: "kilometers", imperial: "miles", english: "miles" };
      const unit = text(v("searchUnits")) || text(v("units"));
      const wanted = units[unit] || (UNITS.some(([k]) => k === unit) ? unit : "kilometers");
      const none = text(v("noResultsMessage"));
      const id = widget("arcgis/near-me", near ? say("Nearby") : say("Look up"), { configInfo: { [DS]: {
        searchSettings: { headingLabel: near ? "" : "", bufferDistance: near && v("enableBufferSearch") !== false ? Number(range.default) || Number(v("distance")) || 5 : 0, distanceUnits: wanted, showInputAddress: true,
          showDistanceSettings: near && v("enableBufferSearch") !== false, sketchTools: { showPoint: true, showPolyline: near && v("inputsEnabled") === true, showPolygon: near && v("inputsEnabled") === true } },
        analysisSettings: { layersInfo: chosenLayers("lookupLayers").map((lid, i) => ({ label: layerTitle(lid), useDataSource: useLayer(lid), analysisInfo: { analysisType: "proximity", analysisId: `a${i}`, displayFeatureCount: near, includeApproxDistance: near && v("includeDistance") !== false,
          expandOnOpen: true, sortFeaturesByDistance: true, highlightResultsOnMap: true, displayField: "", fieldsToExport: v("exportCSV") === true ? ["esriCTApproxDistance"] : [] } })) },
      } }, generalSettings: { noResultsFoundText: none, promptTextMessage: "", keepResultsWhenClosed: true }, }, { useMapWidgetIds: [map], instant: { directions: near && v("showDirections") === true, ...(near ? { limits: { least: Number(range.minimum) || 0, most: Number(range.maximum) || 0, unit: wanted } } : {}) } });
      const parts = [];
      const intro = v("showIntroduction") !== false ? [text(v("introductionTitle")) ? `<h2>${esc(v("introductionTitle"))}</h2>` : "", words(v("introductionContent"))].join("") : "";
      if (intro) parts.push([wordsWidget(intro, say("Introduction")), "auto"]);
      if (words(v("resultsPanelPreText"))) parts.push([wordsWidget(v("resultsPanelPreText"), say("Before the results")), "auto"]);
      const stack = parts.length ? column([...parts, [id, "auto"]]) : tabs([id]);
      body = beside(stack, fixed([[map, FULL], ...toolsOver(map)]), { size: width, start: panelSide("panelSide") });
    } else if (def.shape === "slider") {
      const map = mapWidget();
      const numeric = text(v("sliderBy")) ? v("sliderBy") === "numeric" : isObject(v("sliderBranchingConditional")) && v("sliderBranchingConditional").branchValue === "numeric";
      const bar = numeric ? widget("graticula/number-slider", say("Slider"), { sliders: slidersOf(values) }, { useMapWidgetIds: [map] }) : timeline(map);
      const tall = !numeric && ctx.noBar ? 0 : numeric && slidersOf(values).length > 1 ? 156 : 112;
      return finish(fixed([[map, { left: "0px", right: "0px", top: "0px", bottom: `${tall}px` }], ...toolsOver(map).map(([w, box]) => [w, box.bottom ? { ...box, bottom: `${parseInt(box.bottom, 10) + tall}px` } : box]),
        tall ? [bar, { left: "0px", right: "0px", bottom: "0px", height: `${tall}px` }] : null]));
    } else if (["charts", "legend", "countdown", "attachments", "insets"].includes(def.shape)) {
      const map = mapWidget();
      const uri = { charts: "graticula/charts", legend: "graticula/interactive-legend", countdown: "graticula/countdown", attachments: "graticula/attachments", insets: "graticula/insets" }[def.shape];
      const label = { charts: say("Charts"), legend: say("Legend"), countdown: say("In order"), attachments: say("Attachments"), insets: say("Smaller maps") }[def.shape];
      const field = layersNamed(v("countdownField"))[0];
      const config = def.shape === "charts" ? { charts: list(isObject(v("chartsConfig")) ? v("chartsConfig").charts : v("chartsConfig")) }
        : def.shape === "legend" ? { layers: layersNamed(v("filterLayers")).map(l => l.id), count: v("featureCount") === true }
        : def.shape === "countdown" ? { layerId: field ? field.id : "", field: field ? field.fields[0] || "" : "", descending: v("countdownOrder") !== "ascending", number: Math.min(50, Math.max(2, Number(v("countdownNumber")) || 10)), down: v("countdownDown") !== false }
        : def.shape === "attachments" ? { layerId: (layersNamed(v("attachmentLayer"))[0] || {}).id || "" }
        : { places: list(isObject(v("insetsConfig")) ? v("insetsConfig").places : v("insetsConfig")), itemId: src.id };
      const id = widget(uri, label, config, { useMapWidgetIds: [map] });
      const end = def.shape === "charts" ? text(v("chartsLayout")) !== "start" : def.shape === "insets";
      body = beside(tabs([id]), fixed([[map, FULL], ...toolsOver(map, { skip: def.shape === "legend" ? ["legend"] : [] })]), { size: width, start: !end });
    } else if (def.shape === "manager") {
      const map = mapWidget();
      const ids = chosenLayers("managerLayers");
      const table = widget("common/table", say("Table"), { arrangeType: "TABS", layersConfig: ids.map((lid, i) => ({ id: `t${i}`, name: layerTitle(lid), useDataSource: useLayer(lid), enableSearch: true, enableEdit: false, selectMode: "SINGLE", tableFields: shownFields(lid) })) }, { useDataSources: ids.map(useLayer) });
      const side = v("editing") !== false ? editor(map, ids, { adds: false }) : widget("graticula/feature", say("Feature"), {}, { useMapWidgetIds: [map] });
      const right = fixed([[map, { ...FULL, bottom: small ? "56%" : "45%" }], ...toolsOver(map).filter(([, box]) => "top" in box), [table, { left: "0px", right: "0px", bottom: "0px", height: small ? "56%" : "45%" }]]);
      body = beside(tabs([side]), right, { size: small ? "26%" : width, start: false });
    } else if (def.shape === "reporter") {
      const map = mapWidget();
      const wanted = layersNamed(v("reportLayer")).map(l => l.id);
      const editable = list(ctx.layers).filter(l => l.creates).map(l => String(l.id));
      const ids = wanted.length ? wanted.slice(0, 1) : editable.slice(0, 1);
      const parts = [];
      if (words(v("introductionContent"))) parts.push([wordsWidget(v("introductionContent"), say("Introduction")), "auto"]);
      parts.push([editor(map, ids, { adds: true, only: true }), "auto"]);
      body = beside(column(parts), fixed([[map, FULL], ...toolsOver(map)]), { size: width, start: true });
    } else if (def.shape === "imagery") {
      const map = mapWidget();
      return finish(fixed([[map, { ...FULL, bottom: ctx.noBar ? "0px" : "112px" }], ...toolsOver(map).filter(([, box]) => "top" in box), ctx.noBar ? null : [timeline(map), { left: "0px", right: "0px", bottom: "0px", height: "112px" }]]));
    } else if (def.shape === "compare") {
      const items = itemsNamed(values).slice(0, 4);
      if (!items.length && src.id) items.push({ id: src.id });
      const maps = items.map((it, i) => {
        const ds = `dataSource_${i + 1}`;
        raw.dataSources[ds] = { id: ds, type: "WEB_MAP", itemId: it.id };
        return mapWidget({}, ds, it.title || say("Map"));
      });
      const share = 100 / Math.max(1, maps.length);
      // Each map in a part of its own with its tools, so that the tools stand on the map they are for.
      const parts = maps.map((id, i) => {
        const part = widget("layout/fixed", items[i].title || say("Map"), {}, {});
        raw.widgets[part].layouts = { DEFAULT: { LARGE: fixed([[id, FULL], ...(v("legend") === true || v("layerList") === true ? toolsOver(id, { skip: ["search", "info", "filter", "bookmarks", "measure", "basemapGallery", "sketchTools", "exportToPDF", "elevationProfile", "coordinates"] }) : [])]) } };
        return part;
      });
      const boxes = parts.map((id, i) => [id, small ? { left: "0px", right: "0px", top: `${share * i}%`, height: `${share}%` } : { top: "0px", bottom: "0px", left: `${share * i}%`, width: `${share}%` }]);
      const one = maps.length ? [widget("graticula/together", say("The maps move together"), { maps, on: v("syncMaps") !== false }, { useMapWidgetIds: maps }), { left: "60px", bottom: "28px", width: "240px", height: "40px" }] : null;
      return finish(fixed([...boxes, one]));
    } else if (def.shape === "exhibit") {
      const map = mapWidget();
      const c = v("exhibitConfig");
      const id = widget("graticula/exhibit", say("Slides"), { slides: list(isObject(c) ? c.slides : c), play: v("autoPlay") === true || v("enableAutoPlay") === true, seconds: Math.max(2, Number(v("autoPlayDuration")) || 5), contents: v("tableOfContents") !== false }, { useMapWidgetIds: [map] });
      return finish(fixed([[map, FULL], ...toolsOver(map).filter(([, box]) => "top" in box), [id, { left: small ? "8px" : "5%", right: small ? "8px" : "5%", bottom: "28px", height: small ? "200px" : "168px" }]]));
    } else if (def.shape === "items") {
      const layout = text(v("portfolioLayout")) || text(isObject(v("portfolioAppLayout")) ? v("portfolioAppLayout").branchValue : "") || listLook(template);
      const passed = ["home", "mapZoom", "legend", "layerList", "search", "scalebar", "basemapGallery", "basemapToggle", "measure", "bookmarks", "theme"].filter(k => v(k) !== undefined).reduce((o, k) => ({ ...o, [k]: v(k) }), {});
      const id = widget("graticula/items", say("Items"), { items: itemsNamed(values), group: text(v("groupId")), layout: ["tabbed", "accordion", "carousel", "gallery"].includes(layout) ? layout : "tabbed", tools: passed, first: text(values && values.webmap) });
      return finish(fixed([[id, FULL]]));
    } else {
      const map = mapWidget();
      return finish(fixed([[map, FULL], ...toolsOver(map)]));
    }
    return finish(fixed([[body, FULL]]));

    /** Widgets one under another in a column that scrolls. */
    function column(parts) {
      const id = `layout_c${Object.keys(raw.layouts).length}`;
      raw.layouts[id] = { type: "COLUMN", content: Object.fromEntries(parts.map(([w], i) => [i, { type: "WIDGET", widgetId: w, bbox: { width: "100%", height: "auto" }, setting: { heightMode: "auto", width: "STRETCH", height: "AUTO" } }])), order: parts.map((p, i) => String(i)), setting: { padding: { number: [0, 0, 0, 0], unit: "px" } } };
      return id;
    }

    function editor(map, ids, { adds, only = false }) {
      return widget("common/edit", only ? say("Report") : say("Edit"), { editMode: "GEOMETRY", description: "", noDataMessage: "", layersConfig: ids.map((lid, i) => ({ id: `e${i}`, layerId: lid, name: layerTitle(lid), useDataSource: useLayer(lid), addRecords: adds, deleteRecords: !only, updateRecords: !only,
        updateAttributes: !only, updateGeometries: !only, layerHonorMode: "WEBMAP", showFields: [], groupedFields: [] })) }, { useMapWidgetIds: [map], useDataSources: ids.map(useLayer) });
    }

    /** The page, its header, its welcome. */
    function finish(layout) {
      raw.pages.page_0 = { id: "page_0", label: text(v("title")) || text(ctx.title), mode: "FIT_WINDOW", type: "NORMAL", layout: small ? { LARGE: layout, SMALL: layout } : { LARGE: layout }, isDefault: true, isVisible: true, header: true };
      const look = lookOf(values);
      const own = v("customHeader") === true && text(v("customHeaderHTML") || v("customHeader_HTML"));
      if (own || v("header") === true) {
        const share = v("share") === true;
        const title = text(v("headerTitle")) || text(v("title")) || text(ctx.title);
        const sub = text(v("subtitle"));
        const link = /^https?:\/\//i.test(text(v("titleLink"))) ? text(v("titleLink")) : "";
        const html = own ? own : `<p class="gi-title">${link ? `<a href="${esc(link)}">${esc(title)}</a>` : esc(title)}</p>${sub && !small ? `<p class="gi-sub">${esc(sub)}</p>` : ""}`;
        const els = [];
        const logo = /^https?:\/\//i.test(look.logo) ? look.logo : "";
        if (logo && !own) els.push([widget("common/image", look.logoAlt, { functionConfig: { imageParam: { url: logo }, altText: look.logoAlt }, imageFillMode: "FIT" }), { left: "12px", top: "6px", bottom: "6px", width: "72px" }]);
        els.push([widget("common/text", title, { text: html, style: { verticalAlign: "center", wrap: true } }, { instant: { head: true } }), { left: logo && !own ? "92px" : "16px", right: share ? "116px" : "12px", top: "0px", bottom: "0px" }]);
        if (share) els.push([shareWidget(), { right: "8px", top: "0px", bottom: "0px", width: "104px" }]);
        const tall = own ? "72px" : "56px";
        raw.header = { height: { LARGE: tall }, layout: { LARGE: fixed(els) }, backgroundColor: look.background || "var(--primary)", textColor: look.text || "var(--on-primary)" };
      } else raw.pages.page_0.header = false;

      const cover = (v("coverPage") === true && isObject(v("coverPageConfig")) && v("coverPageConfig")) || (v("landingPage") === true && isObject(v("landingPageConfig")) && v("landingPageConfig")) || null;
      const welcome = v("splash") === true && v("splashOnStart") !== false ? { title: text(v("splashTitle")) || say("Welcome!"), body: words(v("splashContent")), button: text(v("splashButtonText")) || say("Enter the app") } : null;
      if (cover) raw.instantCover = coverOf(cover, say);
      if (welcome && (welcome.body || text(v("splashTitle")))) raw.instantWelcome = welcome;
      return { raw, theme: text(v("theme")) === "dark" ? "dark" : "light", colours: look };
    }
    function shareWidget() {
      const items = ["embed", "qrcode", "email", "facebook", "x", "pinterest", "linkedin", "sharelink"].map(id => ({ id, enable: ["qrcode", "email", "sharelink"].includes(id) }));
      return widget("common/share", say("Share"), { uiMode: "POPUP", popup: { icon: "", items, tooltip: "" }, inline: { items, design: {} } });
    }
  }

  /** What an app may ask for that nothing here draws, by its name for the author. */
  /** A ring around a place as an app asks for it: a distance, its unit, and how it is drawn (`bufferTransparency`: 100 is clear). */
  function bufferOf(values) {
    const clear = Number(values && values.bufferTransparency), c = isObject(values && values.bufferConfig) ? values.bufferConfig : {};
    return { colour: colour(values && values.bufferColor), fill: Number.isFinite(clear) && clear >= 0 && clear <= 100 && values.bufferTransparency !== null ? Math.max(0.05, 1 - clear / 100) : undefined,
      distance: Number(c.distance) || undefined, unit: text(c.unit) };
  }

  /**
   * What a map says of the floors in it (the web map specification's `mapFloorInfo`): the layers of sites, buildings and levels,
   * each `{ layerId, id, name … }` in the fields' own names, or null.
   */
  function floorsOf(doc) {
    const f = isObject(doc) && isObject(doc.mapFloorInfo) ? doc.mapFloorInfo : isObject(doc) && isObject(doc.floorInfo) ? doc.floorInfo : null;
    const level = f && isObject(f.levelLayer) ? f.levelLayer : null, facility = f && isObject(f.facilityLayer) ? f.facilityLayer : null, site = f && isObject(f.siteLayer) ? f.siteLayer : null;
    if (!level || !text(level.levelIdField)) return null;
    return { level: { layerId: String(level.layerId), id: level.levelIdField, facility: text(level.facilityIdField), number: text(level.levelNumberField), order: text(level.verticalOrderField), long: text(level.longNameField), short: text(level.shortNameField) },
      facility: facility && text(facility.facilityIdField) ? { layerId: String(facility.layerId), id: facility.facilityIdField, name: text(facility.nameField), site: text(facility.siteIdField) } : null,
      site: site && text(site.siteIdField) ? { layerId: String(site.layerId), id: site.siteIdField, name: text(site.nameField) } : null };
  }
  /** The field a layer keeps its floor in: the map's word for the layer, else the layer's own; "" where neither says. */
  function floorFieldOf(op, info) {
    const own = [op && op.layerDefinition && op.layerDefinition.floorInfo, op && op.floorInfo, info && info.floorInfo].find(x => isObject(x) && text(x.floorField));
    return own && /^[A-Za-z_][\w.]*$/.test(own.floorField) ? own.floorField : "";
  }

  // ------------------------------------------------------------------------------------------------------ languages

  const LOCALE = /^[a-z]{2,3}(-[A-Za-z0-9]{2,8})*$/;
  /** The languages an author is offered, the experience designer's own list. */
  const LOCALES = ["ar", "bg", "bs", "ca", "cs", "da", "de", "el", "en", "es", "et", "fi", "fr", "he", "hi", "hr", "hu", "id", "it", "ja",
    "ko", "lt", "lv", "nb", "nl", "pl", "pt-BR", "pt-PT", "ro", "ru", "sk", "sl", "sr", "sv", "th", "tr", "uk", "vi", "zh-CN", "zh-HK", "zh-TW"];
  /** The answers that are words an author writes once for each language. */
  const WORDS = ["title", "subtitle", "detailsText", "detailsContent", "introductionTitle", "introductionContent", "noResultsMessage", "resultsPanelPreText", "splashTitle", "splashContent", "splashButtonText"];
  /** The cover page's, which it keeps together. */
  const COVER_WORDS = ["title", "subtitle", "descriptionText", "buttonText"];
  /** The languages an app is written in, its own first: `[{ value, label, words }]`; empty where it says none. */
  function languagesOf(values) {
    const c = isObject(values && values.languageSwitcherConfig) ? values.languageSwitcherConfig : {};
    const main = LOCALE.test(text(c.defaultLocale)) ? c.defaultLocale : "en", seen = new Set([main]);
    const named = v => { try { const n = new Intl.DisplayNames([v], { type: "language" }).of(v) || v; return n.charAt(0).toLocaleUpperCase(v) + n.slice(1); } catch { return v; } };
    const out = [{ value: main, label: named(main), words: {} }];
    for (const l of list(c.locales)) {
      const v = text(isObject(l) ? l.locale : l);
      if (!LOCALE.test(v) || seen.has(v)) continue;
      seen.add(v);
      out.push({ value: v, label: named(v), words: isObject(l) && isObject(l.words) ? l.words : {} });
    }
    return c.defaultLocale || out.length > 1 ? out : [];
  }
  /** An app's answers in one of its languages: that language's words where its author wrote them, its own elsewhere. */
  function inLanguage(values, locale) {
    const l = values && values.languageSwitcher === true ? languagesOf(values).find(x => x.value === locale) : null;
    if (!l) return values;
    const out = { ...values, ...Object.fromEntries(WORDS.filter(k => text(l.words[k]).trim()).map(k => [k, l.words[k]])) };
    if (text(l.words.title).trim() && out.headerTitle) out.headerTitle = l.words.title;
    const cover = isObject(l.words.cover) ? l.words.cover : {}, c = COVER_WORDS.filter(k => text(cover[k]).trim());
    if (c.length) out.coverPageConfig = { ...(isObject(values.coverPageConfig) ? values.coverPageConfig : {}), ...Object.fromEntries(c.map(k => [k, cover[k]])) };
    return out;
  }

  /** A map's first view, as an app that sets its own says it: a middle and a scale, or an extent. */
  function areaState(c, scene) {
    if (scene) return {};
    const g = isObject(c.targetGeometry) ? c.targetGeometry : c;
    if (["xmin", "ymin", "xmax", "ymax"].every(k => Number.isFinite(Number(g[k])) && g[k] !== null && g[k] !== "")) return { isUseCustomMapState: true, initialMapState: { extent: { xmin: Number(g.xmin), ymin: Number(g.ymin), xmax: Number(g.xmax), ymax: Number(g.ymax), spatialReference: g.spatialReference || { wkid: 102100 } }, rotation: Number(c.rotation) || 0 } };
    const x = Number(g.x), y = Number(g.y), s = Number(c.scale);
    if (![x, y, s].every(Number.isFinite) || !(s > 0)) return {};
    const wkid = isObject(g.spatialReference) ? g.spatialReference.latestWkid || g.spatialReference.wkid : 3857;
    if (![102100, 3857].includes(wkid)) return {};
    // Half of what a 1200 by 700 view shows at the scale, at 96 dots an inch.
    const hx = s * 0.000264583 * 600, hy = s * 0.000264583 * 350;
    return { isUseCustomMapState: true, initialMapState: { extent: { xmin: x - hx, ymin: y - hy, xmax: x + hx, ymax: y + hy, spatialReference: { wkid: 102100 } }, rotation: Number(c.rotation) || 0 } };
  }

  /** An app's own colours for its header, from each of the ways the templates have written them. */
  function lookOf(values) {
    const c = isObject(values && values.customTheme) ? values.customTheme : {};
    const p = isObject(c.themeColors) ? c.themeColors : isObject(c.themes) && isObject(c.themes.primary) ? c.themes.primary : {};
    return { background: colour(p.background) || (values && values.enableHeaderBackground === true ? colour(values.headerBackground) : ""), text: colour(p.text) || (values && values.enableHeaderColor === true ? colour(values.headerColor) : ""),
      accent: colour(p.accent), logo: text(c.logo), logoAlt: text(c.logoAltText) };
  }

  /** A cover page, or a landing page as the templates called it before. */
  function coverOf(c, say) {
    const image = text(c.backgroundImage && c.backgroundImage.url || c.backgroundImage || c.backgroundImageSrc);
    return { title: text(c.title || c.titleText), titleColour: colour(c.titleColor || c.textColor), subtitle: text(c.subtitle || c.subtitleText), subtitleColour: colour(c.subtitleColor || c.textColor), description: text(c.descriptionText),
      place: text(c.textPosition || c.alignment) || "center", button: text(c.buttonText || c.entryButtonText) || say("Enter the app"), buttonColour: colour(c.buttonColor || c.entryButtonColor), buttonInk: colour(c.buttonTextColor),
      image: c.backgroundType === "image" && /^https?:\/\/|^\//i.test(image) ? image : "", background: colour(c.backgroundColor) || "#0b5a94" };
  }

  /** The number sliders an app has: the list newer ones keep, or the one older ones spread over their answers. */
  function slidersOf(values) {
    const one = (c, i) => {
      const l = layersNamed(c.numericFieldSelector)[0];
      const r = isObject(c.dataSliderRange) ? c.dataSliderRange : {};
      return l && l.fields[0] ? { id: text(c.dataSliderId) || String(i), title: text(c.dataSliderTitle), layerId: l.id, field: l.fields[0], min: Number(r.minimum), max: Number(r.maximum), start: Number(r.default),
        mode: text(c.dataSliderNumericModes) || "cumulative-from-start", unit: text(c.dataSliderCurrentValueAppend), steps: Number(c.divisionSections) || 0, loop: c.dataSliderLoop === true || c.timeLoop === true, play: c.numericAutoplay === true || c.timeAutoplay === true,
        seconds: Number(list(c.dataSliderSpeed)[0]) || 1 } : null;
    };
    const many = list(values && values.numericSliderConfig).map(one).filter(Boolean);
    return many.length ? many : [one(values || {}, 0)].filter(Boolean);
  }

  /** What a field is called to a reader: its label in the map's pop-up, its alias, or its name made into words. */
  function fieldLabel(f, popup) {
    const name = text(f && f.name), said = list(popup && popup.fieldInfos).find(x => x && text(x.fieldName).toLowerCase() === name.toLowerCase());
    const label = (said && text(said.label)) || text(f && f.alias) || name;
    if (!/^[a-z][a-z0-9]*(_[a-z0-9]+)*$/.test(label)) return label;
    const plain = label.replace(/_/g, " ");
    return plain.charAt(0).toUpperCase() + plain.slice(1);
  }
  /** A layer's fields as a table for people shows them: not the numbers and stamps the server keeps for itself. */
  function tableFieldsOf(info, popup) {
    const e = isObject(info && info.editFieldsInfo) ? info.editFieldsInfo : {};
    const own = new Set([info && info.objectIdField, info && info.globalIdField, e.creationDateField, e.creatorField, e.editDateField, e.editorField].filter(Boolean).map(x => String(x).toLowerCase()));
    return list(info && info.fields).filter(f => f && !own.has(text(f.name).toLowerCase()) && !/^esriFieldType(OID|GlobalID|Geometry|Blob|Raster)$/.test(text(f.type)) && !/^shape(__|\.|_)?(area|length|len)/i.test(text(f.name)))
      .map(f => ({ name: f.name, alias: fieldLabel(f, popup), visible: true }));
  }

  /** The condition a number slider puts on its layer at a value. */
  function sliderWhere(s, value) {
    if (!/^[A-Za-z_][A-Za-z0-9_.]*$/.test(s.field) || !Number.isFinite(value)) return "";
    const n = Math.round(value * 1e6) / 1e6;
    if (s.mode === "instant") {
      const half = s.steps > 0 ? (s.max - s.min) / s.steps / 2 : 0.5;
      return `${s.field} >= ${Math.round((n - half) * 1e6) / 1e6} AND ${s.field} < ${Math.round((n + half) * 1e6) / 1e6}`;
    }
    return s.mode === "cumulative-from-end" ? `${s.field} >= ${n}` : `${s.field} <= ${n}`;
  }

  /**
   * The filters of an app (`filterConfig`): each layer's expressions — a condition of the author's own that is on or
   * off, or a field the reader gives a value, a range or days.
   */
  function filtersOf(config) {
    return list(isObject(config) ? config.layerExpressions : config).filter(l => isObject(l) && l.id !== undefined).map(l => ({ id: String(l.id), title: text(l.title), or: /or/i.test(text(l.operator)),
      expressions: list(l.expressions).filter(isObject).map((e, i) => ({ key: `${l.id}|${e.id ?? i}`, name: text(e.name), where: text(e.definitionExpression), field: /^[A-Za-z_][A-Za-z0-9_.]*$/.test(text(e.field)) ? e.field : "",
        type: ["string", "number", "date", "coded-value", "range"].includes(e.type) ? e.type : e.definitionExpression ? "checkbox" : "string", active: e.active === true, hint: text(e.placeholder),
        min: isObject(e.range) ? e.range.min : undefined, max: isObject(e.range) ? e.range.max : undefined })).filter(e => e.where || e.field) })).filter(l => l.expressions.length);
  }

  const quote = s => `'${String(s).replace(/'/g, "''")}'`;

  /** The condition of one layer's filters, given what the reader answered: `answers[key]` true, a list, or `{from, to}`. */
  function filterWhere(layer, answers) {
    const parts = [];
    for (const e of layer.expressions) {
      const a = answers[e.key];
      if (e.where && !e.field) { if (a === true) parts.push(`(${e.where})`); continue; }
      if (Array.isArray(a)) { if (a.length) parts.push(a.every(x => typeof x === "number") ? `${e.field} IN (${a.join(",")})` : `${e.field} IN (${a.map(quote).join(",")})`); continue; }
      if (!isObject(a)) continue;
      const lim = x => (e.type === "date" ? (/^\d{4}-\d\d-\d\d$/.test(text(x)) ? `DATE '${x}'` : "") : Number.isFinite(Number(x)) && x !== "" && x !== null && x !== undefined ? String(Number(x)) : "");
      const from = lim(a.from), to = lim(a.to);
      const and = [];
      if (from) and.push(`${e.field} >= ${from}`);
      // The last day is in: the range ends where the next day begins.
      if (to) and.push(e.type === "date" ? `${e.field} < DATE '${nextDay(a.to)}'` : `${e.field} <= ${to}`);
      if (and.length) parts.push(and.length > 1 ? `(${and.join(" AND ")})` : and[0]);
    }
    return parts.length > 1 ? `(${parts.join(layer.or ? " OR " : " AND ")})` : parts[0] || "";
  }
  const nextDay = d => new Date(Date.parse(`${d}T00:00:00Z`) + 864e5).toISOString().slice(0, 10);

  /** A renderer's classes, each with the condition that is true for the features in it: an interactive legend's rows. */
  function classesOf(renderer) {
    const r = isObject(renderer) ? renderer : {};
    const ok = f => /^[A-Za-z_][A-Za-z0-9_.]*$/.test(text(f));
    if (r.type === "uniqueValue" && ok(r.field1) && !text(r.valueExpression)) {
      const fields = [r.field1, r.field2, r.field3].filter(ok);
      const glue = text(r.fieldDelimiter) || ",";
      const infos = list(r.uniqueValueInfos).length ? list(r.uniqueValueInfos)
        : list(r.uniqueValueGroups).flatMap(g => list(g.classes).map(c => ({ label: c.label, symbol: c.symbol, values: list(c.values).map(x => list(x).join(glue)) })));
      const one = value => {
        const parts = fields.length > 1 ? String(value).split(glue).map(s => s.trim()) : [value];
        return fields.map((f, i) => { const p = parts[i]; return p === undefined || p === null || p === "" || p === "<Null>" ? `${f} IS NULL` : typeof p === "number" ? `${f} = ${p}` : `${f} = ${quote(p)}`; }).join(" AND ");
      };
      const rows = infos.map((u, i) => { const vs = list(u.values).length ? u.values : [u.value]; const w = vs.map(one); return { key: String(i), label: text(u.label) || String(vs[0] ?? ""), symbol: u.symbol, where: w.length > 1 ? `(${w.map(x => `(${x})`).join(" OR ")})` : `(${w[0]})` }; });
      if (r.defaultSymbol && rows.length) rows.push({ key: "other", label: text(r.defaultLabel) || "Other", other: !text(r.defaultLabel), symbol: r.defaultSymbol, where: `(${fields[0]} IS NULL OR NOT (${rows.map(x => x.where).join(" OR ")}))` });
      return rows;
    }
    if (r.type === "classBreaks" && ok(r.field) && !text(r.valueExpression) && !text(r.normalizationType).replace(/^esriNormalizeNone$/, "")) {
      let low = Number(r.minValue);
      return list(r.classBreakInfos).map((c, i) => {
        const min = Number.isFinite(Number(c.classMinValue)) && c.classMinValue !== null && c.classMinValue !== undefined ? Number(c.classMinValue) : low, max = Number(c.classMaxValue);
        low = max;
        return { key: String(i), label: text(c.label), symbol: c.symbol, where: `(${[Number.isFinite(min) ? `${r.field} ${i ? ">" : ">="} ${min}` : "", Number.isFinite(max) ? `${r.field} <= ${max}` : ""].filter(Boolean).join(" AND ")})` };
      }).filter(c => c.where !== "()");
    }
    return [];
  }

  /** The keywords of an app made here, as Instant Apps writes them, with the template's name kept for both to read. */
  const keywordsFor = template => ["Configurable", "configurableApp", "instantApp", "JavaScript", "Map", "Mapping Site", "Online Map", `sourceId#instant_app_${template}`];
  const addressFor = (template, id) => `/apps/instant/${template}/index.html?appid=${encodeURIComponent(id)}`;

  /**
   * What an app cannot do its work without, or "": its map, its scene, its maps or items; and with `layers`, the map's
   * layers as they were read, what its template is for — a field to order by, a layer with time, charts, files.
   */
  function missing(template, values, layers = null) {
    const def = templateDef(template);
    if (def.shape === "items") return itemsNamed(values || {}).length || text(values && values.groupId) ? "" : "items";
    if (def.shape === "compare") return itemsNamed(values || {}).length ? "" : "maps";
    if (!sourceOf(template, values || {}).id) return def.of.includes("map") ? "map" : "scene";
    const v = key => valueOf(template, values, key), field = f => { const l = layersNamed(v(f))[0]; return !!l && l.fields.length > 0; };
    if (def.shape === "countdown" && !field("countdownField")) return "order";
    if (template === "media" && v("swipe") === true && !sceneOf(template, values || {}) && !layersNamed(v("swipeLeadingLayers")).length && !layersNamed(v("swipeTrailingLayers")).length) return "swipe";
    const some = is => !layers || layers.some(l => l && is(l, l.info || {}, l.op || {}));
    if (def.shape === "slider") {
      const numeric = text(v("sliderBy")) ? v("sliderBy") === "numeric" : isObject(v("sliderBranchingConditional")) && v("sliderBranchingConditional").branchValue === "numeric";
      return numeric ? (slidersOf(values || {}).length ? "" : "numbers") : some((l, info) => info.timeInfo && info.timeInfo.startTimeField) ? "" : "time";
    }
    if (def.shape === "imagery") return some((l, info, op) => (info.timeInfo && info.timeInfo.startTimeField) || /ImageServer/i.test(text(op.url)) || /image/i.test(text(op.layerType))) ? "" : "imagery";
    if (def.shape === "charts") return some((l, info, op) => list(op.charts).length) ? "" : "charts";
    if (def.shape === "attachments") return some((l, info) => info.hasAttachments === true) ? "" : "files";
    if (def.shape === "reporter") return some(l => l.creates) ? "" : "report";
    return "";
  }

  /** What is missing, as its author is told it, and the section of the settings that has it. */
  const LACKS = {
    map: ["Choose the map the app shows before you publish it.", "source"], scene: ["Choose the scene the app shows before you publish it.", "source"],
    maps: ["Choose the maps the app shows before you publish it.", "maps"], items: ["Choose what the app shows before you publish it.", "items"],
    order: ["Choose the layer and the field to order by before you publish the app.", "order", "countdownField"], numbers: ["Choose the layer and the field the slider moves through before you publish the app.", "slider", "numericFieldSelector"],
    swipe: ["Choose the layers of at least one side to compare, or turn Compare two sides off.", "tools", "swipeLeadingLayers"],
    time: ["No layer of this map has time, so the slider has nothing to move through. Choose another map, or a field of numbers.", "slider"],
    imagery: ["This map has no imagery and no layer with time. Choose another map.", "source"], charts: ["This map has no charts. Make one in the map viewer: a layer's Charts.", "charts"],
    files: ["No layer of this map has attachments. Choose another map.", "source"], report: ["This map has no layer people may add to. Choose another map.", "source"],
  };

  // ------------------------------------------------------------------------------------------------- how one looks

  /** The templates by what they are for, as the lists of them are grouped. */
  const GROUPS = [
    ["A map or a scene", ["basic", "media", "3dviewer", "observer"]],
    ["A map with a panel", ["sidebar", "minimalist", "interactivelegend", "charts", "attachmentviewer", "manager", "reporter"]],
    ["A question about a place", ["nearby", "lookup"]],
    ["One after another", ["slider", "imageryviewer", "countdown", "exhibit"]],
    ["Several maps or items", ["insets", "compare", "portfolio", "categorygallery", "atlas"]],
  ];
  /** A small drawing of a template's layout, 48 × 32: what is a map is filled, what is a panel is drawn in lines. */
  function sketchOf(template) {
    const shape = templateDef(template).shape;
    const map = (x, y, w, h) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="1.5" fill="currentColor" fill-opacity=".22"/>`;
    const box = (x, y, w, h) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="1"/>`;
    const row = (x, y, w) => `<path d="M${x} ${y}h${w}"/>`;
    const dot = (x, y, r = 1.6) => `<circle cx="${x}" cy="${y}" r="${r}" fill="currentColor"/>`;
    const globe = '<circle cx="24" cy="17" r="10" fill="currentColor" fill-opacity=".22"/><path d="M14 17h20M24 7c-6 6-6 14 0 20M24 7c6 6 6 14 0 20"/>';
    const side = more => map(17, 2, 29, 28) + more;
    const lines = row(3, 6, 10) + row(3, 11, 10) + row(3, 16, 7);
    const all = {
      map: templateDef(template).of[0] === "scene" ? globe + (template === "observer" ? map(38, 22, 8, 8) : box(39, 3, 6, 6) + box(39, 11, 6, 6)) : map(2, 2, 44, 28) + (template === "media" ? row(24, 2, 0) + '<path d="M24 2v28"/>' : box(5, 5, 4, 8) + box(38, 5, 5, 5)),
      side: side(lines), nearby: side(box(3, 4, 11, 5) + row(3, 14, 10) + row(3, 18, 10) + row(3, 22, 7)) + '<circle cx="31" cy="16" r="8" stroke-dasharray="2 2"/>' + dot(31, 16),
      lookup: side(box(3, 4, 11, 5) + row(3, 14, 10) + row(3, 18, 7)) + '<path d="M22 9l9-3 9 5-3 12-12 1z"/>' + dot(31, 15),
      slider: map(2, 2, 44, 20) + row(4, 27, 40) + dot(28, 27, 2.6), imagery: map(2, 2, 44, 20) + box(4, 25, 8, 5) + box(15, 25, 8, 5) + box(26, 25, 8, 5) + box(37, 25, 8, 5),
      charts: map(2, 2, 27, 28) + '<path d="M34 28v-9M39 28V8M44 28V14" stroke-width="3"/>', legend: side(dot(5, 7, 2) + dot(5, 14, 2) + dot(5, 21, 2) + row(9, 7, 5) + row(9, 14, 5) + row(9, 21, 5)),
      countdown: side('<path d="M4 6l2-1v6M3 17h4l-4 5h4"/>' + row(9, 8, 5) + row(9, 20, 5)), attachments: side(box(3, 4, 11, 9) + '<path d="M4 12l3-4 2 2 2-3 3 5"/>' + row(3, 18, 10) + row(3, 22, 6)),
      manager: map(2, 2, 44, 14) + box(2, 19, 44, 11) + row(2, 24.5, 44) + '<path d="M17 19v11M32 19v11"/>', reporter: side(box(3, 4, 11, 4) + box(3, 11, 11, 8) + '<rect x="3" y="23" width="11" height="5" rx="1" fill="currentColor"/>'),
      insets: map(2, 2, 30, 28) + map(35, 2, 11, 8) + map(35, 12, 11, 8) + map(35, 22, 11, 8), compare: map(2, 2, 21, 28) + map(25, 2, 21, 28),
      exhibit: map(2, 2, 44, 28) + '<rect x="7" y="18" width="34" height="9" rx="1" fill="currentColor" fill-opacity=".35"/><path d="M10 21l-1.5 1.5L10 24M38 21l1.5 1.5L38 24"/>',
      items: template === "categorygallery" ? [2, 18, 34].map(x => map(x, 2, 12, 12) + map(x, 18, 12, 12)).join("") : template === "atlas" ? side([3, 11, 19].map(y => box(3, y, 11, 5)).join("")) : box(2, 2, 12, 5) + box(16, 2, 12, 5) + box(30, 2, 12, 5) + map(2, 9, 44, 21),
    };
    return `<svg viewBox="0 0 48 32" width="48" height="32" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${all[shape] || all.map}</svg>`;
  }

  const API = { TEMPLATES, fieldLabel, tableFieldsOf, GROUPS, LACKS, sketchOf, templateOf, templateDef, isInstant, read, write, valueOf, sceneOf, sourceOf, layersNamed, itemsNamed, settingsOf, toExperience, areaState, lookOf, slidersOf, sliderWhere, filtersOf, filterWhere, classesOf, floorsOf, floorFieldOf, bufferOf, languagesOf, inLanguage, WORDS, COVER_WORDS, LOCALES, keywordsFor, addressFor, missing };
  if (typeof module === "object" && module.exports) module.exports = API;
  else root.GraticulaInstant = API;
})(typeof window === "undefined" ? globalThis : window);
