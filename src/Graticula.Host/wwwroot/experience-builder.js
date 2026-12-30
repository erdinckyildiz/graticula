/*
  Studio's Experience Builder — ADR-361 §5.3. The runtime's page in edit mode: widgets on the left to drag onto the page
  or add with a click, the page in the middle where a widget is moved by dragging it and resized by its corners and
  edges, and the chosen widget's settings on the right. It edits the draft (the resource config/config.json); Save keeps
  the draft, Publish makes it the item's data, as Portal's builder does (web-experience-format.md §1).

  The first version edits the large layout, and places widgets on a FIXED layout; a widget inside a row or a column is
  chosen and set but not dragged (ADR-361 §8). One global, GraticulaExperienceBuilder, because Studio's classic scripts
  share one namespace.
*/
(function () {
  "use strict";

  const X = window.GraticulaExperience;
  const D = window.GraticulaDashboard;
  const $ = id => document.getElementById(id);
  const h = D.escapeHtml;
  // English, filled in; i18n.js translates what reaches the page.
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  /** A word the experience keeps — a new widget's name, its first text — in its author's language, as Portal's builder writes it. */
  const authored = s => { const i = window.GraticulaI18n; try { return i && typeof i.translate === "function" ? i.translate(s) || s : s; } catch { return s; } };
  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  /**
   * The format's own values, written as the format writes them (web-experience-format.md §1, §5.1). Parsed from one
   * JSON text so that no reader of Studio's strings takes "Horizontal" or "status: Published" for words to translate.
   */
  const FORMAT = Object.freeze(JSON.parse('{"across":"Horizontal","upDown":"Vertical","line":"Style0","fit":"Fit","mapCentric":"MapCentric","customSources":"CustomSearchSources","featureService":"FeatureService","geocodeService":"GeocodeService","singleLine":"SingleLine",'
    + '"resultPanel":"Result_Panel","exb":"EXB Experience","web":"Web Experience","published":"status: Published","version":"publishVersion:"}'));

  let page = null;      // GraticulaExperiencePage
  let S = null;         // its state
  let chosen = null;    // the chosen widget's id
  let spot = null;      // the chosen empty place (a placeholder): { layoutId, key }, when no widget is chosen
  let dirty = false;
  let busy = false;
  const undos = [];     // configurations before each change, newest last

  // ------------------------------------------------------------------------------------------- the widgets offered

  const ICON = X.ICON;

  /** What the left panel offers, in groups, each with the size it starts at on a FIXED page (percent of the page). */
  const OFFER = [
    { group: "Page", items: [
      { kind: "common/text", name: "Text", icon: "text", w: 30, h: 10 },
      { kind: "common/image", name: "Image", icon: "image", w: 25, h: 25 },
      { kind: "common/button", name: "Button", icon: "button", w: 14, h: 6 },
      { kind: "common/divider", name: "Divider", icon: "divider", w: 40, h: 3 },
      { kind: "common/embed", name: "Embed", icon: "embed", w: 40, h: 40 },
      { kind: "common/menu", name: "Menu", icon: "menu", w: 40, h: 7 },
      // A section is not a widget: an element of the page holding views (format §3.2, ADR-361 §5.15).
      { kind: "section", name: "Section", icon: "section", w: 50, h: 40 },
      { kind: "common/navigator", name: "Navigator", icon: "navigator", w: 40, h: 7 },
      { kind: "common/card", name: "Card", icon: "card", w: 25, h: 30 },
      { kind: "common/share", name: "Share", icon: "share", w: 36, h: 10 },
      { kind: "common/controller", name: "Widget controller", icon: "controller", w: 20, h: 7 },
      // Menu and toolbar (ADR-361 §5.35 step 2).
      { kind: "common/login", name: "Login", icon: "login", w: 14, h: 6 },
      { kind: "common/language-switcher", name: "Language switcher", icon: "language", w: 16, h: 6 },
      { kind: "common/theme-mode", name: "Theme mode switcher", icon: "thememode", w: 5, h: 6 },
    ] },
    // Experience Builder's layout widgets (ADR-361 §5.35 step 1): each holds a layout of its own, filled as the page is.
    { group: "Layout", items: [
      { kind: "placeholder", name: "Empty place", icon: "placeholder", w: 20, h: 20 },
      { kind: "layout/fixed", name: "Fixed panel", icon: "fixedpanel", w: 40, h: 40 },
      { kind: "layout/row", name: "Row", icon: "row", w: 60, h: 25 },
      { kind: "layout/column", name: "Column", icon: "column", w: 25, h: 55 },
      { kind: "layout/sidebar", name: "Sidebar", icon: "sidebar", w: 70, h: 60 },
      { kind: "layout/grid", name: "Grid", icon: "grid", w: 60, h: 50 },
      { kind: "layout/flowrow", name: "Flow row", icon: "flowrow", w: 60, h: 18 },
      { kind: "layout/accordion", name: "Accordion", icon: "accordion", w: 25, h: 55 },
    ] },
    { group: "Map", items: [
      { kind: "arcgis/arcgis-map", name: "Map", icon: "map", w: 60, h: 60 },
      { kind: "arcgis/legend", name: "Legend", icon: "legend", w: 20, h: 30 },
      { kind: "arcgis/map-layers", name: "Map layers", icon: "layers", w: 20, h: 30 },
      { kind: "arcgis/bookmark", name: "Bookmarks", icon: "bookmark", w: 20, h: 30 },
      { kind: "arcgis/basemap-gallery", name: "Basemap gallery", icon: "basemap", w: 20, h: 30 },
      { kind: "arcgis/coordinates", name: "Coordinates", icon: "coordinates", w: 28, h: 9 },
      { kind: "arcgis/measurement", name: "Measurement", icon: "measure", w: 22, h: 22 },
      { kind: "common/print", name: "Print", icon: "print", w: 22, h: 34 },
      { kind: "arcgis/draw", name: "Draw", icon: "draw", w: 22, h: 26 },
      { kind: "arcgis/near-me", name: "Near me", icon: "nearme", w: 24, h: 45 },
      { kind: "arcgis/swipe", name: "Swipe", icon: "swipe", w: 22, h: 30 },
      { kind: "arcgis/my-location", name: "My location", icon: "mylocation", w: 18, h: 12 },
      { kind: "arcgis/coordinate-conversion", name: "Coordinate conversion", icon: "convert", w: 26, h: 50 },
      { kind: "common/add-data", name: "Add data", icon: "adddata", w: 24, h: 50 },
      { kind: "arcgis/directions", name: "Directions", icon: "directions", w: 26, h: 60 },
      { kind: "common/edit", name: "Edit", icon: "edit", w: 26, h: 60 },
      { kind: "arcgis/elevation-profile", name: "Elevation profile", icon: "profile", w: 30, h: 50 },
      { kind: "arcgis/analysis", name: "Analysis", icon: "analysis", w: 28, h: 60 },
      { kind: "common/search", name: "Search", icon: "search", w: 25, h: 8 },
      { kind: "common/select", name: "Select", icon: "select", w: 22, h: 22 },
      // The three that work on a 3D scene only (step 95): offered with the map's, and each says so over a web map.
      { kind: "arcgis/3d-toolbox", name: "3D toolbox", icon: "tools3d", w: 26, h: 40 },
      { kind: "arcgis/fly-controller", name: "Fly controller", icon: "fly", w: 30, h: 10 },
      { kind: "arcgis/building-explorer", name: "Building explorer", icon: "building", w: 24, h: 45 },
      // The two that work on the map's image layers (step 97), on a web map or a scene.
      { kind: "arcgis/processing-templates", name: "Processing templates", icon: "templates", w: 24, h: 40 },
      { kind: "arcgis/image-collection-explorer", name: "Image collection explorer", icon: "imagecoll", w: 28, h: 60 },
    ] },
    { group: "Data", items: [
      { kind: "common/table", name: "Table", icon: "table", w: 60, h: 35 },
      { kind: "common/list", name: "List", icon: "list", w: 25, h: 45 },
      { kind: "common/chart", name: "Chart", icon: "chart", w: 35, h: 40 },
      { kind: "common/filter", name: "Filter", icon: "filter", w: 22, h: 20 },
      { kind: "arcgis/feature-info", name: "Feature info", icon: "info", w: 25, h: 40 },
      { kind: "arcgis/query", name: "Query", icon: "query", w: 26, h: 55 },
      { kind: "common/timeline", name: "Timeline", icon: "timeline", w: 50, h: 18 },
      { kind: "common/date-filter", name: "Date filter", icon: "datefilter", w: 26, h: 22 },
      { kind: "survey123", name: "Survey123", icon: "survey", w: 30, h: 70 },
      { kind: "common/feature-report", name: "Feature report", icon: "report", w: 26, h: 55 },
    ] },
  ];
  const OFFERED = new Map(OFFER.flatMap(g => g.items).map(i => [i.kind, i]));
  /**
   * Widgets that draw an edge of their own on the canvas; every other shows one while designing. It was a list of the
   * edged ones until the owner pointed at a Map layers with no edge at all (2026-12-21): most widgets draw none.
   */
  const OWN_EDGE = new Set(["arcgis/arcgis-map"]);
  const FOLLOWS_MAP = new Set(["arcgis/legend", "arcgis/map-layers", "arcgis/bookmark", "common/search", "common/select", "arcgis/basemap-gallery", "arcgis/coordinates", "arcgis/measurement", "common/print", "arcgis/draw", "arcgis/near-me", "arcgis/swipe", "arcgis/my-location", "arcgis/coordinate-conversion", "arcgis/directions", "common/edit", "arcgis/elevation-profile", "common/timeline", "arcgis/analysis", "arcgis/3d-toolbox", "arcgis/fly-controller", "arcgis/building-explorer", "arcgis/processing-templates", "arcgis/image-collection-explorer"]);
  const READS_LAYER = new Set(["common/table", "common/list", "common/chart", "arcgis/feature-info"]);

  /** The web scene data source of the map a widget follows (step 95), or null where it follows none or a web map. */
  function sceneSourceOf(w) {
    const map = raw().widgets[(Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0]];
    const uses = map && Array.isArray(map.useDataSources) ? map.useDataSources : [];
    const found = uses.map(u => u && (u.dataSourceId || u.mainDataSourceId)).find(id => id && raw().dataSources && raw().dataSources[id] && raw().dataSources[id].type === "WEB_SCENE");
    return found || null;
  }

  /** A new widget's configuration, Studio's own minimal one in the format's shape (format §5.1). */
  function freshConfig(kind) {
    switch (kind) {
      case "common/text": return { text: `<p>${h(authored("Text"))}</p>`, style: { verticalAlign: "start", wrap: true } };
      case "common/image": return { functionConfig: { imageParam: {}, altText: "", toolTip: "", linkParam: {}, scale: FORMAT.fit, imageFillMode: "FILL" }, styleConfig: {} };
      case "common/button": return { functionConfig: { text: authored("Button"), linkParam: {} }, styleConfig: {} };
      case "common/divider": return { direction: FORMAT.across, strokeStyle: { type: FORMAT.line, color: "var(--dark-200)", size: "1px" },
        pointStart: { pointStyle: "None", pointSize: 2 }, pointEnd: { pointStyle: "None", pointSize: 2 }, themeStyle: { quickStyleType: "None" } };
      // Where the Embed widget keeps its address was not observed (format §5.1): `staticUrl` is INFERRED (ADR-361 (h)).
      case "common/embed": return { embedType: "url", staticUrl: "" };
      case "arcgis/arcgis-map": return { toolConfig: { canZoom: true, canHome: true, canSearch: false, canNavigation: true, canBaseMap: false }, isUseCustomMapState: false };
      case "arcgis/legend": return {};
      // The organisation's gallery, as Portal's new widget starts (format §5.10); a custom list is kept but not drawn.
      case "arcgis/basemap-gallery": return { basemapsType: "ORGANIZATION", customBasemaps: [] };
      // No system listed: latitude and longitude (INFERRED (w)); Portal's lists carry a WKT Studio does not write.
      case "arcgis/coordinates": return {};
      case "arcgis/measurement": return { enableDistance: true, defaultDistanceUnit: "metric", enableArea: true, defaultAreaUnit: "metric", arrangement: "CLASSIC" };
      // The formats and layouts this server prints; no print service is named, as it is always this server's (INFERRED (bb)).
      case "common/print": return { formatList: [...X.PRINT_FORMATS], defaultFormat: "pdf", commonSetting: { layoutOptions: { titleText: "" }, exportOptions: { dpi: 96 } } };
      // The shapes Studio draws, kept on after each drawing, lengths and areas not said: the survey's common case (format §5.16).
      // The five shapes and text, as 978 of the survey's 2,156 widgets list them (§5.35 step 13).
      case "arcgis/draw": return { drawMode: "continuous", arrangement: X.DRAW_ARRANGE.panel, drawingTools: [...X.DRAW_FIRST, "text"], measurementsInfo: { enableMeasurements: false } };
      // Its search is per map, keyed by the map's data source, and written when a layer is chosen (format §5.17).
      // No tool yet: the author adds this server's, each kept with its task's description (format §5.32).
      case "arcgis/analysis": return { toolList: [] };
      // The five tools, as a list across, none open; both ways of flying at the default speed; the explorer zoomed to
      // its building and not filtering the data: the corpus's common case (step 95).
      case "arcgis/3d-toolbox": return { tools: X.TOOLBOX_TOOLS.map(id => ({ id, enable: true, activedOnLoad: false, config: {} })), arrangement: { style: "list", direction: "horizontal" } };
      case "arcgis/fly-controller": return { itemsList: [{ uuid: "0", name: "ROTATE", isInUse: true, direction: "CCW", defaultSpeed: "default", targetMode: "MAPCENTER", rotationPauseTime: "0" },
        { uuid: "1", name: "PATH", isInUse: true, direction: "FORWARD", style: "CURVED", defaultSpeed: "default" }, { uuid: "2", name: "ROUTE", isInUse: false, routes: [] }], layout: "HORIZONTAL" };
      case "arcgis/building-explorer": return { mapSettings: {}, general: { applyFilterOnDs: false, zoomToLayer: true } };
      // The corpus's: two of its three explorers filter to the view and add to the map, all three have list settings,
      // one has the image type filter (step 97). Processing Templates has nothing to set.
      case "arcgis/image-collection-explorer": return { enableAttributeFilter: true, enableSpatialFilter: true, enableImageTypeFilter: false, enableSort: true,
        enableListSettings: true, enableViewImageDetails: true, enableZoomTo: true, enableAddToMap: true, maxImageItemCountPerPage: 60 };
      case "arcgis/near-me": return { configInfo: {}, generalSettings: { noResultsFoundText: "", promptTextMessage: "", keepResultsWhenClosed: true } };
      // One map, divided down the middle and on when the page opens: the survey's common case (format §5.18).
      case "arcgis/swipe": return { swipeMode: "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP", swipeStyle: "SIMPLE_HORIZONTAL", swipeMapViewList: {},
        styleConfig: { defaultActivation: true, sliderPosition: { distance: 50, unit: "%" } } };
      // Follows the reader, at 1:10,000, with how sure the browser is shown (format §5.19).
      case "arcgis/my-location": return { watchLocation: true, zoomScale: 10000, defaultActivation: false,
        highlightInfo: { showCompassOrientation: true, showLocationAccuracy: true, symbolColor: "#007AC2" } };
      // The notations the survey shows on, in its order, at its common scale; address is not one (format §5.20).
      case "arcgis/coordinate-conversion": return { generalSettings: { zoomScale: 50000 }, inputSettings: { defaultCoordinate: "dd" },
        outputSettings: ["dd", "ddm", "dms", "utm", "mgrs", "usng", "xy"].map(name => ({ name, label: X.CONVERSION_DEFAULT_LABELS[name] || name.toUpperCase(), enabled: ["dd", "dms", "utm", "mgrs"].includes(name), isCustom: false })) };
      // Search, address and file, over the four scopes of this portal; Living Atlas is kept off, as it is not this
      // server's (format §5.21).
      case "common/add-data": return { itemCategoriesInfo: [["MY_CONTENT", true], ["MY_GROUP", true], ["MY_ORGANIZATION", true], ["PUBLIC", true], ["LIVING_ATLAS", false]]
        .map(([type, enabled]) => ({ id: type, type, enabled, customLabel: "" })), placeholderText: "" };
      // No route utility: the page uses this organisation's route service (format §5.22, INFERRED (ii)).
      // Drawn on a map, as all six of the survey's are; its layers are added in its settings (format §5.23).
      // Its ground and units live under the map's data source, written when the map is chosen (format §5.24).
      case "arcgis/elevation-profile": return { configInfo: {}, generalSettings: { allowExport: true, buttonStyle: "ICONTEXT", isDrawToolActive: false,
        isSelectToolActive: false, keepResultsWhenClosed: true, showAxisTitles: true, showGridAxis: true, showLegend: true }, useMapWidget: true };
      case "common/edit": return { editMode: "GEOMETRY", layersConfig: [], description: "", noDataMessage: "" };
      // A new response, the five parts every surveyed widget may hide hidden and the form page's offer to keep the form
      // on the device, which inside an experience offers to keep the form and not the experience (UX review 48), and
      // `embeds` as all twenty write it (format §5.25, INFERRED (uu)); the form is chosen in its settings.
      case "survey123": return { surveyItemId: "", portalUrl: "", embeds: ["fullScreen", "onSubmitted"], hides: ["navbar", "header", "description", "footer", "theme", "offline"],
        mode: "new", fieldQuestionMapping: [], activeLinkData: false, selectedSurveyQuestionFields: [] };
      case "arcgis/directions": return { routeConfig: { presetStart: null, presetEnd: null }, searchConfig: { dataConfig: [] } };
      case "arcgis/map-layers": return { useMapWidget: true };
      case "arcgis/bookmark": return { displayFromWeb: true, bookmarks: [] };
      case "common/search": return { sourceType: FORMAT.mapCentric, maxSuggestions: 6, resultMaxNumber: 6, searchResultView: FORMAT.resultPanel, datasourceConfig: [] };
      case "common/table": return { layersConfig: [], arrangeType: "TABS" };
      // As the templates' Feature Info widgets start (format §5.12).
      case "arcgis/feature-info": return { title: true, fields: true, media: true, attachments: true, lastEditInfo: true, noDataMessage: "", styleType: "usePopupDefined" };
      case "common/list": return { maxItems: 100, itemsPerPage: 10, direction: "VERTICAL", pageStyle: "SCROLL", space: 10 };
      case "common/chart": return { template: "bar", tools: { cursorEnable: true } };
      // A card at rest with a light border, its pointed-at state off, as the templates' first style writes it (format §5.7).
      case "common/card": return JSON.parse('{"DEFAULT":{"enable":true,"backgroundStyle":{"border":{"type":"solid","color":"var(--light-400)","width":"1px"},'
        + '"background":{"color":"","fillType":"fit","image":{"url":""}}}},"HOVER":{"enable":false,"backgroundStyle":{"border":{"type":"solid",'
        + '"color":"var(--light-400)","width":"1px"},"boxShadow":{"offsetX":"0px","offsetY":"2px","blur":"8px","spread":"0px","color":"rgba(0,0,0,0.2)"},'
        + '"background":{"color":"","fillType":"fit","image":{"url":""}}}},"itemStyle":"STYLE0","direction":"Horizontal","isItemStyleConfirm":true,'
        + '"isOpenAdvabceSetting":false,"isInitialed":true,"transitionInfo":{"transition":{"type":"None","direction":"H"},"oneByOneEffect":null},"cardLayout":"Auto"}');
      // Share: a link, an email, a QR code; the social networks and the embed code off until the author turns them on
      // (format §5.8, INFERRED (u)).
      case "common/share": {
        const on = new Set(["sharelink", "email", "qrcode"]);
        const items = () => X.SHARE_ITEMS.map(id => ({ id, enable: on.has(id) }));
        return { uiMode: "INLINE", popup: { icon: "", items: items(), tooltip: "" },
          inline: { items: items(), design: { direction: "HORIZONTAL", hideLabel: false, btnRad: 0, btnColor: "", iconColor: "", size: "default", labelColor: "var(--dark)" } } };
      }
      // The Widget Controller's defaults as fifteen of eighteen write them: one panel open at a time (format §5.9).
      case "common/controller": return JSON.parse('{"behavior":{"onlyOpenOne":true,"openStarts":[],"displayType":"STACK","vertical":false,"size":{},"alignment":"start"},'
        + '"appearance":{"space":0,"advanced":false,"card":{"showLabel":false,"labelGrowth":10,"avatar":{"type":"primary","size":"default","shape":"circle"}}}}');
      // The Navigator's defaults as the templates write them (format §5.6); its section is set when it is added.
      case "common/navigator": return JSON.parse('{"data":{"type":"AUTO","section":"","views":[]},"display":{"advanced":false,"vertical":false,'
        + '"type":"nav","navStyle":"default","standard":{"scrollable":true,"textAlign":"center","gap":"0px","showText":true,"showIcon":false,"iconPosition":"start"}}}');
      // A menu across the page; the templates' only one was a drawer (format §5.5, INFERRED (p)).
      case "common/menu": return { type: "nav", vertical: false, menuStyle: "default", standard: { submenuMode: "dropdown" } };
      // The Select widget's defaults as the templates write them (format §5.4).
      case "common/select": return JSON.parse('{"useMap":true,"dataAttributeInfo":{"allowGenerated":false,"dataSourceItems":[]},"mapInfo":{},'
        + '"interactiveTools":{"tools":["rectangle"],"partiallyWithin":true},"spatialSelection":{"enable":false,"useDataSources":[],'
        + '"relationships":["Intersects"],"buffer":{"enable":false,"distance":0,"unit":"Meters"}}}');
      // The Filter widget's defaults as the templates write them (format §5.3); its filters are added in its settings.
      case "common/filter": return JSON.parse('{"logicalOperator":"AND","filterItems":[],"arrangeType":"BLOCK","triggerType":"TOGGLE",'
        + '"omitInternalStyle":false,"resetAll":false,"turnOffAll":false,"groupByLayer":false,"custom":false}');
      // No query yet, each written in its settings; pages of results, as 70 of the survey's 104 widgets (format §5.14).
      case "arcgis/query": return { queryItems: [], arrangeType: "BLOCK", resultPagingStyle: "MultiPage" };
      // The layout widgets' settings as the public survey writes them most (format §4, §4.2, §4.3).
      case "layout/fixed": case "layout/grid": return {};
      case "layout/row": return { space: 10, style: { padding: { number: [0, 0, 0, 0], unit: "px" } } };
      case "layout/column": return { space: 10, style: { padding: { number: [0, 0, 0, 0], unit: "px" }, justifyContent: "flex-start", alignItems: "stretch" } };
      case "layout/flowrow": return { space: 10, style: { padding: { number: [10], unit: "px" }, justifyContent: "flex-start", alignItems: "stretch" } };
      case "layout/accordion": return { gap: 4, padding: { number: [0], unit: "px" }, header: { showWidgetIcon: true }, panel: {}, singleMode: false, showToggleAll: false, useQuickStyle: 1, expandedItems: [] };
      // The first pane folds, 300 px wide, with a line and a button to fold it (format §5, the survey's common case
      // folds the second; the first is chosen here so a new sidebar reads as a side panel beside the page, INFERRED (aaa)).
      case "layout/sidebar": return { direction: "HORIZONTAL", collapseSide: "FIRST", overlay: false, size: "300px",
        divider: { visible: true, lineStyle: { type: "solid", color: "var(--light-500)", width: "1px" } }, resizable: true,
        toggleBtn: { visible: true, icon: "LEFT", offsetX: 0, offsetY: 0, position: "CENTER", iconSize: 14, width: 15, height: 60 }, defaultState: 1 };
      // As the public survey's widgets write them (format §5.26–5.27).
      case "common/login": return { functionConfig: { quickStyleMode: "DEFAULT" } };
      case "common/language-switcher": return { type: "dropdown", useIcon: true };
      case "common/theme-mode": return {};
      // The web map's own time settings, as 57 of the survey's 107 timelines take them (format §5.28).
      case "common/feature-report": return { surveyItemId: "", reportTemplateIds: [], reportName: "", inputFeatureTemplate: "", hides: ["saveToAGSAccount", "showCredits"] };
      case "common/date-filter": return { addSourceByData: true, filterStyle: "INPUT", selectionMode: "SINGLE", autoApply: true, defaultDay: null, layerConfigList: [] };
      case "common/timeline": return { dataSourceType: "WEB_MAP", honorTimeSettings: true, timeStyle: "CLASSIC", enablePlayControl: true,
        autoPlay: false, LoopContinuously: false, timeSettings: null };
      default: return {};
    }
  }

  // ------------------------------------------------------------------------------------------- reading the page

  const raw = () => S.raw;
  const pageLayoutId = () => {
    if (S.screen) { const part = screenPart(); return part ? X.layoutFor(part.layout, size(), "LARGE") : null; }
    if (S.held) return raw().widgets[S.held.widget] ? X.widgetLayout(raw().widgets[S.held.widget], S.held.slot, S.held.size || "LARGE", "LARGE") : null;
    if (S.band) return isObject(raw()[S.band]) ? X.layoutFor(raw()[S.band].layout, "LARGE", "LARGE") : null;
    const v = S.view && isObject(raw().views) ? raw().views[S.view.view] : null;
    if (v) return X.layoutFor(v.layout, size(), "LARGE");
    const d = S.window && isObject(raw().dialogs) ? raw().dialogs[S.window] : null;
    if (d) return X.layoutFor(d.layout, size(), "LARGE");
    const p = raw().pages[S.page];
    return p ? X.layoutFor(p.layout, size(), "LARGE") : null;
  };
  const size = () => S.editSize || "LARGE";
  /** The size a container's contents are edited at: the one its page was shown at when it was opened (step 17). */
  const heldSize = () => (S.held && S.held.size) || "LARGE";
  /** Whether a container's contents at that size follow a larger layout rather than having their own. */
  const heldFollowing = () => {
    const w = S.held && raw().widgets[S.held.widget];
    return !!w && heldSize() !== "LARGE" && !(isObject(w.layouts) && isObject(w.layouts[S.held.slot]) && w.layouts[S.held.slot][heldSize()]);
  };
  /** The `{ LARGE, MEDIUM, SMALL }` map of what is being edited, and the size it is edited at (steps 19, 21). */
  const sizesHere = () => {
    if (S.held) { const w = raw().widgets[S.held.widget]; return isObject(w) && isObject(w.layouts) ? w.layouts[S.held.slot] : null; }
    if (S.window) { const d = isObject(raw().dialogs) ? raw().dialogs[S.window] : null; return isObject(d) ? d.layout : null; }
    if (S.view) { const v = isObject(raw().views) ? raw().views[S.view.view] : null; return isObject(v) ? v.layout : null; }
    if (S.screen) { const part = screenPart(); return part ? part.layout : null; }
    const p = raw().pages[S.page];
    return isObject(p) ? p.layout : null;
  };
  const sizeHere = () => (S.held ? heldSize() : size());
  /** Whether the page being edited follows a larger size's layout at the size shown, rather than having its own. */
  const following = () => {
    if (S.held) return heldFollowing();
    // A window at a medium or phone size follows the larger layout until it has its own (ADR-361 §5.35 step 19).
    if (S.window) return X.dialogLayoutFollows(isObject(raw().dialogs) ? raw().dialogs[S.window] : null, size());
    if (S.view) return X.viewLayoutFollows(isObject(raw().views) ? raw().views[S.view.view] : null, size());
    if (S.band || S.screen || size() === "LARGE") return false;
    const p = raw().pages[S.page];
    return !(p && isObject(p.layout) && p.layout[size()]);
  };
  /**
   * Whether a widget can be removed at the size being edited alone: the page has a layout of its own there, the widget
   * is in it, and another layout keeps it (ADR-361 §5.35 step 16).
   */
  const hereOnly = id => {
    if (!id || following() || S.band || S.view || S.screen || (S.held ? heldSize() : size()) === "LARGE") return false;
    const here = pageLayoutId();
    const holds = l => X.elements(l).some(el => el.widgetId === id || el.sectionId === id);
    return !!here && holds(raw().layouts[here]) && Object.entries(raw().layouts).some(([k, l]) => k !== here && holds(l));
  };
  /** Remove, or, where the size has a layout of its own, Remove at this size and Remove at every size. */
  const removeButtons = id => hereOnly(id)
    ? `<button type="button" id="xbRemoveHere" class="danger">${h(t("Remove at this size"))}</button><button type="button" id="xbRemove" class="danger">${h(t("Remove at every size"))}</button>`
    : `<button type="button" id="xbRemove" class="danger">${h(t("Remove"))}</button>`;
  const widgetsOfKind = kind => Object.values(raw().widgets).filter(w => isObject(w) && X.kindOf(w.uri) === kind);
  const labelOf = w => (w && typeof w.label === "string" && w.label) || (isSection(w) ? authored("Section") : X.kindName(X.kindOf(w && w.uri)));
  /** A section: chosen, moved and removed on the page as a widget is, though it is not one (format §3.2). */
  const isSection = w => isObject(w) && !w.uri && Array.isArray(w.views);
  const sectionOf = id => (isObject(raw().sections) && isObject(raw().sections[id]) ? raw().sections[id] : null);
  /** What a shield or the outline names: a widget, or a section. */
  const itemOf = id => raw().widgets[id] || sectionOf(id);
  const viewLabel = (sid, vid) => {
    const v = isObject(raw().views) ? raw().views[vid] : null;
    const at = (sectionOf(sid) || { views: [] }).views.indexOf(vid);
    return (v && typeof v.label === "string" && v.label) || t("View {0}", at + 1);
  };

  /** The chosen empty place, while it is still empty and drawn: { layoutId, layout, key, el }, or null. */
  function spotAt() {
    if (!spot || chosen) return null;
    const layout = raw().layouts[spot.layoutId];
    const el = isObject(layout) && isObject(layout.content) ? layout.content[spot.key] : null;
    if (!isObject(el) || el.widgetId || el.sectionId || (el.type && el.type !== "WIDGET")) return null;
    if (!$("xbApp").querySelector(`[data-layout="${CSS.escape(spot.layoutId)}"] > .xbPlaceCell[data-key="${CSS.escape(spot.key)}"]`)) return null;
    return { layoutId: spot.layoutId, layout, key: spot.key, el };
  }

  /** Where a widget sits: the layout and the element's key, or null. */
  function placeOf(id) {
    const own = pageLayoutId();
    const ids = Object.keys(raw().layouts);
    for (const layoutId of own ? [own, ...ids.filter(k => k !== own)] : ids) {
      const layout = raw().layouts[layoutId];
      if (!isObject(layout) || !isObject(layout.content)) continue;
      for (const [key, el] of Object.entries(layout.content)) if (isObject(el) && (el.widgetId === id || el.sectionId === id)) return { layoutId, layout, key, el };
    }
    return null;
  }

  // ------------------------------------------------------------------------------------------- changes

  function snapshot() {
    undos.push(JSON.stringify({ raw: raw(), chosen }));
    if (undos.length > 50) undos.shift();
    $("xbUndo").disabled = false;
  }

  function changed(sentence, redraw = true) {
    dirty = true;
    $("xbSave").disabled = false;
    if (sentence) tell(sentence);
    if (redraw) page.render();
  }

  let refusedFor;
  function tell(sentence, bad = false) {
    const p = $("xbBarSays");
    p.textContent = t(sentence);
    p.classList.toggle("bad", !!bad);
    refusedFor = bad ? chosen : undefined;
  }

  function undo() {
    const last = undos.pop();
    if (!last) return;
    const was = JSON.parse(last);
    S.raw = was.raw;
    // The widget chosen before the change is chosen again — a removed one comes back chosen — and has the focus.
    chosen = was.chosen && raw().widgets[was.chosen] ? was.chosen : null;
    $("xbUndo").disabled = !undos.length;
    changed("The last change was undone. Not saved yet.");
    drawSettings();
    if (chosen) focusShield(chosen); else $("xbUndo").focus();
  }

  /** Where a FIXED element is, in whole percent, for the sentence that says it moved and for the fields. */
  function placed(el) {
    const pct = v => { const m = /^(-?[\d.]+)%$/.exec(String(v ?? "")); return m ? Math.round(Number(m[1])) : null; };
    const b = el && isObject(el.bbox) ? el.bbox : {};
    return { l: pct(b.left), t: pct(b.top), w: pct(b.width), h: pct(b.height) };
  }

  /** The sentence after a move or a resize: where it is now, so that each press says something new. */
  function movedSay(id, resized) {
    const at = placeOf(id);
    const p = placed(at && at.el);
    const name = labelOf(itemOf(id));
    return resized ? `“${name}” resized: ${p.w}% wide, ${p.h}% high. Not saved yet.` : `“${name}” moved: ${p.l}% across, ${p.t}% down. Not saved yet.`;
  }

  const sameBox = (a, b) => ["l", "t", "w", "h"].every(k => Math.abs(a[k] - b[k]) < 0.01);

  const isFixed = at => !!at && (!at.layout.type || at.layout.type === "FIXED");

  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

  /** A FIXED element's place in percent, read back from what the page drew (the drawn cell is the truth after autoProps). */
  function rectOf(cell) {
    const host = cell.parentElement.getBoundingClientRect();
    const r = cell.getBoundingClientRect();
    return { l: ((r.left - host.left) / host.width) * 100, t: ((r.top - host.top) / host.height) * 100,
      w: (r.width / host.width) * 100, h: (r.height / host.height) * 100 };
  }

  /** A new widget on the page: at `at` (percent of the page layout) or a little below the last one added. */
  function addWidget(kind, at = null) {
    const offered = OFFERED.get(kind);
    // In a header or a footer a widget fills most of its height: the page's offer there is a sliver (step 4 ux review 1).
    const offer = offered && S.band ? { ...offered, h: 80 } : offered;
    const layoutId = pageLayoutId();
    const layout = layoutId && raw().layouts[layoutId];
    if (offer && !layout && !S.window && !S.view && !S.screen && !S.held && !S.band && !X.isDrawnPage(X.read(raw()), S.page)) {
      // A folder or a link has nowhere to put a widget (ADR-361 §5.35 step 41): said, rather than nothing happening.
      tell(t("A folder or a link has no page to put a widget on. Choose a page first."), true);
      return;
    }
    if (!offer || !layout) return;
    snapshot();
    if (kind === "placeholder") {
      let key;
      if (layout.type && layout.type !== "FIXED") key = X.placeIn(layout, { type: "WIDGET" });
      else {
        layout.content = isObject(layout.content) ? layout.content : {};
        layout.order = Array.isArray(layout.order) ? layout.order : [];
        key = X.nextKey(layout);
        const el = { type: "WIDGET" };
        const where = at ? { l: at.x - offer.w / 2, t: at.y - offer.h / 2 } : X.freeSpot(layout, offer.w, offer.h);
        X.placeAt(el, { l: clamp(where.l, 0, 100 - offer.w), t: clamp(where.t, 0, 100 - offer.h), w: offer.w, h: offer.h });
        layout.content[key] = el;
        layout.order.push(key);
      }
      chosen = null;
      spot = { layoutId, key: String(key) };
      changed("An empty place was added. Choose a widget in Insert to put in it. Not saved yet.");
      drawSettings();
      focusPlace();
      return;
    }
    const into = kind !== "section" ? spotAt() : null;
    if (kind === "section") {
      const spot = at ? { l: at.x - offer.w / 2, t: at.y - offer.h / 2 } : X.freeSpot(layout, offer.w, offer.h);
      const n = Object.keys(isObject(raw().sections) ? raw().sections : {}).length;
      const sid = X.addSection(raw(), layoutId, { l: clamp(spot.l, 0, 100 - offer.w), t: clamp(spot.t, 0, 100 - offer.h), w: offer.w, h: offer.h },
        n ? `${authored("Section")} ${n + 1}` : authored("Section"), `${authored("View")} 1`);
      chosen = sid;
      changed(`“${raw().sections[sid].label}” added, with one view. Not saved yet.`);
      drawSettings();
      focusShield(sid);
      return;
    }
    const id = X.nextId(raw().widgets, "widget");
    const same = widgetsOfKind(kind).length;
    const w = { id, uri: `widgets/${kind}/`, version: raw().exbVersion || "1.17.0", label: same ? `${authored(offer.name)} ${same + 1}` : authored(offer.name), config: freshConfig(kind) };
    if (FOLLOWS_MAP.has(kind)) { const map = widgetsOfKind("arcgis/arcgis-map")[0]; if (map) w.useMapWidgetIds = [map.id]; }
    // A card holds a layout of its own, empty, FIXED as every template's is (format §5.7).
    if (kind === "common/card") w.layouts = { DEFAULT: { LARGE: newLayout() } };
    if (kind === "common/controller") w.layouts = { controller: { LARGE: newLayout() } };
    if (X.LAYOUT_KINDS[kind]) w.layouts = X.newHeldLayouts(raw(), kind);
    // A navigator follows a section of the page it is added to, or else the experience's first (format §5.6).
    if (kind === "common/navigator") w.config.data.section = sectionsHere()[0] || Object.keys(isObject(raw().sections) ? raw().sections : {})[0] || "";
    raw().widgets[id] = w;
    // The chosen empty place takes it, where the place is and at its size (format §5.31).
    if (into) {
      into.el.type = "WIDGET";
      into.el.widgetId = id;
      delete into.el.isPending;
      spot = null;
      chosen = id;
      changed(`“${w.label}” put in the empty place. Not saved yet.`);
      drawSettings();
      focusShield(id);
      return;
    }
    // A grid, a flow row, an accordion, a row and a column place it as Experience Builder does (X.placeIn); a FIXED
    // layout where it was dropped, or in the first free spot.
    let crowded = false;
    if (layout.type && layout.type !== "FIXED") X.placeIn(layout, { type: "WIDGET", widgetId: id });
    else {
      layout.content = isObject(layout.content) ? layout.content : {};
      layout.order = Array.isArray(layout.order) ? layout.order : [];
      const key = X.nextKey(layout);
      const el = { type: "WIDGET", widgetId: id };
      const spot = at ? { l: at.x - offer.w / 2, t: at.y - offer.h / 2 } : X.freeSpot(layout, offer.w, offer.h);
      crowded = !!spot.overlaps;
      X.placeAt(el, { l: clamp(spot.l, 0, 100 - offer.w), t: clamp(spot.t, 0, 100 - offer.h), w: offer.w, h: offer.h });
      layout.content[key] = el;
      layout.order.push(key);
    }
    chosen = id;
    changed(crowded ? `“${w.label}” added over other widgets, as the page has no free place. Move it or make room. Not saved yet.` : `“${w.label}” added. Not saved yet.`);
    drawSettings();
    focusShield(id);
  }

  /** A widget gone, with the layouts it held and the widgets in them (they had nowhere else to be). */
  function drop(wid) {
    const x = raw().widgets[wid];
    if (!x) return;
    for (const slot of Object.values(isObject(x.layouts) ? x.layouts : {})) for (const lid of Object.values(isObject(slot) ? slot : {})) dropLayout(lid);
    delete raw().widgets[wid];
  }

  /** A layout gone, with the widgets in it. */
  function dropLayout(lid) {
    const l = raw().layouts[lid];
    if (l && isObject(l.content)) for (const el of Object.values(l.content)) if (el && el.widgetId) drop(el.widgetId);
    delete raw().layouts[lid];
  }

  /** A new empty FIXED layout; its id. */
  function newLayout() {
    const id = X.nextId(raw().layouts, "layout");
    raw().layouts[id] = { type: "FIXED", content: {}, order: [] };
    return id;
  }

  /** The slots a widget holds a layout in, each with what its settings call it (format §5.1, §5.7). */
  function heldSlots(w) {
    const kind = X.kindOf(w && w.uri);
    const has = slot => isObject(w.layouts) && isObject(w.layouts[slot]) && X.widgetLayout(w, slot, "LARGE", "LARGE");
    if (kind === "common/card") return [["DEFAULT", "Edit what it shows"], ...(has("HOVER") && w.config.HOVER && w.config.HOVER.enable ? [["HOVER", "Edit what it shows when pointed at"]] : [])];
    if (kind === "layout/sidebar") return [["FIRST", "Edit the first pane"], ["SECOND", "Edit the second pane"]].filter(([s]) => has(s));
    if (kind === "common/controller") return has("controller") ? [["controller", "Edit the widgets it opens"]] : [];
    if (["layout/fixed", "layout/row", "layout/column", "layout/grid", "layout/flowrow", "layout/accordion"].includes(kind)) return has("DEFAULT") ? [["DEFAULT", "Edit what is in it"]] : [];
    return [];
  }

  /**
   * Edits what a widget holds — a card's faces, a sidebar's panes, a row or a column — alone on the canvas, at the size
   * the widget has on the page, as a window is edited (ADR-361 §5.16). Back to the page from its settings.
   */
  function editHeld(id, slot) {
    const w = raw().widgets[id];
    if (!w || !X.widgetLayout(w, slot, "LARGE", "LARGE")) return;
    const drawn = $("xbApp").querySelector(`.xbWidget[data-widget="${CSS.escape(id)}"]`);
    const r = drawn ? drawn.getBoundingClientRect() : null;
    const px = (n, lo, fallback) => (r && n >= lo ? `${Math.round(n)}px` : fallback);
    S.band = null;
    // Opened at a medium or phone size, it is edited at that size: its own layout there, or the one it follows
    // (ADR-361 §5.35 step 17); a controller's list too (step 20).
    const at = size();
    S.held = X.kindOf(w.uri) === "common/controller" ? { widget: id, slot, width: "320px", height: "auto", size: at, from: size() }
      : { widget: id, slot, width: px(r && r.width, 120, "600px"), height: px(r && r.height, 80, "400px"), size: at, from: size() };
    S.window = null;
    S.view = null;
    S.screen = null;
    S.editSize = at;
    chosen = null;
    page.render();
    drawSettings();
    tell(at === "SMALL" ? t(heldFollowing() ? "Editing what is in “{0}” on phones, which follow the larger layout. To place widgets differently, give this size its own layout in the settings." : "Editing what is in “{0}” on phones.", labelOf(w))
      : at === "MEDIUM" ? t(heldFollowing() ? "Editing what is in “{0}” on medium screens, which follow the large layout. To place widgets differently, give this size its own layout in the settings." : "Editing what is in “{0}” on medium screens.", labelOf(w))
      : slot === "HOVER" ? `Editing what “${labelOf(w)}” shows when pointed at.` : `Editing what is in “${labelOf(w)}”.`);
    if (heldFollowing()) requestAnimationFrame(() => $("xbTgHeldOwn")?.focus());
    else focusSettings();
  }

  function leaveHeld() {
    const id = S.held && S.held.widget;
    // Back at the size it was opened from.
    if (S.held && S.held.from) S.editSize = S.held.from;
    S.held = null;
    S.band = null;
    chosen = id && raw().widgets[id] ? id : null;
    page.render();
    drawSettings();
    const pname = D.stripTags((raw().pages[S.page] || {}).label || "") || S.page;
    tell(size() === "SMALL" ? t("Editing the page “{0}” on phones.", pname) : size() === "MEDIUM" ? t("Editing the page “{0}” on medium screens.", pname)
      : `Editing the page “${pname}”.`);
    if (chosen) focusShield(chosen);
  }

  /** A controller's widgets in their order, each with buttons that move it (third ux review). */
  function ctlOrder(w) {
    const ids = X.controllerWidgets(X.read(raw()), w, heldSize());
    if (!ids.length) return "";
    // At a size whose list follows a larger one, the order is the larger one's: it is not changed from here (ux review
    // 12, 20-1), and the buttons say why.
    const held = S.held && S.held.widget === w.id;
    const follows = held && heldFollowing();
    const off = follows ? [' aria-disabled="true"', ' aria-describedby="xbCtlOrderWhy"'].join("") : "";
    return `<p class="xbHint" id="xbCtlOrderHead">${h(t("It opens, in this order:"))}</p><ol class="xbCtlOrder" aria-labelledby="xbCtlOrderHead">`
      + ids.map((id, i) => {
        const name = labelOf(raw().widgets[id]);
        return `<li><span translate="no">${h(name)}</span>`
          + `<button type="button" data-ctl-move="${h(id)}" data-step="-1" aria-label="${h(t("Move {0} up", name))}"${i === 0 ? " disabled" : off}>↑</button>`
          + `<button type="button" data-ctl-move="${h(id)}" data-step="1" aria-label="${h(t("Move {0} down", name))}"${i === ids.length - 1 ? " disabled" : off}>↓</button></li>`;
      }).join("") + "</ol>"
      + (follows ? `<p class="xbHint" id="xbCtlOrderWhy">${h(t("This size follows the larger list. Give this size its own layout to set its order here."))}</p>` : "");
  }

  function wireCtlOrder(w) {
    if (!w) return;
    for (const b of $("xbSettings").querySelectorAll("[data-ctl-move]")) b.addEventListener("click", () => {
      if (b.getAttribute("aria-disabled") === "true") { tell(t("This size follows the larger list. Give this size its own layout to set its order here.")); return; }
      moveInController(w, b.dataset.ctlMove, Number(b.dataset.step));
    });
  }

  /**
   * Moves a widget one place in its controller's list: the list of the size it is moved at, which the sizes that follow
   * it share; a size with a list of its own keeps its order (step 20, INFERRED (llll): a phone's own order is the
   * author's to set apart; round 13 found a move at the large size replayed in the phone's own list).
   */
  function moveInController(w, id, step) {
    const ids = X.controllerWidgets(X.read(raw()), w, heldSize());
    const i = ids.indexOf(id);
    if (i < 0 || i + step < 0 || i + step >= ids.length) return;
    snapshot();
    const lists = isObject(w.layouts) && isObject(w.layouts.controller) ? w.layouts.controller : {};
    const own = heldSize() !== "LARGE" && lists[heldSize()];
    const large = lists.LARGE || Object.values(lists)[0];
    const others = !own && Object.entries(lists).some(([size, lid]) => size !== "LARGE" && lid && lid !== large);
    for (const lid of own ? [own] : large ? [large] : []) {
      const L = raw().layouts[lid];
      if (!isObject(L) || !isObject(L.content)) continue;
      const keys = X.elements(L).map(e => e.key);
      const k = keys.findIndex(key => L.content[key] && L.content[key].widgetId === id);
      if (k < 0 || k + step < 0 || k + step >= keys.length) continue;
      [keys[k], keys[k + step]] = [keys[k + step], keys[k]];
      L.order = keys;
    }
    const name = labelOf(raw().widgets[id]);
    changed("");
    tell(!own ? (others ? t(step < 0 ? "Moved “{0}” up. A size with its own order keeps it." : "Moved “{0}” down. A size with its own order keeps it.", name)
        : t(step < 0 ? "Moved “{0}” up." : "Moved “{0}” down.", name))
      : heldSize() === "SMALL" ? t(step < 0 ? "Moved “{0}” up on phones." : "Moved “{0}” down on phones.", name)
      : t(step < 0 ? "Moved “{0}” up on medium screens." : "Moved “{0}” down on medium screens.", name));
    drawSettings();
    const sel = `[data-ctl-move="${CSS.escape(id)}"]`;
    ($("xbSettings").querySelector(`${sel}[data-step="${step}"]:not(:disabled)`) || $("xbSettings").querySelector(`${sel}:not(:disabled)`))?.focus();
  }

  /** The sections a layout of the page being edited places, in its order. */
  function sectionsHere() {
    const lid = pageLayoutId();
    return lid ? X.elements(raw().layouts[lid]).map(el => el.sectionId).filter(s => s && sectionOf(s)) : [];
  }

  /** A section gone, with its views and what was in them. */
  function dropSection(sid) {
    const s = sectionOf(sid);
    if (!s) return;
    for (const vid of Array.isArray(s.views) ? s.views : []) {
      const v = isObject(raw().views) ? raw().views[vid] : null;
      for (const lid of Object.values(v && isObject(v.layout) ? v.layout : {})) dropLayout(lid);
      if (isObject(raw().views)) delete raw().views[vid];
    }
    delete raw().sections[sid];
  }

  /** What pointed at a removed widget lets go of it. */
  function tidy() {
    // A section no layout places any more goes, with its views; a section inside one of them goes on the next round.
    for (let left = X.unplacedSections(raw()); left.length; left = X.unplacedSections(raw())) for (const sid of left) dropSection(sid);
    // A message of a removed widget goes, and an action pointing at one (format §6).
    for (const [mid, m] of Object.entries(isObject(raw().messageConfigs) ? raw().messageConfigs : {})) {
      if (!isObject(m) || !raw().widgets[m.widgetId]) { delete raw().messageConfigs[mid]; continue; }
      if (Array.isArray(m.actions)) m.actions = m.actions.filter(a => !isObject(a) || raw().widgets[a.widgetId]);
      if (Array.isArray(m.actions) && !m.actions.length) delete raw().messageConfigs[mid];
    }
    // A data source a removed widget gave (a Query's results) goes with it.
    for (const [id, d] of Object.entries(isObject(raw().dataSources) ? raw().dataSources : {})) {
      if (isObject(d) && d.isOutputFromWidget && !Object.keys(raw().widgets).some(wid => id.startsWith(`${wid}_output_`))) delete raw().dataSources[id];
    }
    // A legend or layer list that followed a removed map follows nothing.
    for (const x of Object.values(raw().widgets)) if (Array.isArray(x.useMapWidgetIds)) x.useMapWidgetIds = x.useMapWidgetIds.filter(m => raw().widgets[m]);
  }

  function removeWidget(id) {
    const w = itemOf(id);
    const at = placeOf(id);
    if (!w) return;
    snapshot();
    // From every layout it is placed in: one a screen size (ADR-361 §5.14).
    for (const l of Object.values(raw().layouts)) {
      if (!isObject(l) || !isObject(l.content)) continue;
      for (const [k, el] of Object.entries(l.content)) if (isObject(el) && (el.widgetId === id || el.sectionId === id)) {
        // A grid keeps the place, empty, so its splits keep their shares (format §4.1).
        if (l.type === "GRID") { delete el.widgetId; delete el.sectionId; delete el.type; el.isPending = true; continue; }
        delete l.content[k];
        if (Array.isArray(l.order)) l.order = l.order.filter(x => x !== k);
      }
    }
    // A section goes with its views (tidy); a widget with the layouts it held.
    if (!isSection(w)) drop(id);
    tidy();
    chosen = null;
    const order = at && Array.isArray(at.layout.order) && at.layout.order.length ? at.layout.order : at && isObject(at.layout.content) ? Object.keys(at.layout.content) : [];
    const next = order.map(k => at.layout.content[k] && (at.layout.content[k].widgetId || at.layout.content[k].sectionId)).find(Boolean);
    changed(`“${labelOf(w)}” removed. Not saved yet.`);
    drawSettings();
    if (next) focusShield(next); else ($("xbTgBack") || $("xbInsert").querySelector("button"))?.focus();
  }

  /** A widget taken off the layout of the size being edited, kept at the others (ADR-361 §5.35 step 16). */
  function removeHere(id) {
    const w = itemOf(id);
    const lid = pageLayoutId();
    if (!w || !hereOnly(id)) return;
    snapshot();
    const layout = raw().layouts[lid];
    const order = Array.isArray(layout.order) && layout.order.length ? layout.order.slice() : Object.keys(layout.content || {});
    X.removeFromLayout(layout, id);
    chosen = null;
    changed(t((S.held ? heldSize() : size()) === "SMALL" ? "“{0}” removed from phones; the other sizes keep it. Not saved yet." : "“{0}” removed from medium screens; the other sizes keep it. Not saved yet.", labelOf(w)));
    drawSettings();
    const next = order.map(k => layout.content[k] && (layout.content[k].widgetId || layout.content[k].sectionId)).find(Boolean);
    if (next) focusShield(next); else $("xbInsert").querySelector("button")?.focus();
  }

  /** Front and back: a FIXED layout draws its elements in `order`, the last on top (format §4). */
  function restack(id, front) {
    const at = placeOf(id);
    if (!at) return;
    snapshot();
    const order = (Array.isArray(at.layout.order) ? at.layout.order : Object.keys(at.layout.content)).map(String).filter(k => k !== at.key);
    at.layout.order = front ? [...order, at.key] : [at.key, ...order];
    changed(front ? `“${labelOf(itemOf(id))}” brought to the front. Not saved yet.` : `“${labelOf(itemOf(id))}” sent to the back. Not saved yet.`);
    focusShield(id);
  }

  // ------------------------------------------------------------------------------------------- the chrome

  function open(p) {
    page = p;
    S = p.state;
    document.body.classList.add("xbDesigning");
    const bar = document.createElement("header");
    bar.id = "xbBar";
    bar.innerHTML = `
      <a id="xbSkip" href="#xbApp">${h(t("Skip to the page"))}</a>
      <a id="xbBack" href="/studio/item/${encodeURIComponent(page.itemId)}" aria-label="${h(t("Back to the item"))}">‹</a>
      <h1 id="xbName" translate="no">${h(S.item.title || "")}</h1>
      <span id="xbState"></span>
      <p id="xbBarSays" role="status" aria-live="polite"></p>
      <span class="fill"></span>
      <div id="xbSizes" role="group" aria-label="${h(t("Screen size"))}">
        <button type="button" data-size="LARGE" aria-pressed="true">${h(t("Large"))}</button>
        <button type="button" data-size="MEDIUM" aria-pressed="false">${h(t("Medium"))}</button>
        <button type="button" data-size="SMALL" aria-pressed="false">${h(t("Phone"))}</button>
      </div>
      <button type="button" id="xbUndo" disabled>Undo</button>
      <a id="xbPreview" href="/studio/experience.html?id=${encodeURIComponent(page.itemId)}&amp;draft=true" target="_blank" rel="noopener">Preview</a>
      <button type="button" id="xbSave">Save</button>
      <button type="button" id="xbPublish" class="primary">Publish</button>`;
    document.body.prepend(bar);

    const insert = document.createElement("aside");
    insert.id = "xbInsert";
    insert.setAttribute("aria-label", t("Insert widgets"));
    insert.innerHTML = `<h2>Insert</h2><p class="xbHint" id="xbInsertSays">Drag a widget onto the page, or choose it to add it.</p>`
      + OFFER.map(g => `<h3>${h(t(g.group))}</h3><div class="xbTiles">${g.items.map(i =>
        `<button type="button" class="xbTile" data-kind="${h(i.kind)}"><svg viewBox="0 0 24 24" aria-hidden="true">${ICON[i.icon]}</svg><span>${h(t(i.name))}</span></button>`).join("")}</div>`).join("")
      // The pages and windows, each edited here in turn (ADR-361 §5.13).
      + `<h3 id="xbPagesHead">Pages</h3><ul id="xbPages" class="xbTargets" aria-labelledby="xbPagesHead"></ul>`
      + `<div class="xbAddTargets"><button type="button" id="xbAddPage" class="xbAddTarget">${h(t("Add a page"))}</button>`
      + `<button type="button" id="xbAddFolder" class="xbAddTarget">${h(t("Add a folder"))}</button>`
      + `<button type="button" id="xbAddLink" class="xbAddTarget">${h(t("Add a link"))}</button></div>`
      + `<h3 id="xbWindowsHead">Pop-up windows</h3><ul id="xbWindows" class="xbTargets" aria-labelledby="xbWindowsHead"></ul>`
      + `<button type="button" id="xbAddWindow" class="xbAddTarget">${h(t("Add a window"))}</button>`
      // Every widget on the page, in drawing order: the way to one hidden under another (ux review, 2026-12-16).
      + `<h3 id="xbOutlineHead">On this page</h3><ul id="xbOutline" aria-labelledby="xbOutlineHead"></ul>`;
    // Before the page in the document, so the keyboard reaches Insert, then the page, then Settings, as they are seen.
    document.body.insertBefore(insert, $("xbApp"));
    insert.addEventListener("keydown", e => { if (e.key === "Escape" && spotAt() && leavePlace()) e.preventDefault(); });

    const settings = document.createElement("aside");
    settings.id = "xbSettings";
    settings.setAttribute("aria-label", t("Widget settings"));
    document.body.appendChild(settings);
    // Where the chosen widget is, as ArcGIS's builder shows it under its canvas (owner decision 2026-12-21).
    const path = document.createElement("nav");
    path.id = "xbPath";
    path.setAttribute("aria-label", t("Where you are"));
    path.innerHTML = "<ol></ol>";
    document.body.insertBefore(path, settings);
    path.addEventListener("click", e => {
      const b = e.target.closest("[data-crumb]");
      if (b && crumbActs[Number(b.dataset.crumb)]) crumbActs[Number(b.dataset.crumb)]();
    });

    $("xbSizes").addEventListener("click", e => { const b = e.target.closest("[data-size]"); if (b) editSize(b.dataset.size); });
    $("xbUndo").addEventListener("click", undo);
    watchInner();
    $("xbSkip").addEventListener("click", e => {
      e.preventDefault();
      const first = (chosen && $(`xbShield-${chosen}`)) || $("xbApp").querySelector(".xbShield, .xbBandShield");
      if (first) first.focus(); else { $("xbApp").tabIndex = -1; $("xbApp").focus(); }
    });
    $("xbSave").addEventListener("click", () => save());
    // Preview opens what is saved. With changes not saved yet it saves them first, as Experience Builder keeps its
    // draft saved as it goes: the owner pressed Preview on 2026-12-21 and was shown an empty experience. The tab is
    // opened within the click, so no pop-up blocker stops it, and is sent to the preview once the draft is saved.
    $("xbPreview").addEventListener("click", async e => {
      if (!dirty) return;
      e.preventDefault();
      const href = $("xbPreview").href;
      const win = window.open("about:blank", "_blank");
      if (await save(true)) {
        tell("Saved as a draft, and opened in Preview.");
        if (win) { try { win.opener = null; } catch { /* already its own */ } win.location.href = href; }
        else window.open(href, "_blank", "noopener");
      } else if (win) win.close();
    });
    $("xbPublish").addEventListener("click", publish);
    insert.addEventListener("pointerdown", startInsertDrag);
    insert.addEventListener("click", e => {
      const target = e.target.closest("[data-target-page], [data-target-window]");
      if (target) { editTarget(target.dataset.targetPage || null, target.dataset.targetWindow || null); return; }
      if (e.target.closest("#xbAddPage")) { addTarget("page"); return; }
      if (e.target.closest("#xbAddFolder")) { addTarget("folder"); return; }
      if (e.target.closest("#xbAddLink")) { addTarget("link"); return; }
      if (e.target.closest("#xbAddWindow")) { addTarget("window"); return; }
      const listed = e.target.closest("[data-outline]");
      if (listed) { choose(listed.dataset.outline); focusShield(listed.dataset.outline); return; }
      const tile = e.target.closest(".xbTile");
      if (tile && !insertDragged) addWidget(tile.dataset.kind);
      insertDragged = false;
    });
    window.addEventListener("beforeunload", e => { if (dirty) { e.preventDefault(); e.returnValue = ""; } });
    document.addEventListener("keydown", e => {
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === "z" && !e.target.closest("input, textarea, select")) { e.preventDefault(); undo(); }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") { e.preventDefault(); save(); }
    });
    S.onRendered = decorate;
    sayState();
    drawSettings();
    // A first visit is told how the page works, once (as the dashboard designer does, ADR-354).
    let seen = false;
    try { seen = localStorage.getItem("graticula-xb-how") === "1"; localStorage.setItem("graticula-xb-how", "1"); } catch { /* private mode */ }
    if (!seen) tell("Drag a widget onto the page, or choose one to add it. Drag it to move it and its corners to resize it; arrow keys move it too.");
  }

  function sayState() {
    const differs = dirty || JSON.stringify(raw()) !== S.publishedText;
    $("xbState").textContent = t(S.published ? (differs ? "Published, with changes in the draft" : "Published") : "Draft, not published");
  }

  // ------------------------------------------------------------------------------------------- the canvas

  /**
   * After every draw: each widget gets a shield over it — the one thing that takes the pointer and the keyboard while
   * designing, so that a map does not pan and a link does not open — and the chosen one its handles.
   */
  function decorate() {
    // A size that follows a larger one shows that one's layout: chosen and set, never moved, until it has its own.
    const top = $("xbApp").querySelector(".xbPage > .xbLayout");
    if (top && following()) top.dataset.layoutType = "FOLLOWS";
    $("xbApp").classList.toggle("xbFollows", following());
    const outlineHead = $("xbOutlineHead");
    if (outlineHead) outlineHead.textContent = S.window ? "In this window" : "On this page";
    for (const b of document.querySelectorAll("#xbSizes [data-size]")) b.setAttribute("aria-pressed", String(b.dataset.size === size()));
    // A widget chosen in a tab not shown brings its tab forward, so what is chosen is seen (eighth ux review, 2.4.11).
    const hiddenChosen = chosen && $("xbApp").querySelector(`.xbTabPanel[hidden] .xbWidget[data-widget="${CSS.escape(chosen)}"]`);
    if (hiddenChosen) document.getElementById(hiddenChosen.closest(".xbTabPanel").getAttribute("aria-labelledby"))?.click();
    // The header and the footer are chosen whole on the page, and edited on their own (step 4 ux review 1: one way to edit).
    if (!S.band) for (const strip of $("xbApp").querySelectorAll(":scope > .xbHeader, :scope > .xbFooter")) {
      const which = strip.classList.contains("xbHeader") ? "header" : "footer";
      const pick = document.createElement("button");
      pick.type = "button";
      pick.className = "xbBandShield";
      pick.id = `xbBandShield-${which}`;
      pick.dataset.band = which;
      // Shown by CSS, which the page's translator does not reach: translated here (step 4 ux review 2).
      pick.dataset.tag = authored(which === "header" ? "Page header" : "Page footer");
      pick.setAttribute("aria-label", t(which === "header" ? "Edit the header" : "Edit the footer"));
      strip.appendChild(pick);
    }
    for (const frame of $("xbApp").querySelectorAll(".xbWidget[data-widget]")) {
      // What is in a section's view or a card is chosen while it is edited on its own, not through it on the page.
      if (frame.parentElement && frame.parentElement.closest('.xbSectionFrame, .xbWidget[data-kind="common/card"]')) continue;
      // So is what is in the header or the footer.
      if (!S.band && frame.closest("#xbApp > .xbHeader, #xbApp > .xbFooter")) continue;
      const id = frame.dataset.widget;
      const w = itemOf(id);
      const cell = frame.parentElement;
      const fixed = cell && cell.classList.contains("xbCell") && cell.parentElement && cell.parentElement.dataset.layoutType === "FIXED";
      const shield = document.createElement("button");
      shield.type = "button";
      shield.className = "xbShield";
      shield.dataset.for = id;
      shield.id = `xbShield-${id}`;
      const name = labelOf(w), kind = authored(X.kindName(frame.dataset.kind));
      // A name that is the kind, or part of it, is said once ("Widget controller", not "Widget controller, Controller").
      const lower = [name, kind].map(s => String(s).toLowerCase());
      shield.setAttribute("aria-label", lower[1].includes(lower[0]) ? kind : lower[0].includes(lower[1]) ? name : `${name}, ${kind}`);
      shield.setAttribute("aria-pressed", String(id === chosen));
      shield.dataset.name = D.stripTags(name);
      // Inside when there is no room above it: at the page's top, or just under the page's header band.
      const roof = Math.max($("xbApp").getBoundingClientRect().top, ...[...$("xbApp").querySelectorAll(":scope > .xbHeader")].map(x => x.getBoundingClientRect().bottom));
      if (frame.getBoundingClientRect().top - roof < 20) shield.classList.add("xbTagIn");
      const holds = isSection(itemOf(id)) || (raw().widgets[id] && heldSlots(raw().widgets[id]).length > 0);
      const described = [fixed ? "xbMoveHow" : "", holds ? "xbHoldHow" : ""].filter(Boolean).join(" ");
      if (described) shield.setAttribute("aria-describedby", described);
      if (holds) shield.title = t("Press it twice to edit what it holds");
      // A widget shows its edge while designing, unless it draws its own (third ux review, WCAG 1.4.11).
      if (!OWN_EDGE.has(frame.dataset.kind)) shield.classList.add("xbEdge");
      frame.appendChild(shield);
      if (id === chosen) {
        frame.classList.add("xbChosen");
        if (fixed) for (const dir of ["n", "s", "e", "w", "ne", "nw", "se", "sw"]) {
          const hd = document.createElement("span");
          hd.className = `xbHandle ${dir}`;
          hd.dataset.dir = dir;
          hd.setAttribute("aria-hidden", "true");
          frame.appendChild(hd);
        }
        if (fixed) keepHandlesIn(frame);
      }
    }
    // A screen group is chosen by a button over it (step 71): its screens' widgets have shields of their own.
    for (const box of $("xbApp").querySelectorAll(".xbScreens.flat[data-screen-group]")) {
      const gid = box.dataset.screenGroup;
      const b = document.createElement("button");
      b.type = "button";
      b.className = "xbScreenEdit";
      b.id = `xbScreenEdit-${gid}`;
      b.setAttribute("aria-pressed", String(gid === chosen));
      b.textContent = t("Screen group: {0}", D.stripTags((groupOf(gid) || {}).label || "") || gid);
      b.addEventListener("click", () => { choose(gid); focusSettings(); });
      box.prepend(b);
    }
    if (!$("xbMoveHow")) {
      const how = document.createElement("p");
      how.id = "xbMoveHow";
      how.hidden = true;
      how.textContent = t("Enter opens its settings. Arrow keys move it, with Shift in larger steps; Ctrl and an arrow key resize it. Delete removes it.");
      document.body.appendChild(how);
    }
    if (!$("xbPlaceHow")) {
      const how = document.createElement("p");
      how.id = "xbPlaceHow";
      how.hidden = true;
      how.textContent = t("Arrow keys move it, with Shift in larger steps; Ctrl and an arrow key resize it. Delete removes it. Its settings are after the page.");
      document.body.appendChild(how);
    }
    if (!$("xbHoldHow")) {
      const how = document.createElement("p");
      how.id = "xbHoldHow";
      how.hidden = true;
      how.textContent = t("Press it twice to edit what it holds; from the keyboard, Enter, then the button in its settings.");
      document.body.appendChild(how);
    }
    drawOutline();
    drawTargets();
    // The position fields follow a drag or a key, so that typing in one does not put the others back (ux check 2026-12-16).
    if (chosen && $("xbPosL")) {
      const p = placed((placeOf(chosen) || {}).el);
      for (const [id, v] of [["xbPosL", p.l], ["xbPosT", p.t], ["xbPosW", p.w], ["xbPosH", p.h]]) if (document.activeElement !== $(id)) $(id).value = v ?? "";
    }
    const lid = pageLayoutId();
    const empty = !$("xbApp").querySelector(".xbPageNote") && !(lid && raw().layouts[lid] && X.elements(raw().layouts[lid]).some(el => (el.widgetId && raw().widgets[el.widgetId]) || (el.sectionId && sectionOf(el.sectionId)) || (!el.widgetId && !el.sectionId)));
    $("xbApp").classList.toggle("xbEmptyPage", empty);
    if (empty && !$("xbApp").querySelector(".xbEmptyNote")) {
      $("xbApp").querySelector(".xbPage")?.insertAdjacentHTML("beforeend", `<p class="xbEmptyNote"><span>${h(t(S.band
        ? "Empty. Add widgets from Insert."
        : S.held || S.screen
        ? "This is empty. Drag a widget here from Insert, or choose one there."
        : S.view
        ? "This view is empty. Drag a widget here from Insert, or choose one there."
        : S.window ? "This window is empty. Drag a widget here from Insert, or choose one there."
        : "This page is empty. Drag a widget here from Insert, or choose one there."))}</span></p>`);
    }
    if (chosen) spot = null;
    for (const cell of $("xbApp").querySelectorAll(".xbPlaceCell")) {
      if (cell.closest('.xbSectionFrame .xbPlaceCell, .xbWidget[data-kind="common/card"] .xbPlaceCell')) continue;
      if (!S.band && cell.closest("#xbApp > .xbHeader, #xbApp > .xbFooter")) continue;
      const layoutId = cell.parentElement && cell.parentElement.dataset.layout;
      if (!layoutId) continue;
      const b = document.createElement("button");
      b.type = "button";
      b.className = "xbPlaceShield";
      b.dataset.placeLayout = layoutId;
      b.dataset.placeKey = cell.dataset.key;
      b.id = `xbPlace-${layoutId}-${cell.dataset.key}`;
      const on = !!spot && spot.layoutId === layoutId && spot.key === cell.dataset.key;
      b.setAttribute("aria-pressed", String(on));
      b.setAttribute("aria-label", authored("Empty place"));
      if (cell.parentElement.dataset.layoutType === "FIXED") b.setAttribute("aria-describedby", "xbPlaceHow");
      b.innerHTML = `<span aria-hidden="true">+</span><span aria-hidden="true">${h(authored("Empty place"))}</span>`;
      cell.classList.toggle("xbChosenPlace", on);
      // A chosen empty place has handles, as a chosen widget has (condition 4: it is resized by pointer as a widget is).
      if (on && cell.parentElement.dataset.layoutType === "FIXED") for (const dir of ["n", "s", "e", "w", "ne", "nw", "se", "sw"]) {
        const hd = document.createElement("span");
        hd.className = "xbHandle";
        hd.classList.add("xbPHandle", dir);
        hd.dataset.dir = dir;
        hd.setAttribute("aria-hidden", "true");
        cell.appendChild(hd);
      }
      if (on && cell.parentElement.dataset.layoutType === "FIXED") keepHandlesIn(cell);
      const r = cell.getBoundingClientRect();
      const over = [...cell.parentElement.children].some(o => o !== cell && !o.classList.contains("xbPlaceCell") && o.querySelector(".xbWidget") && (() => {
        const q = o.getBoundingClientRect();
        return q.left < r.right && r.left < q.right && q.top < r.bottom && r.top < q.bottom;
      })());
      cell.classList.toggle("xbPlaceOver", over);
      cell.appendChild(b);
    }
    drawTools();
    drawPath();
    muteInner();
    sayInsert();
  }

  /** Insert's line: what choosing a tile does now — adds it, or fills the chosen empty place (place ux review 1). */
  function sayInsert() {
    const says = $("xbInsertSays");
    if (!says) return;
    const filling = !!spotAt();
    says.textContent = authored(filling ? "Choose a widget to put it in the empty place. Press Escape to stop." : "Drag a widget onto the page, or choose it to add it.");
    says.classList.toggle("xbFilling", filling);
    for (const tile of $("xbInsert").querySelectorAll(".xbTile")) tile.setAttribute("aria-describedby", "xbInsertSays");
  }

  /** Lets go of the chosen empty place, and says so. */
  function leavePlace() {
    if (!spot) return false;
    spot = null;
    page.render();
    drawSettings();
    tell("The empty place is no longer chosen.");
    return true;
  }

  function focusPlace() {
    requestAnimationFrame(() => { if (spot) $(`xbPlace-${spot.layoutId}-${spot.key}`)?.focus({ focusVisible: !byPointer }); });
  }

  document.addEventListener("click", e => {
    const b = e.target.closest(".xbPlaceShield");
    if (!b || !S || !S.designing) return;
    chosen = null;
    spot = { layoutId: b.dataset.placeLayout, key: b.dataset.placeKey };
    page.render();
    drawSettings();
    focusPlace();
  });

  /**
   * While designing, a widget's own controls — a timeline's buttons, a map's zoom — are not in the Tab order: the
   * keyboard goes from shield to shield, then the path, then Settings (canvas ux review 1: five stops in a timeline).
   * `inert` is not used, as it would take a row's nested shields with it.
   */
  function muteInner() {
    // A widget's own content, where nothing in it is chosen on the canvas, is inert: that also takes out what no
    // selector finds — a scrolling body, which Chrome gives the keyboard with no tabindex (a table's, 2026-12-21).
    for (const part of $("xbApp").querySelectorAll(".xbWidget > :not(.xbShield, .xbTools, .xbHandle)")) {
      if (!part.inert && !part.querySelector(".xbWidget, .xbShield, .xbPlaceShield, .xbBandShield")) part.inert = true;
    }
    for (const el of $("xbApp").querySelectorAll(".xbWidget a[href], .xbWidget button, .xbWidget input, .xbWidget select, .xbWidget textarea, .xbWidget iframe, .xbWidget [tabindex]")) {
      if (el.closest(".xbShield, .xbTools, .xbHandle, .xbBandShield, .xbPlaceShield") || el.tabIndex === -1) continue;
      el.tabIndex = -1;
    }
  }
  let muting = 0;
  /** Widgets that draw late — a timeline once its layer answers — are muted as they draw. */
  function watchInner() {
    new MutationObserver(() => {
      if (!S || !S.designing || muting) return;
      muting = requestAnimationFrame(() => { muting = 0; muteInner(); });
    }).observe($("xbApp"), { childList: true, subtree: true });
  }

  const TOOL_ICON = {
    front: '<path d="M4 8v12h12"/><path d="M8 4h12v12H8z"/><path d="M14 13V7M11.5 9.5 14 7l2.5 2.5"/>',
    back: '<path d="M4 8v12h12"/><path d="M8 4h12v12H8z"/><path d="M14 7v6M11.5 10.5 14 13l2.5-2.5"/>',
    settings: '<path d="M4 7h10M18 7h2M4 17h4M12 17h8"/><circle cx="16" cy="7" r="2"/><circle cx="10" cy="17" r="2"/>',
    remove: '<path d="M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13"/>',
  };

  /**
   * The chosen widget's toolbar, beside it on the canvas as ArcGIS's builder has one (owner decision 2026-12-21): its
   * place in the stack where it is placed freely, its settings, and Remove. Each presses the settings' own button, so
   * the two cannot do different things. Above the widget, or inside its top corner when there is no room above.
   */
  /**
   * Handles on a side touching the page's edge are drawn inside it: outside, they and their reach made the canvas
   * scroll sideways by a few pixels (date filter's ux review, left).
   */
  function keepHandlesIn(host) {
    const page = host.closest(".xbPage") || $("xbApp");
    const p = page.getBoundingClientRect(), r = host.getBoundingClientRect();
    // By the physical sides, as the handles are placed (ux round 95, C2).
    host.classList.toggle("xbEdgeRight", p.right - r.right < 14);
    host.classList.toggle("xbEdgeLeft", r.left - p.left < 14);
    host.classList.toggle("xbEdgeBottom", p.bottom - r.bottom < 14);
  }
  function drawTools() {
    const place = spotAt();
    const cell = place && $("xbApp").querySelector(`[data-layout="${CSS.escape(place.layoutId)}"] > .xbPlaceCell[data-key="${CSS.escape(place.key)}"]`);
    if (cell && !cell.querySelector(":scope > .xbTools")) {
      const bar = document.createElement("div");
      bar.className = "xbTools";
      bar.setAttribute("role", "toolbar");
      bar.setAttribute("aria-label", t(authored("Tools for “{0}”"), authored("Empty place")));
      bar.innerHTML = `<button type="button" data-act="placeRemove" aria-label="${h(authored("Remove this place"))}" title="${h(authored("Remove this place"))}" class="danger"><svg viewBox="0 0 24 24" aria-hidden="true">${TOOL_ICON.remove}</svg></button>`;
      cell.appendChild(bar);
      const app = $("xbApp").getBoundingClientRect(), r = cell.getBoundingClientRect();
      if (r.top - app.top < 44) bar.classList.add(r.height >= 96 ? "inside" : "below");
    }
    const frame = chosen && $("xbApp").querySelector(`.xbWidget[data-widget="${CSS.escape(chosen)}"]`);
    if (!frame || frame.querySelector(":scope > .xbTools")) return;
    const fixed = isFixed(placeOf(chosen));
    const tools = [...(fixed ? [["front", "Bring to front"], ["back", "Send to back"]] : []), ["settings", "Settings"], ["remove", hereOnly(chosen) ? "Remove at this size" : "Remove"]];
    const bar = document.createElement("div");
    bar.className = "xbTools";
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", t(authored("Tools for “{0}”"), D.stripTags(labelOf(itemOf(chosen)))));
    bar.innerHTML = tools.map(([act, label]) => `<button type="button" data-act="${act}" aria-label="${h(authored(label))}" title="${h(authored(label))}"`
      + `${act === "remove" ? ' class="danger"' : ""}><svg viewBox="0 0 24 24" aria-hidden="true">${TOOL_ICON[act]}</svg></button>`).join("");
    frame.appendChild(bar);
    const app = $("xbApp").getBoundingClientRect(), r = frame.getBoundingClientRect();
    // With no room above, inside its top corner, as ArcGIS's does: below it would cover the widget underneath.
    // A short one keeps its face free: the toolbar goes below it (a widget in a header is 48 pixels).
    if (r.top - app.top < 44) bar.classList.add(r.height >= 96 ? "inside" : "below");
    // Kept on the canvas: a toolbar wider than a narrow widget at either edge is moved back by what sticks out
    // (canvas ux review 2: anchoring it to the other end sent it the wrong way at the start edge).
    const b = bar.getBoundingClientRect();
    const dx = b.right > app.right ? app.right - b.right : b.left < app.left ? app.left - b.left : 0;
    if (dx) bar.style.transform = `translateX(${Math.round(dx)}px)`;
  }

  document.addEventListener("click", e => {
    const b = e.target.closest(".xbTools [data-act]");
    if (!b || !S || !S.designing) return;
    const act = b.dataset.act;
    if (act === "settings") { focusSettings(); return; }
    if (act === "placeRemove") { $("xbPlaceRemove")?.click(); return; }
    // On a size with a layout of its own, the canvas's Remove takes the widget off that size only.
    $({ front: "xbFront", back: "xbBack2", remove: $("xbRemoveHere") ? "xbRemoveHere" : "xbRemove" }[act])?.click();
    if (act !== "remove" && chosen) requestAnimationFrame(() => $("xbApp").querySelector(`.xbTools [data-act="${act}"]`)?.focus());
  });

  let crumbActs = [];

  /**
   * The path under the canvas: the page (or the window), what is being edited in it — the header, a section's view,
   * what a widget holds — the widgets the chosen one is inside, and the chosen one. Each but the last goes there.
   */
  function drawPath() {
    const list = $("xbPath") && $("xbPath").querySelector("ol");
    if (!list) return;
    const m = X.read(raw());
    const crumbs = [];
    const unchoose = () => { chosen = null; page.render(); drawSettings(); focusSettings(); };
    if (S.window && m.dialogs[S.window]) crumbs.push([D.stripTags(m.dialogs[S.window].label || "") || S.window, unchoose]);
    else {
      const p = m.pages[S.page || m.home];
      crumbs.push([D.stripTags((p && p.label) || "") || S.page, () => (S.band ? leaveBand() : S.held ? leaveHeld() : S.view ? leaveView() : S.screen ? leaveScreen() : unchoose())]);
      if (S.screen && groupOf(S.screen.group)) {
        crumbs.push([D.stripTags(groupOf(S.screen.group).label || "") || t("Screen group"), leaveScreen]);
        crumbs.push([screenName(S.screen.screen), unchoose]);
      }
      if (S.band) crumbs.push([authored(S.band === "header" ? "Page header" : "Page footer"), unchoose]);
      if (S.view && sectionOf(S.view.section)) {
        crumbs.push([labelOf(sectionOf(S.view.section)), leaveView]);
        crumbs.push([viewLabel(S.view.section, S.view.view), unchoose]);
      }
      if (S.held && raw().widgets[S.held.widget]) crumbs.push([labelOf(raw().widgets[S.held.widget]), unchoose]);
    }
    const frame = chosen && $("xbApp").querySelector(`.xbWidget[data-widget="${CSS.escape(chosen)}"]`);
    if (frame) {
      const outer = [];
      for (let f = frame.parentElement && frame.parentElement.closest(".xbWidget[data-widget]"); f; f = f.parentElement && f.parentElement.closest(".xbWidget[data-widget]")) {
        if (itemOf(f.dataset.widget)) outer.unshift(f.dataset.widget);
      }
      for (const id of outer) crumbs.push([labelOf(itemOf(id)), () => { choose(id); focusShield(id); }]);
      crumbs.push([labelOf(itemOf(chosen)), null]);
    } else if (spotAt()) crumbs.push([authored("Empty place"), null]);
    const had = document.activeElement && document.activeElement.closest && document.activeElement.closest("#xbPath") ? document.activeElement.dataset.crumb : null;
    crumbActs = crumbs.map(c => c[1]);
    list.innerHTML = crumbs.map(([name, act], i) => i === crumbs.length - 1
      ? `<li><span aria-current="location" translate="no">${h(name)}</span></li>`
      : `<li><button type="button" data-crumb="${i}" translate="no">${h(name)}</button></li>`).join("");
    if (had !== null && had !== undefined) (list.querySelector(`[data-crumb="${had}"]`) || list.querySelector("span"))?.focus();
  }

  // A choice made with the pointer is shown by the chosen border alone, not by a focus ring as well (canvas ux review 2).
  let byPointer = false;
  document.addEventListener("pointerdown", () => { byPointer = true; }, true);
  document.addEventListener("keydown", () => { byPointer = false; }, true);
  function focusShield(id) { requestAnimationFrame(() => $(`xbShield-${id}`)?.focus({ focusVisible: !byPointer })); }

  /** Insert's pages and windows, the one being edited pressed. */
  function drawTargets() {
    const m = X.read(raw());
    const had = document.activeElement && document.activeElement.dataset ? (document.activeElement.dataset.targetPage || document.activeElement.dataset.targetWindow) : null;
    // The pages as the menu has them (ADR-361 §5.35 step 41): a folder or a page, and the pages under it a level in.
    const what = id => { const k = X.pageKind(m.pages[id]); return k === "FOLDER" ? ` <span class="xbHome">${h(authored("Folder"))}</span>` : k === "LINK" ? ` <span class="xbHome">${h(authored("Link"))}</span>` : ""; };
    const entry = id => `<button type="button" data-target-page="${h(id)}"${!S.window && !S.view && !S.screen && !S.held && !S.band && id === S.page ? ' aria-current="true"' : ""} translate="no">${h(D.stripTags(m.pages[id].label || "") || id)}${what(id)}${id === m.home ? ` <span class="xbHome">${h(authored("home page"))}</span>` : ""}</button>`;
    $("xbPages").innerHTML = m.pageTree.map(n => `<li>${entry(n.id)}${n.under.length ? `<ul class="xbTargets xbTargetsUnder">${n.under.map(u => `<li>${entry(u)}</li>`).join("")}</ul>` : ""}</li>`).join("");
    const windows = Object.values(m.dialogs).filter(isObject).sort((a, b) => (a.index || 0) - (b.index || 0));
    $("xbWindows").innerHTML = windows.map(d => `<li><button type="button" data-target-window="${h(d.id)}"${S.window === d.id ? ' aria-current="true"' : ""} translate="no">${h(D.stripTags(d.label || "") || d.id)}</button></li>`).join("")
      || `<li class="xbHint">${h(t("None yet. A window opens from a button, or when the experience starts."))}</li>`;
    if (had) document.querySelector(`#xbInsert [data-target-page="${CSS.escape(had)}"], #xbInsert [data-target-window="${CSS.escape(had)}"]`)?.focus();
  }

  /** Edits the page at another screen size: the canvas that size's width, its own layout or the one it follows. */
  function editSize(next) {
    if (!["LARGE", "MEDIUM", "SMALL"].includes(next) || next === size()) return;
    // In a window, the size bar changes the size it is edited at, and stays in it (ux review 9, W4).
    const win = S.window && raw().dialogs && raw().dialogs[S.window];
    if (win && !S.held) {
      S.editSize = next;
      chosen = null;
      page.render();
      drawSettings();
      const name = D.stripTags(win.label || "") || S.window;
      tell(next === "LARGE" ? t("Editing the window “{0}” on large screens.", name)
        : following() ? t(next === "SMALL" ? "Editing the window “{0}” on phones, which follow the larger layout. To place widgets differently, give this size its own layout in the settings."
          : "Editing the window “{0}” on medium screens, which follow the large layout. To place widgets differently, give this size its own layout in the settings.", name)
        : t(next === "SMALL" ? "Editing the window “{0}” on phones." : "Editing the window “{0}” on medium screens.", name));
      return;
    }
    // In a view, the size bar changes the size it is edited at, and stays in it (step 43): the canvas as wide as the
    // section is at large sizes, and no wider than the screen at the others.
    const vw = S.view && !S.held && raw().views && raw().views[S.view.view];
    if (vw) {
      S.editSize = next;
      S.view.large = S.view.large || S.view.width;
      const screen = next === "SMALL" ? 390 : next === "MEDIUM" ? 820 : 0;
      S.view.width = screen ? `${Math.min(parseInt(S.view.large, 10) || 800, Math.round(screen * 0.96))}px` : S.view.large;
      chosen = null;
      page.render();
      drawSettings();
      const name = viewLabel(S.view.section, S.view.view);
      tell(next === "LARGE" ? t("Editing the view “{0}” on large screens.", name)
        : following() ? t(next === "SMALL" ? "Editing the view “{0}” on phones, which follow the larger layout. To place widgets differently, give this size its own layout in the settings."
          : "Editing the view “{0}” on medium screens, which follow the large layout. To place widgets differently, give this size its own layout in the settings.", name)
        : t(next === "SMALL" ? "Editing the view “{0}” on phones." : "Editing the view “{0}” on medium screens.", name));
      return;
    }
    // Inside a container, the size bar changes the size its contents are edited at, and stays inside (ux review 8, B1).
    const holder = S.held && raw().widgets[S.held.widget];
    if (holder) {
      S.held.size = next; S.held.from = next; S.editSize = next;
      chosen = null;
      page.render();
      drawSettings();
      const name = labelOf(holder);
      tell(next === "LARGE" ? t("Editing what is in “{0}” on large screens.", name)
        : next === "SMALL" ? t(heldFollowing() ? "Editing what is in “{0}” on phones, which follow the larger layout. To place widgets differently, give this size its own layout in the settings." : "Editing what is in “{0}” on phones.", name)
        : t(heldFollowing() ? "Editing what is in “{0}” on medium screens, which follow the large layout. To place widgets differently, give this size its own layout in the settings." : "Editing what is in “{0}” on medium screens.", name));
      return;
    }
    S.editSize = next;
    S.window = null;
    S.view = null;
    S.screen = null;
    S.held = null;
    S.band = null;
    chosen = null;
    page.render();
    drawSettings();
    tell(next === "LARGE" ? "Editing the layout for large screens."
      : next === "MEDIUM" ? (following() ? "Medium screens follow the large layout. To place widgets differently, give this size its own layout in the page's settings."
        : "Editing the layout for medium screens.")
      : following() ? "Phones follow the larger layout. To place widgets differently, give this size its own layout in the page's settings."
      : "Editing the layout for phones.");
  }

  /** Edits another page, or a window: the canvas shows it and Settings its own settings until a widget is chosen. */
  function editTarget(pageId, windowId) {
    chosen = null;
    S.window = windowId;
    S.view = null;
    S.screen = null;
    S.held = null;
    S.band = null;
    if (pageId && pageId !== S.page) {
      // The page is in the address, as a reader's is, so the builder's own Preview opens the same page.
      history.replaceState(null, "", `#mode=edit&page=${encodeURIComponent(pageId)}`);
    }
    page.render();
    drawSettings();
    const m = X.read(raw());
    const name = windowId ? D.stripTags((m.dialogs[windowId] || {}).label || "") || windowId : D.stripTags((m.pages[S.page] || {}).label || "") || S.page;
    const kind = windowId ? null : X.pageKind(m.pages[S.page]);
    tell(windowId ? `Editing the window “${name}”.` : kind === "FOLDER" ? t("Editing the folder “{0}”.", name) : kind === "LINK" ? t("Editing the link “{0}”.", name) : `Editing the page “${name}”.`);
  }

  /**
   * Edits a view of a section: the canvas shows the view alone, at the size the section has on the page, and widgets
   * added go into it (ADR-361 §5.15). Back to the page from its settings, or by choosing the page.
   */
  function editView(sid, vid) {
    const s = sectionOf(sid);
    if (!s || !s.views.includes(vid)) return;
    const drawn = $("xbApp").querySelector(`.xbSection[data-section="${CSS.escape(sid)}"]`);
    const r = drawn ? drawn.getBoundingClientRect() : null;
    const px = (n, lo, fallback) => (r && n >= lo ? `${Math.round(n)}px` : fallback);
    S.view = { section: sid, view: vid, width: px(r && r.width, 120, "800px"), height: px(r && r.height, 80, "400px") };
    S.screen = null;
    S.window = null;
    S.held = null;
    S.band = null;
    // At the size the page was edited at (step 43): the section was measured there.
    S.views.set(sid, vid);
    chosen = null;
    page.render();
    drawSettings();
    tell(`Editing the view “${viewLabel(sid, vid)}” of “${labelOf(s)}”.`);
    focusSettings();
  }

  /** Back from a view to the page, the section chosen. */
  function leaveView() {
    const sid = S.view && S.view.section;
    S.view = null;
    S.screen = null;
    chosen = sid && sectionOf(sid) ? sid : null;
    page.render();
    drawSettings();
    tell(`Editing the page “${D.stripTags((raw().pages[S.page] || {}).label || "") || S.page}”.`);
    if (chosen) focusShield(chosen);
  }

  /** A view gone, with what was in it; a section keeps at least one. */
  function removeView() {
    const { section: sid, view: vid } = S.view || {};
    const s = sectionOf(sid);
    if (!s || s.views.length < 2) return;
    snapshot();
    const name = viewLabel(sid, vid);
    const v = raw().views[vid];
    for (const lid of Object.values(v && isObject(v.layout) ? v.layout : {})) dropLayout(lid);
    delete raw().views[vid];
    s.views = s.views.filter(x => x !== vid);
    if (s.defaultView === vid) delete s.defaultView;
    for (const w of widgetsOfKind("common/navigator")) {
      const d = w.config && w.config.data;
      if (isObject(d) && Array.isArray(d.views)) d.views = d.views.filter(x => x !== vid);
    }
    tidy();
    S.view = null;
    S.screen = null;
    chosen = sid;
    changed(`The view “${name}” was removed with what was in it. Undo brings it back. Not saved yet.`);
    drawSettings();
    focusShield(sid);
  }

  function addTarget(kind) {
    snapshot();
    const m = X.read(raw());
    if (kind === "page") {
      const id = X.addPage(raw(), `${authored("Page")} ${m.pageOrder.length + 1}`);
      changed("", false);
      editTarget(id, null);
      tell(`The page “${raw().pages[id].label}” was added. Not saved yet.`);
    } else if (kind === "folder") {
      const n = Object.values(m.pages).filter(p => X.pageKind(p) === "FOLDER").length + 1;
      const id = X.addFolder(raw(), `${authored("Folder")} ${n}`);
      changed("", false);
      editTarget(id, null);
      tell(t("The folder “{0}” was added. Put pages under it from each page's settings. Not saved yet.", raw().pages[id].label));
    } else if (kind === "link") {
      const n = Object.values(m.pages).filter(p => X.pageKind(p) === "LINK").length + 1;
      const id = X.addLinkPage(raw(), `${authored("Link")} ${n}`);
      changed("", false);
      editTarget(id, null);
      tell(t("The link “{0}” was added. Write its address. Not saved yet.", raw().pages[id].label));
      requestAnimationFrame(() => $("xbTgUrl")?.focus());
      return;
    } else {
      const id = X.addDialog(raw(), `${authored("Window")} ${Object.keys(m.dialogs).length + 1}`);
      changed("", false);
      editTarget(S.page, id);
      tell(`The window “${raw().dialogs[id].label}” was added. Not saved yet.`);
    }
    focusSettings();
  }

  /** A page or a window gone, with what was on it. A link to it is left; the reader's page draws it as no link. */
  function removeTarget() {
    snapshot();
    if (S.window) {
      const d = raw().dialogs[S.window];
      for (const lid of Object.values(isObject(d.layout) ? d.layout : {})) dropLayout(lid);
      delete raw().dialogs[S.window];
      tidy();
      const name = D.stripTags(d.label || "") || d.id;
      S.window = null;
      changed(`The window “${name}” was removed with what was in it. Undo brings it back. Not saved yet.`);
    } else {
      const m = X.read(raw());
      const p = raw().pages[S.page];
      const kind = X.pageKind(p);
      if (kind === "NORMAL" && m.pageOrder.filter(id => X.isDrawnPage(m, id)).length < 2) return;
      const under = (m.pageTree.find(n => n.id === p.id) || { under: [] }).under.length;
      for (const lid of Object.values(isObject(p.layout) ? p.layout : {})) dropLayout(lid);
      X.unlistPage(raw(), p.id);
      delete raw().pages[S.page];
      tidy();
      const rest = X.read(raw());
      if (p.isDefault && rest.home) raw().pages[rest.home].isDefault = true;
      history.replaceState(null, "", `#mode=edit&page=${encodeURIComponent(X.read(raw()).home || "")}`);
      const name = D.stripTags(p.label || "") || p.id;
      changed(kind === "FOLDER" ? (under ? t("The folder “{0}” was removed; its pages are now at the top of the menu. Undo brings it back. Not saved yet.", name) : t("The folder “{0}” was removed. Undo brings it back. Not saved yet.", name))
        : kind === "LINK" ? t("The link “{0}” was removed. Undo brings it back. Not saved yet.", name)
        : under ? t("The page “{0}” was removed with what was on it; the pages under it are now at the top of the menu. Undo brings it back. Not saved yet.", name)
        : `The page “${name}” was removed with what was on it. Undo brings it back. Not saved yet.`);
    }
    drawSettings();
    requestAnimationFrame(() => (document.querySelector('#xbPages [aria-current="true"]') || $("xbAddPage"))?.focus());
  }

  /** A choice of the button's Opens: `page:<id>` or `window:<id>`, joined so that no reader of strings takes it for words. */
  const opensValue = (kind, id) => [kind, id].join(":");

  /** Settings with no widget chosen: the page's or the window's own. */
  function targetSettings() {
    const m = X.read(raw());
    if (S.screen && screenPart()) {
      const panel = S.screen.part === "panel", sc = screenOf(S.screen.screen);
      return `<h2>${h(t(panel ? "Its panel" : "Its stage"))}</h2>`
        + `<p class="xbHint">${h(t(panel ? "The panel of “{0}”, which scrolls past the stage. Widgets added now go into it." : "The stage of “{0}”, held on the screen while its panel scrolls past. Widgets added now go onto it.", screenName(S.screen.screen)))}</p>`
        + `<div class="xbActions">${sc.panel ? `<button type="button" id="xbTgOther">${h(t(panel ? "Edit its stage" : "Edit its panel"))}</button>` : ""}`
        + `<button type="button" id="xbTgBack">${h(t("Back to the page"))}</button></div>`;
    }
    if (S.held && raw().widgets[S.held.widget]) {
      const w = raw().widgets[S.held.widget];
      return `<h2>${h(t(S.held.slot === "HOVER" ? "When pointed at" : "What it holds"))}</h2>`
        + `<p class="xbHint">${h(t(S.held.slot === "HOVER" ? "What “{0}” shows while it is pointed at or has the focus. Widgets added now go here."
          : X.kindOf(w.uri) === "layout/grid" ? "Inside “{0}”. A widget added now fills its first empty place, or a new place beside the others."
          : "Inside “{0}”. Widgets added now go here.", labelOf(w)))}</p>`
        + (X.kindOf(w.uri) === "common/controller" ? ctlOrder(w) : "")
        + heldSizeSettings()
        + `<div class="xbActions"><button type="button" id="xbTgBack">${h(t("Back to the page"))}</button></div>`;
    }
    if (S.band && isObject(raw()[S.band])) {
      const b = raw()[S.band];
      const bg = hexColour(b.backgroundColor), ink = hexColour(b.textColor);
      const own = !!(b.backgroundColor || b.textColor);
      const kept = v => typeof v === "string" && v && !hexColour(v) ? t("Kept as it came: {0}. Choosing a colour replaces it.", v) : "";
      return `<h2>${h(t(S.band === "header" ? "Page header" : "Page footer"))}</h2>`
        + `<p class="xbHint">${h(t(S.band === "header" ? "Shown above every page that shows the header. Widgets added now go into it." : "Shown below every page that shows the footer. Widgets added now go into it."))}</p>`
        + field("xbTgBandH", "Height in pixels", `<input id="xbTgBandH" type="number" min="20" max="400" step="1" value="${h(bandHeight(b))}">`, "From 20 to 400.")
        + `<label class="xbCheck"><input id="xbTgBandOwn" type="checkbox"${own ? " checked" : ""}> ${h(t("Colours of its own"))}</label>`
        + `<div id="xbTgBandColours"${own ? "" : " hidden"}>`
        + field("xbTgBandBg", "Background colour", `<input id="xbTgBandBg" type="color" value="${h(bg || "#ffffff")}">`, kept(b.backgroundColor))
        + field("xbTgBandInk", "Text colour", `<input id="xbTgBandInk" type="color" value="${h(ink || "#1a1a1a")}">`, kept(b.textColor))
        + `<p class="xbHint" id="xbTgBandRead" aria-live="polite">${h(own && bg && ink ? readability(bg, ink) : "")}</p></div>`
        + (S.band === "header" ? `<label class="xbCheck"><input id="xbTgBandSticky" type="checkbox"${b.sticky === true ? " checked" : ""}> ${h(t("Stays at the top when the page scrolls"))}</label>` : "")
        + `<div class="xbActions"><button type="button" id="xbTgBack">${h(t("Back to the page"))}</button></div>`;
    }
    if (S.view && sectionOf(S.view.section) && isObject(m.views[S.view.view])) {
      const v = m.views[S.view.view];
      const only = sectionOf(S.view.section).views.length < 2;
      return `<h2>${h(t("View"))}</h2>`
        + `<p class="xbHint">${h(t("A view of “{0}”. Widgets added now go into it.", labelOf(sectionOf(S.view.section))))}</p>`
        + field("xbTgName", "Name", `<input id="xbTgName" type="text" value="${h(v.label || "")}" translate="no">`)
        + viewLookSettings(v)
        + viewLayoutSettings(v, size())
        + `<div class="xbActions"><button type="button" id="xbTgBack">${h(t("Back to the page"))}</button>`
        + `<button type="button" id="xbTgRemove" class="danger"${only ? [" disabled", ' aria-describedby="xbTgOnly"'].join("") : ""}>${h(t("Remove this view"))}</button></div>`
        + (only ? `<p class="xbHint" id="xbTgOnly">${h(t("A section keeps at least one view."))}</p>` : "");
    }
    if (S.window && m.dialogs[S.window]) {
      const d = m.dialogs[S.window];
      // At a medium or phone size the window's own size there, or the larger one it takes (ADR-361 §5.35 step 18).
      const at = size(), follows = X.dialogFollows(d, at);
      const dims = X.dialogSize(d, at);
      const px = v => (/^(\d+(?:\.\d+)?)px$/.exec(v) || [])[1] || "";
      const off = follows ? [" disabled", ' aria-describedby="xbTgWinWhy"'].join("") : "";
      return `<h2>${h(t("Window"))}</h2>`
        + field("xbTgName", "Name", `<input id="xbTgName" type="text" value="${h(d.label || "")}" translate="no">`)
        + (at === "LARGE" ? "" : `<fieldset class="xbWhen"><legend>${h(t(at === "MEDIUM" ? "Size on medium screens" : "Size on phones"))}</legend>`
          + (follows
            ? `<p class="xbHint" id="xbTgWinWhy">${h(t("At this size the window takes the larger size."))}</p><button type="button" id="xbTgWinOwn">${h(t("Give this size its own window size"))}</button>`
            : `<p class="xbHint">${h(t("The window has a size of its own at this size."))}</p><button type="button" id="xbTgWinFollow">${h(t("Follow the larger size again"))}</button>`)
          + `</fieldset>`)
        + field("xbTgW", "Width in pixels", `<input id="xbTgW" type="number" min="120" max="2000" step="10" value="${h(px(dims.width))}"${off}>`)
        + field("xbTgH", "Height in pixels", `<input id="xbTgH" type="number" min="80" max="2000" step="10" value="${h(px(dims.height))}"${off}>`)
        + windowShown(at, Number(px(dims.width)))
        + windowLayoutSettings(d, at)
        + windowPlaceSettings(d, at, follows)
        + `<label class="xbCheck"><input id="xbTgSplash" type="checkbox"${d.isSplash ? " checked" : ""}> ${h(t("Opens when the experience starts"))}</label>`
        + windowAskSettings(d)
        + windowLookSettings(d)
        + `<p class="xbHint">${h(t("A button opens it: choose the button, then this window under When clicked, opens."))}</p>`
        + `<div class="xbActions"><button type="button" id="xbTgRemove" class="danger">${h(t("Remove this window"))}</button></div>`;
    }
    // Before the first drawing the page is not yet read from the address: the home page is the one shown.
    const pid = S.page || m.home;
    const p = m.pages[pid];
    if (!p) return `<h2>${h(t("Settings"))}</h2>`;
    const kind = X.pageKind(p);
    if (kind !== "NORMAL") {
      const addr = String(p.linkUrl || "");
      return `<h2>${h(t(kind === "FOLDER" ? "Folder" : "Link"))}</h2>`
        + field("xbTgName", "Name", `<input id="xbTgName" type="text" value="${h(p.label || "")}" translate="no">`)
        + (kind === "LINK"
          ? field("xbTgUrl", "Address", `<input id="xbTgUrl" type="url" inputmode="url" spellcheck="false" autocomplete="off" value="${h(addr)}" dir="ltr"${addr && !X.linkAddress(p) ? ' aria-invalid="true"' : ""}>`, "A web address starting https:// or http://, or mailto: and an email address.")
            + (addr && !X.linkAddress(p) ? `<p class="xbFieldError" id="xbTgUrl-why">${h(t("This is not an address a link can open; the menu shows the name without a link."))}</p>` : "")
            + `<label class="xbCheck"><input id="xbTgNewTab" type="checkbox"${X.opensNewTab(p) ? " checked" : ""}> ${h(t("Opens in a new tab"))}</label>`
          : `<p class="xbHint">${h(t(m.pageTree.find(n => n.id === pid)?.under.length ? "A folder shows its pages in a menu and opens on the first of them." : "A folder shows its pages in a menu. Put a page under it from that page's settings."))}</p>`)
        + `<label class="xbCheck"><input id="xbTgMenu" type="checkbox"${p.isVisible !== false ? " checked" : ""}> ${h(t("Listed in a menu"))}</label>`
        + placeSettings(m, pid)
        + `<div class="xbActions"><button type="button" id="xbTgRemove" class="danger">${h(t(kind === "FOLDER" ? "Remove this folder" : "Remove this link"))}</button></div>`;
    }
    const only = m.pageOrder.filter(id => X.isDrawnPage(m, id)).length < 2;
    return `<h2>${h(t("Page"))}</h2>`
      + field("xbTgName", "Name", `<input id="xbTgName" type="text" value="${h(p.label || "")}" translate="no">`)
      + `<label class="xbCheck"><input id="xbTgHome" type="checkbox"${pid === m.home ? [" checked", " disabled"].join("") : ""}> ${h(t("The page the experience opens on"))}</label>`
      + `<label class="xbCheck"><input id="xbTgMenu" type="checkbox"${p.isVisible !== false ? " checked" : ""}> ${h(t("Listed in a menu"))}</label>`
      + placeSettings(m, pid)
      + sizeSettings(p)
      + bandSettings(p, m)
      + `<p class="xbHint">${h(t("Choose a widget on the page to set it."))}</p>`
      + `<div class="xbActions"><button type="button" id="xbTgRemove" class="danger"${only ? [" disabled", ' aria-describedby="xbTgOnly"'].join("") : ""}>${h(t("Remove this page"))}</button></div>`
      + (only ? `<p class="xbHint" id="xbTgOnly">${h(t("An experience keeps at least one page."))}</p>` : "");
  }

  /**
   * Where a page, a folder or a link is in the menu (ADR-361 §5.35 step 41): at the top or under a top-level page or
   * folder, and earlier or later among those beside it — buttons, so the order changes without a drag. A page with
   * pages under it stays at the top: the menu has two levels.
   */
  function placeSettings(m, pid) {
    const node = m.pageTree.find(n => n.id === pid);
    const parent = X.parentPage(m, pid);
    const holds = !!(node && node.under.length);
    const homes = m.pageTree.filter(n => n.id !== pid && X.pageKind(m.pages[n.id]) !== "LINK");
    const siblings = parent ? m.pageTree.find(n => n.id === parent).under : m.pageTree.map(n => n.id);
    const at = siblings.indexOf(pid);
    const choices = [["", t("At the top of the menu")], ...homes.map(n => [n.id, t("Under “{0}”", D.stripTags(m.pages[n.id].label || "") || n.id)])];
    return `<fieldset class="xbWhen"><legend>${h(t("Place in the menu"))}</legend>`
      + field("xbTgUnder", "Placed", `<select id="xbTgUnder"${holds ? [" disabled", ' aria-describedby="xbTgUnderWhy"'].join("") : ""}>${options(choices, parent || "")}</select>`)
      + (holds ? `<p class="xbHint" id="xbTgUnderWhy">${h(t("It has pages under it, so it stays at the top: a menu has two levels."))}</p>` : "")
      + `<div class="xbActions"><button type="button" id="xbTgEarlier"${at <= 0 ? " disabled" : ""}>${h(t("Move earlier"))}</button>`
      + `<button type="button" id="xbTgLater"${at < 0 || at >= siblings.length - 1 ? " disabled" : ""}>${h(t("Move later"))}</button></div></fieldset>`;
  }

  /** A colour as the colour field holds it, #rrggbb, or "" for one written another way (kept as it came). */
  function hexColour(v) { return typeof v === "string" && /^#[0-9a-f]{6}$/i.test(v) ? v.toLowerCase() : ""; }

  /** The contrast of two #rrggbb colours, 1 to 21 (WCAG 2.2, relative luminance). */
  function contrastOf(a, b) {
    const y = hex => {
      const c = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255).map(v => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
      return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
    };
    const [hi, lo] = [y(a), y(b)].sort((p, q) => q - p);
    return (hi + 0.05) / (lo + 0.05);
  }

  /**
   * The contrast of a Share button's chosen icon colour against its fill laid over a white page, when it is under
   * 3 to 1; 0 when it is enough, or when the icon colour is the automatic one, or the fill is the theme's.
   */
  function shareInkWeak(fill, ink) {
    if (ink !== "white" && ink !== "black") return 0;
    const m = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+)\s*)?\)$/i.exec(String(fill || "").trim());
    const hx = hexColour(String(fill || "").trim());
    let rgb;
    if (m) { const a = m[4] === undefined ? 1 : Math.max(0, Math.min(1, Number(m[4]))); rgb = [m[1], m[2], m[3]].map(v => Math.round(Number(v) * a + 255 * (1 - a))); }
    else if (hx) rgb = [1, 3, 5].map(i => parseInt(hx.slice(i, i + 2), 16));
    else return 0;
    const bg = `#${rgb.map(v => Math.max(0, Math.min(255, v)).toString(16).padStart(2, "0")).join("")}`;
    const r = contrastOf(bg, ink === "white" ? "#ffffff" : "#000000");
    return r < 3 ? r : 0;
  }

  /** What the band's colours say: nothing when its text can be read, the contrast when it is below 4.5 to 1. */
  function readability(bg, ink) {
    const r = contrastOf(bg, ink);
    return r < 4.5 ? t("Hard to read: {0} to 1. Text needs at least 4.5 to 1.", ratioText(r)) : "";
  }
  /** A contrast ratio as the page's language writes a number, rounded down to one place (ux review 30, A1). */
  function ratioText(r) {
    return (Math.floor(r * 10) / 10).toLocaleString(document.documentElement.lang || undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
  }

  /** The text colour that reads best on a background: near-black or white. */
  function inkFor(bg) { return contrastOf(bg, "#000000") >= contrastOf(bg, "#ffffff") ? "#000000" : "#ffffff"; }

  /** A band's height at large screens in pixels: a number, or "50px" (format §3). */
  function bandHeight(b) {
    const v = isObject(b.height) ? b.height.LARGE : null;
    const n = typeof v === "number" ? v : parseFloat(String(v || ""));
    return Number.isFinite(n) && n > 0 ? Math.round(n) : 75;
  }

  /**
   * The page's header and footer (ADR-361 §5.35 step 4, format §3): whether this page shows each, and a way to edit
   * it. One header and one footer serve the experience; each page says whether it shows them. A page shows the header
   * unless it says otherwise, and the footer only when it says so, as the runtime draws them.
   */
  function bandSettings(p, m) {
    const row = (which, on, label, edit) => `<div class="xbBandRow"><label class="xbCheck"><input id="xbTgShow${which}" type="checkbox"${on ? " checked" : ""}> ${h(t(label))}</label>`
      + `<button type="button" id="xbTgEdit${which}">${h(t(edit))}</button></div>`;
    return `<fieldset class="xbWhen"><legend>${h(t("Header and footer"))}</legend>`
      + row("Header", !!m.header && p.header !== false, "Show the header on this page", m.header ? "Edit the header" : "Add a header")
      + row("Footer", !!m.footer && p.footer === true, "Show the footer on this page", m.footer ? "Edit the footer" : "Add a footer")
      + `<p class="xbHint">${h(t("One header and one footer serve every page; each page shows them or not."))}</p></fieldset>`;
  }

  /** The header or the footer, made when there is none: an empty FIXED layout, 75 pixels high as most are (format §3). */
  function ensureBand(which) {
    if (isObject(raw()[which]) && isObject(raw()[which].layout) && X.layoutFor(raw()[which].layout, "LARGE", "LARGE")) return false;
    raw()[which] = { layout: { LARGE: newLayout() }, height: { LARGE: 75 } };
    return true;
  }

  /** Edits the header or the footer alone on the canvas; widgets added go into it. Back to the page from its settings. */
  function editBand(which) {
    S.band = which;
    S.window = null;
    S.view = null;
    S.screen = null;
    S.held = null;
    S.editSize = "LARGE";
    chosen = null;
    page.render();
    drawSettings();
    tell(which === "header" ? "Editing the header." : "Editing the footer.");
    focusSettings();
  }

  /** On a widget chosen in the header or the footer, the way back to the band's own settings. */
  function bandBack() {
    return S.band ? `<button type="button" id="xbBandBack">${h(t(S.band === "header" ? "Back to the header" : "Back to the footer"))}</button>` : "";
  }

  document.addEventListener("click", e => {
    if (!S || !S.designing) return;
    const pick = e.target.closest(".xbBandShield");
    if (pick) { editBand(pick.dataset.band); return; }
    if (e.target.closest("#xbBandBack")) { chosen = null; page.render(); drawSettings(); focusSettings(); }
  });

  function leaveBand() {
    const was = S.band;
    S.band = null;
    page.render();
    drawSettings();
    tell(`Editing the page “${D.stripTags((raw().pages[S.page] || {}).label || "") || S.page}”.`);
    $(was === "footer" ? "xbTgEditFooter" : "xbTgEditHeader")?.focus();
  }

  /**
   * Follow the larger layout again, saying first how many widgets placed only in this layout it removes (ux review 8,
   * B3).
   */
  function followButton(id, layoutId) {
    const ids = X.elements(raw().layouts[layoutId]).map(el => el.widgetId).filter(Boolean);
    const only = ids.filter(w => !Object.entries(raw().layouts).some(([k, l]) => k !== layoutId && X.elements(l).some(el => el.widgetId === w))).length;
    const warn = !only ? "" : `<p class="xbHint" id="${id}-why">${h(only === 1 ? t("Following again removes the one widget placed only here.")
      : t("Following again removes the {0} widgets placed only here.", only))}</p>`;
    return `<button type="button" id="${id}"${only ? ` aria-describedby="${id}-why"` : ""}>${h(t("Follow the larger layout again"))}</button>${warn}`;
  }

  /** A window's widgets at the size being edited: a layout of their own there, or the larger one they follow (step 19). */
  /**
   * How a window opens and where (ADR-361 §5.35 step 42): covering the page, in a fixed place with the page still
   * usable, or beside what opened it; for a fixed one, one of nine places and how far from it, at the size being
   * edited — following the larger size's place where the size follows its size; whether a click outside closes it;
   * and how it arrives.
   */
  function windowPlaceSettings(d, at, follows) {
    const how = d.mode === "ANCHORED" ? "anchored" : d.blockPage === false ? "fixed" : "covers";
    const modes = isObject(d.sizeMode) ? d.sizeMode : {};
    const m = modes[at] || modes.LARGE || {};
    const place = X.dialogPlace(m.position);
    const names = { TOP_LEFT: "Top left", TOP_CENTER: "Top centre", TOP_RIGHT: "Top right", MIDDLE_LEFT: "Middle left", MIDDLE_CENTER: "Middle",
      MIDDLE_RIGHT: "Middle right", BOTTOM_LEFT: "Bottom left", BOTTOM_CENTER: "Bottom centre", BOTTOM_RIGHT: "Bottom right" };
    const num = v => (Number.isFinite(Number(v)) ? String(Math.round(Number(v))) : "0");
    const off = follows ? [" disabled", ' aria-describedby="xbTgWinWhy"'].join("") : "";
    const fx = isObject(d.effect) && /^(FADE_IN|FLOAT_IN|FLY_IN|ZOOM_IN|WIPE_IN|SPIN_IN)$/.test(d.effect.type) ? d.effect.type : "NONE";
    const fxOpt = isObject(d.effect) && isObject(d.effect.option) ? d.effect.option : {};
    return field("xbTgOpens", "How it opens", `<select id="xbTgOpens">${options([["covers", t("Over the page, which waits")], ["fixed", t("In its place, the page usable")], ["anchored", t("Beside what opened it")]], how)}</select>`)
      + (how === "anchored" ? `<p class="xbHint">${h(t("It opens under what opened it, or above it where there is no room below."))}</p>`
        : `<fieldset class="xbWhen"><legend>${h(t("Where it opens"))}</legend>`
          + (m.widthMode === "STRETCH" || m.heightMode === "STRETCH" ? `<p class="xbHint">${h(t("It is stretched across the screen between margins, as it was made in Portal."))}</p>`
            : field("xbTgPlace", "Place on the screen", `<select id="xbTgPlace"${off}>${options(X.DIALOG_PLACES.map(v => [v, t(names[v])]), place)}</select>`)
              + field("xbTgOffX", "Moved across, in pixels", `<input id="xbTgOffX" type="number" dir="ltr" step="1" min="-2000" max="2000" value="${h(num(m.offsetX))}"${follows ? " disabled" : ""}>`, "Negative is to the left.")
              + field("xbTgOffY", "Moved down, in pixels", `<input id="xbTgOffY" type="number" dir="ltr" step="1" min="-2000" max="2000" value="${h(num(m.offsetY))}"${follows ? " disabled" : ""}>`, "Negative is up."))
          + `</fieldset>`)
      + (how === "covers" ? `<label class="xbCheck"><input id="xbTgOutside" type="checkbox"${d.closeWhenClickOverlay !== false ? " checked" : ""}> ${h(t("A click outside it closes it"))}</label>` : "")
      + field("xbTgFx", "How it appears", `<select id="xbTgFx">${options([["NONE", t("At once")], ["FADE_IN", t("Fades in")], ["FLOAT_IN", t("Floats up")], ["FLY_IN", t("Flies in")], ["ZOOM_IN", t("Grows")], ["WIPE_IN", t("Wipes in")]], fx === "SPIN_IN" ? "ZOOM_IN" : fx)}</select>`, "A reader who asks for less motion sees it at once.")
      // Where it comes from and how quickly (`effect.option`, ADR-361 §5.35): of 2,157 windows' effects read, a side
      // is named in 420 (578 are one of the three that move), a pace in 1,539.
      + (/^(FLOAT_IN|FLY_IN|WIPE_IN)$/.test(fx) ? field("xbTgFxFrom", "Comes in from", `<select id="xbTgFxFrom">${options([["", t("As it usually does")], ["BOTTOM", t("Below")], ["TOP", t("Above")], ["LEFT", t("The left")], ["RIGHT", t("The right")]], fxOpt.direction || "")}</select>`) : "")
      + (fx !== "NONE" ? field("xbTgFxPace", "Pace", `<select id="xbTgFxPace">${options([["DEFAULT", t("Quick")], ["GENTLE", t("Gentle")], ["SLOW", t("Slow")], ["MOLASSES", t("Very slow")], ["WOBBLY", t("With a bounce")]], fxOpt.configType || "DEFAULT")}</select>`) : "");
  }

  /**
   * A window's background (ADR-361 §5.35): a colour of its own, and a picture on this server and how it fills the
   * window — `dialogBackground`, which the page has drawn since step 42 and the builder did not set.
   */
  function windowLookSettings(d) {
    const bg = isObject(d.dialogBackground) ? d.dialogBackground : {};
    const own = hexColour(bg.color);
    const im = isObject(bg.image) ? bg.image : {};
    const pic = String(im.url || im.originalUrl || "").trim();
    const fits = [["fill", t("Covers the window")], ["fit", t("Fits inside the window")], ["center", t("At its own size, in the middle")], ["tile", t("Repeated across the window")], ["stretch", t("Stretched to the window")]];
    return `<fieldset class="xbWhen"><legend>${h(t("Background"))}</legend>`
      + `<label class="xbCheck"><input id="xbTgWinBgOwn" type="checkbox"${own ? " checked" : ""} aria-describedby="xbTgWinBgOwn-hint"> ${h(t("A colour of its own"))}</label>`
      + `<p class="xbHint" id="xbTgWinBgOwn-hint">${h(t("It starts white; choose the colour under it."))}</p>`
      + `<div id="xbTgWinBgBox"${own ? "" : " hidden"}>` + field("xbTgWinBg", "Background colour", `<input id="xbTgWinBg" type="color" value="${h(own || "#ffffff")}">`) + `</div>`
      + picField("xbTgWinPic", "Background picture address", pic, () => field("xbTgWinFit", "How the picture fits", `<select id="xbTgWinFit">${options(fits, fits.some(([v]) => v === bg.fillType) ? bg.fillType : "fill")}</select>`))
      + `</fieldset>`;
  }

  /**
   * What a window asks before it closes (step 42): nothing; a box *Don't show this again*; or a box that must be ticked
   * before it closes at all. The box's words, a button and how the two sit are the author's.
   */
  function windowAskSettings(d) {
    if (d.mode === "ANCHORED") return "";
    const a = X.dialogAsks(d);
    const kind = !a ? "none" : a.confirm ? "confirm" : "hide";
    const lay = a ? a.layout : "BUTTON_INLINE";
    return `<fieldset class="xbWhen"><legend>${h(t("Before it closes"))}</legend>`
      + field("xbTgAsk", "It asks", `<select id="xbTgAsk">${options([["none", t("Nothing")], ["hide", t("Don't show this again")], ["confirm", t("A box to tick before it closes")]], kind)}</select>`)
      + (a ? field("xbTgAskText", "The box's words", `<input id="xbTgAskText" type="text" value="${h(a.text)}" translate="no" placeholder="${h(t(a.confirm ? "I have read this and agree" : "Don't show this again"))}">`, "Left empty, the words shown are the ones in grey.")
        + field("xbTgAskLay", "Its button", `<select id="xbTgAskLay">${options([["BUTTON_INLINE", t("Beside the box, where there is room")], ["BUTTON_BLOCK", t("Under the box, as wide as the window")], ["NO_BUTTON", t("No button")]], lay)}</select>`)
        + (lay === "NO_BUTTON" ? "" : field("xbTgAskGo", "The button's words", `<input id="xbTgAskGo" type="text" value="${h(a.button)}" translate="no" placeholder="${h(t("Okay"))}">`))
        + (a.confirm ? `<label class="xbCheck"><input id="xbTgAskAlways" type="checkbox"${a.always ? " checked" : ""}> ${h(t("Opens on every visit, even once confirmed"))}</label>` : "")
        : "")
      + `</fieldset>`;
  }

  /** A view's colours (step 43): its own background and text, or the section's; and its picture and how it fits (step 73). */
  function viewLookSettings(v) {
    const bg = hexColour(v.backgroundColor), ink = hexColour(v.textColor);
    const own = !!(v.backgroundColor || v.textColor);
    const kept = c => typeof c === "string" && c && !hexColour(c) ? t("Kept as it came: {0}. Choosing a colour replaces it.", c) : "";
    const im = isObject(v.backgroundIMage) ? v.backgroundIMage : {};
    const pic = String(im.url || im.originalUrl || "").trim();
    return `<label class="xbCheck"><input id="xbTgViewOwn" type="checkbox"${own ? " checked" : ""}> ${h(t("Colours of its own"))}</label>`
      + `<div id="xbTgViewColours"${own ? "" : " hidden"}>`
      + field("xbTgViewBg", "Background colour", `<input id="xbTgViewBg" type="color" value="${h(bg || "#ffffff")}">`, kept(v.backgroundColor))
      + field("xbTgViewInk", "Text colour", `<input id="xbTgViewInk" type="color" value="${h(ink || "#1a1a1a")}">`, kept(v.textColor))
      + `<p class="xbHint" id="xbTgViewRead" aria-live="polite">${h(own && bg && ink ? readability(bg, ink) : "")}</p></div>`
      + picField("xbTgViewPic", "Background picture address", pic, () => field("xbTgViewFit", "How the picture fits", `<select id="xbTgViewFit">${options([["fill", t("Covers the view")], ["fit", t("Fits inside the view")], ["center", t("At its own size, in the middle")], ["stretch", t("Stretched to the view")]], ["fit", "center", "stretch"].includes(v.backgroundPosition) ? v.backgroundPosition : "fill")}</select>`));
  }

  /** A card's state's style as the format writes it (`DEFAULT` or `HOVER`), its border unwrapped from `border.border`. */
  function cardStyleOf(c, state) {
    const bs = isObject(c[state]) && isObject(c[state].backgroundStyle) ? c[state].backgroundStyle : {};
    const bg = isObject(bs.background) ? bs.background : {};
    let line = isObject(bs.border) ? bs.border : {};
    if (isObject(line.border)) line = line.border;
    const str = v => (typeof v === "string" && v.trim() && v.trim() !== "rgba(0,0,0,0)" ? v.trim() : "");
    return { bs, bg, line, fill: str(bg.color), ink: str(bs.textColor), lineWidth: Math.round(parseFloat(line.width) || 0), lineColour: str(line.color) };
  }

  /**
   * A card's look at rest (step 46) or when pointed at or focused (step 68): a colour of its own, a picture from this
   * server and how it is placed, its text's colour, its border, and at rest its corners. A colour the colour field
   * cannot show is named and kept until one is chosen, as a view's is. What the pointed-at face leaves unset is as at
   * rest. The text and fill are said where they are hard to read together.
   */
  function cardLookSettings(c, state = "DEFAULT") {
    const rest = state === "DEFAULT";
    const P = rest ? "xbCard" : "xbCardH";
    // Its field ids, built so that no part of one reads as a word to translate.
    const id = k => P + k[0].toUpperCase() + k.slice(1);
    const { bs, bg, fill: colourNow, ink, lineWidth, lineColour } = cardStyleOf(c, state);
    const hex = hexColour(colourNow);
    const pic = isObject(bg.image) && typeof bg.image.url === "string" ? bg.image.url : "";
    const r = isObject(bs.borderRadius) && Array.isArray(bs.borderRadius.number) && bs.borderRadius.unit !== "%" ? bs.borderRadius.number[0] : null;
    const kept = v => (v && !hexColour(v) ? t("Kept as it came: {0}. Choosing a colour replaces it.", v) : "");
    return `<fieldset class="xbWhen"><legend>${h(t(rest ? "Its look" : "Its look when pointed at or focused"))}</legend>`
      + (rest ? "" : `<p class="xbHint">${h(t("What is not set here stays as it is at rest."))}</p>`)
      + `<label class="xbCheck"><input id="${id("bgOn")}" type="checkbox"${colourNow ? " checked" : ""}> ${h(t("Fill with a colour"))}</label>`
      + (colourNow ? field(`${id("bg")}`, "Colour", `<input id="${id("bg")}" type="color" value="${h(hex || "#ffffff")}" aria-describedby="${id("read")}">`, kept(colourNow)) : "")
      + picField(`${id("pic")}`, "Background picture address", pic, () => field(`${id("fit")}`, "How the picture fits", `<select id="${id("fit")}">${options([["fill", t("Covers the card")], ["fit", t("Fits inside the card")], ["center", t("At its own size, in the middle")], ["stretch", t("Stretched to the card")]], ["fit", "center", "stretch"].includes(bg.fillType) ? bg.fillType : "fill")}</select>`))
      + `<label class="xbCheck"><input id="${id("inkOn")}" type="checkbox"${ink ? " checked" : ""}> ${h(t("Text in a colour of its own"))}</label>`
      + (ink ? field(`${id("ink")}`, "Text colour", `<input id="${id("ink")}" type="color" value="${h(hexColour(ink) || "#1a1a1a")}" aria-describedby="${id("read")}">`, kept(ink)) : "")
      // Under the text colour it is about, as a warning rather than help (ux review 2026-12-24, A3).
      + `<p class="xbHint xbWarnHint" id="${id("read")}" aria-live="polite">${h(cardReadability(c, state))}</p>`
      + field(`${id("lineW")}`, "Border width, in pixels", `<input id="${id("lineW")}" type="number" min="0" max="20" step="1" value="${lineWidth}">`)
      + (lineWidth > 0 ? field(`${id("lineC")}`, "Border colour", `<input id="${id("lineC")}" type="color" value="${h(hexColour(lineColour) || "#6a6a6a")}">`, kept(lineColour)) : "")
      + (rest ? field("xbCardRound", "Rounded corners, in pixels", `<input id="xbCardRound" type="number" min="0" max="200" step="1" value="${Number.isFinite(Number(r)) && r !== null ? Number(r) : ""}" placeholder="4">`) : "")
      + `</fieldset>`;
  }

  /** Whether a card state's text reads on its fill, each falling back to the resting one and then to the page's. */
  function cardReadability(c, state) {
    const here = cardStyleOf(c, state), atRest = cardStyleOf(c, "DEFAULT");
    const fill = hexColour(here.fill) || hexColour(atRest.fill) || (here.fill || atRest.fill ? "" : "#ffffff");
    const ink = hexColour(here.ink) || hexColour(atRest.ink);
    return fill && ink ? readability(fill, ink) : "";
  }

  /** Whether an accordion's header text reads on its closed and open colours, where all are colours the builder reads. */
  function accReadability(hd) {
    const ink = hexColour(isObject(hd.textStyle) ? hd.textStyle.color : "");
    const said = [];
    if (ink) for (const bg of [hexColour(hd.collapsedColor), hexColour(hd.expandedColor)]) {
      const s = bg ? readability(bg, ink) : "";
      if (s) { said.push(s); break; }
    }
    // The header's own open and closed marks against the colour each is shown on, at 3 to 1 for a graphic (ux review
    // 2026-12-24, A4: authored marks at 1.26 and 1.77 to 1 were all but invisible and nothing said so). A mark with no
    // colour of its own is drawn in the text's.
    const markOf = icon => hexColour(isObject(icon) && isObject(icon.properties) ? icon.properties.color : "") || ink;
    let worst = 21;
    for (const [icon, bg] of [[hd.expandIcon, hd.collapsedColor], [hd.collapseIcon, hd.expandedColor]]) {
      const m = isObject(icon) && icon.svg ? markOf(icon) : "", b = hexColour(bg);
      if (m && b) worst = Math.min(worst, contrastOf(b, m));
    }
    // With the way out: the builder has no colour of its own for a mark, so the headers' colours are what can change (A4).
    if (worst < 3) said.push(t("The open or closed mark is hard to see: {0} to 1. A mark needs at least 3 to 1.", ratioText(worst)),
      t("Choose header colours further from the mark's colour."));
    return said;
  }
  /** Each sentence in a node of its own: the page translates a node's text whole, and two sentences joined match no key. */
  const accReadHtml = hd => accReadability(hd).map(x => `<span>${h(x)}</span>`).join(" ");
  const accReadNodes = hd => accReadability(hd).flatMap((x, i) => { const sp = document.createElement("span"); sp.textContent = x; return i ? [" ", sp] : [sp]; });

  /**
   * A field redrawn after its change takes the focus back — unless the change was committed by Tab, when the focus
   * goes on to the next (or, with Shift, the previous) control, as the reader asked (ux review 29: one Tab was lost
   * after a picture's address).
   */
  let lastTab = null;
  document.addEventListener("keydown", e => { if (e.key === "Tab") lastTab = { id: document.activeElement && document.activeElement.id, back: e.shiftKey, at: Date.now() }; }, true);
  function refocus(id) {
    const el = $(id);
    if (!el) return;
    const tab = lastTab && lastTab.id === id && Date.now() - lastTab.at < 1500 ? lastTab : null;
    lastTab = null;
    if (tab) {
      const all = [...document.querySelectorAll("#xbSettings :is(input, select, textarea, button, [tabindex='0']):not([disabled])")].filter(x => x.offsetParent !== null && x.tabIndex >= 0);
      const i = all.indexOf(el);
      const to = i < 0 ? null : all[i + (tab.back ? -1 : 1)];
      if (to) { to.focus(); return; }
    }
    el.focus();
  }

  /**
   * A picture's address field: the hint says why a picture will not be shown — on another site, or not an address at
   * all — in the warning's colour, and the field is marked invalid (ux review 29). `fit` is drawn only for a picture
   * that will be shown.
   */
  const badPic = v => !!v && !/^(https?:\/\/|\/|\$\{appResourceUrl\})/i.test(v);
  function picField(fid, label, pic, fit) {
    const bad = badPic(pic), off = !bad && offSite(pic);
    const hint = bad ? "This is not a picture address. Write one that starts with https:// or /."
      : off ? "This picture is on another site and will not be shown." : "A picture on this server. One on another site is not shown.";
    let html = field(fid, label, `<input id="${fid}" type="url" value="${h(pic)}" translate="no"${bad || off ? ' aria-invalid="true"' : ""}>`, hint);
    if (bad || off) html = html.replace(`class="xbHint" id="${fid}-hint"`, `class="xbHint xbWarnHint" id="${fid}-hint"`);
    return html + (pic && !bad && !off ? fit() : "");
  }

  /** An address on another site than this one (a picture there is not shown). */
  function offSite(url) {
    if (!url || /^\$\{appResourceUrl\}/.test(url)) return false;
    try { return new URL(url, location.href).origin !== location.origin; } catch { return false; }
  }

  function wireCardLook(on, c) {
    wireCardState(on, c, "DEFAULT");
    if (isObject(c.HOVER) && c.HOVER.enable === true) wireCardState(on, c, "HOVER");
    const bs = () => {
      c.DEFAULT = isObject(c.DEFAULT) ? c.DEFAULT : { enable: true };
      return (c.DEFAULT.backgroundStyle = isObject(c.DEFAULT.backgroundStyle) ? c.DEFAULT.backgroundStyle : {});
    };
    on("xbCardRound", "change", el => {
      const n = Math.round(Number(el.value));
      if (el.value === "") { delete bs().borderRadius; return; }
      if (!Number.isFinite(n) || n < 0 || n > 200) { const r = bs().borderRadius; el.value = isObject(r) && Array.isArray(r.number) ? r.number[0] ?? "" : ""; return; }
      bs().borderRadius = { number: [n, n, n, n], unit: "px" };
    });
  }

  /** A card state's look fields (steps 46 and 68), written where Portal writes them: `<state>.backgroundStyle`. */
  function wireCardState(on, c, state) {
    const P = state === "DEFAULT" ? "xbCard" : "xbCardH";
    // Its field ids, built so that no part of one reads as a word to translate.
    const id = k => P + k[0].toUpperCase() + k.slice(1);
    const bs = () => {
      c[state] = isObject(c[state]) ? c[state] : { enable: true };
      return (c[state].backgroundStyle = isObject(c[state].backgroundStyle) ? c[state].backgroundStyle : {});
    };
    const bg = () => { const s = bs(); return (s.background = isObject(s.background) ? s.background : { color: "", fillType: "fill", image: { url: "" } }); };
    // The border as one level, as most of the corpus writes it, whatever shape it came in.
    const line = () => {
      const s = bs();
      const was = isObject(s.border) ? (isObject(s.border.border) ? s.border.border : s.border) : {};
      return (s.border = { type: "solid", color: "", width: "0px", ...was });
    };
    // Choices that change which fields there are draw them again, the focus kept on the choice.
    const again = id => requestAnimationFrame(() => { drawSettings(); refocus(id); });
    const said = () => { const el = $(`${id("read")}`); if (el) el.textContent = cardReadability(c, state); };
    on(`${id("bgOn")}`, "change", el => { bg().color = el.checked ? "#ffffff" : ""; again(`${id("bgOn")}`); });
    on(`${id("bg")}`, "change", el => { bg().color = el.value; said(); });
    on(`${id("pic")}`, "change", el => {
      const b = bg();
      b.image = { ...(isObject(b.image) ? b.image : {}), url: el.value.trim() };
      if (!b.fillType) b.fillType = "fill";
      again(`${id("pic")}`);
    });
    on(`${id("fit")}`, "change", el => { bg().fillType = el.value; });
    on(`${id("inkOn")}`, "change", el => { if (el.checked) bs().textColor = "#1a1a1a"; else delete bs().textColor; again(`${id("inkOn")}`); });
    on(`${id("ink")}`, "change", el => { bs().textColor = el.value; said(); });
    on(`${id("lineW")}`, "change", el => {
      const n = Math.round(Number(el.value));
      if (!Number.isFinite(n) || n < 0 || n > 20) { el.value = String(cardStyleOf(c, state).lineWidth); return; }
      if (n === 0) delete bs().border;
      else { const l = line(); l.width = `${n}px`; if (!l.color) l.color = "#6a6a6a"; }
      again(`${id("lineW")}`);
    });
    on(`${id("lineC")}`, "change", el => { line().color = el.value; });
  }

  /** A view's layout at a medium or phone size: the larger one it follows, or its own (step 43), as a window's. */
  function viewLayoutSettings(v, at) {
    if (at === "LARGE") return "";
    return `<fieldset class="xbWhen"><legend>${h(t(at === "MEDIUM" ? "Layout on medium screens" : "Layout on phones"))}</legend>`
      + (X.viewLayoutFollows(v, at)
        ? `<p class="xbHint">${h(t(at === "SMALL" ? "The view's widgets are read top to bottom at this size, in the larger layout's order." : "The view's widgets are placed as in the larger layout at this size."))}</p>`
          + `<button type="button" id="xbTgViewLayOwn">${h(t("Give this size its own layout"))}</button>`
        : `<p class="xbHint">${h(t("The view's widgets have a layout of their own at this size. Widgets added here are placed only at this size."))}</p>`
          + putBackField(X.missingIn(raw(), v.layout, at))
          + followButton("xbTgViewLayFollow", v.layout[at]))
      + `</fieldset>`;
  }

  function windowLayoutSettings(d, at) {
    if (at === "LARGE") return "";
    return `<fieldset class="xbWhen"><legend>${h(t(at === "MEDIUM" ? "Layout on medium screens" : "Layout on phones"))}</legend>`
      + (X.dialogLayoutFollows(d, at)
        ? `<p class="xbHint">${h(t("The window's widgets are placed as in the larger layout at this size."))}</p>`
          + `<button type="button" id="xbTgWinLayOwn">${h(t("Give this size its own layout"))}</button>`
        : `<p class="xbHint">${h(t("The window's widgets have a layout of their own at this size. Widgets added here are placed only at this size."))}</p>`
          + putBackField(X.missingIn(raw(), d.layout, at))
          + followButton("xbTgWinLayFollow", d.layout[at]))
      + `</fieldset>`;
  }

  /** A container's contents at the size they are edited at: their own layout there, or the larger one they follow. */
  function heldSizeSettings() {
    if (heldSize() === "LARGE") return "";
    const which = heldSize() === "MEDIUM" ? t("Medium screens") : t("Phones");
    return `<fieldset class="xbWhen"><legend>${h(which)}</legend>`
      + (heldFollowing()
        ? `<p class="xbHint">${h(t("What it holds follows the larger layout at this size."))}</p>`
          + `<button type="button" id="xbTgHeldOwn">${h(t("Give this size its own layout"))}</button>`
        : `<p class="xbHint">${h(t("What it holds has a layout of its own at this size. Widgets added here are placed only at this size."))}</p>`
          + putBackField(X.missingIn(raw(), sizesHere(), heldSize()))
          + followButton("xbTgHeldFollow", pageLayoutId()))
      + `</fieldset>`;
  }

  /**
   * How wide a window is shown on the screen size being edited, where that is narrower than its width: the reader opens
   * a window no wider than 96 % of the screen (ux review 9, W1).
   */
  function windowShown(at, width) {
    if (at === "LARGE" || !width) return "";
    const screen = at === "SMALL" ? 390 : 820, shown = Math.round(screen * 0.96);
    return width > shown ? `<p class="xbHint" id="xbTgWinShown">${h(t(at === "SMALL" ? "On a phone {0} px wide it is shown {1} px wide." : "On a medium screen {0} px wide it is shown {1} px wide.", screen, shown))}</p>` : "";
  }

  /** What the page shows at another size and not at this one, offered back (ADR-361 §5.35 step 16). */
  function putBackField(missing) {
    if (!missing.length) return "";
    return field("xbTgMissing", "Shown at another size, not here", `<select id="xbTgMissing">${missing.map(x =>
      `<option value="${h(x.id)}" translate="no">${h(pickName(x.id))}</option>`).join("")}</select>`)
      + `<div class="xbActions"><button type="button" id="xbTgPutBack">${h(t("Put back at this size"))}</button></div>`;
  }

  /** A widget's name with what a Text says, so that several Texts are told apart in a list (ux review 12, 21-a). */
  function pickName(id) {
    const w = itemOf(id);
    const base = labelOf(w);
    const said = w && X.kindOf(w.uri) === "common/text" && isObject(w.config) ? D.stripTags(String(w.config.text || "")).replace(/\s+/g, " ").trim() : "";
    return said && said !== base ? `${base} – ${said.length > 40 ? `${said.slice(0, 39)}…` : said}` : base;
  }

  /** The page's layout at the size being edited: its own, or the larger one's it follows. */
  function sizeSettings(p) {
    if (size() === "LARGE") return "";
    const own = isObject(p.layout) && p.layout[size()];
    const which = size() === "MEDIUM" ? t("Medium screens") : t("Phones");
    return `<fieldset class="xbWhen"><legend>${h(which)}</legend>`
      + (own
        ? `<p class="xbHint">${h(t("This size has a layout of its own. Widgets added here are placed only at this size."))}</p>`
          + putBackField(X.missingAt(raw(), S.page, size()))
          + followButton("xbTgFollow", p.layout[size()])
        : `<p class="xbHint">${h(t(size() === "SMALL" ? "Phones show the larger layout one widget under another, each the full width." : "Medium screens show the large layout, narrower."))}</p>`
          + `<button type="button" id="xbTgOwn">${h(t("Give this size its own layout"))}</button>`)
      + `</fieldset>`;
  }

  function wireTarget() {
    if (S.screen) {
      $("xbTgBack")?.addEventListener("click", leaveScreen);
      $("xbTgOther")?.addEventListener("click", () => { editScreen(S.screen.group, S.screen.screen, S.screen.part === "panel" ? "main" : "panel"); $("xbTgOther")?.focus(); });
      return;
    }
    $("xbTgPutBack")?.addEventListener("click", () => {
      const id = $("xbTgMissing").value;
      const w = itemOf(id);
      if (!w) return;
      snapshot();
      if (!X.putBackIn(raw(), sizesHere(), sizeHere(), id)) return;
      chosen = id;
      changed(t("“{0}” put back at this size. Not saved yet.", labelOf(w)));
      drawSettings();
      focusShield(id);
    });
    $("xbTgOwn")?.addEventListener("click", () => {
      snapshot();
      X.ownLayout(raw(), S.page, size());
      changed(size() === "MEDIUM" ? "Medium screens now have a layout of their own, a copy of the larger one. Not saved yet." : "Phones now have a layout of their own, a copy of the larger one. Not saved yet.");
      drawSettings();
      $("xbTgFollow")?.focus();
    });
    $("xbTgFollow")?.addEventListener("click", () => {
      snapshot();
      const gone = X.followLayout(raw(), S.page, size());
      tidy();
      changed(gone.length === 1 ? "This size follows the larger layout again; the one widget placed only here was removed. Not saved yet."
        : gone.length ? t("This size follows the larger layout again; {0} widgets placed only here were removed. Not saved yet.", gone.length)
        : "This size follows the larger layout again. Not saved yet.");
      drawSettings();
      $("xbTgOwn")?.focus();
    });
    const on = (id, fn) => $(id)?.addEventListener("change", e => { snapshot(); fn(e.target); changed(""); });
    if (S.held) {
      $("xbTgHeldOwn")?.addEventListener("click", () => {
        snapshot();
        X.ownWidgetLayout(raw(), S.held.widget, S.held.slot, heldSize());
        changed(heldSize() === "MEDIUM" ? "What it holds now has a layout of its own on medium screens, a copy of the larger one. Not saved yet."
          : "What it holds now has a layout of its own on phones, a copy of the larger one. Not saved yet.");
        drawSettings();
        $("xbTgHeldFollow")?.focus();
      });
      $("xbTgHeldFollow")?.addEventListener("click", () => {
        snapshot();
        const gone = X.followWidgetLayout(raw(), S.held.widget, S.held.slot, heldSize());
        tidy();
        changed(gone.length === 1 ? "This size follows the larger layout again; the one widget placed only here was removed. Not saved yet."
          : gone.length ? t("This size follows the larger layout again; {0} widgets placed only here were removed. Not saved yet.", gone.length)
          : "This size follows the larger layout again. Not saved yet.");
        drawSettings();
        $("xbTgHeldOwn")?.focus();
      });
      $("xbTgBack")?.addEventListener("click", leaveHeld);
      wireCtlOrder(raw().widgets[S.held.widget]);
      $("xbSettings").onkeydown = null;
      return;
    }
    if (S.band) {
      const b = raw()[S.band];
      on("xbTgBandH", el => {
        const asked = Number(el.value);
        const n = Math.min(400, Math.max(20, Math.round(asked || 75)));
        el.value = n;
        b.height = { ...(isObject(b.height) ? b.height : {}), LARGE: n };
        // A height outside 20 to 400 is put inside it, and said (step 4 ux review 1).
        if (asked !== n) tell(t("The height is {0} pixels: it is from 20 to 400.", n));
      });
      const said = note => { $("xbTgBandRead").textContent = note || readability($("xbTgBandBg").value, $("xbTgBandInk").value); };
      // A background chosen keeps its text readable: text that would fall below 4.5 to 1 turns near-black or white.
      const fitInk = () => {
        const bg = $("xbTgBandBg").value;
        if (contrastOf(bg, $("xbTgBandInk").value) >= 4.5) return "";
        $("xbTgBandInk").value = inkFor(bg);
        b.textColor = $("xbTgBandInk").value;
        const hard = readability(bg, $("xbTgBandInk").value);
        // Neither black nor white reaches 4.5 to 1 on a mid grey: the best of them is taken, and said not to be enough.
        if (hard) return t($("xbTgBandInk").value === "#ffffff" ? "The text colour is now white, the most readable here." : "The text colour is now black, the most readable here.") + " " + hard;
        return t($("xbTgBandInk").value === "#ffffff" ? "The text colour is now white, so that it can be read." : "The text colour is now black, so that it can be read.");
      };
      on("xbTgBandOwn", el => {
        $("xbTgBandColours").hidden = !el.checked;
        if (el.checked) {
          b.backgroundColor = $("xbTgBandBg").value;
          b.textColor = $("xbTgBandInk").value;
          said(fitInk());
        } else { delete b.backgroundColor; delete b.textColor; }
      });
      on("xbTgBandBg", el => { b.backgroundColor = el.value; if (!hexColour(b.textColor)) b.textColor = $("xbTgBandInk").value; said(fitInk()); });
      on("xbTgBandInk", el => { b.textColor = el.value; if (!hexColour(b.backgroundColor)) b.backgroundColor = $("xbTgBandBg").value; said(""); });
      on("xbTgBandSticky", el => { b.sticky = el.checked; });
      $("xbTgBack")?.addEventListener("click", leaveBand);
      // Escape in its settings goes back to the page, as Back does; the focus arrives here on the first field.
      $("xbSettings").onkeydown = e => { if (e.key === "Escape" && !e.target.closest("select")) { e.preventDefault(); leaveBand(); } };
      return;
    }
    if (S.view) {
      const v = raw().views[S.view.view];
      const at = size();
      on("xbTgName", el => { v.label = el.value.trim() || v.id; });
      // Its colours, kept readable as a band's are (step 43).
      const said = note => { $("xbTgViewRead").textContent = note || readability($("xbTgViewBg").value, $("xbTgViewInk").value); };
      const fitInk = () => {
        const bg = $("xbTgViewBg").value;
        if (contrastOf(bg, $("xbTgViewInk").value) >= 4.5) return "";
        $("xbTgViewInk").value = inkFor(bg);
        v.textColor = $("xbTgViewInk").value;
        const hard = readability(bg, $("xbTgViewInk").value);
        if (hard) return t($("xbTgViewInk").value === "#ffffff" ? "The text colour is now white, the most readable here." : "The text colour is now black, the most readable here.") + " " + hard;
        return t($("xbTgViewInk").value === "#ffffff" ? "The text colour is now white, so that it can be read." : "The text colour is now black, so that it can be read.");
      };
      on("xbTgViewOwn", el => {
        $("xbTgViewColours").hidden = !el.checked;
        if (el.checked) { v.backgroundColor = $("xbTgViewBg").value; v.textColor = $("xbTgViewInk").value; said(fitInk()); }
        else { delete v.backgroundColor; delete v.textColor; }
      });
      on("xbTgViewBg", el => { v.backgroundColor = el.value; if (!hexColour(v.textColor)) v.textColor = $("xbTgViewInk").value; said(fitInk()); });
      on("xbTgViewInk", el => { v.textColor = el.value; if (!hexColour(v.backgroundColor)) v.backgroundColor = $("xbTgViewBg").value; said(""); });
      // Its picture (step 73): an address typed replaces the one it came with; emptied, the picture goes.
      on("xbTgViewPic", el => {
        const url = el.value.trim();
        if (url) {
          const was = isObject(v.backgroundIMage) ? v.backgroundIMage : {};
          v.backgroundIMage = was.url === url || was.originalUrl === url ? { ...was, url } : { url };
          if (!v.backgroundPosition) v.backgroundPosition = "fill";
        } else delete v.backgroundIMage;
        requestAnimationFrame(() => { drawSettings(); $("xbTgViewPic")?.focus(); });
      });
      on("xbTgViewFit", el => { v.backgroundPosition = el.value; });
      $("xbTgViewLayOwn")?.addEventListener("click", () => {
        snapshot();
        X.ownViewLayout(raw(), S.view.view, at);
        changed(at === "MEDIUM" ? "The view's widgets now have a layout of their own on medium screens, a copy of the larger one. Not saved yet."
          : "The view's widgets now have a layout of their own on phones, a copy of the larger one. Not saved yet.");
        drawSettings();
        $("xbTgViewLayFollow")?.focus();
      });
      $("xbTgViewLayFollow")?.addEventListener("click", () => {
        snapshot();
        const gone = X.followViewLayout(raw(), S.view.view, at);
        tidy();
        changed(gone.length === 1 ? "This size follows the larger layout again; the one widget placed only here was removed. Not saved yet."
          : gone.length ? t("This size follows the larger layout again; {0} widgets placed only here were removed. Not saved yet.", gone.length)
          : "This size follows the larger layout again. Not saved yet.");
        drawSettings();
        $("xbTgViewLayOwn")?.focus();
      });
      $("xbTgBack")?.addEventListener("click", leaveView);
      $("xbTgRemove")?.addEventListener("click", removeView);
      $("xbSettings").onkeydown = null;
      return;
    }
    if (S.window) {
      const d = raw().dialogs[S.window];
      const at = S.editSize || "LARGE";
      const refuse = (input, text) => {
        let why = $(`${input.id}-why`);
        if (!text) { input.removeAttribute("aria-invalid"); input.removeAttribute("aria-describedby"); why?.remove(); return; }
        if (!why) { why = document.createElement("p"); why.className = "xbFieldError"; why.id = `${input.id}-why`; input.insertAdjacentElement("afterend", why); }
        why.textContent = text;
        input.setAttribute("aria-invalid", "true");
        input.setAttribute("aria-describedby", why.id);
      };
      const resize = () => {
        if (X.dialogFollows(d, at)) return;
        const wIn = $("xbTgW"), hIn = $("xbTgH");
        const w = Number(wIn.value), hh = Number(hIn.value);
        const okW = wIn.value !== "" && w >= 120 && w <= 2000, okH = hIn.value !== "" && hh >= 80 && hh <= 2000;
        refuse(wIn, okW ? "" : t("Enter a width from {0} to {1}.", (120).toLocaleString(document.documentElement.lang || undefined), (2000).toLocaleString(document.documentElement.lang || undefined)));
        refuse(hIn, okH ? "" : t("Enter a height from {0} to {1}.", (80).toLocaleString(document.documentElement.lang || undefined), (2000).toLocaleString(document.documentElement.lang || undefined)));
        if (!okW || !okH) { tell(t("The window's size was not changed.")); return; }
        const m = X.ownDialogSize(d, at);
        m.width = `${Math.round(w)}px`;
        m.height = `${Math.round(hh)}px`;
        const name = D.stripTags(d.label || "") || d.id;
        tell(t(at === "SMALL" ? "The window “{0}” is {1} × {2} px on phones. Not saved yet." : at === "MEDIUM" ? "The window “{0}” is {1} × {2} px on medium screens. Not saved yet." : "The window “{0}” is {1} × {2} px. Not saved yet.", name, Math.round(w), Math.round(hh)));
        // What a phone or a medium screen shows of the new width, said again under the fields (ux review 10, W1).
        $("xbTgWinShown")?.remove();
        const shown = windowShown(at, Math.round(w));
        if (shown) hIn.closest(".xbField")?.insertAdjacentHTML("afterend", shown);
      };
      on("xbTgName", el => { d.label = el.value.trim() || d.id; });
      on("xbTgW", resize); on("xbTgH", resize);
      $("xbTgWinOwn")?.addEventListener("click", () => {
        snapshot();
        X.ownDialogSize(d, at);
        changed(at === "MEDIUM" ? "The window now has a size of its own on medium screens. Not saved yet." : "The window now has a size of its own on phones. Not saved yet.");
        drawSettings();
        $("xbTgW")?.focus();
      });
      $("xbTgWinFollow")?.addEventListener("click", () => {
        snapshot();
        X.followDialogSize(d, at);
        changed("The window takes the larger size again at this size. Not saved yet.");
        drawSettings();
        $("xbTgWinOwn")?.focus();
      });
      $("xbTgWinLayOwn")?.addEventListener("click", () => {
        snapshot();
        X.ownDialogLayout(raw(), d.id || S.window, at);
        changed(at === "MEDIUM" ? "The window's widgets now have a layout of their own on medium screens, a copy of the larger one. Not saved yet."
          : "The window's widgets now have a layout of their own on phones, a copy of the larger one. Not saved yet.");
        drawSettings();
        $("xbTgWinLayFollow")?.focus();
      });
      $("xbTgWinLayFollow")?.addEventListener("click", () => {
        snapshot();
        const gone = X.followDialogLayout(raw(), d.id || S.window, at);
        tidy();
        changed(gone.length === 1 ? "This size follows the larger layout again; the one widget placed only here was removed. Not saved yet."
          : gone.length ? t("This size follows the larger layout again; {0} widgets placed only here were removed. Not saved yet.", gone.length)
          : "This size follows the larger layout again. Not saved yet.");
        drawSettings();
        $("xbTgWinLayOwn")?.focus();
      });
      on("xbTgSplash", el => { d.isSplash = el.checked; });
      // How and where it opens, and what it asks (ADR-361 §5.35 step 42). A choice that changes which fields there are
      // draws the settings again, the focus kept on it.
      const again = id => { drawSettings(); refocus(id); };
      $("xbTgOpens")?.addEventListener("change", e => {
        snapshot();
        d.mode = e.target.value === "anchored" ? "ANCHORED" : "FIXED";
        d.blockPage = e.target.value === "covers";
        changed(e.target.value === "anchored" ? "The window opens beside what opened it. Not saved yet."
          : e.target.value === "fixed" ? "The window opens in its place, and the page stays usable. Not saved yet."
          : "The window opens over the page, which waits until it is closed. Not saved yet.");
        again("xbTgOpens");
      });
      const placeAt = () => X.ownDialogSize(d, at);
      const said = (id, sentence) => $(id)?.addEventListener("change", () => tell(typeof sentence === "function" ? sentence($(id)) : sentence));
      on("xbTgPlace", el => { placeAt().position = el.value; });
      said("xbTgPlace", el => t("The window opens at “{0}”. Not saved yet.", el.selectedOptions[0] ? el.selectedOptions[0].textContent : el.value));
      for (const [id, k] of [["xbTgOffX", "offsetX"], ["xbTgOffY", "offsetY"]]) {
        $(id)?.addEventListener("change", () => {
          const el = $(id);
          const n = Number(el.value);
          if (el.value === "" || !Number.isFinite(n) || Math.abs(n) > 2000) {
            el.value = String(Math.round(Number(placeAt()[k]) || 0));
            tell(t("Between {0} and {1}. {2} was kept.", el.min, el.max, el.value), true);
            return;
          }
          snapshot();
          placeAt()[k] = Math.round(n);
          el.value = String(Math.round(n));
          changed(t("The window is moved {0} pixels. Not saved yet.", Math.round(n)));
        });
      }
      on("xbTgOutside", el => { d.closeWhenClickOverlay = el.checked; });
      said("xbTgOutside", el => el.checked ? "A click outside the window closes it. Not saved yet." : "A click outside the window leaves it open. Not saved yet.");
      // The kind changes and the side and pace stay; the settings are drawn again, as the side is asked only of an
      // effect that moves.
      // Its background (ADR-361 §5.35): a colour of its own or none, and a picture typed in, as a view's is (step 73).
      const winBg = () => (d.dialogBackground = isObject(d.dialogBackground) ? d.dialogBackground : { color: "", fillType: "fill", image: { url: "" } });
      on("xbTgWinBgOwn", el => { $("xbTgWinBgBox").hidden = !el.checked; winBg().color = el.checked ? $("xbTgWinBg").value : ""; });
      said("xbTgWinBgOwn", el => el.checked ? "The window has a background colour of its own. Not saved yet." : "The window takes the page's background. Not saved yet.");
      on("xbTgWinBg", el => { winBg().color = el.value; });
      on("xbTgWinPic", el => {
        const url = el.value.trim(), b = winBg();
        const was = isObject(b.image) ? b.image : {};
        b.image = !url ? { url: "" } : was.url === url || was.originalUrl === url ? { ...was, url } : { url };
        if (!b.fillType) b.fillType = "fill";
        requestAnimationFrame(() => { drawSettings(); $("xbTgWinPic")?.focus(); });
      });
      // Setting the picture is said, as the colour is (ux round 91, A12).
      said("xbTgWinPic", el => el.value.trim() ? "The window's picture was set. Not saved yet." : "The window's picture was taken away. Not saved yet.");
      on("xbTgWinFit", el => { winBg().fillType = el.value; });
      $("xbTgFx")?.addEventListener("change", e => {
        snapshot();
        const was = isObject(d.effect) && isObject(d.effect.option) ? d.effect.option : {};
        d.effect = { type: e.target.value, option: { direction: was.direction || null, configType: was.configType || "DEFAULT" } };
        changed("How the window appears was set. Not saved yet.");
        again("xbTgFx");
      });
      const fxOption = (k, v) => {
        if (!isObject(d.effect)) d.effect = { type: "NONE", option: {} };
        if (!isObject(d.effect.option)) d.effect.option = {};
        d.effect.option[k] = v;
      };
      on("xbTgFxFrom", el => fxOption("direction", el.value || null));
      said("xbTgFxFrom", "Where the window comes in from was set. Not saved yet.");
      on("xbTgFxPace", el => fxOption("configType", el.value));
      said("xbTgFxPace", "How quickly the window appears was set. Not saved yet.");
      $("xbTgAsk")?.addEventListener("change", e => {
        snapshot();
        const v = e.target.value;
        if (v === "none") d.interactionType = null;
        else {
          d.interactionType = d.interactionType || "BUTTON_INLINE";
          d.interactionStyles = isObject(d.interactionStyles) ? d.interactionStyles : { text: "", textSize: "13px", buttonText: "", buttonTextSize: "16px" };
          d.confirmBeforeClose = v === "confirm";
          if (typeof d.alwaysShowConfirmation !== "boolean") d.alwaysShowConfirmation = false;
        }
        changed(v === "none" ? "The window asks nothing before it closes. Not saved yet."
          : v === "confirm" ? "The window closes only once its box is ticked. Not saved yet."
          : "The window offers Don't show this again. Not saved yet.");
        again("xbTgAsk");
      });
      const styles = () => (d.interactionStyles = isObject(d.interactionStyles) ? d.interactionStyles : { text: "", textSize: "13px", buttonText: "", buttonTextSize: "16px" });
      on("xbTgAskText", el => { styles().text = el.value.trim(); });
      on("xbTgAskGo", el => { styles().buttonText = el.value.trim(); });
      $("xbTgAskLay")?.addEventListener("change", e => { snapshot(); d.interactionType = e.target.value; changed(""); again("xbTgAskLay"); });
      on("xbTgAskAlways", el => { d.alwaysShowConfirmation = el.checked; });
    } else {
      const p = raw().pages[S.page || X.read(raw()).home];
      if (!p) return;
      const name = () => D.stripTags(p.label || "") || p.id;
      on("xbTgName", el => { p.label = el.value.trim() || p.id; });
      $("xbTgUnder")?.addEventListener("change", e => {
        snapshot();
        const to = e.target.value || null;
        if (!X.placePage(raw(), p.id, to)) { tell(t("“{0}” cannot go there.", name()), true); drawSettings(); return; }
        const m2 = X.read(raw());
        changed(to ? t("“{0}” is now under “{1}” in the menu. Not saved yet.", name(), D.stripTags(m2.pages[to].label || "") || to) : t("“{0}” is now at the top of the menu. Not saved yet.", name()));
        drawSettings();
        $("xbTgUnder")?.focus();
      });
      for (const [btn, by] of [["xbTgEarlier", -1], ["xbTgLater", 1]]) {
        $(btn)?.addEventListener("click", () => {
          snapshot();
          if (!X.movePage(raw(), p.id, by)) return;
          changed(by < 0 ? t("“{0}” moved earlier in the menu. Not saved yet.", name()) : t("“{0}” moved later in the menu. Not saved yet.", name()));
          drawSettings();
          // The button pressed keeps the focus; at an end, where it is disabled now, the other one takes it.
          const back = $(btn);
          (back && !back.disabled ? back : $(by < 0 ? "xbTgLater" : "xbTgEarlier"))?.focus();
        });
      }
      $("xbTgUrl")?.addEventListener("change", e => {
        snapshot();
        p.linkUrl = e.target.value.trim();
        const bad = !!p.linkUrl && !X.linkAddress(p);
        changed(!p.linkUrl ? t("The link “{0}” has no address yet; the menu shows its name without a link. Not saved yet.", name())
          : bad ? "" : t("The link “{0}” opens {1}. Not saved yet.", name(), p.linkUrl));
        if (bad) tell(t("This is not an address a link can open; the menu shows the name without a link."), true);
        drawSettings();
        $("xbTgUrl")?.focus();
      });
      on("xbTgNewTab", el => { p.openTarget = el.checked ? "_blank" : "_self"; });
      on("xbTgHome", el => { if (el.checked) for (const x of Object.values(raw().pages)) if (isObject(x)) x.isDefault = x.id === p.id; });
      on("xbTgMenu", el => { p.isVisible = el.checked; });
      // Showing a header or footer there is none of makes it, empty; the page shows it from then on.
      for (const [which, Which] of [["header", "Header"], ["footer", "Footer"]]) {
        $(`xbTgShow${Which}`)?.addEventListener("change", e => {
          snapshot();
          const made = e.target.checked && ensureBand(which);
          p[which] = e.target.checked;
          changed(made ? (which === "header" ? "A header was added, empty, and this page shows it. Not saved yet." : "A footer was added, empty, and this page shows it. Not saved yet.")
            : e.target.checked ? (which === "header" ? "This page shows the header. Not saved yet." : "This page shows the footer. Not saved yet.")
            : which === "header" ? "This page does not show the header. Not saved yet." : "This page does not show the footer. Not saved yet.");
          page.render();
          drawSettings();
          $(`xbTgShow${Which}`)?.focus();
        });
        $(`xbTgEdit${Which}`)?.addEventListener("click", () => {
          snapshot();
          // Editing one there is none of makes it; the page is not made to show it (its switch says that).
          if (ensureBand(which)) changed(which === "header" ? "A header was added, empty. Every page shows it unless the page is set not to. Not saved yet."
            : "A footer was added, empty. A page shows it only when the page is set to. Not saved yet.");
          editBand(which);
        });
      }
    }
    $("xbTgRemove")?.addEventListener("click", removeTarget);
    $("xbSettings").onkeydown = null;
  }

  /** Insert's list of the page's widgets, top of the stack last, the chosen one marked. */
  function drawOutline() {
    const list = $("xbOutline");
    if (!list) return;
    const layoutId = pageLayoutId();
    const els = layoutId ? X.elements(raw().layouts[layoutId]) : [];
    const had = document.activeElement && document.activeElement.dataset ? document.activeElement.dataset.outline : null;
    list.innerHTML = els.map(el => (el.widgetId && raw().widgets[el.widgetId] ? el.widgetId : el.sectionId && sectionOf(el.sectionId) ? el.sectionId : null)).filter(Boolean).map(id =>
      `<li><button type="button" data-outline="${h(id)}" aria-pressed="${id === chosen}" translate="no">${h(labelOf(itemOf(id)))}</button></li>`).join("")
      || `<li class="xbHint">${h(t("Nothing yet."))}</li>`;
    if (had) list.querySelector(`[data-outline="${CSS.escape(had)}"]`)?.focus();
  }

  /** The first control of the chosen widget's settings, for Enter on its shield. */
  function focusSettings() {
    requestAnimationFrame(() => $("xbSettings").querySelector(":is(input, select, textarea, button):not(:disabled)")?.focus());
  }

  function choose(id) {
    if (chosen === id) return;
    chosen = id;
    page.render();
    drawSettings();
  }

  // Pointer on the canvas: a shield chooses and moves; a handle resizes. The change is drawn live and written on release.
  document.addEventListener("pointerdown", e => {
    if (!S || !S.designing || e.button !== 0) return;
    if (e.target.closest(".xbTools")) return;
    const handle = e.target.closest(".xbHandle:not(.xbPHandle)");
    const shield = handle ? null : e.target.closest(".xbShield");
    if (!handle && !shield) {
      if (S.band && chosen && e.target.closest("#xbApp")) {
        e.preventDefault();
        chosen = null;
        page.render();
        drawSettings();
        focusSettings();
      }
      return;
    }
    const frame = (handle || shield).closest(".xbWidget");
    const id = frame.dataset.widget;
    if (shield && pressedTwice(id)) { e.preventDefault(); return; }
    if (!handle && chosen !== id) {
      chosen = id;
      // Not redrawn yet: the drag below works on what is drawn; the handles come with the redraw on release.
      for (const f of $("xbApp").querySelectorAll(".xbChosen")) f.classList.remove("xbChosen");
      frame.classList.add("xbChosen");
      drawSettings();
    }
    const cell = frame.parentElement;
    if (!cell || !cell.parentElement || cell.parentElement.dataset.layoutType !== "FIXED") { page.render(); focusShield(id); return; }
    e.preventDefault();
    const host = cell.parentElement.getBoundingClientRect();
    const start = rectOf(cell);
    const x0 = e.clientX, y0 = e.clientY;
    const dir = handle ? handle.dataset.dir : null;
    let now = start, moved = false;
    const shape = (dx, dy) => {
      const px = (dx / host.width) * 100, py = (dy / host.height) * 100;
      if (!dir) return { l: clamp(start.l + px, 0, 100 - start.w), t: clamp(start.t + py, 0, 100 - start.h), w: start.w, h: start.h };
      let { l, t: tp, w, h: hg } = start;
      if (dir.includes("e")) w = clamp(start.w + px, 2, 100 - start.l);
      if (dir.includes("s")) hg = clamp(start.h + py, 2, 100 - start.t);
      if (dir.includes("w")) { const nl = clamp(start.l + px, 0, start.l + start.w - 2); w = start.w + (start.l - nl); l = nl; }
      if (dir.includes("n")) { const nt = clamp(start.t + py, 0, start.t + start.h - 2); hg = start.h + (start.t - nt); tp = nt; }
      return { l, t: tp, w, h: hg };
    };
    const onMove = ev => {
      if (!moved && Math.hypot(ev.clientX - x0, ev.clientY - y0) < 4) return;
      moved = true;
      document.body.classList.add("xbDragging");
      now = shape(ev.clientX - x0, ev.clientY - y0);
      Object.assign(cell.style, { left: `${now.l}%`, top: `${now.t}%`, width: `${now.w}%`, height: `${now.h}%`, right: "", bottom: "", transform: "" });
    };
    const onUp = () => {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      document.removeEventListener("pointercancel", onUp);
      document.body.classList.remove("xbDragging");
      if (moved) {
        const at = placeOf(id);
        if (at) {
          snapshot();
          X.placeAt(at.el, now);
          changed(movedSay(id, !!dir));
        }
      } else page.render();
      focusShield(id);
    };
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
    document.addEventListener("pointercancel", onUp);
  });

  /**
   * A second press on the same shield soon after the first opens what it holds: a section's view, a card's face, a
   * controller's list. Not `dblclick`: the first press draws the canvas again, and the shield it was on is gone.
   */
  let lastPress = { id: null, at: 0 };
  function pressedTwice(id) {
    const now = Date.now(), twice = lastPress.id === id && now - lastPress.at < 450;
    lastPress = twice ? { id: null, at: 0 } : { id, at: now };
    if (!twice) return false;
    if (isSection(itemOf(id))) {
      const s = sectionOf(id);
      if (!s.views.length) return false;
      editView(id, S.views.get(id) || s.views[0]);
      // Opened by the pointer: Back, where Escape also works, rather than the Name field (fourth ux review).
      requestAnimationFrame(() => requestAnimationFrame(() => $("xbTgBack")?.focus()));
      return true;
    }
    const slots = raw().widgets[id] ? heldSlots(raw().widgets[id]) : [];
    if (slots.length) { editHeld(id, slots[0][0]); return true; }
    return false;
  }

  // Escape, with nothing chosen and outside a field, leaves a view or what a widget holds for the page.
  document.addEventListener("keydown", e => {
    if (e.key !== "Escape" || !S || !S.designing || chosen || e.defaultPrevented) return;
    if (e.target.closest && e.target.closest("input, select, textarea, dialog, .xbShield")) return;
    if (S.held) { e.preventDefault(); leaveHeld(); } else if (S.band) { e.preventDefault(); leaveBand(); } else if (S.view) { e.preventDefault(); leaveView(); } else if (S.screen) { e.preventDefault(); leaveScreen(); }
  });

  // Keys on a chosen widget: arrows move, Shift by more, Ctrl resizes; Delete removes; Escape lets go.
  document.addEventListener("keydown", e => {
    const shield = e.target.closest && e.target.closest(".xbShield");
    if (!shield || !S || !S.designing) return;
    const id = shield.dataset.for;
    if (e.key === "Enter") { e.preventDefault(); choose(id); focusSettings(); return; }
    if (e.key === " ") { e.preventDefault(); choose(id); focusShield(id); return; }
    // With nothing chosen, Escape on a shield inside a held layout or a view goes back to the page (fourth ux review).
    if (e.key === "Escape" && !chosen && (S.held || S.view || S.band || S.screen)) { e.preventDefault(); if (S.held) leaveHeld(); else if (S.band) leaveBand(); else if (S.screen) leaveScreen(); else leaveView(); return; }
    if (e.key === "Escape") { chosen = null; page.render(); drawSettings(); focusShield(id); return; }
    if (/^(Delete|Backspace)$/.test(e.key)) { e.preventDefault(); if (hereOnly(id)) removeHere(id); else removeWidget(id); return; }
    const dx = { ArrowLeft: -1, ArrowRight: 1 }[e.key] || 0, dy = { ArrowUp: -1, ArrowDown: 1 }[e.key] || 0;
    if (!dx && !dy) return;
    const cell = shield.closest(".xbWidget").parentElement;
    const at = placeOf(id);
    if (!at || !cell || cell.parentElement.dataset.layoutType !== "FIXED") return;
    e.preventDefault();
    const step = e.shiftKey ? 5 : 1;
    const r = rectOf(cell);
    const next = e.ctrlKey || e.metaKey ? { ...r, w: clamp(r.w + dx * step, 2, 100 - r.l), h: clamp(r.h + dy * step, 2, 100 - r.t) } : { ...r, l: clamp(r.l + dx * step, 0, 100 - r.w), t: clamp(r.t + dy * step, 0, 100 - r.h) };
    if (sameBox(next, r)) { tell("It is already at the page's edge. Nothing changed."); return; }
    snapshot();
    X.placeAt(at.el, next);
    chosen = id;
    changed(movedSay(id, e.ctrlKey || e.metaKey));
    focusShield(id);
  });

  /**
   * An empty place moves, resizes and goes as a widget does (ADR-361 condition 4, measured 2026-12-25: it was the one
   * thing Insert adds that only its position fields could move): dragged by itself or by its handles, moved by the
   * arrows, Shift by more, resized with Ctrl, removed with Delete.
   */
  function placeElement(layoutId, key) {
    const layout = raw().layouts[layoutId];
    const el = layout && isObject(layout.content) ? layout.content[key] : null;
    return isObject(el) ? { layoutId, layout, key: String(key), el } : null;
  }
  const placeSay = (p, resized) => (resized ? `The empty place resized: ${p.w}% wide, ${p.h}% high. Not saved yet.` : `The empty place moved: ${p.l}% across, ${p.t}% down. Not saved yet.`);

  document.addEventListener("keydown", e => {
    const b = e.target.closest && e.target.closest(".xbPlaceShield");
    if (!b || !S || !S.designing) return;
    const at = placeElement(b.dataset.placeLayout, b.dataset.placeKey);
    if (!at) return;
    if (/^(Delete|Backspace)$/.test(e.key)) {
      e.preventDefault();
      chosen = null;
      spot = { layoutId: at.layoutId, key: at.key };
      drawSettings();
      $("xbPlaceRemove")?.click();
      return;
    }
    if (e.key === "Escape") {
      e.preventDefault();
      if (leavePlace()) requestAnimationFrame(() => $(`xbPlace-${at.layoutId}-${at.key}`)?.focus());
      return;
    }
    const dx = { ArrowLeft: -1, ArrowRight: 1 }[e.key] || 0, dy = { ArrowUp: -1, ArrowDown: 1 }[e.key] || 0;
    if (!dx && !dy) return;
    const cell = b.parentElement;
    if (!cell || !cell.parentElement || cell.parentElement.dataset.layoutType !== "FIXED") return;
    e.preventDefault();
    const step = e.shiftKey ? 5 : 1;
    const r = rectOf(cell);
    const resize = e.ctrlKey || e.metaKey;
    const next = resize ? { ...r, w: clamp(r.w + dx * step, 2, 100 - r.l), h: clamp(r.h + dy * step, 2, 100 - r.t) } : { ...r, l: clamp(r.l + dx * step, 0, 100 - r.w), t: clamp(r.t + dy * step, 0, 100 - r.h) };
    // Stopped by the page's edge, the press says so rather than repeating where it already was (ux round 95).
    if (sameBox(next, r)) { tell("It is already at the page's edge. Nothing changed."); return; }
    snapshot();
    X.placeAt(at.el, next);
    chosen = null;
    spot = { layoutId: at.layoutId, key: at.key };
    changed(placeSay(placed(at.el), resize));
    drawSettings();
    focusPlace();
  });

  document.addEventListener("pointerdown", e => {
    if (!S || !S.designing || e.button !== 0) return;
    const handle = e.target.closest(".xbPHandle");
    const b = handle ? null : e.target.closest(".xbPlaceShield");
    if (!handle && !b) return;
    const cell = (handle || b).closest(".xbPlaceCell");
    const sh = cell && cell.querySelector(":scope > .xbPlaceShield");
    if (!sh || !cell.parentElement || cell.parentElement.dataset.layoutType !== "FIXED") return;
    const at = placeElement(sh.dataset.placeLayout, sh.dataset.placeKey);
    if (!at) return;
    e.preventDefault();
    const host = cell.parentElement.getBoundingClientRect();
    const start = rectOf(cell);
    const x0 = e.clientX, y0 = e.clientY;
    const dir = handle ? handle.dataset.dir : null;
    let now = start, moved = false;
    const shape = (dx, dy) => {
      const px = (dx / host.width) * 100, py = (dy / host.height) * 100;
      if (!dir) return { l: clamp(start.l + px, 0, 100 - start.w), t: clamp(start.t + py, 0, 100 - start.h), w: start.w, h: start.h };
      let { l, t: tp, w, h: hg } = start;
      if (dir.includes("e")) w = clamp(start.w + px, 2, 100 - start.l);
      if (dir.includes("s")) hg = clamp(start.h + py, 2, 100 - start.t);
      if (dir.includes("w")) { const nl = clamp(start.l + px, 0, start.l + start.w - 2); w = start.w + (start.l - nl); l = nl; }
      if (dir.includes("n")) { const nt = clamp(start.t + py, 0, start.t + start.h - 2); hg = start.h + (start.t - nt); tp = nt; }
      return { l, t: tp, w, h: hg };
    };
    const onMove = ev => {
      if (!moved && Math.hypot(ev.clientX - x0, ev.clientY - y0) < 4) return;
      moved = true;
      document.body.classList.add("xbDragging");
      now = shape(ev.clientX - x0, ev.clientY - y0);
      Object.assign(cell.style, { left: `${now.l}%`, top: `${now.t}%`, width: `${now.w}%`, height: `${now.h}%`, right: "", bottom: "", transform: "" });
    };
    const onUp = () => {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      document.removeEventListener("pointercancel", onUp);
      document.body.classList.remove("xbDragging");
      chosen = null;
      spot = { layoutId: at.layoutId, key: at.key };
      if (moved) {
        snapshot();
        X.placeAt(at.el, now);
        changed(placeSay(placed(at.el), !!dir));
      } else page.render();
      drawSettings();
      focusPlace();
    };
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
    document.addEventListener("pointercancel", onUp);
  });

  // ------------------------------------------------------------------------------------------- inserting by dragging

  let insertDragged = false;

  function startInsertDrag(e) {
    const tile = e.target.closest(".xbTile");
    if (!tile || e.button !== 0) return;
    // A drag that ended on the page fires no click on the tile, so the flag is cleared here, not only by that click.
    insertDragged = false;
    const kind = tile.dataset.kind;
    const x0 = e.clientX, y0 = e.clientY;
    let ghost = null;
    const onMove = ev => {
      if (!ghost && Math.hypot(ev.clientX - x0, ev.clientY - y0) < 6) return;
      if (!ghost) {
        insertDragged = true;
        ghost = document.createElement("div");
        ghost.className = "xbGhost";
        ghost.textContent = tile.textContent.trim();
        document.body.appendChild(ghost);
        document.body.classList.add("xbDragging");
      }
      ghost.style.left = `${ev.clientX + 8}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
      const into = kind !== "placeholder" && kind !== "section" ? document.elementFromPoint(ev.clientX, ev.clientY)?.closest("#xbApp .xbPlaceCell") : null;
      for (const c of $("xbApp").querySelectorAll(".xbDropInto")) if (c !== into) c.classList.remove("xbDropInto");
      if (into) into.classList.add("xbDropInto");
      ghost.textContent = into ? t(authored("{0} into the empty place"), tile.textContent.trim()) : tile.textContent.trim();
      const over = !into && pageLayoutHost(ev.clientX, ev.clientY);
      $("xbApp").classList.toggle("xbDropping", !!over);
    };
    const onUp = ev => {
      document.removeEventListener("pointermove", onMove);
      document.removeEventListener("pointerup", onUp);
      document.removeEventListener("pointercancel", onUp);
      document.body.classList.remove("xbDragging");
      $("xbApp").classList.remove("xbDropping");
      for (const c of $("xbApp").querySelectorAll(".xbDropInto")) c.classList.remove("xbDropInto");
      if (!ghost) return;
      ghost.remove();
      const place = document.elementFromPoint(ev.clientX, ev.clientY)?.closest("#xbApp .xbPlaceCell");
      const placeHost = place && place.parentElement && place.parentElement.dataset.layout;
      if (place && placeHost && kind !== "placeholder" && kind !== "section") {
        chosen = null;
        spot = { layoutId: placeHost, key: place.dataset.key };
        addWidget(kind);
        return;
      }
      const host = pageLayoutHost(ev.clientX, ev.clientY);
      if (!host) { tell("Not added: drop it on the page."); return; }
      const r = host.getBoundingClientRect();
      addWidget(kind, { x: ((ev.clientX - r.left) / r.width) * 100, y: ((ev.clientY - r.top) / r.height) * 100 });
    };
    document.addEventListener("pointermove", onMove);
    document.addEventListener("pointerup", onUp);
    document.addEventListener("pointercancel", onUp);
  }

  /** The page's own layout under a point, or null. */
  function pageLayoutHost(x, y) {
    const host = $("xbApp").querySelector(".xbPage > .xbLayout");
    if (!host) return null;
    const r = host.getBoundingClientRect();
    return x >= r.left && x <= r.right && y >= r.top && y <= r.bottom ? host : null;
  }

  // ------------------------------------------------------------------------------------------- settings

  // A control that already points somewhere keeps it: a second aria-describedby would be dropped by the parser (ux review 30, A3).
  const hinted = (id, control) => {
    const own = new RegExp(`(<[^>]*\\bid="${id}"[^>]*?)\\saria-describedby="([^"]*)"`);
    return own.test(control) ? control.replace(own, (m, head, ids) => `${head} aria-describedby="${id}-hint ${ids}"`)
      : control.replace(new RegExp(`id="${id}"`), `id="${id}" aria-describedby="${id}-hint"`);
  };
  const field = (id, label, control, hint = "") => `<div class="xbField"><label for="${id}">${h(t(label))}</label>${hint ? hinted(id, control) : control}${hint ? `<p class="xbHint" id="${id}-hint">${h(t(hint))}</p>` : ""}</div>`;
  const options = (list, value) => list.map(([v, l]) => `<option value="${h(v)}"${String(v) === String(value) ? " selected" : ""}>${h(l)}</option>`).join("");

  /**
   * A Basemap Gallery's own list, to choose from (ADR-361 §5.35 step 39): the web maps of the organisation's basemap
   * gallery and the author's own, those the widget lists already first and ticked, in its order. Ticking adds one at
   * the end of the list; clearing takes it out.
   */
  async function fillBasemapChoices(w, before) {
    const box = $("xbSetBmList");
    if (!box) return;
    const listed = (Array.isArray(w.config.customBasemaps) ? w.config.customBasemaps : []).filter(e => isObject(e) && typeof e.id === "string");
    let found = [];
    try {
      const self = await page.api("/sharing/rest/portals/self", { f: "json" });
      const query = self && typeof self.basemapGalleryGroupQuery === "string" ? self.basemapGalleryGroupQuery : "";
      const groups = query ? await page.api("/sharing/rest/community/groups", { q: query, num: "1", f: "json" }) : null;
      const group = groups && groups.results && groups.results[0];
      const user = self && self.user && self.user.username;
      const where = [group ? `group:${group.id}` : "", user ? `owner:${user}` : ""].filter(Boolean);
      if (where.length) found = ((await page.api("/sharing/rest/search", { q: /type:"Web Map" AND /.source + `(${where.join(" OR ")})`, num: "100", sortField: "title", f: "json" })).results || [])
        .filter(x => x && typeof x.id === "string");
    } catch { /* the list says nothing was found */ }
    if (!$("xbSetBmList")) return;
    // A listed web map the searches did not find may still be on the portal; one that is not is marked, since readers
    // will not see it (ux review 22, B2).
    const missing = new Set();
    await Promise.all(listed.filter(e => !found.some(x => x.id === e.id)).map(async e => {
      try { const it = await page.api(`/sharing/rest/content/items/${encodeURIComponent(e.id)}`, { f: "json" }); if (!it || it.error || !it.id) missing.add(e.id); }
      catch { missing.add(e.id); }
    }));
    if (!$("xbSetBmList")) return;
    const rows = [...listed.map(e => ({ id: e.id, title: e.title || (found.find(x => x.id === e.id) || {}).title || e.id })),
      ...found.filter(x => !listed.some(e => e.id === x.id)).map(x => ({ id: x.id, title: x.title || x.id }))];
    const titleOf = id => (rows.find(r => r.id === id) || {}).title || id;
    const chosenNow = () => (Array.isArray(w.config.customBasemaps) ? w.config.customBasemaps : []).filter(e => isObject(e) && typeof e.id === "string");
    // The list is drawn again after every change: those chosen first, numbered in the order readers get them, each
    // with Move up and Move down; then the rest (ux review 22, B1).
    const draw = () => {
      const on = chosenNow();
      const order = [...on.map(e => rows.find(r => r.id === e.id) || { id: e.id, title: e.title || e.id }), ...rows.filter(r => !on.some(e => e.id === r.id))];
      box.innerHTML = `<legend>${h(t("Basemaps"))}</legend>` + (order.length
        ? `<ol class="xbBmChoices">${order.map(r => {
          const i = on.findIndex(e => e.id === r.id);
          const gone = missing.has(r.id) ? ` <span class="xbHint">${h(t("not on this portal"))}</span>` : "";
          return `<li${i < 0 ? ' class="xbBmOff"' : ""}><label class="xbCheck"><input type="checkbox" data-bm="${h(r.id)}"${i < 0 ? "" : " checked"}>`
            + (i < 0 ? "" : ` <span class="xbBmPos" aria-hidden="true">${h(new Intl.NumberFormat(document.documentElement.lang || undefined).format(i + 1))}.</span>`)
            + ` <bdi translate="no">${h(r.title)}</bdi>${gone}</label>`
            + (i < 0 ? "" : `<span class="xbBmMoves"><button type="button" data-bm-move="-1" data-bm-id="${h(r.id)}"${i === 0 ? ' aria-disabled="true"' : ""}>${h(t("Move up"))}</button>`
              + `<button type="button" data-bm-move="1" data-bm-id="${h(r.id)}"${i === on.length - 1 ? ' aria-disabled="true"' : ""}>${h(t("Move down"))}</button></span>`)
            + `</li>`;
        }).join("")}</ol>`
        : `<p class="xbHint">${h(t("No web maps were found to choose from."))}</p>`);
      for (const b of box.querySelectorAll("[data-bm-move]")) {
        const title = titleOf(b.dataset.bmId);
        b.setAttribute("aria-label", t(b.dataset.bmMove === "-1" ? "Move {0} up" : "Move {0} down", title));
      }
      for (const input of box.querySelectorAll("[data-bm]")) {
        const i = on.findIndex(e => e.id === input.dataset.bm);
        if (i >= 0) input.setAttribute("aria-description", authored(t("Position {0} of {1}", "{0}", "{1}")).replace("{0}", String(i + 1)).replace("{1}", String(on.length)));
      }
    };
    draw();
    box.addEventListener("change", e => {
      const input = e.target.closest("[data-bm]");
      if (!input) return;
      before();
      const id = input.dataset.bm;
      const now = chosenNow().filter(x => x.id !== id);
      if (input.checked) now.push({ id, title: titleOf(id), type: "Web Map" });
      w.config.customBasemaps = now;
      changed("");
      draw();
      box.querySelector(`[data-bm="${CSS.escape(id)}"]`)?.focus();
    });
    box.addEventListener("click", e => {
      const b = e.target.closest("[data-bm-move]");
      if (!b || b.getAttribute("aria-disabled") === "true") return;
      const id = b.dataset.bmId, step = Number(b.dataset.bmMove);
      const now = chosenNow();
      const i = now.findIndex(x => x.id === id), j = i + step;
      if (i < 0 || j < 0 || j >= now.length) return;
      before();
      [now[i], now[j]] = [now[j], now[i]];
      w.config.customBasemaps = now;
      changed("");
      draw();
      box.querySelector(`[data-bm-move="${step}"][data-bm-id="${CSS.escape(id)}"]`)?.focus();
    });
  }

  /** The chosen widget's settings, or what the panel is for when none is chosen. */
  function drawSettings() {
    const panel = $("xbSettings");
    if (!panel) return;
    // A refusal about one widget is not left standing under another (ux reviews 24 D5 and 25 F25-1).
    if (refusedFor !== undefined && refusedFor !== chosen && $("xbBarSays").classList.contains("bad")) tell("");
    const group = chosen && !raw().widgets[chosen] ? groupOf(chosen) : null;
    if (group) {
      panel.innerHTML = screenGroupSettings(chosen, group);
      wireScreenGroup(chosen, group);
      return;
    }
    const sec = chosen && !raw().widgets[chosen] ? sectionOf(chosen) : null;
    if (sec) {
      panel.innerHTML = sectionSettings(sec);
      wireSection(sec);
      return;
    }
    const w = chosen && raw().widgets[chosen];
    const place = !w ? spotAt() : null;
    if (place) {
      panel.innerHTML = `<h2>${h(t("Empty place"))}</h2>`
        + `<p class="xbHint">${h(t("A place kept for a widget; readers see nothing here. Choose a widget in Insert, or drag one onto it, to put it here."))}</p>`
        + placeFields(place)
        + `<div class="xbActions"><button type="button" id="xbPlaceRemove" class="danger">${h(t("Remove this place"))}</button></div>`;
      wirePlace(place);
      return;
    }
    if (!w) {
      panel.innerHTML = targetSettings();
      wireTarget();
      return;
    }
    const kind = X.kindOf(w.uri);
    const c = isObject(w.config) ? w.config : (w.config = {});
    let body = field("xbSetLabel", "Name", `<input id="xbSetLabel" type="text" value="${h(labelOf(w))}" translate="no">`);
    const at = placeOf(w.id);
    body += placeFields(at) + arrangeFields(at);
    if (kind === "common/text") {
      const size = (/font-size:\s*(\d+)px/.exec(c.text || "") || [])[1] || "";
      const align = (/text-align:\s*(left|center|right|start|end)/.exec(c.text || "") || [])[1] || "start";
      body += field("xbSetText", "Text", `<textarea id="xbSetText" rows="5" translate="no">${h(X.textLines(c.text || ""))}</textarea>`)
        + field("xbSetSize", "Size in pixels", `<input id="xbSetSize" type="number" min="8" max="96" value="${h(size)}" placeholder="14">`)
        + field("xbSetAlign", "Alignment", `<select id="xbSetAlign">${options([["start", t("Align to the start")], ["center", t("Align to the centre")], ["end", t("Align to the end")]], align === "left" ? "start" : align === "right" ? "end" : align)}</select>`);
    } else if (kind === "common/image") {
      const f = c.functionConfig || (c.functionConfig = {});
      body += field("xbSetUrl", "Image address", `<input id="xbSetUrl" type="url" value="${h((f.imageParam && f.imageParam.url) || "")}" aria-describedby="xbSetUrl-hint">`, "An image on this server. One on another site is shown as a link.")
        + field("xbSetAlt", "Alternative text", `<input id="xbSetAlt" type="text" value="${h(f.altText || "")}">`)
        + field("xbSetFit", "Fit", `<select id="xbSetFit">${options([["FILL", t("Fill the frame")], ["FIT", t("Fit inside the frame")]], f.imageFillMode === "FIT" ? "FIT" : "FILL")}</select>`);
    } else if (kind === "common/button") {
      const f = c.functionConfig || (c.functionConfig = {});
      body += field("xbSetText", "Text", `<input id="xbSetText" type="text" value="${h(f.text || "")}" translate="no">`) + opensField(f.linkParam);
    } else if (kind === "common/card") {
      const hover = isObject(c.HOVER) && c.HOVER.enable === true;
      body += `<label class="xbCheck"><input id="xbSetHover" type="checkbox"${hover ? " checked" : ""} aria-describedby="xbSetHover-hint"> ${h(t("A second face when pointed at or focused"))}</label>`
        + `<p class="xbHint" id="xbSetHover-hint">${h(t("A second layout, empty at first, shown while the card is pointed at or has the focus."))}</p>`
        + (hover ? field("xbCardMove", "How it turns to its second face", `<select id="xbCardMove">${options([["", t("At once")], ["FADE", t("Fades")], ["COVER", t("Slides over")], ["PUSH", t("Pushes the first face out")], ["CUBE", t("Turns like a cube")], ["BOX", t("Grows from the middle")]], (X.cardTransition(c) || {}).type ? String(X.cardTransition(c).type).toUpperCase() : "")}</select>`, "Shown at once to a reader who has asked for less motion.") : "")
        // Its second face's widgets one after another (`oneByOneEffect`, step 78).
        + (hover ? field("xbCardOne", "Its second face's widgets arrive", `<select id="xbCardOne">${options([["", t("All at once")], ["FADE_IN", t("One after another, fading in")], ["FLOAT_IN", t("One after another, rising in")]], ((X.cardOneByOne(c) || {}).type === "fade" ? "FADE_IN" : (X.cardOneByOne(c) || {}).type === "float" ? "FLOAT_IN" : ""))}</select>`) : "")
        + cardLookSettings(c)
        + (hover ? cardLookSettings(c, "HOVER") : "")
        + opensField(c.linkParam)
        + (X.holdsControls(X.read(raw()), w) ? `<p class="xbHint">${h(t("A card holding a button, a map or another control is not one link: its link is kept, and used once it holds none."))}</p>` : "");
    } else if (kind === "common/controller") {
      const be = isObject(c.behavior) ? c.behavior : {};
      const held = X.controllerWidgets(X.read(raw()), w);
      body += (held.length ? ctlOrder(w) : `<p class="xbHint">${h(t("It opens nothing yet. Add widgets to it with the button below."))}</p>`)
        + field("xbSetCtlDir", "Direction", `<select id="xbSetCtlDir">${options([["across", t("Across")], ["down", t("Up and down")]], be.vertical ? "down" : "across")}</select>`)
        + field("xbSetCtlAlign", "Where its buttons sit", `<select id="xbSetCtlAlign">${options([["start", t(be.vertical ? "At the top" : "At the start")], ["center", t("In the middle")], ["end", t(be.vertical ? "At the bottom" : "At the end")]], ["center", "end"].includes(be.alignment) ? be.alignment : "start")}</select>`, "Seen where the controller is longer than its buttons.")
        + field("xbSetCtlOver", "Buttons that do not fit", `<select id="xbSetCtlOver">${options([["", t("Scroll")], ["ARROWS", t("Arrows at its ends")], ["POPUP_WINDOW", t("A More widgets button")]], ["ARROWS", "POPUP_WINDOW"].includes(be.overflownStyle) ? be.overflownStyle : "")}</select>`)
        + `<label class="xbCheck"><input id="xbSetCtlOne" type="checkbox"${be.onlyOpenOne !== false ? " checked" : ""}> ${h(t("One widget open at a time"))}</label>`
        + (be.onlyOpenOne === false ? field("xbSetCtlSide", "When several are open", `<select id="xbSetCtlSide">${options([["STACK", t("Over each other")], ["SIDEBYSIDE", t("Side by side")]], be.displayType === "SIDEBYSIDE" ? "SIDEBYSIDE" : "STACK")}</select>`) : "")
        + (be.arrangement !== "fixed" ? `<p class="xbHint">${h(t("A reader can make an open widget larger or smaller by its corner, or with the arrow keys."))}</p>` : "")
        + `<label class="xbCheck"><input id="xbSetCtlLabels" type="checkbox"${c.appearance && c.appearance.card && c.appearance.card.showLabel ? " checked" : ""}> ${h(t("Names beside the icons"))}</label>`
        + (() => {
          // Its buttons' size, shape, space and marks (§5.35 step 67), where Portal writes them (`appearance.card`).
          const ap = isObject(c.appearance) ? c.appearance : {};
          const card = isObject(ap.card) ? ap.card : {};
          const av = isObject(card.avatar) ? card.avatar : {};
          const size = ["sm", "lg"].includes(av.size) ? av.size : av.size === "custom" ? "custom" : "default";
          const sizes = [["sm", t("Small")], ["default", t("Medium")], ["lg", t("Large")]];
          if (size === "custom") sizes.push(["custom", t("Its own ({0} pixels)", String(X.controllerLook(ap).size))]);
          return field("xbSetCtlSize", "Button size", `<select id="xbSetCtlSize">${options(sizes, size)}</select>`)
            + field("xbSetCtlShape", "Button shape", `<select id="xbSetCtlShape">${options([["circle", t("Round")], ["rectangle", t("Rounded")], ["square", t("Square")]], ["rectangle", "square"].includes(av.shape) ? av.shape : "circle")}</select>`)
            + field("xbSetCtlSpace", "Space between buttons, in pixels", `<input id="xbSetCtlSpace" type="number" min="0" max="48" step="1" value="${h(String(Number(ap.space) || 0))}">`)
            + `<label class="xbCheck"><input id="xbSetCtlDot" type="checkbox"${card.showIndicator === true ? " checked" : ""}> ${h(t("A dot on an open widget's button"))}</label>`
            + (card.showLabel ? "" : `<label class="xbCheck"><input id="xbSetCtlTip" type="checkbox"${card.showTooltip !== false ? " checked" : ""}> ${h(t("Each name shown when its button is pointed at"))}</label>`);
        })();
    } else if (kind === "common/share") {
      const items = new Set(X.shareItems(w));
      const names = { sharelink: "Copy link", email: "Email", qrcode: "QR code", embed: "Embed code", facebook: "Facebook", twitter: "X", linkedin: "LinkedIn", pinterest: "Pinterest" };
      body += field("xbSetShareMode", "Shown as", `<select id="xbSetShareMode">${options([["INLINE", t("Each way to share, in a row")], ["POPUP", t("One Share button that opens them")]], c.uiMode === "POPUP" ? "POPUP" : "INLINE")}</select>`)
        + `<fieldset class="xbWhen"><legend>${h(t("Ways to share"))}</legend>`
        + X.SHARE_ITEMS.map(id => `<label class="xbCheck"><input type="checkbox" data-share-item="${h(id)}"${items.has(id) ? " checked" : ""}> ${["facebook", "twitter", "linkedin", "pinterest"].includes(id) ? `<span translate="no">${h(names[id])}</span>` : h(t(names[id]))}</label>`).join("")
        + `<p class="xbHint">${h(t("Facebook, X, LinkedIn and Pinterest open that site with this experience's address."))}</p></fieldset>`;
      // How each way to share is drawn (§5.35 step 66), where the widget shows them in a row; a pop-up Share's button
      // has its tooltip.
      if (c.uiMode === "POPUP") {
        const tip = isObject(c.popup) && typeof c.popup.tooltip === "string" ? c.popup.tooltip : "";
        body += field("xbSetShareTip", "The button's tooltip", `<input id="xbSetShareTip" type="text" value="${h(tip)}">`, "Shown when the button is pointed at; with none, it says Share.");
      } else {
        const d = isObject(c.inline) && isObject(c.inline.design) ? c.inline.design : {};
        const fills = [["", t("The theme's own")], ["rgba(0,0,0,0.4)", t("Dark, see-through")], ["rgba(255,255,255,0.4)", t("Light, see-through")]];
        const fill = String(d.btnColor || "");
        if (fill && !fills.some(([v]) => v === fill)) fills.push([fill, t("Its own colour ({0})", fill)]);
        body += field("xbSetShareDir", "Laid out", `<select id="xbSetShareDir">${options([["HORIZONTAL", t("In a row")], ["VERTICAL", t("In a column")]], d.direction === "VERTICAL" ? "VERTICAL" : "HORIZONTAL")}</select>`)
          + field("xbSetShareSize", "Button size", `<select id="xbSetShareSize">${options([["sm", t("Small")], ["default", t("Medium")], ["lg", t("Large")]], ["sm", "lg"].includes(d.size) ? d.size : "default")}</select>`)
          + `<label class="xbCheck"><input id="xbSetShareNames" type="checkbox"${d.hideLabel === true ? "" : " checked"}> ${h(t("Names under the icons"))}</label>`
          + (d.hideLabel === true ? `<p class="xbHint">${h(t("Without names, each icon is named when pointed at and to a screen reader."))}</p>` : "")
          + field("xbSetShareFill", "Button colour", `<select id="xbSetShareFill">${options(fills, fill)}</select>`)
          + (fill ? field("xbSetShareRad", "Button corners", `<select id="xbSetShareRad">${options([["0", t("Square")], ["5px", t("Rounded")], ["50%", t("Round")]], d.btnRad === "5px" ? "5px" : d.btnRad === "50%" ? "50%" : "0")}</select>`) : "")
          + field("xbSetShareInk", "Icon colour", `<select id="xbSetShareInk"${shareInkWeak(fill, d.iconColor) ? ' aria-describedby="xbSetShareInkWarn"' : ""}>${options([["", t("Black or white, whichever reads better")], ["white", t("White")], ["black", t("Black")]], ["white", "black"].includes(d.iconColor) ? d.iconColor : "")}</select>`)
          // An icon colour chosen against the button's that stands out by less than 3:1, the least a graphic needs
          // (WCAG 1.4.11; minor finding, review 29: white on the dark see-through grey measured 2.85:1).
          + (shareInkWeak(fill, d.iconColor) ? `<p class="xbHint xbWarnHint" id="xbSetShareInkWarn">${h(t("The icons stand out from their buttons by only {0} to 1. Icons need at least 3 to 1.", ratioText(shareInkWeak(fill, d.iconColor))))}</p>` : "");
      }
    } else if (kind === "common/menu") {
      // How the menu shows the pages (ADR-361 §5.35 step 41): a row, a column, or a button opening a side panel; and
      // the pages under a folder or a page — dropped down under a row, folded or always open in a column.
      const st = isObject(c.standard) ? c.standard : {};
      const look = c.type === "drawer" ? "drawer" : c.vertical === true || /vertical/i.test(String(c.type || "")) ? "column" : "row";
      const sub = st.submenuMode === "static" ? "static" : "foldable";
      body += field("xbSetMenuLook", "Shown as", `<select id="xbSetMenuLook">${options([["row", t("A row of pages")], ["column", t("A column of pages")], ["drawer", t("A button that opens the pages at the side")]], look)}</select>`)
        + (look === "row" ? `<p class="xbHint">${h(t("Pages under a folder or a page drop down under it."))}</p>`
          : field("xbSetMenuSub", "Pages under a folder or a page", `<select id="xbSetMenuSub">${options([["foldable", t("Folded until opened")], ["static", t("Always shown")]], sub)}</select>`))
        + (look === "drawer" ? field("xbSetMenuSide", "Opens from", `<select id="xbSetMenuSide">${options([["left", t("The left side")], ["right", t("The right side")]], st.anchor === "right" ? "right" : "left")}</select>`) : "")
        + field("xbSetMenuStyle", "The page shown is marked", `<select id="xbSetMenuStyle">${options([["default", t("With a line under it")], ["pills", t("Filled in")]], String(c.menuStyle || "").toLowerCase() === "pills" ? "pills" : "default")}</select>`);
    } else if (kind === "common/login") {
      const f = c.functionConfig = isObject(c.functionConfig) ? c.functionConfig : {};
      const m = X.read(raw());
      const pages = [["", t("The page the reader was on")], ...m.pageOrder.filter(id => X.isDrawnPage(m, id)).map(id => [id, t("The page “{0}”", D.stripTags(m.pages[id].label || "") || id)])];
      const pageOf = l => (isObject(l) && l.linkType === "PAGE" ? l.value : "");
      body += field("xbSetLoginLook", "Shown as", `<select id="xbSetLoginLook">${options([["DEFAULT", t("An icon and its words")], ["ICON_ONLY", t("An icon only")]], f.quickStyleMode === "ICON_ONLY" ? "ICON_ONLY" : "DEFAULT")}</select>`)
        + field("xbSetLoginAfter", "After signing in, show", `<select id="xbSetLoginAfter">${options(pages, pageOf(f.afterLoginLinkParam))}</select>`)
        + field("xbSetLogoutAfter", "After signing out, show", `<select id="xbSetLogoutAfter">${options(pages, pageOf(f.afterLogoutLinkParam))}</select>`)
        + `<p class="xbHint">${h(t("Signing in uses this server's sign-in page, which brings the reader back here."))}</p>`;
    } else if (kind === "common/language-switcher") {
      body += field("xbSetLangLook", "Shown as", `<select id="xbSetLangLook">${options([["dropdown", t("A list")], ["button", t("A button that opens a list")]], c.type === "button" ? "button" : "dropdown")}</select>`)
        + `<label class="xbCheck"><input id="xbSetLangIcon" type="checkbox"${c.useIcon !== false ? " checked" : ""}> ${h(t("A globe beside it"))}</label>`
        + languageSettings();
    } else if (kind === "common/theme-mode") {
      body += `<p class="xbHint">${h(t("A switch between light and dark for the reader, kept for this experience in their browser. It works in Preview, not here."))}</p>`;
    } else if (kind === "common/divider") {
      body += field("xbSetDir", "Direction", `<select id="xbSetDir">${options([[FORMAT.across, t("Across")], [FORMAT.upDown, t("Up and down")]], /^vertical$/i.test(c.direction || "") ? FORMAT.upDown : FORMAT.across)}</select>`);
    } else if (kind === "common/embed") {
      body += field("xbSetUrl", "Page address", `<input id="xbSetUrl" type="url" value="${h(c.staticUrl || "")}" aria-describedby="xbSetUrl-hint">`, "A page on this server is shown here; one on another site is shown as a link.");
    } else if (kind === "common/add-data") {
      const o = X.addDataOptions(w);
      const listed = Array.isArray(c.itemCategoriesInfo) ? c.itemCategoriesInfo.filter(isObject) : [];
      const scopeOn = type => (listed.length ? listed.some(x => x.type === type && x.enabled !== false) : type !== "LIVING_ATLAS");
      const ways = { search: "Search this portal", url: "An address on this server", file: "A file from the reader's computer" };
      const scopes = { MY_CONTENT: "My content", MY_GROUP: "My groups", MY_ORGANIZATION: "My organization", PUBLIC: "Public" };
      const curated = listed.filter(x => x.type === "CURATED" && x.enabled !== false);
      body += `<fieldset class="xbWhen" aria-describedby="xbAdWaysHint"><legend>${h(t("Ways to add data"))}</legend>${Object.keys(ways).map(k =>
          `<label class="xbCheck"><input type="checkbox" data-add-way="${k}" aria-describedby="xbAdWaysHint"${o[k] || (k === "search" && c.disableAddBySearch !== true) ? " checked" : ""}> ${h(t(ways[k]))}</label>`).join("")}<p class="xbHint" id="xbAdWaysHint">${h(t("At least one way stays offered."))}</p></fieldset>`
        + `<fieldset class="xbWhen" id="xbAdScopes" aria-describedby="xbAdScopesHint"${c.disableAddBySearch === true ? " disabled" : ""}><legend>${h(t("Search in"))}</legend>${Object.keys(scopes).map(k =>
          `<label class="xbCheck"><input type="checkbox" data-add-scope="${k}"${scopeOn(k) ? " checked" : ""}> ${h(t(scopes[k]))}</label>`).join("")}${curated.map(x =>
          `<p class="xbHint" data-add-curated><span translate="no" dir="auto">${h(x.customLabel || t("Curated"))}</span> — ${h(t("a curated search, kept as it came"))}</p>`).join("")}<p class="xbHint" id="xbAdScopesHint">${h(curated.length ? t("My content, My groups and My organization need the reader to be signed in.") : t("At least one stays offered. My content, My groups and My organization need the reader to be signed in."))}</p></fieldset>`
        + field("xbSetAdEmpty", "Text before anything is added", `<input id="xbSetAdEmpty" type="text" dir="auto" maxlength="200" value="${h(c.placeholderText || "")}" placeholder="${h(t("Nothing has been added yet."))}">`, "Left empty, readers see “Nothing has been added yet.”")
        + `<p class="xbHint">${h(t("What a reader adds is drawn on this page's map for that visit and is not saved. Only layers and files of this server, and files from the reader's computer, can be added."))}</p>`;
    } else if (kind === "common/date-filter") {
      body += dateFilterFields(c);
    } else if (kind === "arcgis/arcgis-map") {
      body += field("xbSetMap", "Web map or scene", `<select id="xbSetMap"><option value="">${h(t("Loading the web maps…"))}</option></select>`)
        // A second, which readers switch to (§5.35 step 88), as Portal's Map widget holds two.
        + field("xbSetMap2", "Second map or scene", `<select id="xbSetMap2" aria-describedby="xbSetMap2-hint"><option value="">${h(t("Loading the web maps…"))}</option></select>`
          + `<p class="xbHint" id="xbSetMap2-hint">${h(t("Readers switch between the two with a button on the map."))}</p>`)
        + `<fieldset class="xbWhen" id="xbSetTools"><legend>${h(t("Map tools"))}</legend>`
        + `<label class="xbCheck"><input id="xbSetZoom" type="checkbox"${c.toolConfig && c.toolConfig.canZoom === false ? "" : " checked"}> ${h(t("Zoom buttons"))}</label>`
        // Portal's other map tools (step 91), in its order; Navigation is drawn on a scene only.
        + MAP_TOOLS.map(([key, name]) => `<label class="xbCheck"><input type="checkbox" data-map-tool="${key}"${c.toolConfig && c.toolConfig[key] === true ? " checked" : ""}> ${h(t(name))}</label>`).join("")
        + `</fieldset>`
        // Where the map opens (step 90), as Portal's Initial view: the map's own, or the view the author leaves it at.
        + `<fieldset class="xbWhen" id="xbSetView" aria-describedby="xbSetView-hint"><legend>${h(t("Initial view"))}</legend>`
        + `<label class="xbCheck"><input type="radio" name="xbSetView" value="default"${c.isUseCustomMapState && c.initialMapState ? "" : " checked"}> ${h(t("Where the web map or scene opens"))}</label>`
        + `<label class="xbCheck"><input type="radio" name="xbSetView" value="custom"${c.isUseCustomMapState && c.initialMapState ? " checked" : ""}${c.initialMapState ? "" : " disabled"}> ${h(t("A view I set"))}</label>`
        + `<button type="button" id="xbSetViewNow">${h(t("Use the map's view now"))}</button>`
        + `<p class="xbHint" id="xbSetView-hint">${h(t("Move the map on the page to where it should open, then use its view now."))}</p></fieldset>`;
    } else if (FOLLOWS_MAP.has(kind)) {
      const maps = widgetsOfKind("arcgis/arcgis-map");
      const now = (w.useMapWidgetIds || [])[0] || "";
      body += maps.length
        ? field("xbSetFollow", "Map", `<select id="xbSetFollow">${options([["", t("None")], ...maps.map(m => [m.id, labelOf(m)])], now)}</select>`)
        : `<p class="xbHint">${h(t("Add a map first: this widget shows what a map holds."))}</p>`;
      if (kind === "common/timeline") body += timelineFields(c);
      if (kind === "arcgis/basemap-gallery") {
        // The organisation's gallery, or a list the author chooses (ADR-361 §5.35 step 39, `basemapsType: CUSTOM`).
        const mine = c.basemapsType === "CUSTOM";
        body += `<fieldset class="xbWhen" id="xbSetBmFrom"><legend>${h(t("Basemaps offered"))}</legend>`
          + `<label class="xbCheck"><input type="radio" name="xbSetBmFrom" value="ORGANIZATION"${mine ? "" : " checked"}> ${h(t("The organization's basemap gallery"))}</label>`
          + `<label class="xbCheck"><input type="radio" name="xbSetBmFrom" value="CUSTOM"${mine ? " checked" : ""}> ${h(t("Basemaps I choose"))}</label></fieldset>`
          + (mine ? `<fieldset class="xbWhen" id="xbSetBmList" aria-describedby="xbSetBmList-hint"><legend>${h(t("Basemaps"))}</legend>`
            + `<p class="xbHint">${h(t("Loading the web maps…"))}</p></fieldset>`
            + `<p class="xbHint" id="xbSetBmList-hint">${h(t("Web maps of the organization's basemap gallery and your own. Readers see those chosen in the order chosen, after the map's own basemap; with none chosen, they see the organization's gallery."))}</p>` : "");
      }
      if (kind === "arcgis/measurement") {
        const o = X.measureOptions(w);
        const lengths = [["metric", t("Metric")], ["imperial", t("Imperial")], ["meters", t("Meters")], ["kilometers", t("Kilometers")], ["feet", t("Feet")],
          ["us-feet", t("US survey feet")], ["yards", t("Yards")], ["miles", t("Miles")], ["nautical-miles", t("Nautical miles")]];
        const areas = [["metric", t("Metric")], ["imperial", t("Imperial")], ["square-meters", t("Square meters")], ["square-kilometers", t("Square kilometers")],
          ["hectares", t("Hectares")], ["acres", t("Acres")], ["square-feet", t("Square feet")], ["square-us-feet", t("Square US survey feet")],
          ["square-yards", t("Square yards")], ["square-miles", t("Square miles")]];
        body += `<label class="xbCheck"><input id="xbSetMeDist" type="checkbox"${o.distance ? " checked" : ""}> ${h(t("Distance"))}</label>`
          + field("xbSetMeDistUnit", "Distance unit", `<select id="xbSetMeDistUnit">${options(lengths, o.distanceUnit)}</select>`)
          + `<label class="xbCheck"><input id="xbSetMeArea" type="checkbox"${o.area ? " checked" : ""}> ${h(t("Area"))}</label>`
          + field("xbSetMeAreaUnit", "Area unit", `<select id="xbSetMeAreaUnit">${options(areas, o.areaUnit)}</select>`)
          + `<p class="xbHint">${h(t("The reader can change the unit while measuring."))}</p>`
          // Classic or Toolbar (§5.35 step 80), as Portal's builder offers them.
          + field("xbSetMeArrange", "Arrangement", `<select id="xbSetMeArrange">${options([["CLASSIC", t("Classic: the tools named in words")], ["TOOLBAR", t("Toolbar: the tools as icons in one row")]], o.arrangement)}</select>`);
      }
      if (kind === "common/search") {
        // What a Search looks in and how it answers (ADR-361 §5.35 step 86): its own layers and the organization's address
        // search, or — with none chosen — the map's own search; the counts, recent searches and filtering.
        const o = X.searchOptions(w);
        const num = (id, label, v, max) => field(id, label, `<input id="${id}" type="number" min="1" max="${max}" step="1" value="${v}" inputmode="numeric">`);
        body += `<fieldset class="xbWhen" id="xbSetSrFrom" aria-describedby="xbSetSrFrom-hint"><legend>${h(t("Search in"))}</legend>`
          + `<label class="xbCheck"><input type="checkbox" id="xbSetSrGeo"${o.sources.some(x => x.kind === "geocoder") ? " checked" : ""}> ${h(t("The organization's address search"))}</label>`
          + `<div id="xbSetSrLayers"><p class="xbHint">${h(t("Loading the layers…"))}</p></div></fieldset>`
          + `<p class="xbHint" id="xbSetSrFrom-hint">${h(t("A layer is searched in the field it is named by. With nothing chosen, the map's own search is used."))}</p>`
          + field("xbSetSrHint", "Hint in the field", `<input id="xbSetSrHint" type="text" value="${h(o.hint)}">`)
          + num("xbSetSrSug", "Suggestions while typing, at most", o.suggestions, 20)
          + num("xbSetSrRes", "Results, at most", o.results, 20)
          + `<label class="xbCheck"><input type="checkbox" id="xbSetSrRecent"${o.recent ? " checked" : ""}> ${h(t("Offer recent searches"))}</label>`
          + `<label class="xbCheck"><input type="checkbox" id="xbSetSrAuto"${o.autoSelect ? " checked" : ""}> ${h(t("Go to the first result at once"))}</label>`
          + `<label class="xbCheck"><input type="checkbox" id="xbSetSrHere"${o.myLocation ? " checked" : ""}> ${h(t("Offer the reader's location"))}</label>`
          + `<label class="xbCheck"><input type="checkbox" id="xbSetSrFilter" aria-describedby="xbSetSrFilter-hint"${o.filtering ? " checked" : ""}> ${h(t("A result filters what reads its layer"))}</label>`
          + `<p class="xbHint" id="xbSetSrFilter-hint">${h(t("Tables, lists and charts reading the layer then show only the record found, until the field is emptied. A Search with no map always does."))}</p>`;
      }
      if (kind === "common/select") {
        // The drawing tools offered and how a shape selects (format §5.4, ADR-361 §5.35 step 8); at least one tool stays.
        const o = X.selectOptions({ dataSources: raw().dataSources || {} }, w);
        const names = { rectangle: "Rectangle", polygon: "Polygon", circle: "Circle", polyline: "Line", point: "Point" };
        body += `<fieldset class="xbWhen" id="xbSetSelTools" aria-describedby="xbSetSelTools-hint"><legend>${h(t("Drawing tools offered"))}</legend>`
          + X.SELECT_TOOLS.map(k => `<label class="xbCheck"><input type="checkbox" data-sel-tool="${k}"${o.tools.includes(k) ? " checked" : ""}> ${h(t(names[k]))}</label>`).join("")
          + `</fieldset><p class="xbHint" id="xbSetSelTools-hint" role="status" hidden></p>`
          + `<label class="xbCheck"><input id="xbSetSelPartly" type="checkbox"${o.partly ? " checked" : ""} aria-describedby="xbSetSelPartly-hint"> ${h(t("Select features partly inside a shape"))}</label>`
          + `<p class="xbHint" id="xbSetSelPartly-hint">${h(t("When off, a shape selects only the features wholly inside it. A line and a point select what they touch."))}</p>`;
        // Selection by another layer's shapes (format §5.4, ADR-361 §5.35 step 24): on, the relationships offered, and
        // a distance around the shapes. Its source is any layer the widget selects in (INFERRED (qqqq)).
        const sc = isObject(w.config.spatialSelection) ? w.config.spatialSelection : {};
        const sp = X.selectSpatial({ dataSources: raw().dataSources || {} }, { config: { ...w.config, spatialSelection: { ...sc, enable: true } } });
        const relNames = { Intersects: "Intersect them", Contains: "Contain them", Crosses: "Cross them", EnvelopeIntersects: "Have bounding boxes that overlap theirs",
          IndexIntersects: "Roughly intersect them (faster)", Overlaps: "Overlap them", Touches: "Touch them", Within: "Are within them" };
        const unitNames = { Meters: "Meters", Kilometers: "Kilometers", Feet: "Feet", Miles: "Miles", NauticalMiles: "Nautical miles", Yards: "Yards" };
        const bf = isObject(sc.buffer) ? sc.buffer : {};
        body += `<label class="xbCheck"><input id="xbSetSelBy" type="checkbox"${sc.enable === true ? " checked" : ""} aria-describedby="xbSetSelBy-hint"> ${h(t("Select by another layer's shapes"))}</label>`
          + `<p class="xbHint" id="xbSetSelBy-hint">${h(t("What is selected in one layer selects features in the others. It needs at least two layers to select in."))}</p>`;
        if (sc.enable === true) {
          body += `<fieldset class="xbWhen" id="xbSetSelRels" aria-describedby="xbSetSelRels-hint"><legend>${h(t("Relationships offered"))}</legend>`
            + Object.keys(relNames).map(k => `<label class="xbCheck"><input type="checkbox" data-sel-rel="${k}"${sp.rels.some(r => r.key === k) ? " checked" : ""}> ${h(t(relNames[k]))}</label>`).join("")
            + `</fieldset><p class="xbHint" id="xbSetSelRels-hint" role="status" hidden></p>`
            + `<label class="xbCheck"><input id="xbSetSelBuf" type="checkbox"${bf.enable === true ? " checked" : ""}> ${h(t("Offer a distance around the shapes"))}</label>`;
          if (bf.enable === true) {
            body += field("xbSetSelBufDist", "Starting distance", `<input id="xbSetSelBufDist" type="text" inputmode="decimal" dir="ltr" value="${h((sp.buffer ? sp.buffer.distance : 0).toLocaleString(document.documentElement.lang || undefined, { useGrouping: false, maximumFractionDigits: 6 }))}">`)
              + field("xbSetSelBufUnit", "Distance unit", `<select id="xbSetSelBufUnit">${options(Object.entries(unitNames).map(([k, v]) => [k, t(v)]), sp.buffer ? sp.buffer.unit : "Meters")}</select>`);
          }
        }
      }
      if (kind === "arcgis/near-me") {
        const mapDs = (((raw().widgets[now] || {}).useDataSources || [])[0] || {}).dataSourceId || "";
        const o = X.nearMeOptions(w, mapDs);
        const unitName = { meters: "Meters", kilometers: "Kilometers", feet: "Feet", miles: "Miles", yards: "Yards" };
        body += field("xbSetNmHead", "Heading", `<input id="xbSetNmHead" type="text" dir="auto" maxlength="200" value="${h(o.heading)}">`)
          + field("xbSetNmPrompt", "Prompt", `<input id="xbSetNmPrompt" type="text" dir="auto" maxlength="300" value="${h(o.prompt)}">`, "Shown above the search buttons.")
          + field("xbSetNmDist", "Distance", `<input id="xbSetNmDist" type="number" min="0" step="any" value="${o.distance || ""}">`, "How far from the location to search.")
          + `<p class="xbFieldError" id="xbSetNmDistErr" hidden></p>`
          + field("xbSetNmUnit", "Distance unit", `<select id="xbSetNmUnit">${options(Object.keys(unitName).map(u => [u, t(unitName[u])]), o.unit)}</select>`)
          + `<label class="xbCheck"><input id="xbSetNmChange" type="checkbox"${o.changeDistance ? " checked" : ""}> ${h(t("The reader can change the distance"))}</label>`
          + `<label class="xbCheck"><input id="xbSetNmArea" type="checkbox"${o.area ? " checked" : ""}> ${h(t("Offer a search of the map's area"))}</label>`
          // The ways to choose the location (`sketchTools`, `showInputAddress`) and the tool pressed on opening
          // (`activeToolWhenWidgetOpens`), as Portal's builder writes them (§5.35 step 63).
          + `<fieldset class="xbWhen" id="xbSetNmTools"><legend>${h(t("Ways to choose the location"))}</legend>`
          + [["point", "showPoint", "A point on the map, or the reader's own location"], ["polyline", "showPolyline", "A line drawn on the map"], ["polygon", "showPolygon", "An area drawn on the map"]]
            .map(([tool, key, label]) => `<label class="xbCheck"><input type="checkbox" data-nm-tool="${key}" value="${tool}"${o.tools.includes(tool) ? " checked" : ""}> ${h(t(label))}</label>`).join("")
          + `<label class="xbCheck"><input id="xbSetNmAddr" type="checkbox" aria-describedby="xbSetNmAddrHint"${o.address ? " checked" : ""}> ${h(t("An address the reader types"))}</label>`
          + `<p class="xbHint" id="xbSetNmAddrHint">${h(t("Found with the organization's geocoder; where it has none, the field is not shown."))}</p>`
          + `<p class="xbFieldError" id="xbSetNmToolsErr" role="status"${o.tools.length || o.address || o.area ? " hidden" : ""}>${h(t("Readers have no way to choose a location."))}</p></fieldset>`
          + field("xbSetNmOpen", "Chosen when the widget opens", `<select id="xbSetNmOpen">${options([["", t("None")], ...o.tools.map(x => [x, t({ point: "A point", polyline: "A line", polygon: "An area" }[x])])], o.opening)}</select>`)
          // Search from the records the page's address selects (`urlParametersEnabled`, §5.35 step 76; ux D).
          + `<label class="xbCheck"><input id="xbSetNmUrl" type="checkbox" aria-describedby="xbSetNmUrlHint"${o.fromUrl ? " checked" : ""}> ${h(t("Search from the records the page's address selects"))}</label>`
          + `<p class="xbHint" id="xbSetNmUrlHint">${h(t("When a link to this page names records (data_s), Near me searches around them as the page opens."))}</p>`
          + field("xbSetNmNone", "When nothing is found", `<input id="xbSetNmNone" type="text" dir="auto" maxlength="200" value="${h(o.noResults)}" placeholder="${h(t("No results found."))}">`)
          + `<label class="xbCheck"><input id="xbSetNmKeep" type="checkbox"${o.keep ? " checked" : ""}> ${h(t("Keep the results when the widget is closed"))}</label>`
          + `<fieldset class="xbWhen" id="xbSetNmLayers"><legend>${h(t("Layers to search"))}</legend><p class="xbHint">${h(t(mapDs ? "Loading the layers…" : "Choose a map, and its web map, first."))}</p></fieldset>`;
      }
      if (kind === "arcgis/swipe") {
        const mapDs = (((raw().widgets[now] || {}).useDataSources || [])[0] || {}).dataSourceId || "";
        const o = X.swipeOptions(w, now, mapDs);
        body += `<fieldset class="xbWhen" id="xbSetSwLayers"><legend>${h(t("Layers on each side"))}</legend><p class="xbHint">${h(t(mapDs ? "Loading the layers…" : "Choose a map, and its web map, first."))}</p></fieldset>`
          + field("xbSetSwAt", "Divider starts at (%)", `<input id="xbSetSwAt" type="number" min="0" max="100" step="1" value="${Math.round(o.position)}">`, "From the map's left edge.")
          + `<label class="xbCheck"><input id="xbSetSwOn" type="checkbox"${o.on ? " checked" : ""}> ${h(t("Swipe is on when the page opens"))}</label>`;
      }
      if (kind === "arcgis/my-location") {
        const o = X.myLocationOptions(w);
        const scales = [[1000, "1:1,000"], [2500, "1:2,500"], [5000, "1:5,000"], [10000, "1:10,000"], [25000, "1:25,000"], [50000, "1:50,000"]];
        if (!scales.some(([v]) => v === o.scale)) scales.push([o.scale, `1:${o.scale}`]);
        body += field("xbSetLcScale", "Zoom scale", `<select id="xbSetLcScale">${options(scales.map(([v, l]) => [v, l]), o.scale)}</select>`)
          + `<label class="xbCheck"><input id="xbSetLcFollow" type="checkbox"${o.follow ? " checked" : ""}> ${h(t("Follow the reader as they move"))}</label>`
          + `<label class="xbCheck"><input id="xbSetLcBar" type="checkbox"${o.toolbar ? " checked" : ""}> ${h(t("Show the buttons in one row, as a toolbar"))}</label>`
          + `<label class="xbCheck"><input id="xbSetLcAcc" type="checkbox"${o.accuracy ? " checked" : ""}> ${h(t("Show how accurate the location is"))}</label>`
          + `<label class="xbCheck"><input id="xbSetLcStart" type="checkbox" aria-describedby="xbLcStartHint"${o.start ? " checked" : ""}> ${h(t("Ask for the location when the page opens"))}</label>`
          + `<p class="xbHint" id="xbLcStartHint">${h(t("Some browsers do not ask when the request is not a click, and the reader then has to press the button."))}</p>`
          + `<p class="xbHint">${h(t("The browser asks the reader first. The location stays in their browser; it is not sent to the server."))}</p>`;
      }
      if (kind === "arcgis/3d-toolbox") {
        // Which tools, which opens with the page, across or down; Daylight's play and today, the starting weather (step 95).
        const NAMES = { daylight: "Daylight", shadowcast: "Shadow cast", lineofsight: "Line of sight", weather: "Weather", slice: "Slice" };
        const list = Array.isArray(c.tools) ? c.tools.filter(isObject) : [];
        const of = id => list.find(x => x.id === id) || {};
        const on = id => !list.length || (list.some(x => x.id === id) && of(id).enable !== false);
        const opens = (list.find(x => x.enable !== false && x.activedOnLoad === true) || {}).id || "";
        const dl = isObject(of("daylight").config) ? of("daylight").config : {};
        const wt = isObject(of("weather").config) ? of("weather").config : {};
        const a = isObject(c.arrangement) ? c.arrangement : {};
        // Each tool's own settings are shown while the tool is on (ux round 89, D3); the last tool on stays on, and says so (D1).
        const needs = ids => ids.some(on) ? "" : " hidden";
        body += `<fieldset class="xbWhen" aria-describedby="xbTbToolsHint xb3dHint"><legend>${h(t("Tools"))}</legend>${X.TOOLBOX_TOOLS.map(id =>
            `<label class="xbCheck"><input type="checkbox" data-tb-tool="${id}" aria-describedby="xbTbToolsHint"${on(id) ? " checked" : ""}> ${h(t(NAMES[id]))}</label>`).join("")}
            <p class="xbHint" id="xbTbToolsHint">${h(t("At least one tool stays on: the last one on cannot be turned off."))}</p></fieldset>`
          + field("xbSetTbOpen", "Open when the page opens", `<select id="xbSetTbOpen">${options([["", t("None")], ...X.TOOLBOX_TOOLS.filter(on).map(id => [id, t(NAMES[id])])], opens)}</select>`)
          + field("xbSetTbDir", "Tools laid out", `<select id="xbSetTbDir">${options([["horizontal", t("Across")], ["vertical", t("Up and down")]], a.direction === "vertical" ? "vertical" : "horizontal")}</select>`)
          + `<label class="xbCheck" data-tb-needs="daylight"${needs(["daylight"])}><input id="xbSetTbPlay" type="checkbox"${dl.dateTimeAutoPlay === true ? " checked" : ""}> ${h(t("Daylight plays the day when it opens"))}</label>`
          + `<label class="xbCheck" data-tb-needs="daylight shadowcast"${needs(["daylight", "shadowcast"])}><input id="xbSetTbNow" type="checkbox"${dl.defaultTimeSettingMode === "syncWithCurrentDateAndTime" ? " checked" : ""}> ${h(t("Daylight and shadow cast start from today's date and time"))}</label>`
          + `<div data-tb-needs="weather"${needs(["weather"])}>` + field("xbSetTbWeather", "Weather it starts with", `<select id="xbSetTbWeather">${options([["sunny", t("Sunny")], ["cloudy", t("Cloudy")], ["rainy", t("Rainy")], ["snowy", t("Snowy")], ["foggy", t("Foggy")]],
            ["sunny", "cloudy", "rainy", "snowy", "foggy"].includes(wt.weatherType) ? wt.weatherType : "sunny")}</select>`) + `</div>`
          + `<p class="xbHint" id="xb3dHint">${h(t("These tools work on a 3D scene. Over a web map, the widget says so."))}</p>`;
      }
      if (kind === "arcgis/fly-controller") {
        const items = Array.isArray(c.itemsList) ? c.itemsList.filter(isObject) : [];
        const item = name => items.find(x => x.name === name) || {};
        const used = name => !items.length || (items.some(x => x.name === name) && item(name).isInUse !== false);
        body += `<fieldset class="xbWhen" aria-describedby="xbFlyWaysHint xb3dHint"><legend>${h(t("Ways of flying"))}</legend>`
          + `<label class="xbCheck"><input type="checkbox" data-fly-way="ROTATE" aria-describedby="xbFlyWaysHint"${used("ROTATE") ? " checked" : ""}> ${h(t("Rotate"))}</label>`
          + `<label class="xbCheck"><input type="checkbox" data-fly-way="PATH" aria-describedby="xbFlyWaysHint"${used("PATH") ? " checked" : ""}> ${h(t("Fly a path"))}</label>`
          + `<p class="xbHint" id="xbFlyWaysHint">${h(t("At least one way stays on: the last one on cannot be turned off."))}</p></fieldset>`
          + `<p class="xbHint" id="xb3dHint">${h(t("The fly controller works on a 3D scene. Over a web map, the widget says so."))}</p>`
          + `<label class="xbCheck"><input id="xbSetFlyCw" type="checkbox"${item("ROTATE").direction === "CW" ? " checked" : ""}> ${h(t("Rotate clockwise"))}</label>`
          + field("xbSetFlySpeed", "Speed", `<select id="xbSetFlySpeed">${options([["slow", t("Slow")], ["default", t("Normal")], ["fast", t("Fast")]],
            ["slow", "fast"].includes(item("ROTATE").defaultSpeed) ? item("ROTATE").defaultSpeed : "default")}</select>`)
          + field("xbSetFlyDir", "Buttons laid out", `<select id="xbSetFlyDir">${options([["HORIZONTAL", t("Across")], ["VERTICAL", t("Up and down")]], c.layout === "VERTICAL" ? "VERTICAL" : "HORIZONTAL")}</select>`);
      }
      if (kind === "arcgis/building-explorer") {
        const g = isObject(c.general) ? c.general : {};
        const ds = sceneSourceOf(w);
        const ms = ds && isObject(c.mapSettings) && isObject(c.mapSettings[ds]) ? c.mapSettings[ds] : {};
        body += `<label class="xbCheck"><input id="xbSetBeZoom" type="checkbox"${g.zoomToLayer !== false ? " checked" : ""}> ${h(t("Zoom to the building when the page opens"))}</label>`
          + `<label class="xbCheck"><input id="xbSetBeFilter" type="checkbox" aria-describedby="xbBeFilterHint"${g.applyFilterOnDs === true ? " checked" : ""}> ${h(t("Filter the building's data by the level and phase chosen"))}</label>`
          + `<p class="xbHint" id="xbBeFilterHint">${h(t("Tables, lists and charts that read the building's layers then show the chosen level and phase only."))}</p>`
          + `<p class="xbHint" id="xb3dHint">${h(t("The building explorer works on a 3D scene with a building layer. Over a web map, the widget says so."))}</p>`
          + (ds ? `<fieldset class="xbWhen" aria-describedby="xbBePartsHint"><legend>${h(t("Shown in the explorer"))}</legend>`
            + `<label class="xbCheck"><input type="checkbox" data-be-part="enableLevel" aria-describedby="xbBePartsHint"${ms.enableLevel !== false ? " checked" : ""}> ${h(t("Levels"))}</label>`
            + `<label class="xbCheck"><input type="checkbox" data-be-part="enablePhase" aria-describedby="xbBePartsHint"${ms.enablePhase !== false ? " checked" : ""}> ${h(t("Phases"))}</label>`
            + `<label class="xbCheck"><input type="checkbox" data-be-part="enableCtegories" aria-describedby="xbBePartsHint"${(ms.enableCategories ?? ms.enableCtegories) !== false ? " checked" : ""}> ${h(t("Categories"))}</label>`
            + `<p class="xbHint" id="xbBePartsHint">${h(t("At least one part stays shown: the last one shown cannot be hidden."))}</p></fieldset>`
            : `<p class="xbHint">${h(t("Choose a map that shows a web scene to choose what the explorer shows."))}</p>`);
      }
      if (kind === "arcgis/processing-templates") {
        body += `<p class="xbHint">${h(t("The raster functions of the map's image layers are offered, with As published first. There is nothing to set."))}</p>`;
      }
      if (kind === "arcgis/image-collection-explorer") {
        // Each as the runtime reads it when the setting is absent (step 97).
        const ICE = [["enableAttributeFilter", "Filter by name", true], ["enableSpatialFilter", "Filter to the map's view", false], ["enableImageTypeFilter", "Include overviews on request", false],
          ["enableSort", "Sort the images", true], ["enableListSettings", "List settings", false], ["enableViewImageDetails", "Details of an image", true], ["enableZoomTo", "Zoom to an image", true], ["enableAddToMap", "Add an image to the map", false]];
        const per = Math.max(1, Math.min(200, Number(c.maxImageItemCountPerPage) || 60));
        body += `<fieldset class="xbWhen" aria-describedby="xbIceOptsHint"><legend>${h(t("Offered to readers"))}</legend>${ICE.map(([k, label, dflt]) =>
            `<label class="xbCheck"><input type="checkbox" data-ice-opt="${k}"${(typeof c[k] === "boolean" ? c[k] : dflt) ? " checked" : ""}> ${h(t(label))}</label>`).join("")}
            <p class="xbHint" id="xbIceOptsHint">${h(t("Each may be off: the list of images and Show only this image are always there."))}</p></fieldset>`
          + field("xbSetIcePer", "Images per page", `<input id="xbSetIcePer" type="number" min="1" max="200" step="1" value="${per}">`, "From 1 to 200; Show more lists the next page.");
      }
      if (kind === "arcgis/coordinate-conversion") {
        const o = X.conversionOptions(w);
        const names = { dd: "Decimal degrees", ddm: "Degrees and decimal minutes", dms: "Degrees, minutes and seconds", utm: "UTM", mgrs: "MGRS", usng: "USNG", xy: "Map X and Y (Web Mercator, metres)", address: "Address" };
        // Each notation's own label and pattern (step 60), as the widget keeps them: shown where the notation is.
        const stored = name => (Array.isArray(w.config.outputSettings) ? w.config.outputSettings : []).find(x => isObject(x) && x.name === name) || {};
        const own = name => {
          const e = stored(name);
          const label = typeof e.label === "string" && e.label.trim() !== X.CONVERSION_DEFAULT_LABELS[name] ? e.label.trim() : "";
          const pattern = typeof e.currentPattern === "string" && e.currentPattern.trim() && (e.isCustom === true || e.currentPattern !== e.defaultPattern) ? e.currentPattern : "";
          return { label, pattern };
        };
        const ownFields = x => `<div class="xbCcOwn" role="group" aria-label="${h(t(names[x]))}" data-cc-of="${x}"${o.formats.includes(x) ? "" : " hidden"}>
            <label for="xbSetCcLabel-${x}">${h(t("Label"))}</label><input type="text" id="xbSetCcLabel-${x}" data-cc-label="${x}" dir="auto" maxlength="60" value="${h(own(x).label)}" placeholder="${h(t(X.CONVERSION_DEFAULT_LABELS[x]))}">
            ${x === "address" ? "" : `<label for="xbSetCcPattern-${x}">${h(t("Pattern"))}</label><input type="text" id="xbSetCcPattern-${x}" data-cc-pattern="${x}" dir="ltr" maxlength="80" value="${h(own(x).pattern)}" placeholder="${h(t("Studio's notation"))}" aria-describedby="xbCcPatHint">`}</div>`;
        const scales = [[1000, "1:1,000"], [5000, "1:5,000"], [10000, "1:10,000"], [50000, "1:50,000"], [250000, "1:250,000"]];
        if (!scales.some(([v]) => v === o.scale)) scales.push([o.scale, `1:${o.scale}`]);
        body += `<fieldset class="xbWhen" aria-describedby="xbCcHint"><legend>${h(t("Notations shown"))}</legend>${Object.keys(names).map(x =>
            `<label class="xbCheck"><input type="checkbox" data-cc-format="${x}"${o.formats.includes(x) ? " checked" : ""}> ${h(t(names[x]))}</label>${ownFields(x)}`).join("")}<p class="xbHint" id="xbCcHint">${h(t("At least one stays shown. Readers can type degrees, UTM, MGRS or USNG whether they are shown or not."))}</p>
            <p class="xbHint" id="xbCcPatHint">${h(t("In a pattern, Y and X stand for the degrees, A to D for minutes and seconds, N and E for the hemispheres; Z, B, S, X and Y for the parts of UTM and MGRS. Left empty, Studio's notation is used."))}</p></fieldset>`
          + field("xbSetCcScale", "Zoom scale", `<select id="xbSetCcScale">${options(scales, o.scale)}</select>`, "The scale a typed place is shown at.");
      }
      if (kind === "arcgis/elevation-profile") {
        const mapDs = (((raw().widgets[now] || {}).useDataSources || [])[0] || {}).dataSourceId || "";
        const o = X.elevationOptions(w, mapDs);
        body += (mapDs ? field("xbSetElGround", "Ground", `<select id="xbSetElGround"><option value="">${h(t("Loading the elevation surfaces…"))}</option></select>`, "The elevation surface a profile is read from.")
            : `<p class="xbHint">${h(t("Choose a map, and its web map, first."))}</p>`)
          + field("xbSetElUnits", "Units", `<select id="xbSetElUnits">${options([["metric", t("Kilometers and meters")], ["imperial", t("Miles and feet")]], o.imperial ? "imperial" : "metric")}</select>`)
          + `<label class="xbCheck"><input id="xbSetElExport" type="checkbox"${o.allowExport ? " checked" : ""}> ${h(t("Readers can download the profile"))}</label>`
          + `<label class="xbCheck"><input id="xbSetElTitles" type="checkbox"${o.axisTitles ? " checked" : ""}> ${h(t("Axis titles"))}</label>`
          + `<label class="xbCheck"><input id="xbSetElLegend" type="checkbox"${o.legend ? " checked" : ""}> ${h(t("Legend"))}</label>`
          + `<label class="xbCheck"><input id="xbSetElKeep" type="checkbox"${o.keep ? " checked" : ""}> ${h(t("Keep the profile when the widget is closed"))}</label>`;
      }
      if (kind === "common/edit") {
        const mapDs = (((raw().widgets[now] || {}).useDataSources || [])[0] || {}).dataSourceId || "";
        body += field("xbSetEdDesc", "Instructions", `<input id="xbSetEdDesc" type="text" dir="auto" maxlength="300" value="${h(X.editOptions(w).description)}">`, "Shown above the editing tools.")
          + `<fieldset class="xbWhen" id="xbSetEdLayers"><legend>${h(t("Layers to edit"))}</legend><p class="xbHint">${h(t(mapDs ? "Loading the layers…" : "Choose a map, and its web map, first."))}</p></fieldset>`;
      }
      if (kind === "arcgis/directions") {
        const o = X.directionsOptions(w, raw());
        // A preset stop as degrees, latitude first, as a reader types one; empty where there is none.
        const at = p => (p ? `${p.y.toFixed(6)}, ${p.x.toFixed(6)}` : "");
        body += field("xbSetDirUnits", "Units", `<select id="xbSetDirUnits">${options([["metric", t("Kilometers and meters")], ["imperial", t("Miles and feet")]], o.imperial ? "imperial" : "metric")}</select>`)
          + `<p class="xbHint" id="xbDirRoute">${h(t("Routes are found by this organization's route service."))}</p>`
          // Where a typed stop is looked up (`searchConfig`, format §5.22; ADR-361 §5.35): as a Search's sources are chosen.
          + `<fieldset class="xbWhen" aria-describedby="xbSetDirFrom-hint"><legend>${h(t("Stops are looked up in"))}</legend>`
          + `<label class="xbCheck"><input type="checkbox" id="xbSetDirGeo"${o.sources.some(x => x.kind === "geocoder") ? " checked" : ""}> ${h(t("The organization's address search"))}</label>`
          + `<div id="xbSetDirLayers"><p class="xbHint">${h(t("Loading the layers…"))}</p></div></fieldset>`
          + `<p class="xbHint" id="xbSetDirFrom-hint">${h(t("A layer is searched in the field it is named by. With nothing chosen, a typed coordinate or the name of something on the map is read."))}</p>`
          + field("xbSetDirHint", "Hint in the field", `<input id="xbSetDirHint" type="text" value="${h(o.hint)}">`)
          + field("xbSetDirSug", "Suggestions while typing, at most", `<input id="xbSetDirSug" type="number" min="1" max="20" step="1" inputmode="numeric" value="${o.suggestions}">`)
          + `<label class="xbCheck"><input type="checkbox" id="xbSetDirHere"${o.myLocation ? " checked" : ""}> ${h(t("Offer the reader's location"))}</label>`
          // The stops it opens with (`routeConfig.presetStart`, `presetEnd`).
          + `<fieldset class="xbWhen" aria-describedby="xbSetDirPreset-hint"><legend>${h(t("Stops it opens with"))}</legend>`
          + field("xbSetDirStart", "Start, as latitude and longitude", `<input id="xbSetDirStart" type="text" dir="ltr" autocomplete="off" spellcheck="false" value="${h(at(o.start))}">`)
          + field("xbSetDirStartName", "The start's name", `<input id="xbSetDirStartName" type="text" value="${h(o.start ? o.start.name : "")}" translate="no">`)
          + field("xbSetDirEnd", "End, as latitude and longitude", `<input id="xbSetDirEnd" type="text" dir="ltr" autocomplete="off" spellcheck="false" value="${h(at(o.end))}">`)
          + field("xbSetDirEndName", "The end's name", `<input id="xbSetDirEndName" type="text" value="${h(o.end ? o.end.name : "")}" translate="no">`)
          + `<p class="xbHint" id="xbSetDirPreset-hint">${h(t("For example 41.0082, 28.9784. Left empty, the reader gives the stop."))}</p></fieldset>`
          + `<p class="xbHint">${h(t("Readers type a coordinate or the name of something on the map, or choose the place on the map. Nothing is saved."))}</p>`;
      }
      if (kind === "arcgis/draw") {
        const o = X.drawOptions(w);
        // The builder's own settings for a Draw's units and decimals, what it offers the reader, and whether its
        // drawings are listed among the map's layers (§5.35 step 54; until then it kept what came).
        const drawMeasureSettings = (w2, o2) => {
          const unitNames = { meters: "Meters", kilometers: "Kilometers", feet: "Feet", yards: "Yards", miles: "Miles", "nautical-miles": "Nautical miles",
            "square-meters": "Square meters", "square-kilometers": "Square kilometers", hectares: "Hectares", acres: "Acres", "square-feet": "Square feet",
            "square-yards": "Square yards", "square-miles": "Square miles", dd: "Decimal degrees", dms: "Degrees, minutes and seconds" };
          const legends = { Point: "Units for coordinates", Polyline: "Units for lengths", Polygon: "Units for areas" };
          const units = Object.keys(X.DRAW_UNITS).map(type => `<fieldset class="xbWhen"><legend>${h(t(legends[type]))}</legend>${X.DRAW_UNITS[type].map(v =>
            `<label class="xbCheck"><input type="checkbox" data-draw-unit="${type}|${v}"${o2.units[type].includes(v) ? " checked" : ""}> ${h(t(unitNames[v]))}</label>`).join("")}</fieldset>`).join("");
          const places = [["point", "Decimals for coordinates"], ["line", "Decimals for lengths"], ["area", "Decimals for areas"]].map(([k, label]) =>
            field(`xbSetDrPlaces-${k}`, label, `<input id="xbSetDrPlaces-${k}" type="number" min="0" max="10" step="1" inputmode="numeric" data-draw-places="${k}" value="${o2.decimals[k]}">`)).join("");
          const d = isObject(w2.config && w2.config.drawOptions) ? w2.config.drawOptions : {};
          const offers = [["featureToFeatureEnabled", "Offer snapping to the map's features"], ["tooltipEnabled", "Offer the measurement while drawing"],
            ["segmentLabelEnabled", "Offer each segment's length"], ["gridEnabled", "Offer a grid to snap to"], ["geometryGuidesEnabled", "Offer guides straight on and at right angles"],
            ["enableExport", "Let readers download their drawings"], ["enableImport", "Let readers add drawings from a file"]]
            .map(([k, label]) => `<label class="xbCheck"><input type="checkbox" data-draw-offer="${k}"${d[k] === true ? " checked" : ""}> ${h(t(label))}</label>`).join("");
          return `<p class="xbHint">${h(t("With no unit chosen, a length or an area is given in the metric unit its size suits, and a coordinate in decimal degrees. With more than one, the reader chooses."))}</p>`
            + units + places + `<fieldset class="xbWhen"><legend>${h(t("What readers are offered"))}</legend>${offers}</fieldset>`
            + `<label class="xbCheck"><input id="xbSetDrListed" type="checkbox"${o2.listed ? " checked" : ""}> ${h(t("List the drawings among the map's layers"))}</label>`;
        };
        const names = { point: "Point", polyline: "Line", polygon: "Polygon", rectangle: "Rectangle", circle: "Circle",
          freehandPolyline: "Freehand line", freehandPolygon: "Freehand polygon", text: "Text" };
        body += `<fieldset class="xbWhen" aria-describedby="xbDrToolsHint"><legend>${h(t("Shapes"))}</legend>${X.DRAW_TOOLS.map(x =>
            `<label class="xbCheck"><input type="checkbox" data-draw-tool="${x}"${o.tools.includes(x) ? " checked" : ""}> ${h(t(names[x]))}</label>`).join("")}<p class="xbHint" id="xbDrToolsHint">${h(t("At least one shape stays offered."))}</p></fieldset>`
          + `<label class="xbCheck"><input id="xbSetDrKeep" type="checkbox"${o.continuous ? " checked" : ""}> ${h(t("Keep a shape chosen after each drawing"))}</label>`
          + `<label class="xbCheck"><input id="xbSetDrMeasure" type="checkbox"${o.measure ? " checked" : ""}> ${h(t("Measure each drawing on the map"))}</label>`
          + `<label class="xbCheck"><input id="xbSetDrToolbar" type="checkbox"${o.toolbar ? " checked" : ""}> ${h(t("Show the tools as a toolbar"))}</label>`
          + drawMeasureSettings(w, o)
          + `<p class="xbHint">${h(t("What a reader draws stays on their screen for that visit; it is not saved."))}</p>`;
      }
      if (kind === "arcgis/analysis") {
        body += `<fieldset class="xbWhen" id="xbSetAnTools"><legend>${h(t("Tools"))}</legend><p class="xbHint">${h(t("Loading this server's tools…"))}</p></fieldset>`
          + `<p class="xbHint">${h(t("A tool is a task of a geoprocessing service on this server. Readers fill in its form and run it; a layer it makes goes on the map this widget follows."))}</p>`;
      }
      if (kind === "common/print") {
        const o = X.printOptions(w);
        const names = { pdf: "PDF", png32: "PNG (32-bit)", png8: "PNG (8-bit)", jpg: "JPG" };
        body += field("xbSetPrTitle", "Title", `<input id="xbSetPrTitle" type="text" dir="auto" maxlength="200" value="${h(o.title)}">`, "The reader can change it before printing.")
          + field("xbSetPrLayout", "Layout the reader starts on", `<select id="xbSetPrLayout">${options(o.templates.map(tp => [tp.layout, tp.own ? tp.label : t(tp.label)]), o.templates[0] && o.templates[0].layout)}</select>`)
          + `<fieldset class="xbWhen" aria-describedby="xbPrFormatsHint"><legend>${h(t("Formats offered"))}</legend>${X.PRINT_FORMATS.map(f =>
              `<label class="xbCheck"><input type="checkbox" data-print-format="${f}"${o.formats.includes(f) ? " checked" : ""}> ${h(t(names[f] || f))}</label>`).join("")}<p class="xbHint" id="xbPrFormatsHint">${h(t("At least one format stays offered."))}</p></fieldset>`
          + field("xbSetPrFormat", "File format", `<select id="xbSetPrFormat">${options(o.formats.map(f => [f, t(names[f] || f)]), o.format)}</select>`)
          // Classic or Compact, and Show print area (`modeType`, `enablePreview`; format §5.15).
          + field("xbSetPrMode", "Mode", `<select id="xbSetPrMode" aria-describedby="xbSetPrMode-hint">${options([["CLASSIC", t("Classic")], ["COMPACT", t("Compact")]], o.compact ? "COMPACT" : "CLASSIC")}</select>`)
          + `<p class="xbHint" id="xbSetPrMode-hint">${h(printModeSays(o.compact))}</p>`
          + `<label class="xbCheck"><input id="xbSetPrPreview" type="checkbox"${o.preview ? " checked" : ""}> ${h(t("Offer Show print area, which outlines on the map what will be printed"))}</label>`;
        // What the reader may change, and what each starts with (format §5.15): the `enable…` switches and the values
        // the templates start with, written on every template — and those `commonSetting` holds, there too.
        const op = (o.templates[0] && o.templates[0].options) || {};
        const may = [["enableAuthor", "Author", op.author], ["enableCopyright", "Copyright", op.copyright], ["enableLegend", "Legend", op.legend],
          ["enableNorthArrow", "North arrow", op.north], ["enableScalebarUnit", "Scale bar units", op.unit], ["enableQuality", "Quality (DPI)", op.quality],
          ["enableMapPrintExtents", "What to print", op.extent], ["enableOutputSpatialReference", "Spatial reference (WKID)", op.sr], ["enableMapSize", "Map size (map only)", op.size]];
        body += `<fieldset class="xbWhen"><legend>${h(t("The reader may change"))}</legend>${may.map(([k, label, v]) =>
            `<label class="xbCheck"><input type="checkbox" data-print-may="${k}"${v ? " checked" : ""}> ${h(t(label))}</label>`).join("")}</fieldset>`
          + field("xbSetPrAuthor", "The author it starts with", `<input id="xbSetPrAuthor" type="text" dir="auto" maxlength="200" value="${h(op.authorText || "")}">`)
          + field("xbSetPrCopy", "The copyright it starts with", `<input id="xbSetPrCopy" type="text" dir="auto" maxlength="200" value="${h(op.copyrightText || "")}">`)
          + `<label class="xbCheck"><input id="xbSetPrLegend" type="checkbox"${op.legendOn !== false ? " checked" : ""}> ${h(t("Include the legend"))}</label>`
          + field("xbSetPrUnit", "The scale bar units it starts with", `<select id="xbSetPrUnit">${options(["Miles", "Kilometers", "Meters", "Feet"].map(u => [u, t(u)]), op.unitValue || "Miles")}</select>`)
          + field("xbSetPrExtent", "What it prints at first", `<select id="xbSetPrExtent">${options([["CURRENT MAP EXTENT", t("The map's current area")], ["CURRENT MAP SCALE", t("The map's current scale")], ["SET MAP SCALE", t("A scale I set")]], op.extentType || "CURRENT MAP EXTENT")}</select>`)
          + field("xbSetPrScale", "Scale 1:", `<input id="xbSetPrScale" type="number" min="1" step="1" inputmode="numeric" value="${op.scale || ""}"${(op.extentType || "CURRENT MAP EXTENT") === "SET MAP SCALE" ? "" : " disabled"}>`, "Used when what to print is a scale set here.")
          + field("xbSetPrDpi", "The quality it starts with (DPI)", `<input id="xbSetPrDpi" type="number" min="48" max="300" step="1" inputmode="numeric" value="${op.dpi || 96}">`)
          + field("xbSetPrWidth", "The map's width it starts with, in pixels", `<input id="xbSetPrWidth" type="number" min="50" max="4000" step="1" inputmode="numeric" value="${op.width || 800}">`)
          + field("xbSetPrHeight", "The map's height it starts with, in pixels", `<input id="xbSetPrHeight" type="number" min="50" max="4000" step="1" inputmode="numeric" value="${op.height || 1100}">`, "Used by a Map only print.")
          + `<p class="xbHint">${h(t("Prints are made by this server's print service, with the layouts it has."))}</p>`;
      }
    } else if (READS_LAYER.has(kind)) {
      body += field("xbSetLayer", "Layer", `<select id="xbSetLayer"><option value="">${h(t("Loading the layers…"))}</option></select>`, "A layer of a web map one of this page's maps shows.");
      if (kind === "arcgis/feature-info") {
        const fst = isObject(c.style) ? c.style : {};
        const hexOf = (v, d) => (/^#[0-9a-f]{6}$/i.test(String(v || "")) ? v : d);
        const size = isObject(fst.fontSize) && Number(fst.fontSize.distance) > 1 ? Number(fst.fontSize.distance) : 14;
        const sty = c.styleType === "custom" ? "custom" : c.styleType === "syncWithTheme" ? "syncWithTheme" : "usePopupDefined";
        body += `<label class="xbCheck"><input id="xbSetFiTitle" type="checkbox"${c.title === false ? "" : " checked"}> ${h(t("Show its title"))}</label>`
          + `<fieldset class="xbWhen"><legend>${h(t("Parts shown"))}</legend>${[["fields", "Fields"], ["media", "Media"], ["attachments", "Attachments"], ["lastEditInfo", "Who edited it last, and when"]].map(([k, label]) =>
            `<label class="xbCheck"><input type="checkbox" data-fi-part="${k}"${c[k] === false ? "" : " checked"}> ${h(t(label))}</label>`).join("")}</fieldset>`
          + `<p class="xbHint">${h(t("Who edited it last is shown where the layer keeps track of edits."))}</p>`
          + field("xbSetFiStyle", "Text style", `<select id="xbSetFiStyle">${options([["usePopupDefined", t("As the pop-up has it")], ["syncWithTheme", t("The page's theme")], ["custom", t("Custom")]], sty)}</select>`)
          + (sty === "custom" ? field("xbSetFiColour", "Text colour", `<input id="xbSetFiColour" type="color" value="${h(hexOf(fst.textColor, "#000000"))}">`)
            + field("xbSetFiSize", "Text size, in pixels", `<input id="xbSetFiSize" type="number" min="8" max="48" step="1" inputmode="numeric" value="${size}">`)
            + field("xbSetFiBack", "Background", `<input id="xbSetFiBack" type="color" value="${h(hexOf(fst.backgroundColor, "#ffffff"))}">`) : "")
          + field("xbSetFiMost", "Records it goes through", `<input id="xbSetFiMost" type="number" min="0" max="1000" step="1" inputmode="numeric" value="${c.limitGraphics === true && Number(c.maxGraphics) > 0 ? Number(c.maxGraphics) : 0}">`, "0 means every record.")
          + `<p class="xbHint">${h(t("A row picked in a table or a list of the same layer shows here."))}</p>`;
      }
      if (kind === "common/chart") {
        const chart = isObject(c.webChart) ? c.webChart : {};
        const s0 = Array.isArray(chart.series) && chart.series[0] ? chart.series[0] : {};
        const st = (chart.dataSource && chart.dataSource.query && (chart.dataSource.query.outStatistics || [])[0]) || {};
        body += field("xbSetKind", "Chart", `<select id="xbSetKind">${options([["bar", t("Bars")], ["pie", t("Pie")]], s0.type === "pieSeries" ? "pie" : "bar")}</select>`)
          + field("xbSetCat", "Category field", `<select id="xbSetCat" data-now="${h(s0.x || "")}"></select>`)
          + field("xbSetStat", "Statistic", `<select id="xbSetStat">${options([["count", t("Count")], ["sum", t("Sum")], ["avg", t("Average")]], st.statisticType || "count")}</select>`)
          + field("xbSetVal", "Value field", `<select id="xbSetVal" data-now="${h(st.statisticType && st.statisticType !== "count" ? st.onStatisticField || "" : "")}"></select>`);
      }
    } else if (kind === "arcgis/query") {
      body += querySettings(w);
    } else if (kind === "common/filter") {
      body += filterSettings(w);
    } else if (kind === "common/navigator") {
      const all = Object.values(isObject(raw().sections) ? raw().sections : {}).filter(isObject);
      const d = isObject(c.display) ? c.display : {};
      body += all.length
        ? field("xbSetSection", "Section", `<select id="xbSetSection">${options([["", t("None")], ...all.map(s => [s.id, labelOf(s)])], (c.data && c.data.section) || "")}</select>`)
          + field("xbSetNavType", "Shown as", `<select id="xbSetNavType">${options([["nav", t("A button for each view")], ["navButtonGroup", t("Previous and Next")]], d.type === "navButtonGroup" ? "navButtonGroup" : "nav")}</select>`)
          + field("xbSetNavDir", "Direction", `<select id="xbSetNavDir">${options([["across", t("Across")], ["down", t("Up and down")]], d.vertical ? "down" : "across")}</select>`)
        : `<p class="xbHint">${h(t("Add a section first: a navigator changes the view a section shows."))}</p>`;
    } else if (kind === "survey123") {
      body += surveySettings(w);
    } else if (kind === "common/feature-report") {
      body += reportSettings(w);
    } else if (["layout/row", "layout/column", "layout/flowrow"].includes(kind)) {
      const gap = typeof c.space === "number" ? c.space : isObject(c.space) && Number.isFinite(Number(c.space.distance)) && c.space.distance !== null ? Number(c.space.distance) : "";
      body += field("xbSetGap", "Space between widgets, in pixels", `<input id="xbSetGap" type="number" min="0" max="200" step="1" value="${h(gap)}" placeholder="0">`);
    } else if (kind === "layout/accordion") {
      const hd = isObject(c.header) ? c.header : {};
      const ts = isObject(hd.textStyle) ? hd.textStyle : {};
      const own = !!(hd.collapsedColor || hd.expandedColor || ts.color);
      const kept = v => (typeof v === "string" && v && !hexColour(v) ? t("Kept as it came: {0}. Choosing a colour replaces it.", v) : "");
      body += `<label class="xbCheck"><input id="xbSetAccOne" type="checkbox"${c.singleMode === true ? " checked" : ""}> ${h(t("One panel open at a time"))}</label>`
        + `<label class="xbCheck"><input id="xbSetAccAll" type="checkbox"${c.showToggleAll === true ? " checked" : ""}${c.singleMode === true ? " disabled" : ""} aria-describedby="xbSetAccAll-hint"> ${h(t("A button that opens or closes them all"))}</label>`
        + `<p class="xbHint" id="xbSetAccAll-hint">${h(t("Not offered when one panel is open at a time."))}</p>`
        // Its headers (§5.35 step 69): the widget's icon, the side the open and close mark is on, and colours.
        + `<fieldset class="xbWhen"><legend>${h(t("Its headers"))}</legend>`
        + `<label class="xbCheck"><input id="xbSetAccIcons" type="checkbox"${hd.showWidgetIcon === true ? " checked" : ""}> ${h(t("Each widget's icon before its name"))}</label>`
        + field("xbSetAccSide", "The open and close mark", `<select id="xbSetAccSide">${options([["right", t("At the end")], ["left", t("At the start")]], hd.togglePosition === "left" ? "left" : "right")}</select>`)
        + `<label class="xbCheck"><input id="xbSetAccOwn" type="checkbox"${own ? " checked" : ""}> ${h(t("Colours of their own"))}</label>`
        + (own ? field("xbSetAccShut", "When closed", `<input id="xbSetAccShut" type="color" aria-describedby="xbSetAccRead" value="${h(hexColour(hd.collapsedColor) || "#f2f2f2")}">`, kept(hd.collapsedColor))
          + field("xbSetAccOpen", "When open", `<input id="xbSetAccOpen" type="color" aria-describedby="xbSetAccRead" value="${h(hexColour(hd.expandedColor) || hexColour(hd.collapsedColor) || "#e6e6e6")}">`, kept(hd.expandedColor))
          + field("xbSetAccInk", "Text colour", `<input id="xbSetAccInk" type="color" aria-describedby="xbSetAccRead" value="${h(hexColour(ts.color) || "#1a1a1a")}">`, kept(ts.color))
          + `<p class="xbHint xbWarnHint" id="xbSetAccRead" aria-live="polite">${accReadHtml(hd)}</p>` : "")
        + `</fieldset>`;
    } else if (kind === "layout/sidebar") {
      body += field("xbSetSideDir", "Panes", `<select id="xbSetSideDir">${options([["HORIZONTAL", t("Side by side")], ["VERTICAL", t("One above the other")]], c.direction === "VERTICAL" ? "VERTICAL" : "HORIZONTAL")}</select>`)
        + field("xbSetSideFolds", "The pane that folds away", `<select id="xbSetSideFolds">${options([["FIRST", t("The first")], ["SECOND", t("The second")]], c.collapseSide === "SECOND" ? "SECOND" : "FIRST")}</select>`)
        + field("xbSetSideSize", "Its size, in pixels", `<input id="xbSetSideSize" type="number" min="40" max="2000" step="1" value="${h(parseInt(c.size, 10) || 300)}">`);
    } else if (kind === "layout/grid") {
      const lid = X.widgetLayout(w, "DEFAULT", "LARGE", "LARGE");
      const L = lid && raw().layouts[lid];
      if (L) body += field("xbSetGridSplit", "Its places are", `<select id="xbSetGridSplit">${options([["across", t("Side by side")], ["down", t("One above the other")], ["tabs", t("Tabs, one shown at a time")]], X.gridSplit(L))}</select>`)
        + (X.gridSplit(L) === "tabs" ? "" : `<label class="xbCheck"><input id="xbSetGridMove" type="checkbox"${isObject(L.setting) && L.setting.resizable === true ? " checked" : ""}> ${h(t("Readers can make its parts larger or smaller"))}</label>`)
        // Portal's Allow expansion, padding and padding colour (format §4.1; ADR-361 §5.21).
        + (() => {
          const st = isObject(L.setting) ? L.setting : {};
          const tree = X.gridTree(L);
          const leaves = [];
          const walk = n => { if (!n) return; if (n.kind === "leaf") { if (!n.empty) leaves.push(n); } else n.children.forEach(walk); };
          walk(tree);
          const grows = leaves.length ? leaves.every(n => n.expandable) : st.expandable === true;
          const pad = isObject(st.style) && isObject(st.style.padding) && Array.isArray(st.style.padding.number) ? Number(st.style.padding.number[0]) || 0 : 0;
          const hex = /^#[0-9a-f]{6}$/i.test(String(st.paddingColor || "")) ? st.paddingColor : "#ffffff";
          return `<label class="xbCheck"><input id="xbSetGridGrow" type="checkbox"${grows ? " checked" : ""}> ${h(t("Readers can expand a part to fill the grid"))}</label>`
            + field("xbSetGridPad", "Padding, in pixels", `<input id="xbSetGridPad" type="number" min="0" max="80" step="1" inputmode="numeric" value="${pad}">`)
            + field("xbSetGridPadColour", "Padding colour", `<input id="xbSetGridPadColour" type="color" value="${h(hex)}">`, "Shown where the padding is more than none.");
        })();
    } else if (kind === "layout/fixed") {
      body += `<p class="xbHint">${h(t("A panel whose widgets are placed freely, as on the page."))}</p>`;
    } else {
      if (!heldSlots(w).length) body += `<p class="xbHint">${h(t("{0} is not drawn in Studio yet. Its settings are kept as they came.", X.kindName(kind)))}</p>`
        + `<p class="xbHint"><a href="${h(X.DEVELOPER_EDITION_GUIDE)}" target="_blank" rel="noopener">${h(t("How to show it with Esri's Experience Builder Developer Edition"))}<span class="xbSr"> ${h(t("(opens in a new tab)"))}</span></a></p>`;
    }
    // Nothing is chosen in a Feature Info: it pages (fourth ux review).
    if (READS_LAYER.has(kind) && kind !== "arcgis/feature-info") body += actionsSettings(w);
    if (X.DATA_ACTION_MATRIX[kind]) body += dataActionSettings(w);
    const slots = heldSlots(w);
    if (slots.length) body += `<div class="xbActions xbHeld">${slots.map(([slot, label]) => `<button type="button" data-edit-held="${h(slot)}">${h(t(label))}</button>`).join("")}</div>`;
    body += `<div class="xbActions">${bandBack()}${isFixed(at) ? `<button type="button" id="xbFront">${h(t("Bring to front"))}</button><button type="button" id="xbBack2">${h(t("Send to back"))}</button>` : ""}${removeButtons(chosen)}</div>`;
    panel.innerHTML = `<h2>${h(t("Settings"))}</h2><p class="xbKind">${h(X.kindName(kind))}</p>${body}`;
    wireSettings(w, kind);
    if (X.DATA_ACTION_MATRIX[kind]) wireDataActions(w);
  }

  /**
   * The Actions button's settings (Portal's builder's Action tab for data actions, format §6.1, step 58): whether the
   * widget offers the button (`enableDataAction`), each action it may offer (`dataActions[name].enabled`) — the
   * matrix's for its kind, and the actions of the target widgets on the page — and whether all the data's group says
   * how many records it holds (`showAllDataCount`).
   */
  function dataActionSettings(w) {
    const kind = X.kindOf(w.uri);
    const offered = X.DATA_ACTION_MATRIX[kind] || [];
    const set = isObject(w.dataActions) ? w.dataActions : {};
    const on = w.enableDataAction !== false;
    const kinds = new Set(Object.values(raw().widgets).filter(isObject).map(x => X.kindOf(x.uri)));
    const targets = X.TARGET_ACTIONS.filter(([, , k]) => kinds.has(k));
    const box = (key, label) => `<label class="xbCheck"><input type="checkbox" data-da-act="${h(key)}"${isObject(set[key]) && set[key].enabled === false ? "" : " checked"}> ${h(t(label))}</label>`;
    return `<fieldset class="xbWhen"><legend>${h(t("Actions on its records"))}</legend>
      <label class="xbCheck"><input type="checkbox" id="xbSetDaOn"${on ? " checked" : ""}> ${h(t("Offer an Actions button"))}</label>
      <fieldset class="xbMapActs" id="xbSetDaList"${on ? "" : " disabled"}><legend>${h(t("The actions it offers"))}</legend>
      ${offered.map(k => box(k, X.DATA_ACTION_NAMES[k] || k)).join("")}${targets.map(([k, label]) => box(k, label)).join("")}</fieldset>
      <label class="xbCheck"><input type="checkbox" id="xbSetDaCount"${w.showAllDataCount === true ? " checked" : ""}${on ? "" : " disabled"}> ${h(t("Show how many records all the data holds"))}</label></fieldset>`;
  }

  function wireDataActions(w) {
    const list = $("xbSetDaList");
    $("xbSetDaOn")?.addEventListener("change", e => {
      snapshot();
      w.enableDataAction = e.target.checked;
      if (list) list.disabled = !e.target.checked;
      if ($("xbSetDaCount")) $("xbSetDaCount").disabled = !e.target.checked;
      changed("");
    });
    for (const b of document.querySelectorAll("#xbSettings [data-da-act]")) b.addEventListener("change", () => {
      snapshot();
      const key = b.dataset.daAct;
      w.dataActions = isObject(w.dataActions) ? w.dataActions : {};
      w.dataActions[key] = { ...(isObject(w.dataActions[key]) ? w.dataActions[key] : {}), enabled: b.checked };
      changed("");
    });
    $("xbSetDaCount")?.addEventListener("change", e => { snapshot(); w.showAllDataCount = e.target.checked; changed(""); });
  }

  /**
   * What choosing something in a table, list or chart does to the other widgets (format §6; Portal's builder calls it
   * the widget's Action tab): each map may go to it — zoom, pan or flash — and filter its layer; each other data widget
   * may filter. Written as the experience's messageConfigs, so Portal's builder shows the same choices.
   */
  function actionsSettings(w) {
    const now = X.choicesOf(X.read(raw()), w.id);
    const has = (action, target) => now.some(c => c.action === action && c.target === target);
    const maps = widgetsOfKind("arcgis/arcgis-map");
    const others = Object.values(raw().widgets).filter(x => isObject(x) && x.id !== w.id && READS_LAYER.has(X.kindOf(x.uri)));
    if (!maps.length && !others.length) return `<fieldset class="xbWhen"><legend>${h(t("When something is chosen in it"))}</legend><p class="xbHint">${h(t("Add a map or another table, list or chart: choosing here can then move or filter it."))}</p></fieldset>`;
    const go = m => has("zoom", m.id) ? "zoom" : has("pan", m.id) ? "pan" : has("flash", m.id) ? "flash" : "";
    // Each map's two choices in a group named for the map, so the checkbox is not one of several alike (ux review 2).
    const rows = maps.map(m => `<fieldset class="xbMapActs"><legend>${h(t("Map “{0}”", labelOf(m)))}</legend>
        <label class="xbSr" for="xbGo-${h(m.id)}">${h(t("Movement"))}</label>
        <select id="xbGo-${h(m.id)}" data-act-go="${h(m.id)}">${options([["", t("Stays where it is")], ["zoom", t("Zooms to it")], ["pan", t("Pans to it")], ["flash", t("Flashes it")]], go(m))}</select>
        <label class="xbCheck"><input type="checkbox" data-act-filter="${h(m.id)}"${has("filter", m.id) ? " checked" : ""}> ${h(t("Shows only what is chosen"))}</label></fieldset>`).join("")
      + others.map(o => `<label class="xbCheck"><input type="checkbox" data-act-filter="${h(o.id)}"${has("filter", o.id) ? " checked" : ""}> ${h(t("Filters “{0}”", labelOf(o)))}</label>`).join("");
    return `<fieldset class="xbWhen"><legend>${h(t("When something is chosen in it"))}</legend>${rows}</fieldset>`;
  }

  /** The choices above written back as the widget's selection message. */
  function wireActions(w) {
    const panel = $("xbSettings");
    const controls = panel.querySelectorAll("[data-act-go], [data-act-filter]");
    for (const el of controls) el.addEventListener("change", () => {
      snapshot();
      const choices = [];
      for (const g of panel.querySelectorAll("[data-act-go]")) if (g.value) choices.push({ action: g.value, target: g.dataset.actGo });
      for (const f of panel.querySelectorAll("[data-act-filter]")) if (f.checked) choices.push({ action: "filter", target: f.dataset.actFilter });
      X.setSelectionActions(raw(), w.id, choices, raw().exbVersion || "1.17.0");
      changed(!choices.length ? `Choosing in “${labelOf(w)}” no longer changes other widgets. Not saved yet.`
        : choices.length === 1 ? `Choosing in “${labelOf(w)}” now changes one other widget. Not saved yet.`
        : `Choosing in “${labelOf(w)}” now changes other widgets in ${choices.length} ways. Not saved yet.`);
    });
  }

  function wireSettings(w, kind) {
    const c = w.config;
    let snapped = false;
    // One undo step per visit to a field, not one per key typed.
    const before = () => { if (!snapped) { snapshot(); snapped = true; } };
    $("xbSettings").onfocusin = () => { snapped = false; };
    // A change that redraws the settings gives the focus back to the field it came from (ux review of §5.35 step 2).
    // A change committed by Tab goes on to where Tab was going: the redraw dropped the field it went to, and the focus
    // came back to the field it left (ux review 21). The direction is the last key; a pointer clears it.
    // Listened to beside the panel's own keydown, which other settings replace.
    const panel = $("xbSettings");
    if (!panel.xbTabbed) {
      panel.xbTabbed = { going: 0 };
      panel.addEventListener("keydown", e => { panel.xbTabbed.going = e.key === "Tab" ? (e.shiftKey ? -1 : 1) : 0; }, true);
      panel.addEventListener("pointerdown", () => { panel.xbTabbed.going = 0; }, true);
    }
    const on = (id, ev, fn) => { const el = $(id); if (el) el.addEventListener(ev, () => {
      const going = panel.xbTabbed.going;
      panel.xbTabbed.going = 0;
      before(); fn(el); changed("");
      if (document.activeElement && document.activeElement !== document.body) return;
      const back = $(id);
      if (!back) return;
      if (going) {
        const all = [...$("xbSettings").querySelectorAll("input, select, textarea, button, [tabindex]")]
          .filter(x => !x.disabled && x.tabIndex >= 0 && !x.closest("[hidden]") && x.getClientRects().length);
        const next = all[all.indexOf(back) + going];
        if (next) { next.focus(); return; }
      }
      back.focus();
    }); };
    on("xbSetLabel", "change", el => { w.label = el.value.trim() || X.kindName(kind); });
    // What is saved is what the field shows: a value past its bounds is brought inside them, and said (ux review 1).
    // A number as typed, in the page's language: where both marks are, the last is the decimal one; a mark written
    // more than once between threes of digits is grouping ("1,000,000" in either language); one mark is the
    // language's decimal mark, or grouping where it is the other mark before three digits ("1,250" in English,
    // "1.250" in Turkish), else a decimal mark still, as an author who types "12,5" means (ux reviews 16 and 17).
    // What it was read as is said wherever it reads differently from what was typed.
    // Arabic-Indic and Persian digits are digits, and their decimal and grouping signs are marks (ux review 18).
    // `reread` says whether a mark that could have been read the other way was — a comma or point taken as
    // grouping, or the other language's decimal mark taken as one — which is what is worth saying; "12.50" read as
    // 12.5 is not, nor a space or U+066C dropped, which can only be grouping (ux reviews 18 and 19).
    let reread = false;
    const typed = text => {
      const r = X.typedNumber(text, document.documentElement.lang || undefined);
      reread = r.reread;
      return r.value;
    };
    const bounded = (el, lo, hi, dflt, decimals) => {
      const raw = decimals ? typed(el.value) : Number(el.value);
      const v = el.value === "" || !Number.isFinite(raw) ? dflt : raw;
      const n = Math.min(hi, Math.max(lo, decimals ? v : Math.round(v)));
      if (decimals) {
        const shown = n.toLocaleString(document.documentElement.lang || undefined, { useGrouping: false, maximumFractionDigits: 6 });
        if (n !== raw) { el.value = shown; const num = x => Number(x).toLocaleString(document.documentElement.lang || undefined);
          tell(el.value === "" || !Number.isFinite(raw) ? t("“{0}” needs a number, so {1} was kept.", (el.labels && el.labels[0] ? el.labels[0].textContent.trim() : ""), num(n))
            : t("“{0}” goes from {1} to {2}, so {3} was kept.", (el.labels && el.labels[0] ? el.labels[0].textContent.trim() : ""), num(lo), num(hi), num(n))); }
        else {
          const was = el.value.trim();
          el.value = shown;
          // Said only where a mark was read otherwise; a reading that needs no word clears an earlier one, which
          // named a value no longer stored (ux review 18).
          if (was !== "" && reread && was.replace(/\s/g, "") !== shown) tell(t("“{0}” was read as {1}.", was, shown));
          else if ($("xbBarSays").textContent) tell("");
        }
        return n;
      }
      if (String(n) !== el.value) { el.value = n; const num = v => Number(v).toLocaleString(document.documentElement.lang || undefined);
        tell(t("“{0}” goes from {1} to {2}, so {3} was kept.", (el.labels && el.labels[0] ? el.labels[0].textContent.trim() : ""), num(lo), num(hi), num(n))); }
      return n;
    };
    on("xbSetGap", "change", el => { const n = bounded(el, 0, 200, 0); w.config.space = kind === "layout/column" && isObject(w.config.space) ? { ...w.config.space, distance: n } : n; });
    on("xbSetAccOne", "change", el => { w.config.singleMode = el.checked; if (el.checked) w.config.showToggleAll = false; drawSettings(); $("xbSetAccOne")?.focus(); });
    on("xbSetAccAll", "change", el => { w.config.showToggleAll = el.checked; });
    const accHead = () => (w.config.header = isObject(w.config.header) ? w.config.header : {});
    const accSaid = () => { const el = $("xbSetAccRead"); if (el) el.replaceChildren(...accReadNodes(accHead())); };
    on("xbSetAccIcons", "change", el => { accHead().showWidgetIcon = el.checked; });
    on("xbSetAccSide", "change", el => { accHead().togglePosition = el.value; });
    on("xbSetAccOwn", "change", el => {
      const hd = accHead();
      hd.textStyle = isObject(hd.textStyle) ? hd.textStyle : {};
      if (el.checked) { hd.collapsedColor = "#f2f2f2"; hd.expandedColor = "#e6e6e6"; hd.textStyle.color = "#1a1a1a"; }
      else { delete hd.collapsedColor; delete hd.expandedColor; delete hd.textStyle.color; }
      drawSettings(); $("xbSetAccOwn")?.focus();
    });
    on("xbSetAccShut", "change", el => { accHead().collapsedColor = el.value; accSaid(); });
    on("xbSetAccOpen", "change", el => { accHead().expandedColor = el.value; accSaid(); });
    on("xbSetAccInk", "change", el => { const hd = accHead(); hd.textStyle = { ...(isObject(hd.textStyle) ? hd.textStyle : {}), color: el.value }; accSaid(); });
    on("xbSetSideDir", "change", el => { w.config.direction = el.value; });
    on("xbSetSideFolds", "change", el => { w.config.collapseSide = el.value; });
    on("xbSetSideSize", "change", el => { w.config.size = `${bounded(el, 40, 2000, 300)}px`; });
    on("xbSetGridSplit", "change", el => { const lid = X.widgetLayout(w, "DEFAULT", "LARGE", "LARGE"); if (lid && raw().layouts[lid]) X.setGridSplit(raw().layouts[lid], el.value); drawSettings(); $("xbSetGridSplit")?.focus(); });
    const gridOf = () => { const lid = X.widgetLayout(w, "DEFAULT", "LARGE", "LARGE"); const L = lid && raw().layouts[lid]; if (L) L.setting = isObject(L.setting) ? L.setting : {}; return L; };
    on("xbSetGridGrow", "change", el => {
      const L = gridOf();
      if (!L) return;
      // The grid's switch and every part's, as Portal writes them (a part's own value is what the reader gets).
      L.setting.expandable = el.checked;
      for (const part of Object.values(isObject(L.content) ? L.content : {})) if (isObject(part) && !Array.isArray(part.children)) part.expandable = el.checked;
    });
    on("xbSetGridPad", "change", el => {
      const L = gridOf();
      if (!L) return;
      const n = Math.max(0, Math.min(80, Math.round(Number(el.value)) || 0));
      el.value = String(n);
      L.setting.style = { ...(isObject(L.setting.style) ? L.setting.style : {}), padding: { number: [n, n, n, n], unit: "px" } };
    });
    on("xbSetGridPadColour", "change", el => { const L = gridOf(); if (L) L.setting.paddingColor = el.value; });
    on("xbSetGridMove", "change", el => {
      const lid = X.widgetLayout(w, "DEFAULT", "LARGE", "LARGE");
      const L = lid && raw().layouts[lid];
      if (!L) return;
      L.setting = isObject(L.setting) ? L.setting : {};
      if (el.checked) L.setting.resizable = true; else delete L.setting.resizable;
      requestAnimationFrame(() => tell(t(el.checked ? "Readers can now make the parts of “{0}” larger or smaller. Not saved yet." : "Readers can no longer make the parts of “{0}” larger or smaller. Not saved yet.", labelOf(w))));
    });
    on("xbSetFiTitle", "change", el => { w.config.title = el.checked; });
    for (const box of $("xbSettings").querySelectorAll("[data-fi-part]")) box.addEventListener("change", () => { before(); w.config[box.dataset.fiPart] = box.checked; changed(""); });
    on("xbSetFiStyle", "change", el => { w.config.styleType = el.value; drawSettings(); $("xbSetFiStyle")?.focus(); });
    const fiStyle = () => (w.config.style = isObject(w.config.style) ? w.config.style : {});
    on("xbSetFiColour", "change", el => { fiStyle().textColor = el.value; });
    on("xbSetFiBack", "change", el => { fiStyle().backgroundColor = el.value; });
    on("xbSetFiSize", "change", el => {
      const n = Math.max(8, Math.min(48, Math.round(Number(el.value)) || 14));
      el.value = String(n);
      Object.assign(fiStyle(), { fontSize: { distance: n, unit: "px" }, fontSizeType: "custom" });
    });
    on("xbSetFiMost", "change", el => {
      const n = Math.max(0, Math.min(1000, Math.round(Number(el.value)) || 0));
      el.value = String(n);
      w.config.limitGraphics = n > 0;
      w.config.maxGraphics = n;
    });
    // One of distance and area stays on: a Measurement with neither would offer nothing.
    on("xbSetMeDist", "change", el => { w.config.enableDistance = el.checked; if (!el.checked) { w.config.enableArea = true; const a = $("xbSetMeArea"); if (a) a.checked = true; } });
    on("xbSetMeArea", "change", el => { w.config.enableArea = el.checked; if (!el.checked) { w.config.enableDistance = true; const d = $("xbSetMeDist"); if (d) d.checked = true; } });
    on("xbSetMeDistUnit", "change", el => { w.config.defaultDistanceUnit = el.value; });
    // A Search's settings (step 86).
    // A MapCentric Search's sources are those set for its map (X.searchConfigList): the first change makes them its own,
    // and from then it keeps its own list, empty or not — empty is the map's own search.
    const srList = () => (w.config.datasourceConfig = (Array.isArray(w.config.datasourceConfig) && w.config.datasourceConfig.length ? w.config.datasourceConfig
      : X.searchConfigList(w).map(d => JSON.parse(JSON.stringify(d)))).filter(isObject));
    const srMode = () => { w.config.sourceType = FORMAT.customSources; srList(); };
    on("xbSetSrGeo", "change", el => {
      const list = srList().filter(d => d.searchServiceType !== FORMAT.geocodeService);
      if (el.checked) list.unshift({ configId: `config_${Date.now().toString(36)}`, label: t("Addresses"), hint: "", searchServiceType: FORMAT.geocodeService, isSupportSuggest: true, singleLineFieldName: FORMAT.singleLine });
      w.config.datasourceConfig = list; srMode();
    });
    on("xbSetSrHint", "change", el => { w.config.hint = el.value.trim(); });
    const count = (el, key) => { const n = Math.round(Number(el.value)); if (Number.isFinite(n) && n >= 1 && n <= 20) w.config[key] = n; else el.value = String(w.config[key] || 6); };
    on("xbSetSrSug", "change", el => count(el, "maxSuggestions"));
    on("xbSetSrRes", "change", el => count(el, "resultMaxNumber"));
    on("xbSetSrRecent", "change", el => { w.config.isShowRecentSearches = el.checked; if (el.checked && !w.config.recentSearchesMaxNumber) w.config.recentSearchesMaxNumber = 5; });
    on("xbSetSrAuto", "change", el => { w.config.isAutoSelectFirstResult = el.checked; });
    on("xbSetSrHere", "change", el => { w.config.isUseCurrentLoation = el.checked; });
    on("xbSetSrFilter", "change", el => { w.config.enableFiltering = el.checked; });
    $("xbSetSelTools")?.addEventListener("change", e => {
      const box = e.target.closest("[data-sel-tool]");
      if (!box) return;
      const picked = [...$("xbSetSelTools").querySelectorAll("[data-sel-tool]")].filter(x => x.checked).map(x => x.dataset.selTool);
      const hint = $("xbSetSelTools-hint");
      // A refused click is said (role=status) and makes no undo step (ux review of step 8).
      if (!picked.length) {
        box.checked = true;
        hint.textContent = t("At least one drawing tool stays offered.");
        hint.hidden = false;
        return;
      }
      hint.hidden = true;
      before();
      const it = w.config.interactiveTools = isObject(w.config.interactiveTools) ? w.config.interactiveTools : { partiallyWithin: true };
      it.tools = picked;
      changed("");
    });
    const selBy = () => (w.config.spatialSelection = isObject(w.config.spatialSelection) ? w.config.spatialSelection
      : { enable: false, useDataSources: [], relationships: ["Intersects"], buffer: { enable: false, distance: 0, unit: "Meters" } });
    $("xbSetBmFrom")?.addEventListener("change", e => {
      const r = e.target.closest("input[type=radio]");
      if (!r) return;
      before();
      w.config.basemapsType = r.value;
      if (!Array.isArray(w.config.customBasemaps)) w.config.customBasemaps = [];
      changed("");
      drawSettings();
      document.querySelector(`#xbSetBmFrom input[value="${r.value}"]`)?.focus();
    });
    if ($("xbSetBmList")) fillBasemapChoices(w, before);
    $("xbSetSelBy")?.addEventListener("change", e => { before(); selBy().enable = e.target.checked; changed(""); drawSettings(); $("xbSetSelBy")?.focus(); });
    $("xbSetSelRels")?.addEventListener("change", e => {
      const box = e.target.closest("[data-sel-rel]");
      if (!box) return;
      const picked = [...$("xbSetSelRels").querySelectorAll("[data-sel-rel]")].filter(x => x.checked).map(x => x.dataset.selRel);
      const hint = $("xbSetSelRels-hint");
      if (!picked.length) {
        box.checked = true;
        hint.textContent = t("At least one relationship stays offered.");
        hint.hidden = false;
        return;
      }
      hint.hidden = true;
      before();
      selBy().relationships = picked;
      changed("");
    });
    $("xbSetSelBuf")?.addEventListener("change", e => {
      before();
      const s = selBy();
      s.buffer = { ...(isObject(s.buffer) ? s.buffer : { distance: 0, unit: "Meters" }), enable: e.target.checked };
      changed(""); drawSettings(); $("xbSetSelBuf")?.focus();
    });
    // A distance refused keeps the one stored before it, as the sentence that refuses it says (ux review 20).
    on("xbSetSelBufDist", "change", el => { const s = selBy(); const was = Number(isObject(s.buffer) ? s.buffer.distance : NaN);
      s.buffer = { ...(isObject(s.buffer) ? s.buffer : {}), distance: bounded(el, 0, 1000000, Number.isFinite(was) && was >= 0 && was <= 1000000 ? was : 0, true) }; });
    // What the last value was read as is not said of the next one being typed: a value typed again unchanged fires no
    // change, and the status went on naming the reading before it (ux review 19).
    on("xbSetSelBufDist", "input", () => { if ($("xbBarSays").textContent) tell(""); });
    on("xbSetSelBufUnit", "change", el => { const s = selBy(); s.buffer = { ...(isObject(s.buffer) ? s.buffer : {}), unit: el.value }; });
    on("xbSetSelPartly", "change", el => {
      const it = w.config.interactiveTools = isObject(w.config.interactiveTools) ? w.config.interactiveTools : { tools: ["rectangle"] };
      it.partiallyWithin = el.checked;
    });
    on("xbSetMeAreaUnit", "change", el => { w.config.defaultAreaUnit = el.value; });
    on("xbSetMeArrange", "change", el => { w.config.arrangement = el.value; });
    on("xbSetPrTitle", "change", el => {
      const cs = w.config.commonSetting = isObject(w.config.commonSetting) ? w.config.commonSetting : {};
      cs.layoutOptions = { ...(isObject(cs.layoutOptions) ? cs.layoutOptions : {}), titleText: el.value.trim() };
    });
    on("xbSetPrFormat", "change", el => { w.config.defaultFormat = el.value; });
    on("xbSetPrMode", "change", el => { w.config.modeType = el.value; const hint = $("xbSetPrMode-hint"); if (hint) hint.textContent = printModeSays(el.value === "COMPACT"); });
    on("xbSetPrPreview", "change", el => { w.config.enablePreview = el.checked; });
    // The widget's templates as objects to write on: its own, or the server's layouts written out as Portal writes them.
    const prTemplates = () => {
      if (!Array.isArray(w.config.printCustomTemplate) || !w.config.printCustomTemplate.some(isObject)) {
        const o = X.printOptions(w);
        w.config.printCustomTemplate = o.templates.map(tp => ({ label: tp.label === "Map only" ? "MAP_ONLY" : tp.label, layout: tp.layout, layoutTemplate: tp.layout, format: w.config.defaultFormat || o.format }));
      }
      return w.config.printCustomTemplate.filter(isObject);
    };
    const prCommon = () => (w.config.commonSetting = isObject(w.config.commonSetting) ? w.config.commonSetting : {});
    const prSet = (key, value) => {
      for (const tp of prTemplates()) tp[key] = value;
      if (X.PRINT_COMMON.includes(key)) prCommon()[key] = value;
    };
    const prLayout = (key, value) => {
      for (const tp of prTemplates()) tp.layoutOptions = { ...(isObject(tp.layoutOptions) ? tp.layoutOptions : {}), [key]: value };
      if (isObject(prCommon().layoutOptions)) prCommon().layoutOptions[key] = value;
    };
    for (const box of $("xbSettings").querySelectorAll("[data-print-may]")) box.addEventListener("change", () => {
      before(); prSet(box.dataset.printMay, box.checked); changed("");
    });
    on("xbSetPrAuthor", "change", el => prLayout("authorText", el.value.trim()));
    on("xbSetPrCopy", "change", el => prLayout("copyrightText", el.value.trim()));
    on("xbSetPrLegend", "change", el => prSet("legendEnabled", el.checked));
    on("xbSetPrUnit", "change", el => prLayout("scalebarUnit", el.value));
    on("xbSetPrExtent", "change", el => { prSet("printExtentType", el.value); const sc = $("xbSetPrScale"); if (sc) sc.disabled = el.value !== "SET MAP SCALE"; });
    on("xbSetPrScale", "change", el => { const n = Math.round(Number(el.value)); if (n >= 1) prSet("outScale", n); });
    on("xbSetPrDpi", "change", el => {
      const n = Math.max(48, Math.min(300, Math.round(Number(el.value)) || 96));
      el.value = String(n);
      for (const tp of prTemplates()) tp.exportOptions = { ...(isObject(tp.exportOptions) ? tp.exportOptions : {}), dpi: n };
      prCommon().exportOptions = { ...(isObject(prCommon().exportOptions) ? prCommon().exportOptions : {}), dpi: n };
    });
    for (const [id, key, fallback] of [["xbSetPrWidth", "width", 800], ["xbSetPrHeight", "height", 1100]]) on(id, "change", el => {
      const n = Math.max(50, Math.min(4000, Math.round(Number(el.value)) || fallback));
      el.value = String(n);
      for (const tp of prTemplates()) tp.exportOptions = { ...(isObject(tp.exportOptions) ? tp.exportOptions : {}), [key]: n };
      prCommon().exportOptions = { ...(isObject(prCommon().exportOptions) ? prCommon().exportOptions : {}), [key]: n };
    });
    // The starting layout is the first of the widget's templates, as Portal lists them (format §5.15): the list is
    // written with the chosen one first, the rest in their order.
    on("xbSetPrLayout", "change", el => {
      // The templates keep what is set on them; only their order changes.
      const all = prTemplates();
      const chosen = all.find(tp => (tp.layout || tp.layoutTemplate) === el.value);
      w.config.printCustomTemplate = [chosen, ...all.filter(tp => tp !== chosen)].filter(Boolean);
    });
    // A group of which one must stay ticked: the last one ticked cannot be unticked, and says so by being disabled.
    const keepOne = sel => {
      const boxes = [...$("xbSettings").querySelectorAll(sel)];
      const ticked = boxes.filter(b => b.checked);
      for (const b of boxes) b.disabled = ticked.length === 1 && b.checked;
    };
    for (const sel of ["[data-print-format]", "[data-draw-tool]", "[data-cc-format]"]) {
      keepOne(sel);
      for (const b of $("xbSettings").querySelectorAll(sel)) b.addEventListener("change", () => keepOne(sel));
    }
    // One format stays offered, and the starting one is one of those offered.
    for (const box of $("xbSettings").querySelectorAll("[data-print-format]")) box.addEventListener("change", () => {
      before();
      const boxes = [...$("xbSettings").querySelectorAll("[data-print-format]")];
      if (!boxes.some(b => b.checked)) box.checked = true;
      w.config.formatList = boxes.filter(b => b.checked).map(b => b.dataset.printFormat);
      if (!w.config.formatList.includes(w.config.defaultFormat)) w.config.defaultFormat = w.config.formatList[0];
      changed("");
      const sel = $("xbSetPrFormat"), names = { pdf: "PDF", png32: "PNG (32-bit)", png8: "PNG (8-bit)", jpg: "JPG" };
      if (sel) sel.innerHTML = options(w.config.formatList.map(f => [f, t(names[f] || f)]), w.config.defaultFormat);
    });
    // Near Me's search is the map's: its distance, unit and layers live under the map's data source.
    const nearOf = () => {
      const mapId = (w.useMapWidgetIds || [])[0];
      const ds = (((raw().widgets[mapId] || {}).useDataSources || [])[0] || {}).dataSourceId;
      if (!ds) return null;
      w.config.configInfo = isObject(w.config.configInfo) ? w.config.configInfo : {};
      const ci = w.config.configInfo[ds] = isObject(w.config.configInfo[ds]) ? w.config.configInfo[ds] : {};
      ci.searchSettings = { headingLabel: "", bufferDistance: 1, distanceUnits: "kilometers", searchByActiveMapArea: false, showDistanceSettings: true,
        showInputAddress: false, sketchTools: { showPoint: true, showPolyline: false, showPolygon: false }, ...(isObject(ci.searchSettings) ? ci.searchSettings : {}) };
      ci.analysisSettings = { layersInfo: [], displayFeatureCount: true, ...(isObject(ci.analysisSettings) ? ci.analysisSettings : {}) };
      return { ds, ci };
    };
    // A distance of nothing, or past half the earth, is refused where it is typed, and not stored.
    $("xbSetNmDist")?.addEventListener("change", e => {
      const el = e.target, err = $("xbSetNmDistErr");
      const value = Number(el.value), unit = ($("xbSetNmUnit") || {}).value || "kilometers";
      const metres = value * (X.NEAR_UNITS[unit] || X.NEAR_UNITS.kilometers)[1];
      const bad = !(value > 0) ? t("Enter a distance greater than 0.") : metres > 20037508 ? t("Enter a distance of at most {0}.", D.measureText("length", 20037508, unit)) : "";
      el.toggleAttribute("aria-invalid", !!bad);
      if (bad) el.setAttribute("aria-invalid", "true");
      el.setAttribute("aria-describedby", bad ? "xbSetNmDistErr xbSetNmDist-hint" : "xbSetNmDist-hint");
      if (err) { err.textContent = bad; err.hidden = !bad; }
      if (bad) return;
      before();
      const n = nearOf();
      if (n) n.ci.searchSettings.bufferDistance = value;
      changed("");
    });
    on("xbSetNmHead", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.headingLabel = el.value.trim(); });
    on("xbSetNmChange", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.showDistanceSettings = el.checked; });
    on("xbSetNmArea", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.searchByActiveMapArea = el.checked; });
    on("xbSetNmPrompt", "change", el => { w.config.generalSettings = { ...(isObject(w.config.generalSettings) ? w.config.generalSettings : {}), promptTextMessage: el.value.trim() }; });
    on("xbSetNmUrl", "change", el => { w.config.generalSettings = { ...(isObject(w.config.generalSettings) ? w.config.generalSettings : {}), urlParametersEnabled: el.checked }; });
    on("xbSetNmKeep", "change", el => { w.config.generalSettings = { ...(isObject(w.config.generalSettings) ? w.config.generalSettings : {}), keepResultsWhenClosed: el.checked }; });
    on("xbSetNmNone", "change", el => { w.config.generalSettings = { ...(isObject(w.config.generalSettings) ? w.config.generalSettings : {}), noResultsFoundText: el.value.trim() }; });
    on("xbSetNmUnit", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.distanceUnits = el.value; });
    // The ways to choose the location: a tool no longer offered is not the one pressed on opening, and a widget left
    // with no way at all says so where it is set.
    const nmToolsSaid = () => {
      const n = nearOf();
      const s = n ? n.ci.searchSettings : {};
      const tools = [["point", s.sketchTools.showPoint !== false], ["polyline", s.sketchTools.showPolyline === true], ["polygon", s.sketchTools.showPolygon === true]].filter(([, x]) => x).map(([k]) => k);
      if (s.activeToolWhenWidgetOpens && !tools.includes(s.activeToolWhenWidgetOpens)) s.activeToolWhenWidgetOpens = "";
      const sel = $("xbSetNmOpen");
      if (sel) sel.innerHTML = options([["", t("None")], ...tools.map(x => [x, t({ point: "A point", polyline: "A line", polygon: "An area" }[x])])], s.activeToolWhenWidgetOpens || "");
      const err = $("xbSetNmToolsErr");
      if (err) err.hidden = !!(tools.length || s.showInputAddress || s.searchByActiveMapArea);
    };
    for (const cb of document.querySelectorAll("[data-nm-tool]")) cb.addEventListener("change", () => {
      before();
      const n = nearOf();
      if (n) n.ci.searchSettings.sketchTools = { ...n.ci.searchSettings.sketchTools, [cb.dataset.nmTool]: cb.checked };
      nmToolsSaid();
      changed("");
    });
    on("xbSetNmAddr", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.showInputAddress = el.checked; nmToolsSaid(); });
    $("xbSetNmArea")?.addEventListener("change", () => nmToolsSaid());
    on("xbSetNmOpen", "change", el => { const n = nearOf(); if (n) n.ci.searchSettings.activeToolWhenWidgetOpens = el.value; });
    if (kind === "arcgis/near-me") fillNearLayers(w, nearOf);
    const styleOf = () => (w.config.styleConfig = isObject(w.config.styleConfig) ? w.config.styleConfig : {});
    $("xbSetSwAt")?.addEventListener("change", e => {
      before();
      const n = Math.max(0, Math.min(100, Math.round(Number(e.target.value))));
      e.target.value = String(Number.isFinite(n) ? n : 50);
      styleOf().sliderPosition = { distance: Number.isFinite(n) ? n : 50, unit: "%" };
      changed("");
    });
    on("xbSetSwOn", "change", el => { styleOf().defaultActivation = el.checked; });
    if (kind === "arcgis/swipe") fillSwipeLayers(w);
    on("xbSetLcScale", "change", el => { w.config.zoomScale = Number(el.value); });
    on("xbSetDirUnits", "change", el => { w.config.unit = el.value; });
    // Directions' lookup and preset stops (ADR-361 §5.35), written where the format keeps them.
    const dirSc = () => (w.config.searchConfig = isObject(w.config.searchConfig) ? w.config.searchConfig : { dataConfig: [] });
    const dirList = () => (dirSc().dataConfig = (Array.isArray(dirSc().dataConfig) ? dirSc().dataConfig : []).filter(isObject));
    on("xbSetDirGeo", "change", el => {
      const list = dirList().filter(d => d.searchServiceType !== FORMAT.geocodeService);
      if (el.checked) list.unshift({ configId: `config_${Date.now().toString(36)}`, label: t("Addresses"), hint: "", searchServiceType: FORMAT.geocodeService, isSupportSuggest: true, singleLineFieldName: FORMAT.singleLine });
      dirSc().dataConfig = list;
    });
    on("xbSetDirHint", "change", el => { const sc = dirSc(); sc.generalConfig = { ...(isObject(sc.generalConfig) ? sc.generalConfig : {}), hint: el.value.trim() }; });
    on("xbSetDirSug", "change", el => {
      const n = Math.round(Number(el.value)), sc = dirSc();
      const sg = sc.suggestionConfig = isObject(sc.suggestionConfig) ? sc.suggestionConfig : {};
      if (Number.isFinite(n) && n >= 1 && n <= 20) sg.maxSuggestions = n; else el.value = String(sg.maxSuggestions || 6);
    });
    on("xbSetDirHere", "change", el => { const sc = dirSc(); sc.suggestionConfig = { ...(isObject(sc.suggestionConfig) ? sc.suggestionConfig : {}), isUseCurrentLoation: el.checked }; });
    const presetOf = (box, nameBox, key) => {
      const rc = w.config.routeConfig = isObject(w.config.routeConfig) ? w.config.routeConfig : {};
      const input = $(box), text = input.value.trim(), was = input.getAttribute("aria-invalid") === "true";
      const why = $(`${box}-why`);
      const clear = () => { input.removeAttribute("aria-invalid"); input.removeAttribute("aria-describedby"); why?.remove(); };
      if (!text) { clear(); rc[key] = null; return; }
      const ll = X.parseCoordinate(text);
      if (!ll) {
        // The refusal sits under its own field, so a screen reader hears it on the field and it stays until the value is good (ux round 91, A4).
        const p = why || Object.assign(document.createElement("p"), { className: "xbFieldError", id: `${box}-why` });
        if (!why) input.insertAdjacentElement("afterend", p);
        p.textContent = t("{0} cannot be read as a latitude and a longitude. The stop was kept as it was.", `\u2068${text}\u2069`);
        input.setAttribute("aria-invalid", "true");
        input.setAttribute("aria-describedby", p.id);
        tell(p.textContent, true);
        return;
      }
      clear();
      rc[key] = { name: $(nameBox).value.trim(), geometry: { x: ll[1], y: ll[0], spatialReference: { wkid: 4326 } } };
      if (was) tell(t("The stop was set."));
    };
    for (const [box, nameBox, key] of [["xbSetDirStart", "xbSetDirStartName", "presetStart"], ["xbSetDirEnd", "xbSetDirEndName", "presetEnd"]]) {
      on(box, "change", () => presetOf(box, nameBox, key));
      on(nameBox, "change", () => presetOf(box, nameBox, key));
    }
    on("xbSetEdDesc", "change", el => { w.config.description = el.value.trim(); });
    // An Elevation Profile's ground and units, under the map's data source as Portal writes them (format §5.24).
    const elevOf = () => {
      const mapId = (w.useMapWidgetIds || [])[0];
      const ds = (((raw().widgets[mapId] || {}).useDataSources || [])[0] || {}).dataSourceId;
      if (!ds) return null;
      w.config.configInfo = isObject(w.config.configInfo) ? w.config.configInfo : {};
      w.config.activeDataSource = ds;
      const ci = w.config.configInfo[ds] = isObject(w.config.configInfo[ds]) ? w.config.configInfo[ds] : {};
      ci.elevationLayersSettings = { addedElevationLayers: [], groundLayerId: "", elevationUnit: "", linearUnit: "", showVolumetricObjLineInGraph: false,
        ...(isObject(ci.elevationLayersSettings) ? ci.elevationLayersSettings : {}) };
      return ci.elevationLayersSettings;
    };
    const generalOf = () => (w.config.generalSettings = isObject(w.config.generalSettings) ? w.config.generalSettings : {});
    on("xbSetElUnits", "change", el => { const e = elevOf(); if (e) { e.linearUnit = el.value === "imperial" ? "miles" : ""; e.elevationUnit = el.value === "imperial" ? "feet" : ""; } });
    on("xbSetElExport", "change", el => { generalOf().allowExport = el.checked; });
    on("xbSetElTitles", "change", el => { generalOf().showAxisTitles = el.checked; });
    on("xbSetElLegend", "change", el => { generalOf().showLegend = el.checked; });
    on("xbSetElKeep", "change", el => { generalOf().keepResultsWhenClosed = el.checked; });
    if ($("xbSetElGround")) page.api("/sharing/rest/search", { f: "json", q: ["typekeywords", JSON.stringify(["Elevation", "3D", "Layer"].join(" "))].join(":"), num: "50", sortField: "title" }).then(found => {
      // A search that did not answer is not an organization without a surface (ux round 95): the catch says so.
      if (!found || found.error || !Array.isArray(found.results)) throw new Error("search");
      const sel = $("xbSetElGround");
      if (!sel) return;
      const list = found.results.filter(x => x && x.url);
      const e = elevOf();
      const entry = e && (e.addedElevationLayers || []).find(l => isObject(l) && l.id === e.groundLayerId);
      const now = entry && list.some(x => x.url === entry.elevationLayerUrl) ? entry.elevationLayerUrl : "";
      sel.innerHTML = options([["", list.length ? t("Default: {0}", list[0].title) : t("No elevation surface yet")],
        ...list.map(x => [x.url, x.title])], now);
      // Nothing to choose is a list that does not open, not one that offers a surface that is not there (ux round 95).
      sel.disabled = !list.length;
      sel.title = sel.selectedOptions[0] ? sel.selectedOptions[0].textContent : "";
      if (!list.length) {
        const hint = $("xbSetElGround-hint");
        // A mark beside the words, not their colour alone, and the way to the page where a surface is marked
        // (twenty-fourth review, left).
        if (hint) { hint.className = "xbFieldError xbWarnLine"; hint.setAttribute("role", "status");
          hint.innerHTML = `<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M8 1.5 15 14H1z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/><path d="M8 6v4M8 11.6v.4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`
            + `<span>${h(t("This organization has no elevation surface yet, so readers cannot draw a profile. An administrator marks an image service as one on its page."))} `
            + `<a href="/server/services" target="_blank" rel="noopener">${h(t("Services"))}<span class="xbSr"> ${h(t("(opens in a new tab)"))}</span></a></span>`; }
      }
    }).catch(() => {
      const sel = $("xbSetElGround");
      if (!sel) return;
      sel.innerHTML = options([["", t("The elevation surfaces could not be listed.")]], "");
      sel.disabled = true;
      const hint = $("xbSetElGround-hint");
      if (hint) { hint.className = "xbFieldError xbWarnLine"; hint.setAttribute("role", "status");
        hint.innerHTML = `<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M8 1.5 15 14H1z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/><path d="M8 6v4M8 11.6v.4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`
          + `<span>${h(t("The elevation surfaces could not be listed. Close the settings and open them again to retry."))}</span>`; }
    });
    on("xbSetElGround", "change", el => {
      el.title = el.selectedOptions[0] ? el.selectedOptions[0].textContent : "";
      const e = elevOf();
      if (!e) return;
      if (!el.value) { e.addedElevationLayers = []; e.groundLayerId = ""; return; }
      const id = `ground-${Date.now()}`;
      const stats = X.PROFILE_STATS.map(name => ({ name, label: name, enabled: true }));
      e.addedElevationLayers = [{ id, label: el.selectedOptions[0].textContent, elevationLayerUrl: el.value, useDataSource: null, displayStatistics: true,
        selectedStatistics: stats, style: { lineColor: "#b54900", lineThickness: 2, lineType: "solid-line" } }];
      e.groundLayerId = id;
    });
    if (kind === "common/edit") fillEditLayers(w);
    if (kind === "arcgis/analysis") fillAnalysisTools(w);
    if (kind === "common/search") fillSearchLayers(w);
    if (kind === "arcgis/directions") fillSearchLayers(w, "xbSetDirLayers");
    // Which route service the page will use, said where the author can act on it.
    if ($("xbDirRoute")) page.api("/sharing/rest/portals/self", { f: "json" }).then(self => {
      const o = X.directionsOptions(w, raw());
      const url = X.routeServiceUrl(o.utility, self && self.helperServices && self.helperServices.route && self.helperServices.route.url, location.origin);
      const at = $("xbDirRoute");
      if (!at) return;
      // The service by the name an administrator gave it, not its address.
      const named = decodeURIComponent((/\/rest\/services\/(?:[^/]+\/)?([^/]+)\/NAServer/i.exec(url || "") || [])[1] || "");
      at.textContent = url ? t("Routes are found by the route service {0}.", named || url)
        : t("This organization has no route service yet. An administrator chooses one under Network services; until then readers are told so.");
    }).catch(() => {});
    on("xbSetCcScale", "change", el => { w.config.generalSettings = { ...(isObject(w.config.generalSettings) ? w.config.generalSettings : {}), zoomScale: Number(el.value) }; });
    // One notation stays shown; the order is the widget's, with any newly shown one put back in its place.
    for (const box of $("xbSettings").querySelectorAll("[data-cc-format]")) box.addEventListener("change", () => {
      before();
      const boxes = [...$("xbSettings").querySelectorAll("[data-cc-format]")];
      if (!boxes.some(b => b.checked)) box.checked = true;
      const on = new Set(boxes.filter(b => b.checked).map(b => b.dataset.ccFormat));
      const list = Array.isArray(w.config.outputSettings) ? w.config.outputSettings.filter(isObject) : [];
      for (const b of boxes) if (!list.some(x => x.name === b.dataset.ccFormat)) list.push({ name: b.dataset.ccFormat, label: X.CONVERSION_DEFAULT_LABELS[b.dataset.ccFormat] || b.dataset.ccFormat.toUpperCase(), isCustom: false });
      w.config.outputSettings = list.map(x => (boxes.some(b => b.dataset.ccFormat === x.name) ? { ...x, enabled: on.has(x.name) } : x));
      // A notation's own label and pattern are offered while it is shown.
      for (const b of boxes) { const g = $("xbSettings").querySelector(`[data-cc-of="${b.dataset.ccFormat}"]`); if (g) g.hidden = !b.checked; }
      changed("");
    });
    // A label left empty is the builder's own; a pattern left empty is Studio's notation (step 60).
    const ccEntry = name => {
      w.config.outputSettings = Array.isArray(w.config.outputSettings) ? w.config.outputSettings.filter(isObject) : [];
      let e = w.config.outputSettings.find(x => x.name === name);
      if (!e) { e = { name, label: X.CONVERSION_DEFAULT_LABELS[name], defaultPattern: "", currentPattern: "", enabled: true, isCustom: false }; w.config.outputSettings.push(e); }
      return e;
    };
    for (const el of $("xbSettings").querySelectorAll("[data-cc-label]")) el.addEventListener("change", () => {
      before();
      ccEntry(el.dataset.ccLabel).label = el.value.trim() || X.CONVERSION_DEFAULT_LABELS[el.dataset.ccLabel];
      changed("");
    });
    for (const el of $("xbSettings").querySelectorAll("[data-cc-pattern]")) el.addEventListener("change", () => {
      before();
      const e = ccEntry(el.dataset.ccPattern);
      e.currentPattern = el.value.trim() || (typeof e.defaultPattern === "string" ? e.defaultPattern : "");
      changed("");
    });
    on("xbSetLcFollow", "change", el => { w.config.watchLocation = el.checked; });
    on("xbSetLcBar", "change", el => { w.config.arrangement = el.checked ? "TOOLBAR" : "PANEL"; });
    // The 3D Toolbox (step 95): its tools, the one open with the page, the row's direction and three of the tools' own.
    const tbTools = () => {
      const list = Array.isArray(w.config.tools) && w.config.tools.length ? w.config.tools.filter(isObject) : X.TOOLBOX_TOOLS.map(id => ({ id, enable: true, activedOnLoad: false, config: {} }));
      for (const id of X.TOOLBOX_TOOLS) if (!list.some(x => x.id === id)) list.push({ id, enable: false, activedOnLoad: false, config: {} });
      w.config.tools = list;
      return list;
    };
    const tbTool = id => { const x = tbTools().find(y => y.id === id); if (!isObject(x.config)) x.config = {}; return x; };
    for (const box of $("xbSettings").querySelectorAll("[data-tb-tool]")) box.addEventListener("change", () => {
      before();
      const boxes = [...$("xbSettings").querySelectorAll("[data-tb-tool]")];
      const kept = !boxes.some(b => b.checked);
      if (kept) box.checked = true;
      const opened = tbTools().find(x => x.enable !== false && x.activedOnLoad === true);
      for (const b of boxes) { const x = tbTool(b.dataset.tbTool); x.enable = b.checked; if (!b.checked) x.activedOnLoad = false; }
      const closed = opened && opened.enable === false;
      // The tool opened with the page is chosen among the tools on, and a tool's own settings show while it is (ux 89, D3).
      const sel = $("xbSetTbOpen");
      if (sel) {
        const none = sel.options[0] ? sel.options[0].text : "";
        const now = (tbTools().find(x => x.enable !== false && x.activedOnLoad === true) || {}).id || "";
        sel.replaceChildren(new Option(none, ""), ...boxes.filter(b => b.checked).map(b => new Option(b.closest("label").textContent.trim(), b.dataset.tbTool)));
        sel.value = now;
      }
      for (const el of $("xbSettings").querySelectorAll("[data-tb-needs]")) {
        el.hidden = !el.dataset.tbNeeds.split(" ").some(id => boxes.some(b => b.dataset.tbTool === id && b.checked));
      }
      changed(kept ? "At least one tool stays on: the last one on cannot be turned off."
        : closed ? "Nothing opens with the page now: the tool that did is off." : "");
      $("xbSettings").querySelector(`[data-tb-tool="${box.dataset.tbTool}"]`)?.focus();
    });
    on("xbSetTbOpen", "change", el => { for (const x of tbTools()) x.activedOnLoad = x.id === el.value; });
    on("xbSetTbDir", "change", el => { w.config.arrangement = { ...(isObject(w.config.arrangement) ? w.config.arrangement : { style: "list" }), direction: el.value }; });
    on("xbSetTbPlay", "change", el => { tbTool("daylight").config.dateTimeAutoPlay = el.checked; });
    on("xbSetTbNow", "change", el => {
      tbTool("daylight").config.defaultTimeSettingMode = el.checked ? "syncWithCurrentDateAndTime" : "syncWithScene";
      tbTool("shadowcast").config.defaultTimePeriodSettingMode = el.checked ? "syncWithCurrentDateAndTime" : "syncWithScene";
    });
    on("xbSetTbWeather", "change", el => { tbTool("weather").config.weatherType = el.value; });
    // The Fly Controller: its two ways, the rotation's direction, one speed for both, the buttons' direction.
    const flyItems = () => {
      const fresh = freshConfig("arcgis/fly-controller").itemsList;
      const list = Array.isArray(w.config.itemsList) && w.config.itemsList.length ? w.config.itemsList.filter(isObject) : fresh;
      for (const f of fresh) if (!list.some(x => x.name === f.name)) list.push({ ...f, isInUse: false });
      w.config.itemsList = list;
      return list;
    };
    for (const box of $("xbSettings").querySelectorAll("[data-fly-way]")) box.addEventListener("change", () => {
      before();
      const boxes = [...$("xbSettings").querySelectorAll("[data-fly-way]")];
      const kept = !boxes.some(b => b.checked);
      if (kept) box.checked = true;
      for (const b of boxes) flyItems().find(x => x.name === b.dataset.flyWay).isInUse = b.checked;
      changed(kept ? "At least one way stays on: the last one on cannot be turned off." : "");
      $("xbSettings").querySelector(`[data-fly-way="${box.dataset.flyWay}"]`)?.focus();
    });
    on("xbSetFlyCw", "change", el => { flyItems().find(x => x.name === "ROTATE").direction = el.checked ? "CW" : "CCW"; });
    on("xbSetFlySpeed", "change", el => { for (const x of flyItems()) if (x.name !== "ROUTE") x.defaultSpeed = el.value; });
    on("xbSetFlyDir", "change", el => { w.config.layout = el.value; });
    // The Building Explorer: zoom, filter of the data, and the parts shown, under the followed scene's data source.
    const beGeneral = () => { w.config.general = { ...(isObject(w.config.general) ? w.config.general : {}) }; return w.config.general; };
    on("xbSetBeZoom", "change", el => { beGeneral().zoomToLayer = el.checked; });
    on("xbSetBeFilter", "change", el => { beGeneral().applyFilterOnDs = el.checked; });
    for (const box of $("xbSettings").querySelectorAll("[data-be-part]")) box.addEventListener("change", () => {
      before();
      const ds = sceneSourceOf(w);
      if (!ds) return;
      const kept = ![...$("xbSettings").querySelectorAll("[data-be-part]")].some(b => b.checked);
      if (kept) box.checked = true;
      w.config.mapSettings = { ...(isObject(w.config.mapSettings) ? w.config.mapSettings : {}) };
      w.config.mapSettings[ds] = { ...(isObject(w.config.mapSettings[ds]) ? w.config.mapSettings[ds] : {}), [box.dataset.bePart]: box.checked };
      changed(kept ? "At least one part stays shown: the last one shown cannot be hidden." : "");
      $("xbSettings").querySelector(`[data-be-part="${box.dataset.bePart}"]`)?.focus();
    });
    on("xbSetLcStart", "change", el => { w.config.defaultActivation = el.checked; });
    // The Image Collection Explorer's switches and page size (step 97).
    for (const box of $("xbSettings").querySelectorAll("[data-ice-opt]")) box.addEventListener("change", () => {
      before();
      w.config[box.dataset.iceOpt] = box.checked;
      changed("");
      $("xbSettings").querySelector(`[data-ice-opt="${box.dataset.iceOpt}"]`)?.focus();
    });
    $("xbSetIcePer")?.addEventListener("change", e => {
      const el = e.currentTarget;
      before();
      const typedText = String(el.value).trim();
      const typed = Number(el.value), n = Math.round(typed);
      const kept = Math.max(1, Math.min(200, Number.isFinite(n) ? n : 60));
      w.config.maxImageItemCountPerPage = kept;
      // The field shows the number kept, not the one typed: the sentence said it changed (ux round 91, A6).
      el.value = String(kept);
      changed(String(kept) === typedText ? "" : kept === 200 ? "Images per page set to 200, the most allowed."
        : kept === 1 ? "Images per page set to 1, the fewest allowed." : "Images per page set to a whole number.");
      const per = $("xbSetIcePer");
      if (per) { per.value = String(kept); per.focus(); }
    });
    on("xbSetLcAcc", "change", el => { w.config.highlightInfo = { ...(isObject(w.config.highlightInfo) ? w.config.highlightInfo : {}), showLocationAccuracy: el.checked }; });
    on("xbSetDrKeep", "change", el => { w.config.drawMode = el.checked ? "continuous" : "single"; });
    on("xbSetDrToolbar", "change", el => { w.config.arrangement = el.checked ? X.DRAW_ARRANGE.toolbar : X.DRAW_ARRANGE.panel; });
    on("xbSetDrMeasure", "change", el => { w.config.measurementsInfo = { ...(isObject(w.config.measurementsInfo) ? w.config.measurementsInfo : {}), enableMeasurements: el.checked }; });
    // A Draw's units, decimals and what it offers the reader (ADR-361 §5.35 step 54).
    for (const box of $("xbSettings").querySelectorAll("[data-draw-unit]")) box.addEventListener("change", () => {
      before();
      const on = { Point: [], Polyline: [], Polygon: [] };
      for (const b of $("xbSettings").querySelectorAll("[data-draw-unit]:checked")) { const [type, value] = b.dataset.drawUnit.split("|"); on[type].push(value); }
      w.config.measurementsUnitsInfos = X.drawUnitInfos(w.config.measurementsUnitsInfos, on);
      changed("");
    });
    for (const input of $("xbSettings").querySelectorAll("[data-draw-places]")) input.addEventListener("change", () => {
      const n = Number(input.value);
      if (!Number.isInteger(n) || n < 0 || n > 10) { input.value = String(X.drawOptions(w).decimals[input.dataset.drawPlaces]); return; }
      before();
      const mi = isObject(w.config.measurementsInfo) ? w.config.measurementsInfo : {};
      w.config.measurementsInfo = { ...mi, decimalPlaces: { ...(isObject(mi.decimalPlaces) ? mi.decimalPlaces : {}), [input.dataset.drawPlaces]: n } };
      changed("");
    });
    for (const box of $("xbSettings").querySelectorAll("[data-draw-offer]")) box.addEventListener("change", () => {
      before();
      const d = isObject(w.config.drawOptions) ? { ...w.config.drawOptions } : {};
      d[box.dataset.drawOffer] = box.checked;
      // What is offered is on at first only where it was before; what is no longer offered is not on.
      const first = { featureToFeatureEnabled: "defaultFeatureToFeatureEnabled", tooltipEnabled: "defaultTooltipEnabled", segmentLabelEnabled: "defaultSegmentLabelEnabled",
        gridEnabled: "defaultGridEnabled", geometryGuidesEnabled: "defaultGeometryGuidesEnabled" }[box.dataset.drawOffer];
      if (first && !box.checked) d[first] = false;
      w.config.drawOptions = d;
      changed("");
    });
    on("xbSetDrListed", "change", el => { w.config.layerListMode = el.checked ? "show" : "hide"; });
    // One shape stays chosen: a Draw with none would offer nothing.
    for (const box of $("xbSettings").querySelectorAll("[data-draw-tool]")) box.addEventListener("change", () => {
      before();
      const boxes = [...$("xbSettings").querySelectorAll("[data-draw-tool]")];
      if (!boxes.some(b => b.checked)) box.checked = true;
      w.config.drawingTools = boxes.filter(b => b.checked).map(b => b.dataset.drawTool);
      changed("");
    });
    for (const b of $("xbSettings").querySelectorAll("[data-edit-held]")) b.addEventListener("click", () => editHeld(w.id, b.dataset.editHeld));
    if (kind === "common/text") {
      const write = () => { c.text = X.textHtml($("xbSetText").value, Number($("xbSetSize").value) || 0, $("xbSetAlign").value); };
      on("xbSetText", "input", write); on("xbSetSize", "change", write); on("xbSetAlign", "change", write);
    } else if (kind === "common/image") {
      on("xbSetUrl", "change", el => { c.functionConfig.imageParam = el.value.trim() ? { url: el.value.trim(), imgSourceType: "BY_URL" } : {}; });
      on("xbSetAlt", "change", el => { c.functionConfig.altText = el.value; });
      on("xbSetFit", "change", el => { c.functionConfig.imageFillMode = el.value; });
    } else if (kind === "common/button") {
      on("xbSetText", "input", el => { c.functionConfig.text = el.value; });
      wireOpens(on, lp => { c.functionConfig.linkParam = lp; });
    } else if (kind === "common/card") {
      wireOpens(on, lp => { c.linkParam = lp; });
      wireCardLook(on, c);
      on("xbCardOne", "change", el => {
        const ti = (c.transitionInfo = isObject(c.transitionInfo) ? c.transitionInfo : {});
        const was = isObject(ti.oneByOneEffect) && isObject(ti.oneByOneEffect.option) ? ti.oneByOneEffect.option : {};
        // As Portal writes it: the type, and the option it keeps (the pace is kept where the author had one).
        ti.oneByOneEffect = { type: el.value || "NONE", option: { direction: null, parentMode: "ONE_BY_ONE", start: "AFTER_PREVIOUS", ...(was.configType ? { configType: was.configType } : {}) } };
      });
      on("xbCardMove", "change", el => {
        const ti = (c.transitionInfo = isObject(c.transitionInfo) ? c.transitionInfo : { oneByOneEffect: null });
        const was = isObject(ti.transition) ? ti.transition : {};
        ti.transition = { type: el.value || "None", direction: was.direction === "V" ? "V" : "H" };
      });
      on("xbSetHover", "change", el => {
        c.HOVER = { ...(isObject(c.HOVER) ? c.HOVER : {}), enable: el.checked };
        // Its own layout, empty: a copy would put the same widgets in two places (format §5.7).
        if (el.checked) { w.layouts = isObject(w.layouts) ? w.layouts : {}; if (!X.widgetLayout(w, "HOVER", "LARGE", "LARGE")) w.layouts.HOVER = { LARGE: newLayout() }; }
        requestAnimationFrame(() => { drawSettings(); $("xbSetHover")?.focus(); });
      });
    } else if (kind === "common/controller") {
      const be = () => (c.behavior = isObject(c.behavior) ? c.behavior : {});
      on("xbSetCtlDir", "change", el => { be().vertical = el.value === "down"; });
      on("xbSetCtlOne", "change", el => { be().onlyOpenOne = el.checked; requestAnimationFrame(() => { drawSettings(); $("xbSetCtlOne")?.focus(); }); });
      on("xbSetCtlAlign", "change", el => { be().alignment = el.value; });
      on("xbSetCtlOver", "change", el => { if (el.value) be().overflownStyle = el.value; else delete be().overflownStyle; });
      on("xbSetCtlSide", "change", el => { be().displayType = el.value; });
      wireCtlOrder(w);
      const ctlCard = () => {
        c.appearance = isObject(c.appearance) ? c.appearance : {};
        return (c.appearance.card = isObject(c.appearance.card) ? c.appearance.card : {});
      };
      const ctlAvatar = () => (ctlCard().avatar = isObject(ctlCard().avatar) ? ctlCard().avatar : { type: "primary", size: "default", shape: "circle" });
      on("xbSetCtlSize", "change", el => { if (el.value !== "custom") ctlAvatar().size = el.value; });
      on("xbSetCtlShape", "change", el => { ctlAvatar().shape = el.value; });
      on("xbSetCtlSpace", "change", el => { const n = Math.round(Number(el.value)); c.appearance = isObject(c.appearance) ? c.appearance : {}; c.appearance.space = Number.isFinite(n) ? Math.max(0, Math.min(48, n)) : 0; });
      on("xbSetCtlDot", "change", el => { ctlCard().showIndicator = el.checked; });
      on("xbSetCtlTip", "change", el => { ctlCard().showTooltip = el.checked; });
      on("xbSetCtlLabels", "change", el => {
        c.appearance = isObject(c.appearance) ? c.appearance : {};
        c.appearance.card = { ...(isObject(c.appearance.card) ? c.appearance.card : {}), showLabel: el.checked };
      });
    } else if (kind === "common/share") {
      const lists = () => ["inline", "popup"].map(k => (c[k] = isObject(c[k]) ? c[k] : {}));
      on("xbSetShareMode", "change", el => { c.uiMode = el.value; drawSettings(); });
      const design = () => {
        c.inline = isObject(c.inline) ? c.inline : {};
        return (c.inline.design = isObject(c.inline.design) ? c.inline.design : {});
      };
      on("xbSetShareTip", "change", el => { c.popup = isObject(c.popup) ? c.popup : {}; c.popup.tooltip = el.value.trim(); });
      on("xbSetShareDir", "change", el => { design().direction = el.value; });
      on("xbSetShareSize", "change", el => { design().size = el.value; });
      on("xbSetShareNames", "change", el => { design().hideLabel = !el.checked; drawSettings(); });
      on("xbSetShareFill", "change", el => { design().btnColor = el.value; if (!el.value) design().btnRad = 0; drawSettings(); refocus("xbSetShareFill"); });
      on("xbSetShareRad", "change", el => { design().btnRad = el.value === "0" ? 0 : el.value; });
      on("xbSetShareInk", "change", el => { design().iconColor = el.value; drawSettings(); refocus("xbSetShareInk"); });
      for (const box of $("xbSettings").querySelectorAll("[data-share-item]")) {
        box.addEventListener("change", () => {
          before();
          for (const l of lists()) {
            const items = Array.isArray(l.items) ? l.items : (l.items = X.SHARE_ITEMS.map(id => ({ id, enable: id === "sharelink" })));
            const it = items.find(i => isObject(i) && i.id === box.dataset.shareItem);
            if (it) it.enable = box.checked; else items.push({ id: box.dataset.shareItem, enable: box.checked });
          }
          changed("");
        });
      }
    } else if (kind === "common/menu") {
      const st = () => (c.standard = isObject(c.standard) ? c.standard : {});
      on("xbSetMenuLook", "change", el => {
        c.type = el.value === "drawer" ? "drawer" : "nav";
        c.vertical = el.value !== "row";
        if (el.value === "row") st().submenuMode = "dropdown";
        else if (st().submenuMode !== "static") st().submenuMode = "foldable";
        drawSettings();
      });
      on("xbSetMenuSub", "change", el => { st().submenuMode = el.value; });
      on("xbSetMenuSide", "change", el => { st().anchor = el.value; });
      on("xbSetMenuStyle", "change", el => { c.menuStyle = el.value; });
    } else if (kind === "common/login") {
      const f = () => (c.functionConfig = isObject(c.functionConfig) ? c.functionConfig : {});
      const link = v => (v ? { linkType: "PAGE", value: v, openType: "_self" } : undefined);
      on("xbSetLoginLook", "change", el => { f().quickStyleMode = el.value; });
      on("xbSetLoginAfter", "change", el => { const l = link(el.value); if (l) f().afterLoginLinkParam = l; else delete f().afterLoginLinkParam; });
      on("xbSetLogoutAfter", "change", el => { const l = link(el.value); if (l) f().afterLogoutLinkParam = l; else delete f().afterLogoutLinkParam; });
    } else if (kind === "common/language-switcher") {
      on("xbSetLangLook", "change", el => { c.type = el.value; });
      on("xbSetLangIcon", "change", el => { c.useIcon = el.checked; });
      wireLanguages(before);
    } else if (kind === "common/divider") {
      on("xbSetDir", "change", el => { c.direction = el.value; });
    } else if (kind === "common/embed") {
      on("xbSetUrl", "change", el => { c.staticUrl = el.value.trim(); });
    } else if (kind === "common/add-data") {
      // A curated search is a scope too: with one, every portal scope may be switched off.
      const curatedHere = !!$("xbSettings").querySelector("[data-add-curated]");
      for (const sel of ["[data-add-way]", ...(curatedHere ? [] : ["[data-add-scope]"])]) {
        keepOne(sel);
        for (const b of $("xbSettings").querySelectorAll(sel)) b.addEventListener("change", () => keepOne(sel));
      }
      const flags = { search: "disableAddBySearch", url: "disableAddByUrl", file: "disableAddByFile" };
      for (const box of $("xbSettings").querySelectorAll("[data-add-way]")) box.addEventListener("change", () => {
        before();
        c[flags[box.dataset.addWay]] = !box.checked;
        // The scopes are the search's: with the search off they are kept, but cannot be changed.
        if (box.dataset.addWay === "search") $("xbAdScopes").disabled = !box.checked;
        changed("");
      });
      // The scopes keep their order and any the builder does not show (Living Atlas, curated searches) as they came.
      for (const box of $("xbSettings").querySelectorAll("[data-add-scope]")) box.addEventListener("change", () => {
        before();
        const list = Array.isArray(c.itemCategoriesInfo) && c.itemCategoriesInfo.length ? c.itemCategoriesInfo.filter(isObject)
          : ["MY_CONTENT", "MY_GROUP", "MY_ORGANIZATION", "PUBLIC"].map(type => ({ id: type, type, enabled: true, customLabel: "" }));
        if (!list.some(x => x.type === box.dataset.addScope)) list.push({ id: box.dataset.addScope, type: box.dataset.addScope, enabled: true, customLabel: "" });
        c.itemCategoriesInfo = list.map(x => (x.type === box.dataset.addScope ? { ...x, enabled: box.checked } : x));
        changed("");
      });
      on("xbSetAdEmpty", "change", el => { c.placeholderText = el.value.trim(); });
    } else if (kind === "common/date-filter") {
      wireDateFilter(w, on);
    } else if (kind === "arcgis/arcgis-map") {
      fillWebMaps(w);
      on("xbSetMap", "change", el => setWebMap(w, el.value, el.selectedOptions[0] ? el.selectedOptions[0].textContent : "", !!(el.selectedOptions[0] && el.selectedOptions[0].hasAttribute("data-scene"))));
      on("xbSetMap2", "change", el => setSecondMap(w, el.value, el.selectedOptions[0] ? el.selectedOptions[0].textContent : "", !!(el.selectedOptions[0] && el.selectedOptions[0].hasAttribute("data-scene"))));
      on("xbSetZoom", "change", el => { c.toolConfig = { ...(c.toolConfig || {}), canZoom: el.checked }; });
      for (const box of document.querySelectorAll("[data-map-tool]")) box.addEventListener("change", () => {
        before(); c.toolConfig = { ...(c.toolConfig || {}), [box.dataset.mapTool]: box.checked }; changed("");
      });
      for (const r of document.querySelectorAll('input[name="xbSetView"]')) r.addEventListener("change", () => {
        if (!r.checked) return;
        before(); c.isUseCustomMapState = r.value === "custom" && !!c.initialMapState; changed("");
      });
      on("xbSetViewNow", "click", () => {
        const now = page.viewNow(w.id);
        if (!now) { tell("The map is not drawn yet.", true); return; }
        c.isUseCustomMapState = true;
        c.initialMapState = now;
        const mine = document.querySelector('input[name="xbSetView"][value="custom"]');
        if (mine) { mine.disabled = false; mine.checked = true; }
        tell("The map opens where it is now.");
      });
    } else if (FOLLOWS_MAP.has(kind)) {
      on("xbSetFollow", "change", el => { w.useMapWidgetIds = el.value ? [el.value] : []; });
      if (kind === "common/timeline") wireTimeline(w, on);
      // Near Me's layers are the followed map's: another map lists its own.
      if (kind === "arcgis/near-me" || kind === "arcgis/swipe" || kind === "common/edit" || kind === "arcgis/elevation-profile") $("xbSetFollow")?.addEventListener("change", () => { drawSettings(); $("xbSetFollow")?.focus(); });
    } else if (READS_LAYER.has(kind)) {
      fillLayers(w, kind);
      wireActions(w);
    } else if (kind === "common/filter") {
      wireFilters(w);
    } else if (kind === "arcgis/query") {
      wireQueries(w);
    } else if (kind === "survey123") {
      wireSurvey(w, on, before);
    } else if (kind === "common/feature-report") {
      wireReport(w, on, before);
    } else if (kind === "common/navigator") {
      const d = () => (c.display = isObject(c.display) ? c.display : {});
      on("xbSetSection", "change", el => { c.data = { ...(isObject(c.data) ? c.data : {}), type: "AUTO", section: el.value, views: (sectionOf(el.value) || { views: [] }).views.slice() }; });
      on("xbSetNavType", "change", el => { d().type = el.value; });
      on("xbSetNavDir", "change", el => { d().vertical = el.value === "down"; });
    }
    wireCommon(w.id, before);
  }

  /** The parts of a form's page a Survey123 may hide, named as the form's own embed names them (ADR-362 §5.3). */
  const SURVEY_HIDE_NAMES = { navbar: "The top bar's buttons (Drafts, Outbox, language)", header: "The header", description: "The description",
    footer: "The footer", theme: "The colours", offline: "The offer to keep the form on the device" };

  /**
   * A Survey123's settings (ADR-361 §5.34): its form, what it opens, the layer whose selected record it reads, which
   * answers a selected record fills (a new response only), and the parts of the form's page it hides.
   */
  function surveySettings(w) {
    const o = X.surveyOptions(w);
    const fresh = o.mode === "new";
    return field("xbSetSvForm", "Form", `<select id="xbSetSvForm"><option value="">${h(t("Loading the forms…"))}</option></select>`, "A form of this server. A reader who may not open it is told so.")
      + field("xbSetSvMode", "What it opens", `<select id="xbSetSvMode">${options([["new", t("A new response")], ["edit", t("The selected record, to change it")], ["view", t("The selected record, to read it")]], o.mode)}</select>`)
      + field("xbSetSvLayer", "Records from", `<select id="xbSetSvLayer"><option value="">${h(t("Loading the layers…"))}</option></select>`,
        fresh ? "A record selected in this layer fills the answers chosen below. With no layer, every response starts empty."
          : "The record selected in this layer, in a table, a list or by a Select widget, is opened. It must be the form's own layer.")
      + (fresh ? "" : `<p class="xbFieldError" id="xbSetSvLayerErr" hidden></p>`)
      + (fresh ? `<fieldset class="xbWhen" id="xbSetSvMap"><legend>${h(t("Answers filled from the selected record"))}</legend><p class="xbHint">${h(t("Loading the questions…"))}</p></fieldset>` : "")
      + `<fieldset class="xbWhen"><legend>${h(t("Hidden in the widget"))}</legend>${X.SURVEY_HIDES.map(p =>
        `<label class="xbCheck"><input type="checkbox" data-sv-hide="${h(p)}"${o.hide.includes(p) ? " checked" : ""}> ${h(t(SURVEY_HIDE_NAMES[p]))}</label>`).join("")}</fieldset>`
      // `embeds` (§5.35 step 82), as Portal's builder offers them.
      + `<label class="xbCheck"><input type="checkbox" id="xbSetSvFull"${o.fullScreen ? " checked" : ""}> ${h(t("A full-screen button over the form"))}</label>`
      + `<label class="xbCheck"><input type="checkbox" id="xbSetSvSent"${o.onSubmitted ? " checked" : ""}> ${h(t("Show a sent answer in the experience's other widgets"))}</label>`;
  }

  const REPORT_HIDE_NAMES = { selectTemplate: "The template list", reportName: "The file name", outputFormat: "The format", fileOptions: "One document or several" };

  /**
   * A Feature Report's settings (ADR-361 §5.35 step 3, format §5.30): its form, the layer whose selected records it
   * reports on — the form's own —, the form's templates it offers, the report's file name, the line each record is
   * listed by, and the parts it hides.
   */
  function reportSettings(w) {
    const o = X.reportOptions(w);
    return field("xbSetRpForm", "Form", `<select id="xbSetRpForm"><option value="">${h(t("Loading the forms…"))}</option></select>`, "A form of this server with report templates. A reader who may not open it is told so.")
      + field("xbSetRpLayer", "Records from", `<select id="xbSetRpLayer"><option value="">${h(t("Loading the layers…"))}</option></select>`,
        "The records selected in this layer, on the map, in a table, a list or by a Select widget, are reported on. It must be the form's own layer.")
      + `<p class="xbFieldError" id="xbSetRpLayerErr" hidden></p>`
      + `<fieldset class="xbWhen" id="xbSetRpTemplates"><legend>${h(t("Templates offered"))}</legend><p class="xbHint">${h(o.formId ? t("Loading the templates…") : t("Choose a form first."))}</p></fieldset>`
      + `<div class="xbField"><label for="xbSetRpName">${h(t("File name"))}</label><input id="xbSetRpName" value="${h(o.name)}" aria-describedby="xbSetRpName-hint">`
      + `<p class="xbHint" id="xbSetRpName-hint">${h(t("Without an extension. {0} puts a record's value in it; empty, the form's title and the record's number.", "${field}"))}</p></div>`
      + `<div class="xbField"><label for="xbSetRpLine">${h(t("Each record listed as"))}</label><input id="xbSetRpLine" value="${h(o.line)}" aria-describedby="xbSetRpLine-hint">`
      + `<p class="xbHint" id="xbSetRpLine-hint">${h(t("Braces only, without $: {0} puts a record's value in it; empty, its number.", "{field}"))}</p></div>`
      + `<fieldset class="xbWhen"><legend>${h(t("Hidden in the widget"))}</legend>${X.REPORT_HIDES.map(p =>
        `<label class="xbCheck"><input type="checkbox" data-rp-hide="${h(p)}"${o.hide.includes(p) ? " checked" : ""}> ${h(t(REPORT_HIDE_NAMES[p]))}</label>`).join("")}</fieldset>`;
  }

  function wireReport(w, on, before) {
    const c = w.config;
    const formSel = $("xbSetRpForm");
    let forms = [];
    page.api("/sharing/rest/search", { f: "json", q: 'type:"Form"', num: 100, sortField: "title", sortOrder: "asc" }).then(found => {
      if ($("xbSetRpForm") !== formSel) return;
      const o = X.reportOptions(w);
      const list = ((found && found.results) || []).filter(x => x && typeof x.id === "string");
      forms = list;
      const known = list.find(x => x.id.toLowerCase() === o.formId.toLowerCase());
      formSel.innerHTML = options([["", t(list.length ? "Choose a form" : "No form can be chosen yet. Make one in Forms first.")],
        ...(o.formId && !known ? [[o.formId, t("A survey that is not on this server ({0})", o.formId)]] : []),
        ...list.map(x => [x.id, x.title || x.id])], known ? known.id : o.formId);
    }).catch(() => {
      if ($("xbSetRpForm") === formSel) formSel.innerHTML = `<option value="">${h(t("The forms could not be listed."))}</option>`;
    });
    on("xbSetRpForm", "change", el => {
      // Another form has other templates: the ones named for the last are let go.
      c.surveyItemId = el.value; c.reportTemplateIds = [];
      const title = ((forms.find(x => x.id === el.value) || {}).title || "");
      const label = typeof w.label === "string" ? w.label.trim() : "";
      if (title && (!label || /^Feature report(?: \d+)?$/.test(label) || label === authored("Feature report"))) w.label = title;
    });
    formSel.addEventListener("change", () => { drawSettings(); $("xbSetRpForm")?.focus(); });
    on("xbSetRpName", "change", el => { c.reportName = el.value.trim(); });
    on("xbSetRpLine", "change", el => { c.inputFeatureTemplate = el.value.trim(); });
    for (const box of $("xbSettings").querySelectorAll("[data-rp-hide]")) box.addEventListener("change", () => {
      before();
      const keep = (Array.isArray(c.hides) ? c.hides : []).filter(p => !X.REPORT_HIDES.includes(p));
      c.hides = [...keep, ...X.REPORT_HIDES.filter(p => { const b = $("xbSettings").querySelector(`[data-rp-hide="${p}"]`); return b && b.checked; })];
      changed("");
    });
    const o = X.reportOptions(w);
    const tplBox = $("xbSetRpTemplates");
    if (o.formId) {
      page.api(`/admin/forms/${encodeURIComponent(o.formId.toLowerCase())}/reports/templates`).then(info => {
        if ($("xbSetRpTemplates") !== tplBox) return;
        const have = ((info && info.templates) || []).map(x => x && x.name).filter(Boolean);
        if (!have.length) { tplBox.querySelector("p").textContent = t("The form has no report template yet. Add one in Forms, on the form's Results, under Reports."); return; }
        const named = new Set(o.templates.map(x => x.toLowerCase()));
        const any = have.some(n => named.has(n.toLowerCase()));
        tplBox.innerHTML = `<legend>${h(t("Templates offered"))}</legend>`
          + have.map((n, i) => `<label class="xbCheck"><input type="checkbox" data-rp-tpl="${h(n)}"${!any || named.has(n.toLowerCase()) ? " checked" : ""}> <span translate="no">${h(n)}</span></label>`).join("")
          + `<p class="xbHint">${h(t("All of them are offered when none is ticked."))}</p>`;
        for (const box of tplBox.querySelectorAll("[data-rp-tpl]")) box.addEventListener("change", () => {
          before();
          const ticked = [...tplBox.querySelectorAll("[data-rp-tpl]")].filter(b => b.checked).map(b => b.dataset.rpTpl);
          c.reportTemplateIds = ticked.length === have.length ? [] : ticked;
          changed("");
        });
      }).catch(() => {
        if ($("xbSetRpTemplates") === tplBox) tplBox.querySelector("p").textContent = t("The form's templates could not be listed.");
      });
    }
    const layerSel = $("xbSetRpLayer");
    layerChoices({ tables: true }).then(async choices => {
      if ($("xbSetRpLayer") !== layerSel) return;
      const now = o.use ? (o.use.mainDataSourceId || o.use.dataSourceId) : "";
      layerSel.innerHTML = choices.length
        ? options([["", t("No layer")], ...choices.map(x => [`${x.dsId}-${x.layerId}`, x.label])], now)
        : `<option value="">${h(t("Add a map and choose its web map first"))}</option>`;
      // The selection view, as Portal's builder writes it: the widget reports on what is selected.
      const useFor = pick => [{ ...useOf(pick.dsId, pick.layerId), dataSourceId: `${pick.dsId}-${pick.layerId}-selection`, dataViewId: "selection" }];
      layerSel.addEventListener("change", () => {
        const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layerSel.value);
        snapshot();
        w.useDataSources = pick ? useFor(pick) : [];
        changed("");
        drawSettings(); $("xbSetRpLayer")?.focus();
      });
      // With a form and no layer yet, the map's layer that is the form's own is chosen for the author (ux review 1).
      if (!now && o.formId && choices.length) {
        let client = null;
        try { client = await page.api(`/forms/${encodeURIComponent(o.formId.toLowerCase())}/form.json`); } catch { client = null; }
        if ($("xbSetRpLayer") !== layerSel) return;
        const own = client && client.publication ? choices.find(x => X.surveyLayerMatches(client.publication, x.url, location.origin)) : null;
        if (own) {
          w.useDataSources = useFor(own);
          changed("");
          layerSel.value = `${own.dsId}-${own.layerId}`;
          return;
        }
      }
      // The form's own layer, or it is said beside the list (as the Survey123 widget's is, UX review 48).
      const err = $("xbSetRpLayerErr");
      const pick = now ? choices.find(x => `${x.dsId}-${x.layerId}` === now) : null;
      let bad = "";
      if (pick && o.formId) {
        let client = null;
        try { client = await page.api(`/forms/${encodeURIComponent(o.formId.toLowerCase())}/form.json`); } catch { client = null; }
        if ($("xbSetRpLayerErr") !== err) return;
        if (client && !client.publication) bad = t("This form is not published yet, so it has no records to report on.");
        else if (client && !X.surveyLayerMatches(client.publication, pick.url, location.origin)) bad = t("This layer is not the form's own, so its records cannot be put in a report. Choose the layer the form's responses are in.");
      }
      err.textContent = bad; err.hidden = !bad;
      if (bad) layerSel.setAttribute("aria-invalid", "true"); else layerSel.removeAttribute("aria-invalid");
      layerSel.setAttribute("aria-describedby", bad ? "xbSetRpLayerErr xbSetRpLayer-hint" : "xbSetRpLayer-hint");
    });
  }

  /** A Survey123's settings wired: each change written in the format's shape, and the panel drawn again where it depends on it. */
  function wireSurvey(w, on, before) {
    const c = w.config;
    const again = id => { drawSettings(); refocus(id); };
    const embed = (name, onIt) => {
      const now = Array.isArray(c.embeds) ? c.embeds.filter(x => x !== name) : ["fullScreen", "onSubmitted"].filter(x => x !== name);
      c.embeds = onIt ? ["fullScreen", "onSubmitted"].filter(x => x === name || now.includes(x)) : now;
    };
    on("xbSetSvFull", "change", el => embed("fullScreen", el.checked));
    on("xbSetSvSent", "change", el => embed("onSubmitted", el.checked));
    const formSel = $("xbSetSvForm");
    let forms = [];
    page.api("/sharing/rest/search", { f: "json", q: 'type:"Form"', num: 100, sortField: "title", sortOrder: "asc" }).then(found => {
      if ($("xbSetSvForm") !== formSel) return;
      const o = X.surveyOptions(w);
      const list = ((found && found.results) || []).filter(x => x && typeof x.id === "string");
      forms = list;
      const known = list.some(x => x.id.toLowerCase() === o.formId.toLowerCase());
      formSel.innerHTML = options([["", t(list.length ? "Choose a form" : "No form can be chosen yet. Make one in Forms first.")],
        ...(o.formId && !known ? [[o.formId, t("A survey that is not on this server ({0})", o.formId)]] : []),
        ...list.map(x => [x.id, x.title || x.id])], known ? list.find(x => x.id.toLowerCase() === o.formId.toLowerCase()).id : o.formId);
    }).catch(() => {
      if ($("xbSetSvForm") === formSel) formSel.innerHTML = `<option value="">${h(t("The forms could not be listed."))}</option>`;
    });
    // Another form: its questions are other ones, and the older shape's copy of the survey named the one before (INFERRED (uu)).
    on("xbSetSvForm", "change", el => {
      // The widget is named by its form while its name is still the one it was added with, or the last form's title
      // (UX review 48): a reader's screen reader names the group by it.
      const titleOf = id => ((forms.find(x => x.id.toLowerCase() === String(id || "").toLowerCase()) || {}).title || "");
      const was = titleOf(c.surveyItemId), now = titleOf(el.value);
      const label = typeof w.label === "string" ? w.label.trim() : "";
      if (now && (!label || /^Survey123(?: \d+)?$/.test(label) || label === authored("Survey123") || (was && label === was))) w.label = now;
      c.surveyItemId = el.value; c.portalUrl = ""; delete c.selectedSurvey; X.setSurveyMapping(c, []);
    });
    formSel.addEventListener("change", () => again("xbSetSvForm"));
    on("xbSetSvMode", "change", el => { c.mode = el.value; });
    $("xbSetSvMode").addEventListener("change", () => again("xbSetSvMode"));
    for (const box of $("xbSettings").querySelectorAll("[data-sv-hide]")) box.addEventListener("change", () => {
      before();
      c.hides = X.SURVEY_HIDES.filter(p => { const b = $("xbSettings").querySelector(`[data-sv-hide="${p}"]`); return b && b.checked; });
      changed("");
    });
    const layerSel = $("xbSetSvLayer");
    // A form without a location question publishes a table, which a web map holds in `tables` (UX review 48).
    layerChoices({ tables: true }).then(async choices => {
      if ($("xbSetSvLayer") !== layerSel) return;
      const o = X.surveyOptions(w);
      const now = o.use ? o.use.dataSourceId : "";
      layerSel.innerHTML = choices.length
        ? options([["", t("No layer")], ...choices.map(x => [`${x.dsId}-${x.layerId}`, x.label])], now)
        : `<option value="">${h(t("Add a map and choose its web map first"))}</option>`;
      layerSel.addEventListener("change", () => {
        const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layerSel.value);
        snapshot();
        w.useDataSources = pick ? [useOf(pick.dsId, pick.layerId)] : [];
        // The map layer the older shape named would stand in for no layer at all.
        delete c.layerViewInfo;
        X.setSurveyMapping(c, []);
        changed("");
        again("xbSetSvLayer");
      });
      await checkSurveyLayer(w, choices);
      await fillSurveyMap(w, choices, before);
    });
  }

  /**
   * Edit and view open a record of the form's own layer: another layer's would open a different record, or none. The
   * builder says so where the layer is chosen, tied to it, rather than leaving the reader to find out (UX review 48).
   */
  async function checkSurveyLayer(w, choices) {
    const err = $("xbSetSvLayerErr"), sel = $("xbSetSvLayer");
    if (!err || !sel) return;
    const o = X.surveyOptions(w);
    const pick = o.use ? choices.find(x => `${x.dsId}-${x.layerId}` === o.use.dataSourceId) : null;
    let bad = "";
    if (pick && X.surveyWhere(o, location.origin) === "ask") {
      let client = null;
      try { client = await page.api(`/forms/${encodeURIComponent(o.formId.toLowerCase())}/form.json`); } catch { client = null; }
      if ($("xbSetSvLayerErr") !== err) return;
      if (client && !client.publication) bad = t("This form is not published yet, so it has no records to open.");
      else if (client && !X.surveyLayerMatches(client.publication, pick.url, location.origin)) {
        bad = t("This layer is not the form's own, so its records cannot be opened in the form. Choose the layer the form's responses are in.");
      }
    }
    err.textContent = bad;
    err.hidden = !bad;
    if (bad) sel.setAttribute("aria-invalid", "true"); else sel.removeAttribute("aria-invalid");
    sel.setAttribute("aria-describedby", bad ? "xbSetSvLayerErr xbSetSvLayer-hint" : "xbSetSvLayer-hint");
  }

  /**
   * The fields offered for one question: the layer's own, the type that holds its answer first (UX review 48). A field
   * already mapped that the list leaves out (an older mapping to a system field) is kept, so that it is not lost unseen.
   */
  function surveyFieldsFor(info, type, mappedName, all) {
    const list = X.surveyMapFields(info, type);
    if (mappedName && !list.some(f => f.name === mappedName)) {
      const raw = ((info && info.fields) || []).find(f => f && f.name === mappedName);
      if (raw) list.push({ name: raw.name, alias: raw.alias || raw.name, type: raw.type });
    }
    return list.length || !all ? list : all;
  }

  /** A new response's mapping: a row for each of the form's questions, choosing the field of the layer that fills it. */
  async function fillSurveyMap(w, choices, before) {
    const box = $("xbSetSvMap");
    if (!box) return;
    const o = X.surveyOptions(w);
    const legend = `<legend>${h(t("Answers filled from the selected record"))}</legend>`;
    const pick = o.use ? choices.find(x => `${x.dsId}-${x.layerId}` === o.use.dataSourceId) : null;
    if (X.surveyWhere(o, location.origin) !== "ask" || !pick) {
      box.innerHTML = `${legend}<p class="xbHint">${h(t("Choose a form of this server and a layer first."))}</p>`;
      return;
    }
    let client = null;
    try { client = await page.api(`/forms/${encodeURIComponent(o.formId.toLowerCase())}/form.json`); } catch { client = null; }
    const info = await layerInfo(pick.url);
    if ($("xbSetSvMap") !== box) return;
    const questions = X.surveyQuestions(client);
    const fields = X.surveyMapFields(info, "");
    if (!client || !questions.length) {
      box.innerHTML = `${legend}<p class="xbHint">${h(t(client ? "This form has no question an answer can be filled into." : "The form's questions could not be read."))}</p>`;
      return;
    }
    const mapped = new Map(o.mapping.map(m => [m.question, m.field]));
    box.innerHTML = legend + questions.map((q, i) => `<div class="xbField"><label for="xbSvQ${i}" translate="no">${h(q.label)}</label>`
      + `<select id="xbSvQ${i}" data-sv-q="${h(q.name)}">${options([["", t("Not filled")], ...surveyFieldsFor(info, q.type, mapped.get(q.name), fields).map(f => [f.name, f.alias || f.name])], mapped.get(q.name) || "")}</select></div>`).join("")
      + `<p class="xbHint">${h(t("Each answer is filled from the field chosen for it when a reader has selected a record. The reader can still change it."))}</p>`;
    for (const sel of box.querySelectorAll("[data-sv-q]")) sel.addEventListener("change", () => {
      before();
      X.setSurveyMapping(w.config, [...box.querySelectorAll("[data-sv-q]")].filter(s => s.value).map(s => ({ field: s.value, question: s.dataset.svQ })));
      changed("");
    });
  }

  /** "When clicked, opens": nothing, an address, a page, a window, or a view of a section on this page. */
  function opensField(link) {
    const lp = isObject(link) ? link : {};
    const m = X.read(raw());
    const now = lp.linkType === "WEB_ADDRESS" ? "url" : lp.linkType === "PAGE" ? opensValue("page", lp.value) : lp.linkType === "DIALOG" ? opensValue("window", lp.value)
      : lp.linkType === "VIEW" ? opensValue("view", lp.value) : "";
    return field("xbSetOpens", "When clicked, opens", `<select id="xbSetOpens">${options([["", t("Nothing")], ["url", t("A web address")],
        ...m.pageOrder.filter(id => X.isDrawnPage(m, id)).map(id => [opensValue("page", id), t("The page “{0}”", D.stripTags(m.pages[id].label || "") || id)]),
        ...Object.values(m.dialogs).filter(isObject).map(d => [opensValue("window", d.id), t("The window “{0}”", D.stripTags(d.label || "") || d.id)]),
        // A view of a section on this page, written `"<page>,<view>"` (format §3.2).
        ...sectionsHere().flatMap(sid => sectionOf(sid).views.filter(v => isObject(raw().views[v])).map(v =>
          [opensValue("view", [S.page, v].join(",")), t("The view “{0}” of “{1}”", viewLabel(sid, v), labelOf(sectionOf(sid)))]))], now)}</select>`)
      + `<div id="xbSetUrlField"${now === "url" ? "" : " hidden"}>` + field("xbSetUrl", "Web address", `<input id="xbSetUrl" type="url" value="${h((lp.linkType === "WEB_ADDRESS" && lp.value) || "")}" placeholder="https://" aria-describedby="xbSetUrl-hint">`, "Opened in a new tab.") + `</div>`;
  }

  function wireOpens(on, write) {
    on("xbSetUrl", "change", el => { write(el.value.trim() ? { linkType: "WEB_ADDRESS", value: el.value.trim(), openType: "_blank" } : {}); });
    on("xbSetOpens", "change", el => {
      const v = el.value;
      $("xbSetUrlField").hidden = v !== "url";
      if (v === "url") { const u = $("xbSetUrl").value.trim(); write(u ? { linkType: "WEB_ADDRESS", value: u, openType: "_blank" } : {}); }
      else if (v.startsWith(opensValue("page", ""))) write({ linkType: "PAGE", value: v.slice(5) });
      else if (v.startsWith(opensValue("window", ""))) write({ linkType: "DIALOG", value: v.slice(7) });
      else if (v.startsWith(opensValue("view", ""))) write({ linkType: "VIEW", value: v.slice(5), openType: "_self" });
      else write({});
    });
  }

  /** Where an element is and how big, in percent of a FIXED layout: without a drag (WCAG 2.5.7), and exact. */
  function placeFields(at) {
    if (!isFixed(at)) return "";
    const p = placed(at.el);
    const num = (id, label, v) => `<div class="xbField"><label for="${id}">${h(t(label))}</label><input id="${id}" type="number" min="0" max="100" step="1" value="${v ?? ""}"></div>`;
    const of = S.band === "header" ? "Position and size, in % of the header" : S.band === "footer" ? "Position and size, in % of the footer" : "Position and size, in % of the page";
    return `<fieldset class="xbPlace"><legend>${h(t(of))}</legend>`
      + num("xbPosL", "From the left", p.l) + num("xbPosT", "From the top", p.t) + num("xbPosW", "Width", p.w) + num("xbPosH", "Height", p.h) + `</fieldset>`;
  }

  /**
   * Where an element sits in a row, a column, a flow row, an accordion or a grid, and buttons that move it one place —
   * the way to rearrange one without a drag (WCAG 2.5.7). In a row, the column it starts at and how many it spans.
   */
  function arrangeFields(at) {
    if (!at || isFixed(at)) return "";
    const place = X.placeAmong(at.layout, at.key);
    if (!place) return "";
    const grid = at.layout.type === "GRID";
    let out = `<fieldset class="xbPlace"><legend>${h(t(grid ? "Place in the grid" : "Place in its container"))}</legend>`
      + `<p class="xbHint" id="xbArrangeSays">${h(t("Place {0} of {1}.", place.at, place.of))}</p>`
      + `<div class="xbActions"><button type="button" id="xbMoveEarlier" aria-describedby="xbArrangeSays"${place.at === 1 ? " disabled" : ""}>${h(t("Move earlier"))}</button>`
      + `<button type="button" id="xbMoveLater" aria-describedby="xbArrangeSays"${place.at === place.of ? " disabled" : ""}>${h(t("Move later"))}</button></div>`;
    if (at.layout.type === "FLOW") {
      // How wide and how tall an element of a scrolling page is (step 45): its width in percent of the page, and its
      // height either its content's or fixed, as `setting.width` and `heightMode` write them.
      const st = isObject(at.el.setting) ? at.el.setting : {};
      const b = isObject(at.el.bbox) ? at.el.bbox : {};
      const w = String(st.width || "");
      const tall = parseInt(b.height, 10) || 300;
      if (st.isFloating === true) {
        // A floating element is as wide and as tall as its box, in pixels; its content does not size it (ux round 23, D3).
        const px = /^\d+(\.\d+)?px$/.test(w) ? Math.round(parseFloat(w)) : parseInt(b.width, 10) || 200;
        out += `<div class="xbField"><label for="xbFlowWpx">${h(t("Width, in pixels"))}</label><input id="xbFlowWpx" type="number" min="40" max="4000" step="1" value="${px}" aria-describedby="xbFlowFloat-hint"></div>`
          + `<div class="xbField"><label for="xbFlowPx">${h(t("Height, in pixels"))}</label><input id="xbFlowPx" type="number" min="40" max="4000" step="1" value="${tall}" aria-describedby="xbFlowFloat-hint"></div>`
          + `<p class="xbHint" id="xbFlowFloat-hint">${h(t("It floats: it stays in its place on the screen as the page scrolls."))}</p>`;
      } else {
        const pct = /^\d+(\.\d+)?%$/.test(w) ? Math.round(parseFloat(w)) : w ? "" : 100;
        const fixed = st.heightMode === "fixed";
        out += `<div class="xbField"><label for="xbFlowWidth">${h(t("Width, in % of the page"))}</label><input id="xbFlowWidth" type="number" min="10" max="100" step="1" value="${pct}"${pct === "" ? ' aria-describedby="xbFlowWidth-hint"' : ""}></div>`
          + (pct === "" ? `<p class="xbHint" id="xbFlowWidth-hint">${h(t("Kept as it came: {0}. A percentage replaces it.", w))}</p>` : "")
          + `<div class="xbField"><label for="xbFlowTall">${h(t("Height"))}</label><select id="xbFlowTall"${fixed ? "" : ' aria-describedby="xbFlowTall-hint"'}>${options([["auto", t("Grows with its content")], ["fixed", t("A fixed height")]], fixed ? "fixed" : "auto")}</select></div>`
          + (fixed ? "" : `<p class="xbHint" id="xbFlowTall-hint">${h(t("At least {0} pixels, taller if its content needs it", tall))}</p>`)
          + (fixed ? `<div class="xbField"><label for="xbFlowPx">${h(t("Height, in pixels"))}</label><input id="xbFlowPx" type="number" min="40" max="4000" step="1" value="${tall}"></div>` : "");
      }
    }
    if (at.layout.type === "ROW") {
      const b = isObject(at.el.bbox) ? at.el.bbox : {};
      const left = Math.round(Number(b.left) || 0), span = Math.round(Number(b.width) || 12);
      out += `<div class="xbField"><label for="xbRowStart">${h(t("Starts at column"))}</label><input id="xbRowStart" type="number" min="1" max="12" step="1" value="${left + 1}"></div>`
        + `<div class="xbField"><label for="xbRowSpan">${h(t("Columns wide"))}</label><input id="xbRowSpan" type="number" min="1" max="12" step="1" value="${span}"></div>`;
    }
    return out + `</fieldset>`;
  }

  function wireArrange(id, before) {
    const step = n => {
      const at = placeOf(id);
      if (!at) return;
      snapshot();
      if (!X.moveIn(at.layout, at.key, n)) return;
      changed("");
      drawSettings();
      const now = X.placeAmong(at.layout, at.key);
      tell(t(n < 0 ? "Moved “{0}” earlier: place {1} of {2}. Not saved yet." : "Moved “{0}” later: place {1} of {2}. Not saved yet.", labelOf(itemOf(id)), now.at, now.of));
      ($(n < 0 ? "xbMoveEarlier" : "xbMoveLater").disabled ? $(n < 0 ? "xbMoveLater" : "xbMoveEarlier") : $(n < 0 ? "xbMoveEarlier" : "xbMoveLater"))?.focus();
    };
    $("xbMoveEarlier")?.addEventListener("click", () => step(-1));
    $("xbMoveLater")?.addEventListener("click", () => step(1));
    const span = () => {
      const at = placeOf(id);
      if (!at) return;
      before();
      const asked = Math.round(Number($("xbRowSpan").value) || 12);
      const r = X.rowSpan(at.layout, at.key, Number($("xbRowStart").value) - 1, asked);
      if (!r) return;
      // A span cut short by the row's end says why (ux review 2).
      if (asked > r.width && !r.moved.length) {
        $("xbRowStart").value = r.left + 1; $("xbRowSpan").value = r.width;
        changed(t("From column {0}, “{1}” can be at most {2} columns wide, so {2} was kept. Not saved yet.", r.left + 1, labelOf(itemOf(id)), r.width));
        return;
      }
      $("xbRowStart").value = r.left + 1;
      $("xbRowSpan").value = r.width;
      // The others it pushed are named, so a start that moved a neighbour is not a surprise (ux review 1 of §5.35).
      const names = r.moved.map(m => `“${labelOf(itemOf(at.layout.content[m.key].widgetId || at.layout.content[m.key].sectionId))}”`).join(", ");
      changed(names
        ? t("“{0}” starts at column {1} and spans {2}; {3} moved along after it. Not saved yet.", labelOf(itemOf(id)), r.left + 1, r.width, names)
        : t("“{0}” starts at column {1} and spans {2}. Not saved yet.", labelOf(itemOf(id)), r.left + 1, r.width));
    };
    $("xbRowStart")?.addEventListener("change", span);
    $("xbRowSpan")?.addEventListener("change", span);
    // A scrolling page's element (step 45): an emptied or unreadable number is put back as it was.
    const flow = (fieldId, write, back) => $(fieldId)?.addEventListener("change", () => {
      const at = placeOf(id);
      if (!at) return;
      const el = $(fieldId);
      const n = Math.round(Number(el.value));
      if (el.value === "" || !Number.isFinite(n) || n < Number(el.min) || n > Number(el.max)) {
        el.value = back(at);
        tell(t("Between {0} and {1}. {2} was kept.", el.min, el.max, el.value), true);
        return;
      }
      snapshot();
      write(at, n);
      el.value = String(n);
      changed(t("“{0}” was resized. Not saved yet.", labelOf(itemOf(id))));
    });
    const setting = at => (at.el.setting = isObject(at.el.setting) ? at.el.setting : {});
    const box = at => (at.el.bbox = isObject(at.el.bbox) ? at.el.bbox : {});
    flow("xbFlowWidth", (at, n) => { setting(at).width = `${n}%`; }, at => parseInt(setting(at).width, 10) || 100);
    flow("xbFlowPx", (at, n) => { box(at).height = `${n}px`; }, at => parseInt(box(at).height, 10) || 300);
    flow("xbFlowWpx", (at, n) => { setting(at).width = `${n}px`; }, at => parseInt(setting(at).width, 10) || parseInt(box(at).width, 10) || 200);
    $("xbFlowTall")?.addEventListener("change", e => {
      const at = placeOf(id);
      if (!at) return;
      snapshot();
      setting(at).heightMode = e.target.value === "fixed" ? "fixed" : "auto";
      if (e.target.value === "fixed" && !parseInt(box(at).height, 10)) box(at).height = "300px";
      changed(t("“{0}” was resized. Not saved yet.", labelOf(itemOf(id))));
      drawSettings();
      $("xbFlowTall")?.focus();
    });
  }

  /** An empty place's settings: its position where it is placed freely, Remove, and Escape back to it. */
  function wirePlace(place) {
    if ($("xbPosL")) {
      for (const f of ["xbPosL", "xbPosT", "xbPosW", "xbPosH"]) $(f).addEventListener("change", () => {
        const v = id => Number($(id).value);
        const r = { l: v("xbPosL"), t: v("xbPosT"), w: v("xbPosW"), h: v("xbPosH") };
        if (Object.values(r).some(n => !Number.isFinite(n))) return;
        snapshot();
        X.placeAt(place.el, r);
        const p = placed(place.el);
        changed(f === "xbPosW" || f === "xbPosH" ? `The empty place resized: ${p.w}% wide, ${p.h}% high. Not saved yet.` : `The empty place moved: ${p.l}% across, ${p.t}% down. Not saved yet.`);
        $("xbPosL").value = p.l; $("xbPosT").value = p.t; $("xbPosW").value = p.w; $("xbPosH").value = p.h;
      });
    }
    $("xbPlaceRemove").addEventListener("click", () => {
      snapshot();
      // The neighbour in the same layout is found before the key goes: the next one, else the one before (ux round 2).
      const keys = (Array.isArray(place.layout.order) ? place.layout.order : Object.keys(place.layout.content || {})).map(String);
      const at = keys.indexOf(String(place.key));
      const near = [...keys.slice(at + 1), ...keys.slice(0, Math.max(0, at)).reverse()];
      delete place.layout.content[place.key];
      if (Array.isArray(place.layout.order)) place.layout.order = place.layout.order.filter(k => String(k) !== String(place.key));
      spot = null;
      changed("The empty place was removed. Not saved yet.");
      drawSettings();
      requestAnimationFrame(() => {
        const shieldOf = k => {
          const el = (place.layout.content || {})[k];
          if (!isObject(el)) return null;
          return el.widgetId ? $(`xbShield-${el.widgetId}`) : $(`xbPlace-${place.layoutId}-${k}`);
        };
        const next = near.map(shieldOf).find(Boolean) || $("xbApp").querySelector(".xbShield, .xbPlaceShield, .xbBandShield");
        const tile = $("xbInsert")?.querySelector('.xbTile[data-kind="placeholder"]');
        if (next) next.focus(); else if (tile) tile.focus(); else focusSettings();
      });
    });
    $("xbSettings").onkeydown = e => { if (e.key === "Escape" && !e.target.closest("select")) { e.preventDefault(); focusPlace(); } };
  }

  /** Remove, front and back, the position fields and Escape: the same for a widget and a section. */
  function wireCommon(id, before) {
    $("xbRemove").addEventListener("click", () => removeWidget(id));
    $("xbRemoveHere")?.addEventListener("click", () => removeHere(id));
    wireArrange(id, before);
    $("xbFront")?.addEventListener("click", () => restack(id, true));
    $("xbBack2")?.addEventListener("click", () => restack(id, false));
    if ($("xbPosL")) {
      const place = el => {
        const at = placeOf(id);
        if (!at) return;
        const v = f => Number($(f).value);
        const r = { l: v("xbPosL"), t: v("xbPosT"), w: v("xbPosW"), h: v("xbPosH") };
        if (Object.values(r).some(n => !Number.isFinite(n))) return;
        before();
        X.placeAt(at.el, r);
        changed(movedSay(id, el.id === "xbPosW" || el.id === "xbPosH"));
        // What was kept on the page is what the fields show.
        const p = placed(at.el);
        $("xbPosL").value = p.l; $("xbPosT").value = p.t; $("xbPosW").value = p.w; $("xbPosH").value = p.h;
      };
      for (const f of ["xbPosL", "xbPosT", "xbPosW", "xbPosH"]) $(f).addEventListener("change", () => place($(f)));
    }
    // Escape in the settings goes back to the widget on the page.
    $("xbSettings").onkeydown = e => { if (e.key === "Escape" && chosen && !e.target.closest("select")) { e.preventDefault(); focusShield(chosen); } };
  }

  /** A screen group on the page, or null (step 71). */
  const groupOf = id => (id && isObject(raw().screenGroups) && isObject(raw().screenGroups[id]) ? raw().screenGroups[id] : null);
  const screenOf = id => (isObject(raw().screens) && isObject(raw().screens[id]) ? raw().screens[id] : null);

  /** The part of a screen being edited on its own: its stage or its panel (step 72). */
  const screenPart = () => {
    const sc = S.screen ? screenOf(S.screen.screen) : null;
    const part = sc && (S.screen.part === "panel" ? sc.panel : sc.main);
    return isObject(part) ? part : null;
  };
  const screenName = sid => D.stripTags((screenOf(sid) || {}).label || "") || sid;

  /**
   * A screen's stage or panel edited on its own (ADR-361 §5.35 step 72), as a view is: at the size it has on the page,
   * where a widget added goes into it.
   */
  function editScreen(gid, sid, part) {
    const sc = screenOf(sid);
    if (!sc || !groupOf(gid)) return;
    const drawn = $("xbApp").querySelector(`.xbScreens[data-screen-group="${CSS.escape(gid)}"] .xbScreenFlat`);
    const r = drawn ? drawn.getBoundingClientRect() : null;
    const wide = r && r.width >= 120 ? r.width : 800, tall = r && r.height >= 80 ? r.height : 500;
    const p = X.screenPanel(sc);
    const panel = part === "panel" && !!p;
    const across = panel ? (/%$/.test(p.size) ? wide * parseFloat(p.size) / 100 : parseFloat(p.size) || wide * 0.3) : wide;
    S.view = null;
    S.screen = null;
    S.window = null;
    S.held = null;
    S.band = null;
    S.screen = { group: gid, screen: sid, part: panel ? "panel" : "main", width: `${Math.round(Math.max(120, across))}px`, height: `${Math.round(tall)}px` };
    chosen = null;
    page.render();
    drawSettings();
    tell(t(panel ? "Editing the panel of “{0}”." : "Editing the stage of “{0}”.", screenName(sid)));
    focusSettings();
  }

  /** Back from a screen to the page, its group chosen. */
  function leaveScreen() {
    const gid = S.screen && S.screen.group;
    S.screen = null;
    chosen = groupOf(gid) ? gid : null;
    page.render();
    drawSettings();
    tell(`Editing the page “${D.stripTags((raw().pages[S.page] || {}).label || "") || S.page}”.`);
    if (chosen) requestAnimationFrame(() => $(`xbScreenEdit-${chosen}`)?.focus());
  }

  /** A new screen at the end of a group: an empty stage, and an empty panel on the left over it (step 72). Its id. */
  function addScreen(g) {
    raw().screens = isObject(raw().screens) ? raw().screens : {};
    const id = X.nextId(raw().screens, "screen");
    const stage = newLayout();
    const panel = X.nextId(raw().layouts, "layout");
    raw().layouts[panel] = { type: "COLUMN", content: {}, order: [] };
    const blank = { color: "", fillType: "fill", image: { url: "" } };
    raw().screens[id] = { id, label: `${authored("Screen")} ${(Array.isArray(g.screens) ? g.screens.length : 0) + 1}`,
      main: { layout: { LARGE: stage }, background: { ...blank } },
      panel: { side: "left", size: "30%", offset: "0px", overlay: true, layout: { LARGE: panel }, padding: { number: [20, 20, 20, 20], unit: "px" }, background: { ...blank, color: "#ffffff" } } };
    g.screens = Array.isArray(g.screens) ? [...g.screens, id] : [id];
    return id;
  }

  /**
   * A screen group's settings (ADR-361 §5.35 step 71): its name; how its stage changes, where a panel changes it, how
   * a panel arrives, the space between panels and whether each is a screen tall; and each screen's name, its panel's
   * side, width and whether it lies over the stage, its place in the group and its removal.
   */
  function screenGroupSettings(gid, g) {
    const look = X.screenGroupLook(g);
    const share = look.space.share !== undefined ? Math.round(look.space.share * 100) : "";
    let body = `<h2>${h(t("Settings"))}</h2><p class="xbKind">${h(t("Screen group"))}</p>`
      + field("xbSgLabel", "Name", `<input id="xbSgLabel" type="text" value="${h(look.label)}" translate="no">`)
      + field("xbSgMain", "How the stage changes", `<select id="xbSgMain">${options([["FADE", t("It fades into the next")], ["COVER", t("The next slides over it")], ["PUSH", t("The next pushes it away")]], look.main.toUpperCase())}</select>`)
      + field("xbSgTrigger", "Where a panel changes the stage", `<select id="xbSgTrigger">${options([["TOP", t("At the top of the screen")], ["UPPER", t("A quarter of the way down")], ["LOWER", t("Three quarters of the way down")], ["BOTTOM", t("At the bottom of the screen")]], g.triggerType in { TOP: 1, UPPER: 1, LOWER: 1, BOTTOM: 1 } ? g.triggerType : "LOWER")}</select>`)
      + field("xbSgPanel", "How a panel arrives", `<select id="xbSgPanel">${options([["PUSH", t("It scrolls in")], ["FADE", t("It fades in")]], look.panel.toUpperCase())}</select>`)
      + field("xbSgSpace", "Space between panels, in percent of the screen's height", `<input id="xbSgSpace" type="number" min="0" max="100" step="5" value="${h(share)}" placeholder="${look.space.px !== undefined ? h(String(look.space.px) + " px") : ""}">`)
      + `<label class="xbCheck"><input id="xbSgStretch" type="checkbox"${look.stretch ? " checked" : ""}> ${h(t("Each panel at least a screen tall"))}</label>`;
    const ids = look.screens.filter(screenOf);
    body += `<h3>${h(t("Screens"))}</h3>`;
    ids.forEach((sid, i) => {
      const s = screenOf(sid), p = X.screenPanel(s);
      const name = D.stripTags(s.label || "") || sid;
      const pct = p && /%$/.test(p.size) ? Math.round(parseFloat(p.size)) : "";
      body += `<fieldset class="xbGroupBox" data-screen="${h(sid)}"><legend>${h(t("Screen {0}: {1}", i + 1, name))}</legend>`
        + field(`xbSc${i}Label`, "Name", `<input id="xbSc${i}Label" type="text" value="${h(s.label || "")}" translate="no">`)
        + (p ? field(`xbSc${i}Side`, "Its panel", `<select id="xbSc${i}Side">${options([["left", t("On the left")], ["center", t("In the middle")], ["right", t("On the right")]], p.side)}</select>`)
            + field(`xbSc${i}Size`, "Panel width, in percent", `<input id="xbSc${i}Size" type="number" min="10" max="100" step="5" value="${h(pct)}" placeholder="${pct === "" ? h(p.size) : ""}">`)
            + `<label class="xbCheck"><input id="xbSc${i}Over" type="checkbox"${p.overlay ? " checked" : ""}> ${h(t("The panel lies over the stage"))}</label>`
          : `<p class="xbHint">${h(t("This screen has no panel: its stage is shown on its own for a screen of scrolling."))}</p>`)
        + `<div class="xbActions"><button type="button" id="xbSc${i}Main">${h(t("Edit its stage"))}</button>${p ? `<button type="button" id="xbSc${i}Panel">${h(t("Edit its panel"))}</button>` : ""}</div>`
        + `<div class="xbActions"><button type="button" id="xbSc${i}Up"${i === 0 ? " disabled" : ""}>${h(t("Move earlier"))}</button>`
        + `<button type="button" id="xbSc${i}Down"${i === ids.length - 1 ? " disabled" : ""}>${h(t("Move later"))}</button>`
        + `<button type="button" id="xbSc${i}Del" class="danger"${ids.length < 2 ? " disabled" : ""}>${h(t("Remove this screen"))}</button></div>`
        + (ids.length < 2 && i === 0 ? `<p class="xbHint">${h(t("A screen group keeps at least one screen."))}</p>` : "")
        + `</fieldset>`;
    });
    body += `<div class="xbActions"><button type="button" id="xbSgAdd">${h(t("Add a screen"))}</button></div>`;
    return body;
  }

  function wireScreenGroup(gid, g) {
    $("xbSgAdd")?.addEventListener("click", () => {
      snapshot();
      const sid = addScreen(g);
      changed(t("The screen “{0}” was added at the end. Add widgets to its stage and its panel. Not saved yet.", screenName(sid)), false);
      editScreen(gid, sid, "main");
    });
    let snapped = false;
    const before = () => { if (!snapped) { snapshot(); snapped = true; } };
    $("xbSettings").onfocusin = () => { snapped = false; };
    const on = (id, fn, again = false) => {
      const el = $(id);
      if (el) el.addEventListener("change", () => {
        before();
        const said = fn(el);
        changed(said === false ? "" : said || "");
        if (again) { drawSettings(); $(id)?.focus(); }
      });
    };
    const name = () => D.stripTags(g.label || "") || t("Screen group");
    on("xbSgLabel", el => { g.label = el.value.trim() || g.id || gid; return t("The screen group is called “{0}”. Not saved yet.", name()); });
    on("xbSgMain", el => { g.transitionType = el.value; return "How the stage changes was set. Not saved yet."; });
    on("xbSgTrigger", el => { g.triggerType = el.value; return "Where a panel changes the stage was set. Not saved yet."; });
    on("xbSgPanel", el => { g.panelTransitionType = el.value; return "How a panel arrives was set. Not saved yet."; });
    on("xbSgStretch", el => { g.stretchPanel = el.checked; return el.checked ? "Each panel is at least a screen tall. Not saved yet." : "Each panel is as tall as what is in it. Not saved yet."; });
    on("xbSgSpace", el => {
      const n = Number(el.value);
      if (el.value === "" || !Number.isFinite(n) || n < 0 || n > 100) {
        const look = X.screenGroupLook(g);
        el.value = look.space.share !== undefined ? String(Math.round(look.space.share * 100)) : "";
        tell(t("Between {0} and {1}. {2} was kept.", el.min, el.max, el.value || g.verticalSpace || "0"), true);
        return false;
      }
      g.verticalSpace = `${Math.round(n)}%`;
      return t("Panels are {0}% of the screen's height apart. Not saved yet.", Math.round(n));
    });
    const ids = X.screenGroupLook(g).screens.filter(screenOf);
    ids.forEach((sid, i) => {
      const s = screenOf(sid);
      on(`xbSc${i}Label`, el => { s.label = el.value.trim() || sid; return t("The screen is called “{0}”. Not saved yet.", s.label); }, true);
      on(`xbSc${i}Side`, el => { s.panel.side = el.value; return "The panel's side was set. Not saved yet."; });
      on(`xbSc${i}Over`, el => { s.panel.overlay = el.checked; return el.checked ? "The panel lies over the stage. Not saved yet." : "The panel is beside the stage. Not saved yet."; });
      on(`xbSc${i}Size`, el => {
        const n = Number(el.value);
        if (el.value === "" || !Number.isFinite(n) || n < 10 || n > 100) {
          const p = X.screenPanel(s);
          el.value = p && /%$/.test(p.size) ? String(Math.round(parseFloat(p.size))) : "";
          tell(t("Between {0} and {1}. {2} was kept.", el.min, el.max, el.value || (p ? p.size : "")), true);
          return false;
        }
        s.panel.size = `${Math.round(n)}%`;
        return t("The panel is {0}% wide. Not saved yet.", Math.round(n));
      });
      const move = (by, focusId) => {
        snapshot();
        const list = g.screens;
        const a = list.indexOf(sid), b = list.indexOf(ids[i + by]);
        if (a < 0 || b < 0) return;
        [list[a], list[b]] = [list[b], list[a]];
        changed(t("“{0}” is screen {1} of {2}. Not saved yet.", D.stripTags(s.label || "") || sid, i + by + 1, ids.length));
        drawSettings();
        const k = i + by;
        const target = $(`xbSc${k}${focusId}`);
        (target && !target.disabled ? target : $(`xbSc${k}${focusId === "Up" ? "Down" : "Up"}`))?.focus();
      };
      $(`xbSc${i}Main`)?.addEventListener("click", () => editScreen(gid, sid, "main"));
      $(`xbSc${i}Panel`)?.addEventListener("click", () => editScreen(gid, sid, "panel"));
      $(`xbSc${i}Up`)?.addEventListener("click", () => move(-1, "Up"));
      $(`xbSc${i}Down`)?.addEventListener("click", () => move(1, "Down"));
      $(`xbSc${i}Del`)?.addEventListener("click", () => {
        if (ids.length < 2) return;
        const label = D.stripTags(s.label || "") || sid;
        snapshot();
        g.screens = g.screens.filter(x => x !== sid);
        const used = new Set(Object.values(raw().screenGroups).flatMap(x => (Array.isArray(x.screens) ? x.screens : [])));
        if (!used.has(sid)) {
          for (const part of [s.main, s.panel]) for (const lid of Object.values(isObject(part) && isObject(part.layout) ? part.layout : {})) if (typeof lid === "string") dropLayout(lid);
          delete raw().screens[sid];
        }
        changed(t("The screen “{0}” was removed. Undo brings it back. Not saved yet.", label));
        drawSettings();
        ($(`xbSc${Math.min(i, ids.length - 2)}Del`) || $("xbSgLabel"))?.focus();
      });
    });
  }

  /** A section's settings: its name and place, its views — each opened to edit it — and how a reader changes them. */
  function sectionSettings(s) {
    const at = placeOf(s.id);
    const views = Array.isArray(s.views) ? s.views.filter(v => isObject(raw().views) && isObject(raw().views[v])) : [];
    const arrows = isObject(s.arrowsNav) && s.arrowsNav.visible === true, dots = isObject(s.dotsNav) && s.dotsNav.visible === true;
    return `<h2>${h(t("Settings"))}</h2><p class="xbKind">${h(t("Section"))}</p>`
      + field("xbSetLabel", "Name", `<input id="xbSetLabel" type="text" value="${h(labelOf(s))}" translate="no">`)
      + placeFields(at) + arrangeFields(at)
      + `<h3 id="xbViewsHead">${h(t("Views"))}</h3><p class="xbHint" id="xbViewsHint">${h(t("Choose a view to edit what is in it."))}</p>`
      + `<ul class="xbTargets" aria-labelledby="xbViewsHead" aria-describedby="xbViewsHint">${views.map(v => `<li><button type="button" data-edit-view="${h(v)}" translate="no">${h(viewLabel(s.id, v))}</button></li>`).join("")}</ul>`
      + `<button type="button" id="xbAddView" class="xbAddTarget">${h(t("Add a view"))}</button>`
      + `<fieldset class="xbWhen"><legend>${h(t("The reader changes the view with"))}</legend>`
      + `<label class="xbCheck"><input id="xbSetArrows" type="checkbox"${arrows ? " checked" : ""}> ${h(t("Arrows at its sides"))}</label>`
      + `<label class="xbCheck"><input id="xbSetDots" type="checkbox"${dots ? " checked" : ""}> ${h(t("Dots along its bottom"))}</label>`
      + `<p class="xbHint">${h(t("A Navigator widget, or a button that opens a view, changes it too."))}</p></fieldset>`
      + sectionMoveSettings(s, views)
      + `<div class="xbActions">${bandBack()}${isFixed(at) ? `<button type="button" id="xbFront">${h(t("Bring to front"))}</button><button type="button" id="xbBack2">${h(t("Send to back"))}</button>` : ""}${removeButtons(chosen)}</div>`;
  }

  /**
   * The view a section opens on, how it goes from view to view, and whether it plays them by itself (ADR-361 §5.35
   * step 43). A section that plays by itself always has a pause on the reader's page.
   */
  function sectionMoveSettings(s, views) {
    const first = X.sectionStart(X.read(raw()), s.id) || "";
    const tr = X.sectionTransition(s);
    const type = tr ? tr.type : "NONE";
    const plays = s.autoPlay === true;
    const secs = Number.isFinite(Number(s.interval)) && Number(s.interval) >= 1 ? Math.round(Number(s.interval)) : 5;
    return (views.length > 1 ? field("xbSetFirst", "Opens on", `<select id="xbSetFirst" translate="no">${views.map(v => `<option value="${h(v)}"${v === first ? " selected" : ""}>${h(viewLabel(s.id, v))}</option>`).join("")}</select>`, "The view shown when the page opens.") : "")
      + field("xbSetMove", "From view to view", `<select id="xbSetMove">${options([["NONE", t("At once")], ["FADE", t("Fades")], ["PUSH", t("Slides, pushing the other out")], ["COVER", t("Slides over the other")], ["CUBE", t("Turns, as a cube")], ["BOX", t("Shrinks and grows")]], type)}</select>`, "A reader who asks for less motion sees it at once.")
      + (["PUSH", "COVER", "CUBE"].includes(type) ? field("xbSetMoveWay", "Moving", `<select id="xbSetMoveWay">${options([["H", t("Across")], ["V", t("Up and down")]], tr.down ? "V" : "H")}</select>`) : "")
      + `<label class="xbCheck"><input id="xbSetPlay" type="checkbox"${plays ? " checked" : ""}${views.length < 2 ? [" disabled", ' aria-describedby="xbSetPlayWhy"'].join("") : ""}> ${h(t("Plays its views by itself"))}</label>`
      + (views.length < 2 ? `<p class="xbHint" id="xbSetPlayWhy">${h(t("A section with one view has nothing to play."))}</p>` : "")
      + (plays && views.length > 1 ? field("xbSetEvery", "Seconds on each view", `<input id="xbSetEvery" type="number" min="1" max="3600" step="1" value="${h(String(secs))}">`, "The reader's page has a button that pauses it, and it waits while the reader is in it.")
        + (secs < 5 ? `<p class="xbHint">${h(t("Under 5 seconds, a view moves on before most readers have read it."))}</p>` : "")
        + `<p class="xbHint">${h(t("A reader who asks for less motion finds it paused, with the button there to play it."))}</p>`
        + `<label class="xbCheck"><input id="xbSetLoop" type="checkbox"${s.loop === true ? " checked" : ""}> ${h(t("Starts again after the last view"))}</label>` : "");
  }

  function wireSection(s) {
    let snapped = false;
    const before = () => { if (!snapped) { snapshot(); snapped = true; } };
    $("xbSettings").onfocusin = () => { snapped = false; };
    const on = (id, fn) => { const el = $(id); if (el) el.addEventListener("change", () => { before(); const said = fn(el); changed(said === false ? "" : said || ""); }); };
    on("xbSetLabel", el => { s.label = el.value.trim() || s.id; });
    on("xbSetArrows", el => { s.arrowsNav = { ...(isObject(s.arrowsNav) ? s.arrowsNav : { size: 32, offset: 10 }), visible: el.checked };
      return el.checked ? "Readers can change the view with arrows. Not saved yet." : "The arrows were taken away. Not saved yet."; });
    on("xbSetDots", el => { s.dotsNav = { ...(isObject(s.dotsNav) ? s.dotsNav : { size: 10, offset: 8 }), visible: el.checked };
      return el.checked ? "Readers can change the view with dots. Not saved yet." : "The dots were taken away. Not saved yet."; });
    on("xbSetFirst", el => { s.defaultView = el.value; return t("“{0}” opens on “{1}”. Not saved yet.", labelOf(s), viewLabel(s.id, el.value)); });
    on("xbSetMoveWay", el => { s.transition = { ...(isObject(s.transition) ? s.transition : {}), direction: el.value };
      return el.value === "V" ? "The views move up and down. Not saved yet." : "The views move across. Not saved yet."; });
    on("xbSetLoop", el => { s.loop = el.checked; return el.checked ? "It starts again after the last view. Not saved yet." : "It stops at the last view. Not saved yet."; });
    on("xbSetEvery", el => {
      const n = Number(el.value);
      if (el.value === "" || !Number.isFinite(n) || n < 1 || n > 3600) {
        el.value = String(Number(s.interval) >= 1 ? Math.round(Number(s.interval)) : 5);
        tell(t("Between {0} and {1}. {2} was kept.", el.min, el.max, el.value), true);
        return false;
      }
      const was = Number(s.interval) >= 1 ? Number(s.interval) : 5;
      s.interval = Math.round(n);
      // Crossing five seconds shows or takes away the hint about it.
      if ((was < 5) !== (s.interval < 5)) requestAnimationFrame(() => { drawSettings(); $("xbSetEvery")?.focus(); });
      return t("Each view is shown for {0} seconds. Not saved yet.", s.interval);
    });
    // Choices that change which settings there are draw them again, the focus kept on the choice.
    for (const [id, fn] of [["xbSetMove", el => { s.transition = el.value === "NONE" ? { type: "None" } : { type: el.value, direction: (s.transition && s.transition.direction) || "H" };
                              return el.value === "NONE" ? "The views change at once. Not saved yet." : "How the views change was set. Not saved yet."; }],
                            ["xbSetPlay", el => { s.autoPlay = el.checked; if (el.checked && !(Number(s.interval) >= 1)) s.interval = 5;
                              return el.checked ? "The section plays its views by itself. Not saved yet." : "The section no longer plays by itself. Not saved yet."; }]]) {
      $(id)?.addEventListener("change", e => { before(); changed(fn(e.target) || ""); drawSettings(); $(id)?.focus(); });
    }
    for (const b of $("xbSettings").querySelectorAll("[data-edit-view]")) b.addEventListener("click", () => editView(s.id, b.dataset.editView));
    $("xbAddView").addEventListener("click", () => {
      snapshot();
      const vid = X.addView(raw(), s.id, `${authored("View")} ${s.views.length + 1}`);
      for (const w of widgetsOfKind("common/navigator")) {
        const d = w.config && w.config.data;
        if (isObject(d) && d.section === s.id && d.type === "AUTO" && Array.isArray(d.views)) d.views.push(vid);
      }
      changed("", false);
      editView(s.id, vid);
      tell(`The view “${viewLabel(s.id, vid)}” was added to “${labelOf(s)}”. Not saved yet.`);
    });
    wireCommon(s.id, before);
  }

  // ------------------------------------------------------------------------------------------- data choices

  async function fillWebMaps(w) {
    const select = $("xbSetMap");
    try {
      // Web scenes too (step 83): Portal's Map widget shows either, and the experience draws a scene in 3D.
      const found = await page.api("/sharing/rest/search", { f: "json", q: ["Web Map", "Web Scene"].map(type => `type:"${type}"`).join(" OR "), num: 100, sortField: "title", sortOrder: "asc" });
      const model = X.read(raw());
      const now = X.webMapOf(model, w) || X.webSceneOf(model, w) || "";
      const of = type => (found.results || []).filter(r => r.type === type).map(r => [r.id, r.title || r.id]);
      const maps = of("Web Map"), scenes = of("Web Scene");
      if ($("xbSetMap") !== select) return;
      select.innerHTML = `<option value="">${h(t("Choose a web map or scene"))}</option>`
        + (maps.length ? `<optgroup label="${h(t("Web maps"))}">${options(maps, now)}</optgroup>` : "")
        + (scenes.length ? `<optgroup label="${h(t("Web scenes"))}">${scenes.map(([v, l]) => `<option value="${h(v)}" data-scene${v === now ? " selected" : ""}>${h(l)}</option>`).join("")}</optgroup>` : "");
      if (!maps.length && !scenes.length) select.innerHTML = `<option value="">${h(t("No web map is shared with you"))}</option>`;
      const second = $("xbSetMap2");
      if (second) {
        const srcs = X.mapSources(model, w);
        const two = (srcs.find(x => x.itemId !== now) || {}).itemId || "";
        second.innerHTML = `<option value="">${h(t("None"))}</option>`
          + (maps.length ? `<optgroup label="${h(t("Web maps"))}">${options(maps.filter(([v]) => v !== now), two)}</optgroup>` : "")
          + (scenes.length ? `<optgroup label="${h(t("Web scenes"))}">${scenes.filter(([v]) => v !== now).map(([v, l]) => `<option value="${h(v)}" data-scene${v === two ? " selected" : ""}>${h(l)}</option>`).join("")}</optgroup>` : "");
        second.disabled = !now;
      }
    } catch (e) {
      select.innerHTML = `<option value="">${h(t("The web maps could not be listed: {0}", e.message))}</option>`;
    }
  }

  /** A map shows a web map through a data source of the experience, one per web map (format §5.2). */
  function setWebMap(w, itemId, title, scene = false) {
    if (!itemId) { w.useDataSources = []; delete w.config.initialMapDataSourceID; return; }
    raw().dataSources = isObject(raw().dataSources) ? raw().dataSources : {};
    const type = scene ? "WEB_SCENE" : "WEB_MAP";
    let ds = Object.values(raw().dataSources).find(d => d && d.type === type && d.itemId === itemId);
    if (!ds) {
      const id = X.nextId(raw().dataSources, "dataSource");
      ds = raw().dataSources[id] = { id, type, sourceLabel: title, itemId, portalUrl: location.origin };
    }
    // A second map kept, unless it is the one now chosen first.
    const kept = (Array.isArray(w.useDataSources) ? w.useDataSources : []).filter(u => u && u.dataSourceId !== ds.id && u.dataSourceId !== w.config.initialMapDataSourceID).slice(0, 1);
    w.useDataSources = [{ dataSourceId: ds.id, mainDataSourceId: ds.id }, ...kept];
    w.config.initialMapDataSourceID = ds.id;
  }

  /** The second map or scene of a map widget (step 88): added after the first, or taken away. */
  /** The Map widget's tools beyond zoom, as Portal's settings list them (`toolConfig`, step 91). */
  const MAP_TOOLS = [["canHome", "Home"], ["canNavigation", "Pan and rotate (3D)"], ["canLocate", "My location"], ["canCompass", "Compass"],
    ["canSearch", "Search"], ["canLayers", "Layers"], ["canBaseMap", "Basemap"], ["canMeasure", "Measure"], ["canFullScreen", "Full screen"],
    ["canScaleBar", "Scale bar"], ["canSelect", "Select"], ["canExtentNavigate", "Previous and next view"], ["canOverviewMap", "Overview map"]];

  function setSecondMap(w, itemId, title, scene = false) {
    const first = (Array.isArray(w.useDataSources) ? w.useDataSources : []).find(u => u && u.dataSourceId === w.config.initialMapDataSourceID) || (w.useDataSources || [])[0];
    if (!first) return;
    if (!itemId) { w.useDataSources = [first]; return; }
    const type = scene ? "WEB_SCENE" : "WEB_MAP";
    let ds = Object.values(raw().dataSources || {}).find(d => d && d.type === type && d.itemId === itemId);
    if (!ds) {
      const id = X.nextId(raw().dataSources, "dataSource");
      ds = raw().dataSources[id] = { id, type, sourceLabel: title, itemId, portalUrl: location.origin };
    }
    w.useDataSources = [first, { dataSourceId: ds.id, mainDataSourceId: ds.id }];
  }

  const webmapCache = new Map();
  const webmapData = itemId => {
    if (!webmapCache.has(itemId)) webmapCache.set(itemId, page.api(`/sharing/rest/content/items/${encodeURIComponent(itemId)}/data`, { f: "json" }).catch(() => null));
    return webmapCache.get(itemId);
  };
  // A web map's title, where its data source was written without one (ux round 91, A13: a raw id was the label).
  const webmapTitles = new Map();
  const webmapTitle = itemId => {
    if (!webmapTitles.has(itemId)) webmapTitles.set(itemId, page.api(`/sharing/rest/content/items/${encodeURIComponent(itemId)}`, { f: "json" }).then(r => (r && r.title) || "").catch(() => ""));
    return webmapTitles.get(itemId);
  };
  const layerInfoCache = new Map();
  const layerInfo = url => {
    if (!layerInfoCache.has(url)) layerInfoCache.set(url, page.api(url, { f: "json" }).catch(() => null));
    return layerInfoCache.get(url);
  };

  /**
   * Every layer of every web map the experience's maps show, as `{ dsId, layerId, label, url }`; with `tables`, the web
   * maps' tables too, keyed the same way (a Survey123 widget's records may be in one: UX review 48).
   */
  async function layerChoices(options = {}) {
    const out = [];
    for (const ds of Object.values(raw().dataSources || {})) {
      if (!ds || ds.type !== "WEB_MAP" || !ds.itemId) continue;
      const wm = await webmapData(ds.itemId);
      const mapName = ds.sourceLabel || (await webmapTitle(ds.itemId)) || ds.itemId;
      const walk = (layers, prefix) => {
        for (const l of layers || []) {
          if (!l || typeof l !== "object") continue;
          if (Array.isArray(l.layers) && !l.url) { walk(l.layers, `${prefix}${l.title || l.id} › `); continue; }
          if (l.url && l.id) out.push({ dsId: ds.id, layerId: String(l.id), label: `${mapName} › ${prefix}${l.title || l.id}`, url: /\/\d+\/?$/.test(l.url) ? l.url.replace(/\/$/, "") : `${l.url.replace(/\/$/, "")}/${l.layerId ?? 0}` });
        }
      };
      walk(wm && wm.operationalLayers, "");
      if (options.tables) walk(wm && Array.isArray(wm.tables) ? wm.tables : [], "");
    }
    return out;
  }

  const useOf = (dsId, layerId) => ({ dataSourceId: `${dsId}-${layerId}`, mainDataSourceId: `${dsId}-${layerId}`, rootDataSourceId: dsId });

  /**
   * Near Me's analyses: a row for each, with what it answers and a way to take it out, and a layer of the map to add
   * one for. A layer may be searched twice — every feature within the distance, and the nearest — so a row is an
   * analysis, not a layer, and changing one leaves the others as they were.
   */
  /**
   * An Analysis's tools (ADR-361 §5.35 step 5): each one it lists, with the name readers see, whether a layer it makes goes
   * on the map, and Remove; and the tools of this server's toolboxes to add. A tool is kept as Experience Builder
   * keeps it, with a copy of its task's description (format §5.32).
   */
  /** The layers a Search may look in: one box a layer of the experience's web maps, searched by its display field. */
  async function fillSearchLayers(w, boxId = "xbSetSrLayers") {
    const box = $(boxId);
    if (!box) return;
    const choices = await layerChoices();
    if ($(boxId) !== box) return;
    // A Search keeps its sources in `datasourceConfig`; a Directions in `searchConfig.dataConfig` (format §5.22).
    const dirs = boxId === "xbSetDirLayers";
    const keep = next => {
      if (dirs) { w.config.searchConfig = { ...(isObject(w.config.searchConfig) ? w.config.searchConfig : {}), dataConfig: next }; return; }
      w.config.datasourceConfig = next;
      w.config.sourceType = FORMAT.customSources;
    };
    // A MapCentric Search lists the sources set for its map until it is changed (X.searchConfigList).
    const list = () => (dirs ? (isObject(w.config.searchConfig) && Array.isArray(w.config.searchConfig.dataConfig) ? w.config.searchConfig.dataConfig : [])
      : X.searchConfigList(w).map(d => (w.config.sourceType === FORMAT.mapCentric ? JSON.parse(JSON.stringify(d)) : d))).filter(isObject);
    const isOn = x => list().some(d => d.searchServiceType === FORMAT.featureService && d.useDataSource && d.useDataSource.dataSourceId === `${x.dsId}-${x.layerId}`);
    box.innerHTML = choices.length
      ? choices.map((x, i) => `<label class="xbCheck"><input type="checkbox" data-sr-layer="${i}"${isOn(x) ? " checked" : ""}> <bdi translate="no">${h(x.label)}</bdi></label>`).join("")
      : `<p class="xbHint">${h(t("Add a map and choose its web map first"))}</p>`;
    box.addEventListener("change", async e => {
      const el = e.target.closest("[data-sr-layer]");
      if (!el) return;
      const x = choices[Number(el.dataset.srLayer)];
      const id = `${x.dsId}-${x.layerId}`;
      snapshot();
      let next = list().filter(d => !(d.useDataSource && d.useDataSource.dataSourceId === id));
      if (el.checked) {
        const info = await layerInfo(x.url);
        const fields = ((info && info.fields) || []).filter(f => f && f.type === "esriFieldTypeString");
        const by = fields.find(f => f.name === (info && info.displayField)) || fields[0];
        if (!by) { el.checked = false; tell(t("{0} has no text field to search in.", x.label.split(" › ").pop())); return; }
        const f = { jimuName: by.name, name: by.name, type: "STRING", esriType: "esriFieldTypeString", alias: by.alias || by.name };
        next = [...next, { configId: `config_${Date.now().toString(36)}`, label: x.label.split(" › ").pop(), hint: "", searchServiceType: FORMAT.featureService,
          useDataSource: useOf(x.dsId, x.layerId), searchFields: [f], displayFields: [f], searchExact: false }];
      }
      keep(next);
      changed("");
    });
  }

  async function fillAnalysisTools(w) {
    const box = $("xbSetAnTools");
    if (!box) return;
    let offer = [], unread = "";
    const offeredAs = new Map();   // a task's address -> its toolbox's title and the tool's, as Add a tool says them
    try {
      const answer = await page.api("/content/toolboxes", { f: "json" });
      offer = ((answer && answer.toolboxes) || []).flatMap(tb => (tb.tools || []).map(tl => ({
        url: `${tb.url}/${encodeURIComponent(tl.name)}`, label: `${tb.title || tb.name} › ${tl.label || tl.name}` })));
      for (const o of offer) offeredAs.set(o.url, o.label);
    } catch (e) { unread = e.message || String(e); }
    if ($("xbSetAnTools") !== box) return;
    const list = () => (w.config.toolList = (Array.isArray(w.config.toolList) ? w.config.toolList : []).filter(isObject));
    const cfgOf = i => { const e = list()[i]; e.config = isObject(e.config) ? e.config : {}; return e.config; };
    // The task as its server names it — service › task — which stays when the author renames the tool.
    const taskOf = x => {
      if (offeredAs.has(x.url)) return offeredAs.get(x.url);
      try {
        const parts = new URL(x.url, location.href).pathname.split("/").filter(Boolean).map(decodeURIComponent);
        const at = parts.indexOf("GPServer");
        return at > 0 ? `${parts[at - 1]} › ${parts.slice(at + 1).join("/") || x.name}` : x.name;
      } catch { return x.name || x.label; }
    };
    const render = focus => {
      const tools = X.analysisTools(w, location.origin);
      const have = new Set(tools.map(x => x.url));
      const free = offer.filter(o => !have.has(o.url));
      box.innerHTML = `<legend>${h(t("Tools"))}</legend>`
        + (tools.length ? `<ul class="xbAnRows">${tools.map((x, i) => {
          const where = !x.custom ? t("ArcGIS's own tool: readers cannot run it here.") : !x.here ? t("On another server: readers cannot run it here.") : "";
          const outs = x.outputs.filter(o => o.type === "GPFeatureRecordSetLayer");
          return `<li><fieldset class="xbAnRow"><legend translate="no" dir="auto">${h(taskOf(x))}</legend><div class="xbField"><label for="xbAnName${i}">${h(t("Name shown to readers"))}</label><input type="text" id="xbAnName${i}" data-an-name="${i}" dir="auto" maxlength="120" value="${h(x.label)}"${where ? ` aria-describedby="xbAnWhere${i}"` : ""}>
              ${where ? `<p class="xbHint" id="xbAnWhere${i}">${h(where)}</p>` : ""}</div>
            ${outs.map(o => `<label class="xbCheck"><input type="checkbox" data-an-out="${i}" data-out="${h(o.name)}"${o.toMap ? " checked" : ""}> ${h(t("Put the new layer on the map:"))} <span translate="no" dir="auto">${h(o.label)}</span></label>`).join("")}
            <button type="button" class="xbNmRemove" data-an-remove="${i}" aria-label="${h(t("Remove {0}", x.label))}">${h(t("Remove"))}</button></fieldset></li>`;
        }).join("")}</ul>` : `<p class="xbHint">${h(t("No tool is chosen yet."))}</p>`)
        + (unread ? `<p class="xbHint xbFieldError">${h(t("This server's tools could not be read: {0}", unread))}</p>`
          : free.length ? `<div class="xbField"><label for="xbAnAdd">${h(t("Add a tool"))}</label><select id="xbAnAdd">${free.map(o => `<option value="${h(o.url)}" translate="no">${h(o.label)}</option>`).join("")}</select>
              <button type="button" id="xbAnAddGo" class="xbNmAddGo">${h(t("Add"))}</button></div>`
          : `<p class="xbHint">${h(t(offer.length ? "Every tool of this server is chosen." : "This server has no tool you can run. A Python toolbox published in Content gives one for each of its tools."))}</p>`);
      for (const el of box.querySelectorAll("[data-an-name]")) el.addEventListener("change", () => {
        snapshot();
        const c = cfgOf(Number(el.dataset.anName));
        const tool = X.analysisTools(w, location.origin)[Number(el.dataset.anName)];
        c.option = { ...(isObject(c.option) ? c.option : {}), toolDisplayName: el.value.trim() || (isObject(c.toolInfo) && c.toolInfo.displayName) || tool.name };
        el.value = c.option.toolDisplayName;
        changed("");
      });
      for (const el of box.querySelectorAll("[data-an-out]")) el.addEventListener("change", () => {
        snapshot();
        const c = cfgOf(Number(el.dataset.anOut));
        c.output = isObject(c.output) ? c.output : {};
        c.output.addResultLayersToMapAuto = { ...(isObject(c.output.addResultLayersToMapAuto) ? c.output.addResultLayersToMapAuto : {}), [el.dataset.out]: el.checked };
        changed("");
      });
      for (const b of box.querySelectorAll("[data-an-remove]")) b.addEventListener("click", () => {
        snapshot();
        const rows = list(), i = Number(b.dataset.anRemove);
        const gone = X.analysisTools(w, location.origin)[i];
        rows.splice(i, 1);
        changed(`“${gone ? gone.label : ""}” removed from the tools. Not saved yet.`);
        render(rows.length ? `[data-an-name="${Math.min(i, rows.length - 1)}"]` : "#xbAnAdd");
      });
      $("xbAnAddGo")?.addEventListener("click", async () => {
        const pick = offer.find(o => o.url === $("xbAnAdd").value);
        if (!pick) return;
        let info;
        try { info = await page.api(pick.url, { f: "json" }); }
        catch (e) { tell(t("“{0}” could not be read: {1}", pick.label, e.message || String(e))); return; }
        if ($("xbSetAnTools") !== box) return;
        snapshot();
        const id = typeof crypto !== "undefined" && crypto.randomUUID ? crypto.randomUUID() : `tool-${Date.now()}`;
        list().push(X.analysisEntry(pick.url, info, id));
        changed(`“${(info && info.displayName) || pick.label}” added to the tools. Not saved yet.`);
        render(`[data-an-name="${list().length - 1}"]`);
      });
      if (focus) box.querySelector(focus)?.focus();
    };
    render();
  }

  async function fillNearLayers(w, nearOf) {
    const box = $("xbSetNmLayers");
    if (!box) return;
    const mapId = (w.useMapWidgetIds || [])[0];
    const ds = (((raw().widgets[mapId] || {}).useDataSources || [])[0] || {}).dataSourceId;
    if (!ds) return;
    const choices = (await layerChoices()).filter(x => x.dsId === ds);
    if ($("xbSetNmLayers") !== box) return;
    const list = () => { const n = nearOf(); return n ? n.ci.analysisSettings.layersInfo = (n.ci.analysisSettings.layersInfo || []).filter(l => isObject(l) && isObject(l.useDataSource)) : []; };
    const kinds = [["proximity", t("Every feature within the distance")], ["closest", t("Only the nearest feature")], ["summary", t("A summary of what is found")]];
    // A summary's statistics (step 22): a total or a count of one field, as all 36 of the survey's are (INFERRED (nnnn)).
    const stats = [["SUM", t("Total of")], ["COUNT", t("Count of")]];
    const fieldsByUse = new Map();
    const urlOf = use => (choices.find(x => `${x.dsId}-${x.layerId}` === (use && use.dataSourceId)) || {}).url;
    const loadFields = async l => {
      const key = l.useDataSource.dataSourceId;
      if (fieldsByUse.has(key) || !urlOf(l.useDataSource)) return;
      try { fieldsByUse.set(key, ((await page.api(urlOf(l.useDataSource), { f: "json" })) || {}).fields || []); }
      catch { fieldsByUse.set(key, []); }
    };
    const summaryOf = l => (isObject(l.analysisInfo) && Array.isArray(l.analysisInfo.summaryFields) ? l.analysisInfo.summaryFields : []);
    const summaryRows = (l, i) => {
      const list = summaryOf(l);
      const read = X.nearSummaryFields(list);
      const fields = fieldsByUse.get(l.useDataSource.dataSourceId) || [];
      const numeric = f => /Integer|Double|Single|SmallInteger|BigInteger/.test(String(f.type || ""));
      const first = fields.some(numeric) ? "SUM" : "COUNT";
      const pick = first === "SUM" ? (fields.find(numeric) || {}).name : (fields[0] || {}).name;
      return `<div class="xbNmSum" role="group" aria-labelledby="xbNmName${i} xbNmSumHead${i}"><p class="xbHint" id="xbNmSumHead${i}">${h(t("The summary shows:"))}</p>`
        + (list.length ? `<ul>${list.map((sf, k) => {
          const shown = read.find(x => x.label === (sf.fieldLabel || "").trim()) || null;
          const name = (isObject(sf) && sf.fieldLabel) || (shown && shown.label) || "";
          return `<li><span id="xbNmSum${i}-${k}" translate="no" dir="auto">${h(name)}</span>`
            + `<button type="button" data-nm-sum-remove="${i}-${k}" aria-describedby="xbNmSum${i}-${k}">${h(t("Remove"))}</button></li>`;
        }).join("")}</ul>` : `<p class="xbHint">${h(t("Nothing yet: it shows how many features are found."))}</p>`)
        + `<div class="xbNmSumAdd"><label for="xbNmSumStat${i}">${h(t("Statistic"))}</label><select id="xbNmSumStat${i}" data-nm-sum-stat="${i}">${options(stats, first)}</select>`
        + `<label for="xbNmSumField${i}">${h(t("Field"))}</label><select id="xbNmSumField${i}" data-nm-sum-field="${i}">${fields.map(f => `<option value="${h(f.name)}" data-numeric="${numeric(f) ? 1 : 0}"${first === "SUM" && !numeric(f) ? " disabled" : ""}${f.name === pick ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("")}</select>`
        + `<label for="xbNmSumLabel${i}">${h(t("Label"))}</label><input id="xbNmSumLabel${i}" type="text" translate="no" data-nm-sum-label="${i}" aria-describedby="xbNmSumLabelHint${i}"><p class="xbFieldError" id="xbNmSumWhy${i}" hidden></p><p class="xbHint" id="xbNmSumLabelHint${i}">${h(t("Left empty, it says the statistic and the field."))}</p>`
        + `<button type="button" data-nm-sum-add="${i}">${h(t("Add to the summary"))}</button></div></div>`;
    };
    const store = () => {
      const seen = new Set();
      w.useDataSources = list().map(l => l.useDataSource).filter(u => !seen.has(u.dataSourceId) && seen.add(u.dataSourceId));
      changed("");
    };
    // How a layer's results are listed (§5.35 step 63): by distance or by a field, grouped by a field and, under each
    // group, by a second; the keys Portal's builder writes (`sortFeatures`, `groupFeatures`, `subGroupFeatures`).
    const listRows = (l, i) => {
      const a = isObject(l.analysisInfo) ? l.analysisInfo : {};
      const fields = (fieldsByUse.get(l.useDataSource.dataSourceId) || []).filter(f => f && f.name && !/Geometry|Blob|Raster|XML|OID|GlobalID/.test(String(f.type || "")));
      const read = X.nearMeOptions({ config: { configInfo: { x: { analysisSettings: { layersInfo: [l] } } } } }, "x").layers[0] || {};
      const fieldOpts = (none, chosen, skip) => `<option value="">${h(none)}</option>` + fields.filter(f => f.name !== skip)
        .map(f => `<option value="${h(f.name)}"${f.name === chosen ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("");
      const sort = read.sort, group = read.group, sub = group && group.sub;
      const orders = [["ASC", t("Ascending")], ["DESC", t("Descending")]];
      return `<div class="xbNmSum xbNmList" role="group" aria-labelledby="xbNmName${i} xbNmListHead${i}"><p class="xbHint" id="xbNmListHead${i}">${h(t("How the results are listed:"))}</p><div class="xbNmSumAdd">`
        + `<label for="xbNmSort${i}">${h(t("Sorted by"))}</label><select id="xbNmSort${i}" data-nm-sort="${i}">${fieldOpts(t("Distance, nearest first"), sort ? sort.field : "")}</select>`
        + (sort ? `<label for="xbNmSortOrder${i}">${h(t("Sort order"))}</label><select id="xbNmSortOrder${i}" data-nm-sort-order="${i}">${options(orders, sort.order)}</select>` : "")
        + `<label for="xbNmGroup${i}">${h(t("Grouped by"))}</label><select id="xbNmGroup${i}" data-nm-group="${i}">${fieldOpts(t("Not grouped"), group ? group.field : "")}</select>`
        + (group ? `<label for="xbNmGroupOrder${i}">${h(t("Groups listed"))}</label><select id="xbNmGroupOrder${i}" data-nm-group-order="${i}">${options([...orders, ["COUNT", t("Largest first")]], group.byCount ? "COUNT" : group.order)}</select>`
          + `<label for="xbNmGroupNone${i}">${h(t("Records with no value are listed under"))}</label><input id="xbNmGroupNone${i}" type="text" dir="auto" maxlength="100" data-nm-group-none="${i}" value="${h(group.none)}" placeholder="${h(t("No value"))}">`
          + `<label for="xbNmSub${i}">${h(t("Then grouped by"))}</label><select id="xbNmSub${i}" data-nm-sub="${i}">${fieldOpts(t("Not grouped further"), sub ? sub.field : "", group.field)}</select>` : "")
        + (fields.length ? "" : `<p class="xbHint">${h(t("This layer's fields could not be read."))}</p>`)
        + `</div></div>`;
    };
    // What names a result and the colour it is drawn in on the map (`displayField`, `highlightColorOnMap`; step 64).
    const shownRows = (l, i) => {
      const a = isObject(l.analysisInfo) ? l.analysisInfo : {};
      const fields = (fieldsByUse.get(l.useDataSource.dataSourceId) || []).filter(f => f && f.name && !/Geometry|Blob|Raster|XML|GlobalID/.test(String(f.type || "")));
      const colour = typeof a.highlightColorOnMap === "string" && /^#[0-9a-f]{6}$/i.test(a.highlightColorOnMap) ? a.highlightColorOnMap : "#f507f5";
      return `<div class="xbNmSum xbNmShown" role="group" aria-labelledby="xbNmName${i}"><div class="xbNmSumAdd">`
        + (a.analysisType === "summary" ? "" : `<label for="xbNmDisp${i}">${h(t("Results are named by"))}</label><select id="xbNmDisp${i}" data-nm-disp="${i}"><option value="">${h(t("The layer's display field"))}</option>`
          + fields.map(f => `<option value="${h(f.name)}"${f.name === a.displayField ? " selected" : ""} translate="no">${h(f.alias || f.name)}</option>`).join("") + `</select>`)
        + `<label class="xbCheck"><input type="checkbox" data-nm-hl="${i}"${a.highlightResultsOnMap === false ? "" : " checked"}> ${h(t("Draw the results on the map"))}</label>`
        + `<label for="xbNmColour${i}">${h(t("Their colour"))}</label><input id="xbNmColour${i}" type="color" data-nm-colour="${i}" value="${colour}"${a.highlightResultsOnMap === false ? " disabled" : ""}>`
        + `</div></div>`;
    };
    const render = focus => {
      const rows = list();
      box.innerHTML = `<legend>${h(t("Layers to search"))}</legend>`
        + (rows.length ? `<ul class="xbNmRows">${rows.map((l, i) => {
          const a = isObject(l.analysisInfo) ? l.analysisInfo : {};
          return `<li class="xbNmRow"><span class="xbNmName" id="xbNmName${i}" translate="no" dir="auto">${h(l.label || l.useDataSource.dataSourceId)}</span>
            <button type="button" class="xbNmRemove" data-nm-remove="${i}" aria-describedby="xbNmName${i}">${h(t("Remove"))}</button>
            <select data-nm-kind="${i}" aria-labelledby="xbNmName${i} xbNmKindHint">${options(kinds, a.analysisType === "closest" || a.analysisType === "summary" ? a.analysisType : "proximity")}</select>${shownRows(l, i)}${a.analysisType === "summary" ? summaryRows(l, i) : a.analysisType === "closest" ? "" : listRows(l, i)}</li>`;
        }).join("")}</ul><p class="xbHint" id="xbNmKindHint">${h(t("What each search answers."))}</p>`
          : `<p class="xbHint">${h(t("No layer is searched yet."))}</p>`)
        + (choices.length ? `<div class="xbField"><label for="xbNmAdd">${h(t("Add a layer"))}</label><select id="xbNmAdd">${options(choices.map(x => [`${x.dsId}-${x.layerId}`, x.label]), "")}</select>
            <button type="button" id="xbNmAddGo" class="xbNmAddGo">${h(t("Add"))}</button></div>`
          : `<p class="xbHint">${h(t("This map's web map has no layers."))}</p>`);
      for (const sel of box.querySelectorAll("[data-nm-kind]")) sel.addEventListener("change", () => {
        snapshot();
        const l = list()[Number(sel.dataset.nmKind)];
        if (!l) return;
        l.analysisInfo = { ...(isObject(l.analysisInfo) ? l.analysisInfo : {}), analysisType: sel.value };
        if (sel.value === "summary" && !Array.isArray(l.analysisInfo.summaryFields)) l.analysisInfo.summaryFields = [];
        store();
        // The kind decides what follows it in the row: a summary's statistics, a list's order, or nothing.
        loadFields(l).then(() => render(`[data-nm-kind="${sel.dataset.nmKind}"]`));
      });
      const infoOf = i => { const l = list()[Number(i)]; if (!l) return null; l.analysisInfo = isObject(l.analysisInfo) ? l.analysisInfo : {}; return l.analysisInfo; };
      const listChange = (attr, fn, again) => { for (const el of box.querySelectorAll(`[data-${attr}]`)) el.addEventListener("change", () => {
        const i = el.getAttribute(`data-${attr}`), a = infoOf(i);
        if (!a) return;
        snapshot(); fn(a, el.value.trim()); store();
        if (again) render(`[data-${attr}="${i}"]`);
      }); };
      listChange("nm-disp", (a, v) => { a.displayField = v; });
      listChange("nm-colour", (a, v) => { a.highlightColorOnMap = v; });
      for (const cb of box.querySelectorAll("[data-nm-hl]")) cb.addEventListener("change", () => {
        const a = infoOf(cb.dataset.nmHl);
        if (!a) return;
        snapshot(); a.highlightResultsOnMap = cb.checked; store();
        const c = $(`xbNmColour${cb.dataset.nmHl}`);
        if (c) c.disabled = !cb.checked;
      });
      listChange("nm-sort", (a, v) => {
        a.sortFeaturesByDistance = !v;
        a.sortFeatures = v ? { sortFeaturesByField: v, sortFeaturesOrder: (isObject(a.sortFeatures) && a.sortFeatures.sortFeaturesOrder) || "ASC" } : (isObject(a.sortFeatures) ? a.sortFeatures : {});
      }, true);
      listChange("nm-sort-order", (a, v) => { a.sortFeatures = { ...(isObject(a.sortFeatures) ? a.sortFeatures : {}), sortFeaturesOrder: v }; });
      listChange("nm-group", (a, v) => {
        a.groupFeaturesEnabled = !!v;
        if (v) a.groupFeatures = { groupFeaturesOrder: "ASC", sortGroupsByCount: false, noValueGroupLabel: "", ...(isObject(a.groupFeatures) ? a.groupFeatures : {}), groupFeaturesByField: v };
        if (!v || (isObject(a.subGroupFeatures) && a.subGroupFeatures.subGroupFeaturesByField === v)) a.subGroupFeaturesEnabled = false;
      }, true);
      listChange("nm-group-order", (a, v) => {
        a.groupFeatures = { ...(isObject(a.groupFeatures) ? a.groupFeatures : {}), sortGroupsByCount: v === "COUNT", groupFeaturesOrder: v === "COUNT" ? ((a.groupFeatures || {}).groupFeaturesOrder || "ASC") : v };
      });
      listChange("nm-group-none", (a, v) => { a.groupFeatures = { ...(isObject(a.groupFeatures) ? a.groupFeatures : {}), noValueGroupLabel: v }; });
      listChange("nm-sub", (a, v) => {
        a.subGroupFeaturesEnabled = !!v;
        if (v) a.subGroupFeatures = { subGroupFeaturesOrder: "ASC", sortSubGroupsByCount: false, noValueSubGroupLabel: "", ...(isObject(a.subGroupFeatures) ? a.subGroupFeatures : {}), subGroupFeaturesByField: v };
      });
      for (const b of box.querySelectorAll("[data-nm-sum-remove]")) b.addEventListener("click", () => {
        const [i, k] = b.dataset.nmSumRemove.split("-").map(Number);
        const l = list()[i];
        if (!l) return;
        snapshot();
        const name = summaryOf(l)[k] && summaryOf(l)[k].fieldLabel;
        summaryOf(l).splice(k, 1);
        store();
        tell(t("“{0}” taken out of the summary. Not saved yet.", name || ""));
        render(summaryOf(l).length ? `[data-nm-sum-remove="${i}-${Math.min(k, summaryOf(l).length - 1)}"]` : `#xbNmSumStat${i}`);
      });
      const clearWhy = i => {
        const why = $(`xbNmSumWhy${i}`);
        if (why) { why.hidden = true; why.textContent = ""; }
        for (const id of [`xbNmSumField${i}`, `xbNmSumLabel${i}`]) { const el = $(id); if (el && el.getAttribute("aria-invalid")) { el.removeAttribute("aria-invalid"); el.setAttribute("aria-describedby", id === `xbNmSumLabel${i}` ? `xbNmSumLabelHint${i}` : ""); if (!el.getAttribute("aria-describedby")) el.removeAttribute("aria-describedby"); } }
      };
      for (const s of box.querySelectorAll("[data-nm-sum-stat]")) s.addEventListener("change", () => {
        const i = s.dataset.nmSumStat, f = $(`xbNmSumField${i}`);
        for (const o of f.options) o.disabled = s.value === "SUM" && o.dataset.numeric !== "1";
        if (f.selectedOptions[0] && f.selectedOptions[0].disabled) { const ok = [...f.options].find(o => !o.disabled); if (ok) f.value = ok.value; }
        clearWhy(i);
      });
      for (const s of box.querySelectorAll("[data-nm-sum-field], [data-nm-sum-label]")) s.addEventListener(s.tagName === "INPUT" ? "input" : "change", () => clearWhy(s.dataset.nmSumField || s.dataset.nmSumLabel));
      for (const b of box.querySelectorAll("[data-nm-sum-add]")) b.addEventListener("click", () => {
        const i = Number(b.dataset.nmSumAdd);
        const l = list()[i];
        const stat = $(`xbNmSumStat${i}`).value, fieldSel = $(`xbNmSumField${i}`), why = $(`xbNmSumWhy${i}`);
        const opt = fieldSel.selectedOptions[0];
        // A total is of numbers; a count is of any field.
        const bad = !opt ? t("This layer's fields could not be read.") : stat === "SUM" && opt.dataset.numeric !== "1" ? t("A total needs a field of numbers.") : "";
        why.hidden = !bad; why.textContent = bad;
        if (bad) { fieldSel.setAttribute("aria-invalid", "true"); fieldSel.setAttribute("aria-describedby", why.id); fieldSel.focus(); return; }
        fieldSel.removeAttribute("aria-invalid"); fieldSel.removeAttribute("aria-describedby");
        // 22-1: an empty label says the statistic and the field, never the expression; 22-4: a label shown twice is refused.
        const labelIn = $(`xbNmSumLabel${i}`);
        const alias = opt.textContent.trim() || opt.value;
        const T = window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t : t;
        const label = labelIn.value.trim() || T(stat === "SUM" ? "Total of {0}" : "Count of {0}", alias);
        // Turkish dotted and dotless i fold to one letter: "READING TOPLAMI" is "reading toplamı" (ux review 14, R2).
        const same = v => String(v || "").trim().replace(/\s+/g, " ").toLowerCase().replace(/\u0131/g, "i").replace(/\u0307/g, "");
        if (summaryOf(l).some(sf => isObject(sf) && same(sf.fieldLabel) === same(label))) {
          why.hidden = false; why.textContent = t("The summary already shows “{0}”.", label);
          labelIn.setAttribute("aria-invalid", "true"); labelIn.setAttribute("aria-describedby", `${why.id} xbNmSumLabelHint${i}`); labelIn.focus();
          return;
        }
        snapshot();
        const entry = X.nearSummaryEntry(stat, opt.value, label, l.useDataSource.dataSourceId);
        summaryOf(l).push(entry);
        store();
        tell(t("“{0}” added to the summary. Not saved yet.", entry.fieldLabel));
        render(`[data-nm-sum-remove="${i}-${summaryOf(l).length - 1}"]`);
      });
      for (const b of box.querySelectorAll("[data-nm-remove]")) b.addEventListener("click", () => {
        snapshot();
        const rows2 = list(), i = Number(b.dataset.nmRemove);
        rows2.splice(i, 1);
        store();
        render(rows2.length ? `[data-nm-remove="${Math.min(i, rows2.length - 1)}"]` : "#xbNmAdd");
      });
      $("xbNmAddGo")?.addEventListener("click", () => {
        const pick = choices.find(x => `${x.dsId}-${x.layerId}` === $("xbNmAdd").value);
        if (!pick) return;
        snapshot();
        const n = nearOf();
        if (!n) return;
        list().push({ label: pick.label.split(" › ").pop(), useDataSource: useOf(pick.dsId, pick.layerId),
          analysisInfo: { analysisType: "proximity", displayField: "", displayFeatureCount: true, expandOnOpen: false, includeApproxDistance: true,
            sortFeaturesByDistance: true, highlightResultsOnMap: true, highlightColorOnMap: "#f507f5" } });
        store();
        const added = list()[list().length - 1];
        loadFields(added).then(() => render(`[data-nm-kind="${list().length - 1}"]`));
      });
      if (focus) box.querySelector(focus)?.focus();
    };
    // A summary's statistics and a list's order both choose among the layer's fields.
    for (const l of list()) await loadFields(l);
    if ($("xbSetNmLayers") !== box) return;
    render();
  }

  /**
   * Edit's layers: a row for each, with what readers may do there — add, change attributes, change shapes, delete —
   * and a way to take it out; and a layer of the map to add. A layer is listed once (format §5.23).
   */
  async function fillEditLayers(w) {
    const box = $("xbSetEdLayers");
    if (!box) return;
    const mapId = (w.useMapWidgetIds || [])[0];
    const ds = (((raw().widgets[mapId] || {}).useDataSources || [])[0] || {}).dataSourceId;
    if (!ds) return;
    const choices = (await layerChoices()).filter(x => x.dsId === ds);
    if ($("xbSetEdLayers") !== box) return;
    const list = () => (w.config.layersConfig = (Array.isArray(w.config.layersConfig) ? w.config.layersConfig : []).filter(l => isObject(l) && isObject(l.useDataSource)));
    const flags = [["addRecords", t("Add features"), true], ["updateAttributes", t("Change attributes"), true], ["updateGeometries", t("Change shapes"), true], ["deleteRecords", t("Delete features"), false]];
    const store = () => {
      const seen = new Set();
      w.useDataSources = list().map(l => l.useDataSource).filter(u => !seen.has(u.dataSourceId) && seen.add(u.dataSourceId));
      changed("");
    };
    const render = focus => {
      const rows = list();
      const listed = new Set(rows.map(l => l.useDataSource.dataSourceId));
      const left = choices.filter(x => !listed.has(`${x.dsId}-${x.layerId}`));
      box.innerHTML = `<legend>${h(t("Layers to edit"))}</legend>`
        + (rows.length ? rows.map((l, i) => {
          const on = flags.map(([key, , d]) => (typeof l[key] === "boolean" ? l[key] : d));
          return `<fieldset class="xbEdRow"><legend><span translate="no" dir="auto" id="xbEdName${i}">${h(l.name || l.useDataSource.dataSourceId)}</span></legend>
            ${flags.map(([key, label], k) => `<label class="xbCheck"><input type="checkbox" data-ed-flag="${key}" data-ed-row="${i}"${on[k] ? " checked" : ""}${on.some(Boolean) ? "" : ` aria-describedby="xbEdNone${i}"`}> ${h(label)}</label>`).join("")}
            ${on.some(Boolean) ? "" : `<p class="xbFieldError" id="xbEdNone${i}" role="status">${h(t("Readers cannot change this layer: choose at least one."))}</p>`}
            <button type="button" class="xbNmRemove" data-ed-remove="${i}" aria-describedby="xbEdName${i}">${h(t("Remove"))}</button></fieldset>`;
        }).join("")
          : `<p class="xbHint">${h(t("No layer is edited yet."))}</p>`)
        + (left.length ? `<div class="xbField"><label for="xbEdAdd">${h(t("Add a layer"))}</label><select id="xbEdAdd">${options(left.map(x => [`${x.dsId}-${x.layerId}`, x.label]), "")}</select>
            <button type="button" id="xbEdAddGo" class="xbNmAddGo">${h(t("Add"))}</button></div>`
          : choices.length ? "" : `<p class="xbHint">${h(t("This map's web map has no layers."))}</p>`)
        + `<p class="xbHint">${h(t("Readers can only make the changes their own access to a layer allows."))}</p>`;
      for (const cb of box.querySelectorAll("[data-ed-flag]")) cb.addEventListener("change", () => {
        snapshot();
        const l = list()[Number(cb.dataset.edRow)];
        if (!l) return;
        l[cb.dataset.edFlag] = cb.checked;
        // Changing a feature is either of its two halves (format §5.23).
        l.updateRecords = l.updateAttributes !== false || l.updateGeometries !== false;
        store();
        render(`[data-ed-row="${cb.dataset.edRow}"][data-ed-flag="${cb.dataset.edFlag}"]`);
      });
      for (const b of box.querySelectorAll("[data-ed-remove]")) b.addEventListener("click", () => {
        snapshot();
        const all = list(), i = Number(b.dataset.edRemove);
        all.splice(i, 1);
        store();
        render(all.length ? `[data-ed-remove="${Math.min(i, all.length - 1)}"]` : "#xbEdAdd");
      });
      $("xbEdAddGo")?.addEventListener("click", () => {
        const pick = choices.find(x => `${x.dsId}-${x.layerId}` === $("xbEdAdd").value);
        if (!pick) return;
        snapshot();
        const use = useOf(pick.dsId, pick.layerId);
        list().push({ id: use.dataSourceId, name: pick.label.split(" › ").pop(), useDataSource: use, addRecords: true, deleteRecords: false, updateRecords: true,
          updateAttributes: true, updateGeometries: true, featureSnapping: false, layerHonorMode: "WEBMAP", showFields: [], groupedFields: [] });
        store();
        render(`[data-ed-row="${list().length - 1}"]`);
      });
      if (focus) box.querySelector(focus)?.focus();
    };
    render();
  }

  /**
   * Swipe's layers: for each layer of the map it follows, which side of the divider it is drawn on, or neither. A
   * layer is on one side at most; Portal names it by the map, the map's data source and the layer (format §5.18).
   */
  async function fillSwipeLayers(w) {
    const box = $("xbSetSwLayers");
    if (!box) return;
    const mapId = (w.useMapWidgetIds || [])[0];
    const ds = (((raw().widgets[mapId] || {}).useDataSources || [])[0] || {}).dataSourceId;
    if (!ds) return;
    const choices = (await layerChoices()).filter(x => x.dsId === ds);
    if ($("xbSetSwLayers") !== box) return;
    const o = X.swipeOptions(w, mapId, ds);
    const sides = [["left", t("Left")], ["right", t("Right")], ["", t("Neither")]];
    const sideOf = id => o.leading.includes(id) ? "left" : o.trailing.includes(id) ? "right" : "";
    box.innerHTML = `<legend>${h(t("Layers on each side"))}</legend>` + (choices.length ? choices.map((x, i) =>
      `<div class="xbField"><label for="xbSwL${i}" translate="no" dir="auto">${h(x.label)}</label><select id="xbSwL${i}" data-swipe-layer="${h(x.layerId)}" aria-describedby="xbSwSidesHint">${options(sides, sideOf(x.layerId))}</select></div>`).join("")
      + `<p class="xbHint" id="xbSwSidesHint">${h(t("Each layer is drawn only on its own side of the divider. A layer on neither side is drawn whole."))}</p>`
      : `<p class="xbHint">${h(t("This map's web map has no layers."))}</p>`);
    for (const sel of box.querySelectorAll("[data-swipe-layer]")) sel.addEventListener("change", () => {
      snapshot();
      const all = [...box.querySelectorAll("[data-swipe-layer]")];
      const name = id => `${mapId}-${ds}-${id}`;
      w.config.swipeMode = "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP";
      w.config.swipeMapViewList = { ...(isObject(w.config.swipeMapViewList) ? w.config.swipeMapViewList : {}), [`${mapId}-${ds}`]: {
        leadingLayersId: all.filter(s => s.value === "left").map(s => name(s.dataset.swipeLayer)),
        trailingLayersId: all.filter(s => s.value === "right").map(s => name(s.dataset.swipeLayer)) } };
      changed("");
    });
  }

  async function fillLayers(w, kind) {
    const select = $("xbSetLayer");
    const choices = await layerChoices();
    if ($("xbSetLayer") !== select) return;
    const c = w.config;
    const nowUse = kind === "common/table" ? ((c.layersConfig || [])[0] || {}).useDataSource : (w.useDataSources || [])[0];
    const now = nowUse ? nowUse.dataSourceId : "";
    select.innerHTML = choices.length
      ? options([["", t("Choose a layer")], ...choices.map(x => [`${x.dsId}-${x.layerId}`, x.label])], now)
      : `<option value="">${h(t("Add a map and choose its web map first"))}</option>`;
    const current = choices.find(x => `${x.dsId}-${x.layerId}` === now);
    if (kind === "common/chart") await fillChartFields(w, current);
    select.addEventListener("change", async () => {
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === select.value);
      snapshot();
      await setLayer(w, kind, pick);
      changed("");
      if (kind === "common/chart") await fillChartFields(w, pick);
    });
  }

  /** A table, list or chart reads a layer: the table its fields, the chart a statistic by a category (format §5.1). */
  async function setLayer(w, kind, pick) {
    const c = w.config;
    if (!pick) {
      if (kind === "common/table") c.layersConfig = []; else w.useDataSources = [];
      return;
    }
    const use = useOf(pick.dsId, pick.layerId);
    const info = await layerInfo(pick.url);
    const fields = ((info && info.fields) || []).filter(f => f && f.type !== "esriFieldTypeGeometry");
    if (kind === "common/table") {
      c.layersConfig = [{ id: `${use.dataSourceId}-table`, name: pick.label.split(" › ").pop(), useDataSource: use,
        tableFields: fields.slice(0, 12).map((f, i) => ({ name: f.name, alias: f.alias || f.name, visible: i < 8 })),
        enableSearch: false, enableEdit: false, enableSelect: true, selectMode: "SINGLE", allowCsv: false }];
    } else {
      w.useDataSources = [use];
      if (kind === "common/chart") writeChart(w, info, null);
    }
  }

  const CATEGORY = X.CATEGORY_TYPES, NUMERIC = X.NUMBER_TYPES;

  /** A chart's statistic written into its widget (experience-core chartOf). */
  function writeChart(w, info, choice) {
    const made = X.chartOf((info && info.fields) || [], choice, info && info.objectIdField);
    w.config.template = made.template;
    w.config.webChart = made.webChart;
    if (Array.isArray(w.useDataSources) && w.useDataSources[0]) w.useDataSources[0].fields = made.fields;
  }

  async function fillChartFields(w, pick) {
    const cat = $("xbSetCat"), val = $("xbSetVal");
    if (!cat || !val) return;
    const info = pick ? await layerInfo(pick.url) : null;
    const fields = ((info && info.fields) || []);
    cat.innerHTML = options(fields.filter(f => CATEGORY.has(f.type)).map(f => [f.name, f.alias || f.name]), cat.dataset.now);
    val.innerHTML = options(fields.filter(f => NUMERIC.has(f.type)).map(f => [f.name, f.alias || f.name]), val.dataset.now);
    const stat = $("xbSetStat");
    val.disabled = stat.value === "count";
    const rewrite = () => { snapshot(); writeChart(w, info, { kind: $("xbSetKind").value, x: cat.value, stat: stat.value, on: val.value }); val.disabled = stat.value === "count"; changed(""); };
    for (const el of [cat, val, stat, $("xbSetKind")]) el.onchange = rewrite;
  }


  // ------------------------------------------------------------------------------------------- the Filter widget

  /** The conditions offered, by the field's kind: the runtime's `CLAUSES` names without their prefix. */
  const conditions = kind => kind === "NUMBER"
    ? [["IS", t("is equal to")], ["IS_NOT", t("is not")], ["IS_AT_LEAST", t("is at least")], ["IS_AT_MOST", t("is at most")]]
    : [["IS", t("is equal to")], ["IS_NOT", t("is not")], ["CONTAINS", t("contains the text")]];

  /**
   * A Filter widget's settings (ADR-361 §5.11): how its filters join, and each filter — its name, its layer, one
   * condition on one field, and whether it is on when the experience opens. A filter made in Portal's builder with a
   * condition Studio cannot show keeps it, and only its name and its first state are changed here.
   */
  // Conditions added to a filter and not yet filled: a row each, kept until the settings are drawn from a filter again.
  const filterRowsAdded = new Map();
  // What half-filled rows held when the settings were drawn again for a row added or removed: a field chosen without
  // a value was not written, and the redraw lost it (ux round 91, A3). By row position, used once.
  const filterDrafts = new Map();
  const filterRowCount = (w, f) => Math.max((f.clauses || []).length || 1, filterRowsAdded.get(`${w.id}:${f.index}`) || 0);

  function filterSettings(w) {
    const c = w.config;
    const items = X.filterItems(w);
    let body = field("xbFJoin", "When more than one filter is on", `<select id="xbFJoin">${options([["AND", t("Show what matches all of them")], ["OR", t("Show what matches any of them")]], X.filterJoin(w))}</select>`);
    // How the filters are shown (format §5.3: BLOCK 5,336, INLINE 1,896, POPPER 742) and turned on (TOGGLE, BUTTON).
    body += field("xbFArrange", "Shown as", `<select id="xbFArrange">${options([["BLOCK", t("One under another")], ["INLINE", t("Side by side")], ["POPPER", t("A button each that opens it")]],
      ["INLINE", "POPPER"].includes(c.arrangeType) ? c.arrangeType : "BLOCK")}</select>`)
      + field("xbFTrigger", "Turned on with", `<select id="xbFTrigger">${options([["TOGGLE", t("A switch")], ["BUTTON", t("A button that stays pressed")]], c.triggerType === "BUTTON" ? "BUTTON" : "TOGGLE")}</select>`);
    const raws = Array.isArray(c.filterItems) ? c.filterItems : [];
    for (const f of items) {
      const i = f.index;
      const made = raws[i] && raws[i].sqlExprObj && !f.clauses;
      // Its conditions, one row each (ADR-361 §5.35): as many as it has, or as many as were added and not yet filled.
      const rows = filterRowCount(w, f);
      const clauseRow = k => {
        const x = (f.clauses || [])[k] || null;
        // Each condition headed where the author sees it, and its operator called a comparison, so "Condition" is not
        // said twice (ux round 91, A6).
        return `<fieldset class="xbFClause" data-fc="${i}:${k}"><legend>${h(t("Condition {0}", k + 1))}</legend>`
          + field(`xbFField-${i}-${k}`, "Field", `<select id="xbFField-${i}-${k}"></select>`)
          + field(`xbFOp-${i}-${k}`, "Comparison", `<select id="xbFOp-${i}-${k}"></select>`)
          + field(`xbFVal-${i}-${k}`, "Value", `<input id="xbFVal-${i}-${k}" type="text" value="${h(x ? String(x.value ?? "") : "")}" translate="no">`)
          + (rows > 1 ? `<button type="button" data-fcdel="${i}:${k}">${h(t("Remove condition {0}", k + 1))}</button>` : "")
          + `</fieldset>`;
      };
      body += `<fieldset class="xbFilterSet" data-fi="${i}"><legend>${h(t("Filter {0}", items.indexOf(f) + 1))}</legend>`
        + field(`xbFName-${i}`, "Name", `<input id="xbFName-${i}" type="text" value="${h(f.name)}" translate="no">`)
        + field(`xbFLayer-${i}`, "Layer", `<select id="xbFLayer-${i}"><option value="">${h(t("Loading the layers…"))}</option></select>`)
        + (made
          ? `<p class="xbHint">${h(t("Its condition was made elsewhere and is kept: {0}", f.sql))}</p>`
          : Array.from({ length: rows }, (_, k) => clauseRow(k)).join("")
            + (rows > 1 ? field(`xbFMatch-${i}`, "Show what matches", `<select id="xbFMatch-${i}">${options([["AND", t("All of these conditions")], ["OR", t("Any of these conditions")]], f.join)}</select>`) : "")
            + `<button type="button" data-fcadd="${i}">${h(t("Add a condition"))}</button>`)
        + `<label class="xbCheck"><input id="xbFAuto-${i}" type="checkbox"${f.auto ? " checked" : ""}> ${h(t("On when the experience opens"))}</label>`
        + `<p class="xbHint xbFilterSays" id="xbFSays-${i}" aria-live="polite"></p>`
        + `<button type="button" data-fremove="${i}">${h(t("Remove this filter"))}</button></fieldset>`;
    }
    if (!items.length) body += `<p class="xbHint">${h(t("No filter yet. Each filter is a switch the reader turns on to see only what matches it."))}</p>`;
    return body + `<button type="button" id="xbFAdd">${h(t("Add a filter"))}</button>`;
  }

  async function wireFilters(w) {
    const c = w.config;
    c.filterItems = Array.isArray(c.filterItems) ? c.filterItems : [];
    const label = labelOf(w);
    $("xbFJoin").addEventListener("change", e => { snapshot(); c.logicalOperator = e.target.value; changed(""); });
    $("xbFArrange").addEventListener("change", e => { snapshot(); c.arrangeType = e.target.value; changed(""); });
    $("xbFTrigger").addEventListener("change", e => { snapshot(); c.triggerType = e.target.value; changed(""); });
    $("xbFAdd").addEventListener("click", () => {
      snapshot();
      c.filterItems.push({ type: "SINGLE", name: `${authored("Filter")} ${c.filterItems.length + 1}`, useDataSources: [], sqlExprObj: null, autoApplyWhenWidgetOpen: false, collapseFilterExprs: false });
      changed(`A filter was added to “${label}”. Not saved yet.`);
      drawSettings();
      $(`xbFName-${c.filterItems.length - 1}`)?.focus();
    });
    for (const b of document.querySelectorAll("#xbSettings [data-fremove]")) b.addEventListener("click", () => {
      snapshot();
      c.filterItems.splice(Number(b.dataset.fremove), 1);
      for (const k of [...filterRowsAdded.keys()]) if (k.startsWith(`${w.id}:`)) filterRowsAdded.delete(k);
      changed(`A filter was removed from “${label}”. Not saved yet.`);
      drawSettings();
      $("xbFAdd")?.focus();
    });
    const choices = await layerChoices();
    if (!$("xbFJoin")) return;
    for (const f of X.filterItems(w)) wireFilter(w, f, choices);
  }

  /** One filter's fields: its layer's fields listed, and every change written back as the filter item. */
  async function wireFilter(w, f, choices) {
    const i = f.index;
    const c = w.config;
    const layer = $(`xbFLayer-${i}`);
    const nowLayer = f.use ? f.use.dataSourceId || f.use.mainDataSourceId : "";
    layer.innerHTML = choices.length
      ? options([["", t("Choose a layer")], ...choices.map(x => [`${x.dsId}-${x.layerId}`, x.label])], nowLayer)
      : `<option value="">${h(t("Add a map and choose its web map first"))}</option>`;
    // The rows on the screen, each its field, condition and value, and the clause it was drawn from.
    const rowsNow = () => [...document.querySelectorAll(`#xbSettings [data-fc^="${i}:"]`)].map(el => {
      const k = Number(el.dataset.fc.split(":")[1]);
      return { k, field: $(`xbFField-${i}-${k}`), op: $(`xbFOp-${i}-${k}`), val: $(`xbFVal-${i}-${k}`), was: (f.clauses || [])[k] || null };
    }).filter(r => r.field);
    let fields = [];
    const kindOfField = name => { const x = fields.find(y => y.name === name); return x && NUMERIC.has(x.type) ? "NUMBER" : "STRING"; };
    const fillOps = (r, want) => {
      const list = conditions(kindOfField(r.field.value));
      r.op.innerHTML = options(list, list.some(([v]) => v === want) ? want : "IS");
    };
    const fillFields = async first => {
      const rows = rowsNow();
      if (!rows.length) return;
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layer.value);
      const info = pick ? await layerInfo(pick.url) : null;
      fields = ((info && info.fields) || []).filter(x => x && (CATEGORY.has(x.type) || NUMERIC.has(x.type)));
      const drafts = first ? filterDrafts.get(`${w.id}:${i}`) : null;
      if (drafts) filterDrafts.delete(`${w.id}:${i}`);
      rows.forEach((r, n) => {
        const d = drafts && drafts[n];
        const now = d ? d.field : first && r.was ? r.was.field : r.field.value;
        r.field.innerHTML = options([["", t("Choose a field")], ...fields.map(x => [x.name, x.alias || x.name])], now);
        fillOps(r, d ? d.op : first && r.was ? String(r.was.operator || "").replace(/^(STRING|NUMBER)_OPERATOR_/, "") : r.op.value);
        if (d) r.val.value = d.val;
      });
      if (drafts && rows.some(r => !r.field.value || r.val.value === "")) {
        const says = $(`xbFSays-${i}`);
        if (says) says.textContent = t("A condition with no field or no value is left out until it has both.");
      }
    };
    const keepDrafts = () => filterDrafts.set(`${w.id}:${i}`, rowsNow().map(r => ({ field: r.field.value, op: r.op.value, val: r.val.value })));
    await fillFields(true);
    const says = $(`xbFSays-${i}`);
    const write = () => {
      snapshot();
      // The layer is written as the survey writes it, `useDataSources` (20,787 of 21,723; format §5.3); a singular one
      // from an older Studio item is dropped when the filter is written again.
      const { useDataSource: _single, ...old } = c.filterItems[i] || {};
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layer.value);
      const use = pick ? useOf(pick.dsId, pick.layerId) : null;
      const name = $(`xbFName-${i}`).value.trim();
      const auto = $(`xbFAuto-${i}`).checked;
      const rows = rowsNow();
      says.textContent = "";
      if (!rows.length) {
        // A condition made elsewhere: kept, with its name and first state as set here.
        c.filterItems[i] = { ...c.filterItems[i], name, autoApplyWhenWidgetOpen: auto };
      } else {
        const done = rows.filter(r => r.field.value && r.val.value !== "");
        if (!use || !done.length) {
          c.filterItems[i] = { ...old, type: "SINGLE", name, useDataSources: use ? [use] : [], sqlExprObj: null, autoApplyWhenWidgetOpen: auto };
          says.textContent = t("Choose a layer and a field and give a value; until then the reader cannot turn this filter on.");
        } else {
          try {
            c.filterItems[i] = { ...old, ...X.filterItem({ name, use, auto, join: ($(`xbFMatch-${i}`) || {}).value || "AND",
              clauses: done.map(r => ({ fieldName: r.field.value, operator: `${kindOfField(r.field.value)}_OPERATOR_${r.op.value}`, value: r.val.value })) }) };
          } catch (e) {
            says.textContent = t("Not written: {0}", e.message);
            return;
          }
          if (done.length < rows.length) says.textContent = t("A condition with no field or no value is left out until it has both.");
        }
      }
      changed(`The filter “${name || t("Filter")}” of “${labelOf(w)}” was changed. Not saved yet.`);
    };
    layer.addEventListener("change", async () => { for (const r of rowsNow()) r.field.value = ""; await fillFields(false); write(); });
    for (const r of rowsNow()) {
      r.field.addEventListener("change", () => { fillOps(r, r.op.value); write(); });
      r.op.addEventListener("change", write);
      r.val.addEventListener("change", write);
    }
    $(`xbFMatch-${i}`)?.addEventListener("change", write);
    $(`xbFName-${i}`).addEventListener("change", write);
    $(`xbFAuto-${i}`).addEventListener("change", write);
    // A condition added: a new row, empty until it is filled; one removed: the rest written, and the settings drawn again.
    document.querySelector(`#xbSettings [data-fcadd="${i}"]`)?.addEventListener("click", () => {
      const n = rowsNow().length;
      filterRowsAdded.set(`${w.id}:${i}`, n + 1);
      keepDrafts();
      tell(t("Condition {0} was added. Choose its field and give its value.", n + 1));
      drawSettings();
      $(`xbFField-${i}-${n}`)?.focus();
    });
    for (const b of document.querySelectorAll(`#xbSettings [data-fcdel^="${i}:"]`)) b.addEventListener("click", () => {
      const k = Number(b.dataset.fcdel.split(":")[1]);
      const row = document.querySelector(`#xbSettings [data-fc="${i}:${k}"]`);
      if (row) row.remove();
      filterRowsAdded.set(`${w.id}:${i}`, rowsNow().length);
      write();
      keepDrafts();
      tell(t("Condition {0} was removed.", k + 1));
      drawSettings();
      document.querySelector(`#xbSettings [data-fcadd="${i}"]`)?.focus();
    });
  }

  // ------------------------------------------------------------------------------------------- queries

  const DATE_FIELD = new Set(["esriFieldTypeDate", "esriFieldTypeDateOnly", "esriFieldTypeTimestampOffset"]);
  const STRING_FIELD = new Set(["esriFieldTypeString", "esriFieldTypeGUID", "esriFieldTypeGlobalID"]);
  const fieldKind = f => (!f ? "" : DATE_FIELD.has(f.type) ? "DATE" : NUMERIC.has(f.type) ? "NUMBER" : STRING_FIELD.has(f.type) ? "STRING" : "");
  const QUERY_CONDITION_NAMES = { IS: "Is", CONTAINS: "Contains", STARTS_WITH: "Starts with", IS_ANY_OF: "Is any of",
    IS_AT_LEAST: "Is at least", IS_AT_MOST: "Is at most", IS_BETWEEN: "Is between", IS_ON: "Is on", IS_BEFORE: "Is before", IS_AFTER: "Is after" };
  const queryConditions = kind => (X.QUERY_ASKS[kind] || []).map(c => [c, t(kind === "NUMBER" && c === "IS" ? "Equals" : QUERY_CONDITION_NAMES[c])]);

  /**
   * A Query's queries (ADR-361 §5.35 step 1): each a name, a layer and one thing it asks the reader — a field, a
   * condition, a list of the layer's own values or a box to type in, the words the reader sees — and the field its
   * results are titled by. A query made in Portal's builder that asks more than one thing is kept as it came.
   */
  function querySettings(w) {
    const raws = Array.isArray(w.config.queryItems) ? w.config.queryItems : [];
    let body = "";
    raws.forEach((q, i) => {
      const ask = X.queryAsk(q);
      const made = isObject(q) && isObject(q.sqlExprObj) && !ask;
      // The legend names it and the sentence under it says what the reader gets, first (ux review 1 of §5.35).
      body += `<fieldset class="xbFilterSet" data-qi="${i}"><legend><span>${h(t("Query {0}", i + 1))}</span><span id="xbQLegend-${i}" translate="no">${h(legendName(q && q.name, i))}</span></legend>`
        + `<p class="xbHint xbFilterSays" id="xbQSays-${i}" aria-live="polite"></p>`
        + field(`xbQName-${i}`, "Name", `<input id="xbQName-${i}" type="text" value="${h((q && q.name) || "")}" translate="no">`)
        + (made
          ? `<p class="xbHint">${h(t("It was made elsewhere and asks more than Studio edits; it is kept as it came."))}</p>`
          : field(`xbQLayer-${i}`, "Layer", `<select id="xbQLayer-${i}"><option value="">${h(t("Loading the layers…"))}</option></select>`)
            + field(`xbQField-${i}`, "It asks the reader for", `<select id="xbQField-${i}"></select>`)
            + field(`xbQCond-${i}`, "Condition", `<select id="xbQCond-${i}"></select>`)
            + `<label class="xbCheck"><input id="xbQList-${i}" type="checkbox"${ask && ask.list ? " checked" : ""}${ask && ask.list ? ' data-chosen="1"' : ""} aria-describedby="xbQList-${i}-hint"> ${h(t("Offer the layer's own values as a list"))}</label>`
            + `<p class="xbHint" id="xbQList-${i}-hint">${h(t("Otherwise the reader types the value. Always a list for “Is any of”; not offered for a date or a range."))}</p>`
            + field(`xbQLabel-${i}`, "What the reader sees", `<input id="xbQLabel-${i}" type="text" value="${h(ask ? ask.label : "")}" translate="no">`, "Left empty, the field's name is shown.")
            + field(`xbQHint-${i}`, "A hint under it", `<input id="xbQHint-${i}" type="text" value="${h(ask ? ask.hint : "")}" translate="no">`)
            + field(`xbQTitle-${i}`, "Each result is titled by", `<select id="xbQTitle-${i}"></select>`)
            + querySortSpatial(q, i))
        + `<button type="button" class="danger" data-qremove="${i}">${h(t("Remove this query"))}</button></fieldset>`;
    });
    if (!raws.length) body += `<p class="xbHint">${h(t("No query yet. Each query asks the reader for a value and lists the features that match it."))}</p>`;
    return body + `<button type="button" id="xbQAdd">${h(t("Add a query"))}</button>`;
  }

  /**
   * A query's order and where it looks (ADR-361 §5.35; format §5.14): the field its results are sorted by
   * (`sortOptions`, the first; the others it came with are kept) and which way; whether the reader may limit it to the
   * map's area or to a shape they draw, the shapes, a distance around the shape, and how a result must lie against it.
   */
  // The format's names for a spatial filter's kinds and a buffer's units: patterns' sources, as the catalogue reads a
  // capitalised literal as a word to translate.
  const Q_EXTENT = /CurrentMapExtent/.source, Q_DRAW = /InteractiveDrawMode/.source;
  const Q_UNITS = [[/Meters/.source, "Metres"], [/Kilometers/.source, "Kilometres"], [/Feet/.source, "Feet"], [/Yards/.source, "Yards"], [/Miles/.source, "Miles"], [/NauticalMiles/.source, "Nautical miles"]];
  function querySortSpatial(q, i) {
    const sort = (Array.isArray(q && q.sortOptions) ? q.sortOptions : []).find(isObject) || {};
    const types = Array.isArray(q && q.spatialFilterTypes) ? q.spatialFilterTypes : [];
    const on = q && q.useSpatialFilter !== false;
    const extent = on && types.includes(Q_EXTENT), draw = on && types.includes(Q_DRAW);
    const named = Array.isArray(q && q.spatialInteractiveCreateToolTypes) && q.spatialInteractiveCreateToolTypes.length ? q.spatialInteractiveCreateToolTypes : X.QUERY_SHAPES;
    const within = (Array.isArray(q && q.spatialRelations) ? q.spatialRelations : []).map(r => String(r).toLowerCase()).includes("within");
    const unit = Q_UNITS.some(([v]) => v === (q && q.spatialInteractiveBufferUnit)) ? q.spatialInteractiveBufferUnit : Q_UNITS[0][0];
    const SHAPES = { Point: "A point", Polyline: "A line", Polygon: "An area", Rectangle: "A rectangle", Circle: "A circle" };
    return field(`xbQSort-${i}`, "Results sorted by", `<select id="xbQSort-${i}" data-now="${h(String(sort.jimuFieldName || sort.fieldName || ""))}"></select>`)
      + field(`xbQOrder-${i}`, "Order", `<select id="xbQOrder-${i}">${options([["ASC", t("Smallest, earliest or A first")], ["DESC", t("Largest, latest or Z first")]], String(sort.order).toUpperCase() === "DESC" ? "DESC" : "ASC")}</select>`)
      + `<fieldset class="xbWhen"><legend>${h(t("Where it looks"))}</legend>`
      + `<label class="xbCheck"><input id="xbQExtent-${i}" type="checkbox"${extent ? " checked" : ""}> ${h(t("The reader can limit it to the map's current area"))}</label>`
      + `<label class="xbCheck"><input id="xbQDraw-${i}" type="checkbox"${draw ? " checked" : ""}> ${h(t("The reader can limit it to a shape they draw"))}</label>`
      + `<div id="xbQDrawBox-${i}"${draw ? "" : " hidden"}><fieldset class="xbWhen"><legend>${h(t("Shapes offered"))}</legend>`
      + X.QUERY_SHAPES.map(x => `<label class="xbCheck"><input type="checkbox" data-qshape="${i}:${x}"${named.includes(x) ? " checked" : ""}> ${h(t(SHAPES[x]))}</label>`).join("") + `</fieldset>`
      + `<label class="xbCheck"><input id="xbQBuf-${i}" type="checkbox"${q && q.spatialInteractiveEnableBuffer === true ? " checked" : ""}> ${h(t("Also a distance around the shape"))}</label>`
      + field(`xbQBufD-${i}`, "Distance", `<input id="xbQBufD-${i}" type="number" min="0" step="any" dir="ltr" value="${h(String(Number(q && q.spatialInteractiveBufferDistance) || 0))}"${q && q.spatialInteractiveEnableBuffer === true ? "" : " disabled"}>`)
      + field(`xbQBufU-${i}`, "Unit", `<select id="xbQBufU-${i}"${q && q.spatialInteractiveEnableBuffer === true ? "" : " disabled"}>${options(Q_UNITS.map(([v, n]) => [v, t(n)]), unit)}</select>`)
      + `</div>`
      + field(`xbQRel-${i}`, "A result is one that", `<select id="xbQRel-${i}"${extent || draw ? "" : " disabled"}>${options([["intersects", t("Touches or crosses the area")], ["within", t("Lies wholly inside the area")]], within ? "within" : "intersects")}</select>`)
      + `</fieldset>`
      // By what is selected in other layers (`spatialRelationUseDataSources`, format §5.14): its layers are filled in
      // when the map's layers are known (ux round 91's question: ADR-361 step 102 said it and the builder lacked it).
      + `<fieldset class="xbWhen" id="xbQSelBox-${i}" aria-describedby="xbQSel-${i}-hint"><legend>${h(t("By what is selected in other layers"))}</legend>`
      + `<div id="xbQSelList-${i}"></div>`
      + `<p class="xbHint" id="xbQSel-${i}-hint">${h(t("The reader can limit the query to features near what is selected in the layers ticked here."))}</p>`
      + `<label class="xbCheck"><input id="xbQSelBuf-${i}" type="checkbox"${q && q.spatialRelationEnableBuffer === true ? " checked" : ""}> ${h(t("Also a distance around what is selected"))}</label>`
      + field(`xbQSelBufD-${i}`, "Distance around the selection", `<input id="xbQSelBufD-${i}" type="number" min="0" step="any" dir="ltr" value="${h(String(Number(q && q.spatialRelationBufferDistance) || 0))}">`)
      + field(`xbQSelBufU-${i}`, "Unit of that distance", `<select id="xbQSelBufU-${i}">${options(Q_UNITS.map(([v, n]) => [v, t(n)]), Q_UNITS.some(([v]) => v === (q && q.spatialRelationBufferUnit)) ? q.spatialRelationBufferUnit : Q_UNITS[0][0])}</select>`)
      + `</fieldset>`;
  }

  /** The layers a query may be limited by the selection of: every layer but its own, ticked where it names it. */
  function fillQuerySelection(w, i, choices) {
    const box = $(`xbQSelList-${i}`);
    if (!box) return;
    const q = w.config.queryItems[i] || {};
    const own = isObject(q.useDataSource) ? q.useDataSource.dataSourceId : "";
    const named = new Set((Array.isArray(q.spatialRelationUseDataSources) ? q.spatialRelationUseDataSources : []).filter(isObject)
      .map(u => String(u.mainDataSourceId || String(u.dataSourceId || "").replace(/-selection$/, ""))));
    const others = choices.filter(x => `${x.dsId}-${x.layerId}` !== own);
    box.innerHTML = others.length
      ? others.map(x => `<label class="xbCheck"><input type="checkbox" data-qsel="${i}" value="${h(`${x.dsId}-${x.layerId}`)}"${named.has(`${x.dsId}-${x.layerId}`) ? " checked" : ""}> <span translate="no">${h(x.label)}</span></label>`).join("")
      : `<p class="xbHint">${h(t("The map has no other layer to select in."))}</p>`;
    const buf = $(`xbQSelBuf-${i}`), d = $(`xbQSelBufD-${i}`), u = $(`xbQSelBufU-${i}`);
    const show = () => {
      const any = !!box.querySelector("input:checked");
      buf.closest(".xbCheck").hidden = !any;
      d.closest(".xbField").hidden = u.closest(".xbField").hidden = !any || !buf.checked;
    };
    show();
    const write = () => {
      snapshot();
      const qi = w.config.queryItems[i] = isObject(w.config.queryItems[i]) ? w.config.queryItems[i] : {};
      // The selection's id, as Portal's builder writes it (format §2: `<data source id>-selection`).
      qi.spatialRelationUseDataSources = [...box.querySelectorAll("input:checked")].map(b => {
        const pick = choices.find(x => `${x.dsId}-${x.layerId}` === b.value);
        return { dataSourceId: `${b.value}-selection`, mainDataSourceId: b.value, ...(pick ? { rootDataSourceId: pick.dsId } : {}) };
      });
      qi.spatialRelationEnableBuffer = buf.checked;
      const n = Number(d.value);
      qi.spatialRelationBufferDistance = Number.isFinite(n) && n >= 0 ? n : 0;
      qi.spatialRelationBufferUnit = u.value;
      show();
      changed(qi.spatialRelationUseDataSources.length ? "The query can be limited by what is selected in other layers. Not saved yet." : "The query is not limited by other layers' selection. Not saved yet.");
    };
    // Drawn again when the query's own layer changes, so its handlers are set, not added.
    box.onchange = write;
    for (const el of [buf, d, u]) el.onchange = write;
    if (own && named.has(own)) write();
  }

  /** What a print mode does, under its select (ux round 91, A9). */
  function printModeSays(compact) {
    return compact ? t("One print at a time, as set here, and Reset for the next.") : t("The reader chooses the layout, format and options, and keeps every print.");
  }

  /** A query's name beside "Query n" in its legend, unless it is still the name it was given (ux review 2). */
  function legendName(name, i) {
    const n = String(name || "").trim();
    return !n || n === `${authored("Query")} ${i + 1}` || n === `Query ${i + 1}` ? "" : ` — ${n}`;
  }

  async function wireQueries(w) {
    const c = w.config;
    c.queryItems = Array.isArray(c.queryItems) ? c.queryItems : [];
    const label = labelOf(w);
    $("xbQAdd").addEventListener("click", () => {
      snapshot();
      const configId = `${Date.now()}${Math.floor(Math.random() * 1000)}`.slice(-16);
      c.queryItems.push({ configId, name: `${authored("Query")} ${c.queryItems.length + 1}`, useDataSource: null,
        outputDataSourceId: `${w.id}_output_${configId}`, spatialRelationUseDataSources: [] });
      changed(`A query was added to “${label}”. Not saved yet.`);
      drawSettings();
      $(`xbQName-${c.queryItems.length - 1}`)?.focus();
    });
    for (const b of document.querySelectorAll("#xbSettings [data-qremove]")) b.addEventListener("click", () => {
      snapshot();
      c.queryItems.splice(Number(b.dataset.qremove), 1);
      syncQueryOutputs(w, []);
      changed(`A query was removed from “${label}”. Not saved yet.`);
      drawSettings();
      $("xbQAdd")?.focus();
    });
    const choices = await layerChoices({ tables: true });
    if (!$("xbQAdd")) return;
    c.queryItems.forEach((q, i) => wireQuery(w, i, choices));
  }

  /**
   * What a Query reads and gives, written as Portal's builder writes it (format §5.14): its layers as `useDataSources`,
   * and for each query on a layer a result data source — `outputDataSources` on the widget, and an entry in the
   * experience's `dataSources` marked `isOutputFromWidget` — so the item opens in Portal's builder with its results.
   */
  function syncQueryOutputs(w, choices) {
    const items = (Array.isArray(w.config.queryItems) ? w.config.queryItems : []).filter(q => isObject(q) && isObject(q.useDataSource) && q.outputDataSourceId);
    const ds = raw().dataSources = isObject(raw().dataSources) ? raw().dataSources : {};
    const was = {};
    for (const [id, d] of Object.entries(ds)) if (isObject(d) && d.isOutputFromWidget && id.startsWith(`${w.id}_output_`)) { was[id] = d; delete ds[id]; }
    const uses = new Map();
    for (const q of items) {
      const use = q.useDataSource;
      if (!uses.has(use.dataSourceId)) uses.set(use.dataSourceId, { ...use });
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === use.dataSourceId);
      const before = was[q.outputDataSourceId] || {};
      const name = pick ? pick.label.split(" › ").pop() : String(before.sourceLabel || q.name || "");
      const url = pick ? pick.url : before.url;
      ds[q.outputDataSourceId] = { id: q.outputDataSourceId, label: `${name} result`, type: "FEATURE_LAYER", ...(url ? { url } : {}),
        originDataSources: [{ ...use }], isOutputFromWidget: true, sourceLabel: name };
    }
    w.useDataSources = [...uses.values()];
    w.outputDataSources = items.map(q => q.outputDataSourceId);
  }

  /** What the reader gets from a complete query, in one sentence (ux review 1 of §5.35). */
  function querySays(f, cond, listed, titled) {
    const name = f ? f.alias || f.name : "";
    // From the condition's English name, translated here: an option just redrawn may not be translated yet (ux review 2).
    const v0 = cond.value, en = fieldKind(f) === "NUMBER" && v0 === "IS" ? "Equals" : QUERY_CONDITION_NAMES[v0] || "";
    const how = en ? authored(en) : "";
    const by = titled ? `“${titled.alias || titled.name}”` : t("the layer's display field");
    const v = cond.value;
    // Written inside t(…), so the catalogue finds each sentence (tools/i18n.py reads the literals given to t).
    return t(v === "IS_ANY_OF" ? "The reader picks any of the layer's values of “{0}”. Condition: {1}. The features that match are listed, each titled by {2}."
      : v === "IS_BETWEEN" ? "The reader gives a range of “{0}”. Condition: {1}. The features that match are listed, each titled by {2}."
      : fieldKind(f) === "DATE" ? "The reader picks a date for “{0}”. Condition: {1}. The features that match are listed, each titled by {2}."
      : listed ? "The reader chooses one of the layer's values of “{0}”. Condition: {1}. The features that match are listed, each titled by {2}."
      : "The reader types a value of “{0}”. Condition: {1}. The features that match are listed, each titled by {2}.", name, how, by);
  }

  /** One query's fields: its layer's fields listed, and every change written back as the query item. */
  async function wireQuery(w, i, choices) {
    const c = w.config;
    const q = c.queryItems[i] || {};
    const name = $(`xbQName-${i}`), layer = $(`xbQLayer-${i}`), fieldEl = $(`xbQField-${i}`), cond = $(`xbQCond-${i}`);
    const list = $(`xbQList-${i}`), lbl = $(`xbQLabel-${i}`), hint = $(`xbQHint-${i}`), title = $(`xbQTitle-${i}`), says = $(`xbQSays-${i}`);
    if (!layer) {
      // Made elsewhere: its name is all that is edited here.
      name.addEventListener("change", () => { snapshot(); c.queryItems[i] = { ...q, name: name.value.trim() }; changed(""); });
      return;
    }
    name.addEventListener("input", () => { const l = $(`xbQLegend-${i}`); if (l) l.textContent = legendName(name.value, i); });
    const ask = X.queryAsk(q);
    const nowLayer = isObject(q.useDataSource) ? q.useDataSource.dataSourceId || "" : "";
    layer.innerHTML = choices.length
      ? options([["", t("Choose a layer")], ...choices.map(x => [`${x.dsId}-${x.layerId}`, x.label])], nowLayer)
      : `<option value="">${h(t("Add a map and choose its web map first"))}</option>`;
    fillQuerySelection(w, i, choices);
    let fields = [];
    const kindNow = () => fieldKind(fields.find(f => f.name === fieldEl.value));
    const fillConds = want => {
      const k = kindNow();
      const list2 = k ? queryConditions(k) : [];
      cond.innerHTML = options(list2, list2.some(([v]) => v === want) ? want : (list2[0] || [""])[0]);
      cond.disabled = !list2.length;
      const listable = k && k !== "DATE" && cond.value !== "IS_BETWEEN" && cond.value !== "IS_ANY_OF";
      list.disabled = !listable;
      // A condition that forces the box sets it for as long as it is chosen; leaving it gives the author's own back.
      list.checked = listable ? list.dataset.chosen === "1" : cond.value === "IS_ANY_OF";
    };
    list.addEventListener("change", () => { list.dataset.chosen = list.checked ? "1" : ""; });
    let all = [];
    const fillFields = async () => {
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layer.value);
      const info = pick ? await layerInfo(pick.url) : null;
      fields = ((info && info.fields) || []).filter(f => f && fieldKind(f));
      all = ((info && info.fields) || []).filter(f => f && f.type !== "esriFieldTypeGeometry");
      const nowField = fieldEl.value || (ask ? ask.field : "");
      fieldEl.innerHTML = options([["", t("Choose a field")], ...fields.map(f => [f.name, f.alias || f.name])], nowField);
      const nowTitle = title.value || (/^\{(.+)\}$/.exec(String(q.resultTitleExpression || "")) || [])[1] || "";
      title.innerHTML = options([["", t("The layer's display field")], ...all.map(f => [f.name, f.alias || f.name])], nowTitle);
      const sortEl = $(`xbQSort-${i}`);
      if (sortEl) sortEl.innerHTML = options([["", t("The layer's own order")], ...all.map(f => [f.name, f.alias || f.name])], sortEl.value || sortEl.dataset.now || "");
      fillConds(cond.value || (ask ? ask.condition : ""));
    };
    await fillFields();
    if (fieldEl.value && cond.value) says.textContent = querySays(fields.find(f => f.name === fieldEl.value), cond, list.checked && !list.disabled, all.find(f => f.name === title.value));
    const write = () => {
      snapshot();
      const old = c.queryItems[i] || {};
      const pick = choices.find(x => `${x.dsId}-${x.layerId}` === layer.value);
      const use = pick ? useOf(pick.dsId, pick.layerId) : null;
      says.textContent = "";
      if (!use || !fieldEl.value || !cond.value) {
        c.queryItems[i] = { ...old, name: name.value.trim(), useDataSource: use };
        delete c.queryItems[i].sqlExprObj;
        says.textContent = t("Choose a layer and a field; until then the reader is not offered this query.");
      } else {
        try {
          const made = X.queryItem({ widgetId: w.id, configId: old.configId || `${Date.now()}`, name: name.value.trim(), use,
            fieldName: fieldEl.value, kind: kindNow(), condition: cond.value, list: list.checked && !list.disabled,
            label: lbl.value.trim(), hint: hint.value.trim(), titleField: title.value });
          // What Studio does not edit — the results' fields, sorting, a spatial filter — is kept as it came.
          const keep = { ...old };
          delete keep.resultTitleExpression; delete keep.attributeFilterLabel;
          c.queryItems[i] = { ...keep, ...made };
          // A new item names no other layer's selection; the one set below the query is kept.
          if (Array.isArray(keep.spatialRelationUseDataSources)) c.queryItems[i].spatialRelationUseDataSources = keep.spatialRelationUseDataSources;
          says.textContent = querySays(fields.find(f => f.name === fieldEl.value), cond, list.checked && !list.disabled, all.find(f => f.name === title.value));
        } catch (e) {
          says.textContent = t("Not written: {0}", e.message);
          return;
        }
      }
      syncQueryOutputs(w, choices);
      changed(`The query “${name.value.trim() || t("Query")}” of “${labelOf(w)}” was changed. Not saved yet.`);
    };
    layer.addEventListener("change", async () => { fieldEl.value = ""; title.value = ""; await fillFields(); write(); fillQuerySelection(w, i, choices); });
    fieldEl.addEventListener("change", () => { fillConds(cond.value); write(); });
    cond.addEventListener("change", () => { fillConds(cond.value); write(); });
    for (const el of [list, lbl, hint, title, name]) el.addEventListener("change", write);
    // Its order and where it looks, written onto the query as they change; the rest of it is not touched.
    const at = () => (c.queryItems[i] = isObject(c.queryItems[i]) ? c.queryItems[i] : {});
    const sortEl = $(`xbQSort-${i}`), orderEl = $(`xbQOrder-${i}`);
    const writeSort = () => {
      snapshot();
      const qi = at();
      const rest = (Array.isArray(qi.sortOptions) ? qi.sortOptions : []).filter(isObject).slice(1);
      qi.sortOptions = sortEl.value ? [{ jimuFieldName: sortEl.value, order: orderEl.value }, ...rest] : rest;
      orderEl.disabled = !sortEl.value;
      changed(sortEl.value ? "The results' order was set. Not saved yet." : "The results come in the layer's own order. Not saved yet.");
    };
    if (sortEl) { orderEl.disabled = !sortEl.value && !sortEl.dataset.now; sortEl.addEventListener("change", writeSort); orderEl.addEventListener("change", writeSort); }
    const writeSpatial = () => {
      snapshot();
      const qi = at();
      const extent = $(`xbQExtent-${i}`).checked, draw = $(`xbQDraw-${i}`).checked;
      $(`xbQDrawBox-${i}`).hidden = !draw;
      qi.useSpatialFilter = extent || draw;
      qi.spatialFilterTypes = [...(extent ? [Q_EXTENT] : []), ...(draw ? [Q_DRAW] : [])];
      const shapes = [...document.querySelectorAll(`#xbSettings [data-qshape^="${i}:"]`)].filter(b => b.checked).map(b => b.dataset.qshape.split(":")[1]);
      qi.spatialInteractiveCreateToolTypes = shapes.length ? shapes : X.QUERY_SHAPES.slice();
      qi.spatialInteractiveEnableBuffer = $(`xbQBuf-${i}`).checked;
      const d = Number($(`xbQBufD-${i}`).value);
      qi.spatialInteractiveBufferDistance = Number.isFinite(d) && d >= 0 ? d : 0;
      qi.spatialInteractiveBufferUnit = $(`xbQBufU-${i}`).value;
      qi.spatialRelations = [$(`xbQRel-${i}`).value];
      // A distance only with its box, and how a result lies only where there is an area (ux round 91, A8).
      $(`xbQBufD-${i}`).disabled = $(`xbQBufU-${i}`).disabled = !qi.spatialInteractiveEnableBuffer;
      $(`xbQRel-${i}`).disabled = !qi.useSpatialFilter;
      changed(!qi.useSpatialFilter ? "The query looks everywhere. Not saved yet." : "Where the query looks was set. Not saved yet.");
    };
    for (const id of ["xbQExtent", "xbQDraw", "xbQBuf", "xbQBufD", "xbQBufU", "xbQRel"]) $(`${id}-${i}`)?.addEventListener("change", writeSpatial);
    for (const b of document.querySelectorAll(`#xbSettings [data-qshape^="${i}:"]`)) b.addEventListener("change", () => {
      // At least one shape stays offered: the last one ticked is not taken away.
      if (![...document.querySelectorAll(`#xbSettings [data-qshape^="${i}:"]`)].some(x => x.checked)) { b.checked = true; tell(t("At least one shape stays offered.")); return; }
      writeSpatial();
    });
  }

  // ------------------------------------------------------------------------------------------- the timeline

  const TL_UNITS = [["minute", "Minutes"], ["hour", "Hours"], ["day", "Days"], ["week", "Weeks"], ["month", "Months"], ["year", "Years"]];
  const TL_SPEEDS = [["SLOWEST", "Slowest"], ["SLOW", "Slow"], ["MEDIUM", "Medium"], ["FAST", "Fast"], ["FASTEST", "Fastest"]];
  const TL_ACCURACY = [["", "Same as the step"], ["year", "Years"], ["month", "Months"], ["day", "Days"], ["hour", "Hours"], ["minute", "Minutes"], ["second", "Seconds"]];

  /**
   * A Timeline's settings (ADR-361 §5.35 step 3, format §5.28): the web map's own time settings, or its own — the span
   * from the layers' first time to their last, a step, and whether each step shows its own time or all time up to it.
   */
  function timelineFields(c) {
    const own = c.honorTimeSettings !== true && isObject(c.timeSettings);
    const ts = isObject(c.timeSettings) ? c.timeSettings : {};
    const step = isObject(ts.stepLength) ? ts.stepLength : { val: 1, unit: "day" };
    const units = TL_UNITS.map(([v, l]) => [v, t(l)]);
    // The span's ends and how it is divided (ux review of step 3, left): the layers' own ends, today or a date; a
    // step length, or a number of equal steps.
    const bound = (spec, edge) => { const v = isObject(spec) ? spec.value : null; return v === "TODAY" ? "TODAY" : Number.isFinite(Number(v)) && v !== null && v !== "" ? "DATE" : edge; };
    const dateOf = spec => { const v = isObject(spec) ? Number(spec.value) : NaN; return Number.isFinite(v) && isObject(spec) && spec.value !== null && spec.value !== "" ? new Date(v).toISOString().slice(0, 10) : ""; };
    const from = bound(ts.startTime, "MIN"), to = bound(ts.endTime, "MAX");
    const byCount = !(isObject(ts.stepLength) && Number(ts.stepLength.val) > 0) && Number(ts.dividedCount) > 0;
    // Each end's choice takes the panel's width and its date box goes under it: side by side, the choice was cut to
    // "The layers' las" (ux round 95, M5). An empty date box says what is used until a date is chosen (m16).
    const ends = (id, which, edge, value, date, first, until) => `<div class="xbTlEnd">`
      + field(id, which, `<select id="${id}" aria-describedby="xbTlSpanSay">${options([[edge, first], ["TODAY", t("Today")], ["DATE", t("A date")]], value)}</select>`)
      + `<div id="${id}-box"${value === "DATE" ? "" : " hidden"}>` + field(`${id}-d`, which === "Begins at" ? "Start date" : "End date", `<input id="${id}-d" type="date" value="${h(date)}" aria-describedby="${id}-dh xbTlSpanSay">`)
      + `<p class="xbHint" id="${id}-dh"${date ? " hidden" : ""}>${h(until)}</p></div></div>`;
    return `<fieldset class="xbWhen"><legend>${h(t("Time settings"))}</legend>`
      + `<label class="xbCheck"><input id="xbSetTlHonor" type="checkbox"${own ? "" : " checked"} aria-describedby="xbSetTlHonor-hint"> ${h(t("Use the web map's time settings"))}</label>`
      + `<p class="xbHint" id="xbSetTlHonor-hint">${h(t("Uses the steps and speed set on the web map's time slider. If it has none: ten equal steps across the layers' time."))}</p>`
      + `<div id="xbTlOwn"${own ? "" : " hidden"}>`
      + ends("xbSetTlFrom", "Begins at", "MIN", from, dateOf(ts.startTime), t("The layers' first time"), t("Until a date is chosen, the layers' first time is used."))
      + ends("xbSetTlTo", "Ends at", "MAX", to, dateOf(ts.endTime), t("The layers' last time"), t("Until a date is chosen, the layers' last time is used."))
      + `<p class="xbHint" id="xbTlSpanSay" aria-live="polite"></p>`
      + field("xbSetTlBy", "Steps", `<select id="xbSetTlBy">${options([["LENGTH", t("A step length")], ["COUNT", t("A number of equal steps")]], byCount ? "COUNT" : "LENGTH")}</select>`)
      + `<div id="xbTlCountBox"${byCount ? "" : " hidden"}>` + field("xbSetTlCount", "Number of steps", `<input id="xbSetTlCount" type="number" min="1" max="1000" step="1" value="${h(Number(ts.dividedCount) > 0 ? Math.round(Number(ts.dividedCount)) : 10)}">`) + `</div>`
      + `<div class="xbTlStepRow" id="xbTlLengthBox"${byCount ? " hidden" : ""}>` + field("xbSetTlStep", "Step length", `<input id="xbSetTlStep" type="number" min="1" max="1000" step="1" value="${h(Number(step.val) || 1)}">`)
      + field("xbSetTlUnit", "Step unit", `<select id="xbSetTlUnit">${options(units, TL_UNITS.some(([v]) => v === step.unit) ? step.unit : "day")}</select>`) + `</div>`
      + field("xbSetTlShow", "Each step shows", `<select id="xbSetTlShow">${options([["CURRENT", t("Only that step")], ["CUMULATIVE", t("Everything up to that step")]], ts.timeDisplayStrategy === "CUMULATIVE" ? "CUMULATIVE" : "CURRENT")}</select>`)
      + field("xbSetTlSpeed", "Speed", `<select id="xbSetTlSpeed">${options(TL_SPEEDS.map(([v, l]) => [v, t(l)]), TL_SPEEDS.some(([v]) => v === ts.speed) ? ts.speed : "MEDIUM")}</select>`)
      + `</div></fieldset>`
      + field("xbSetTlAccuracy", "Date precision", `<select id="xbSetTlAccuracy">${options(TL_ACCURACY.map(([v, l]) => [v, t(l)]), c.enableDisplayAccuracy === false ? "" : c.displayAccuracy || "")}</select>`)
      + `<label class="xbCheck"><input id="xbSetTlPlay" type="checkbox"${c.enablePlayControl !== false ? " checked" : ""}> ${h(t("Show Play button"))}</label>`
      + `<label class="xbCheck"><input id="xbSetTlAuto" type="checkbox"${c.autoPlay === true ? " checked" : ""}${c.enablePlayControl === false ? " disabled" : ""} aria-describedby="xbSetTlAuto-hint"> ${h(t("Play on open"))}</label>`
      + `<p class="xbHint" id="xbSetTlAuto-hint">${h(t("Skipped for readers who turned on reduced motion. Needs the Play button."))}</p>`
      + `<label class="xbCheck"><input id="xbSetTlLoop" type="checkbox"${c.LoopContinuously === true ? " checked" : ""}> ${h(t("Loop after the last step"))}</label>`
      + `<label class="xbCheck"><input id="xbSetTlFilter" type="checkbox"${c.applyFilteringByDefault !== false ? " checked" : ""}> ${h(t("Show only the chosen time on open"))}</label>`;
  }

  function wireTimeline(w, on) {
    const c = w.config;
    const ts = () => (c.timeSettings = isObject(c.timeSettings) ? c.timeSettings
      : { speed: "MEDIUM", layerList: null, startTime: { value: "MIN" }, endTime: { value: "MAX" }, timeDisplayStrategy: "CURRENT",
        accuracy: "day", stepLength: { val: 1, unit: "day" }, dividedCount: null });
    on("xbSetTlHonor", "change", el => {
      c.honorTimeSettings = el.checked;
      if (!el.checked) ts();
      $("xbTlOwn").hidden = el.checked;
    });
    on("xbSetTlStep", "change", el => {
      const n = Math.min(1000, Math.max(1, Math.round(Number(el.value) || 1)));
      el.value = n;
      ts().stepLength = { val: n, unit: $("xbSetTlUnit").value };
    });
    // A dated end is read as that day at midnight UTC, as the layers' times are; one not after the start is said.
    const spanSay = () => {
      const a = $("xbSetTlFrom"), b = $("xbSetTlTo"), say = $("xbTlSpanSay");
      if (!a || !b || !say) return;
      // Today is a day too: compared as one, where the old test let it through (ux round 95, M6). The layers' own
      // ends are not known here and are not compared.
      const lo = timeEnd(a.value, $("xbSetTlFrom-d").value), hi = timeEnd(b.value, $("xbSetTlTo-d").value);
      const wrong = lo !== null && hi !== null && hi <= lo;
      if (wrong) {
        say.className = "xbFieldError xbWarnLine";
        say.innerHTML = `<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M8 1.5 15 14H1z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/><path d="M8 6v4M8 11.6v.4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`
          + `<span>${h(t("The end is not after the start, so the Timeline would have nothing to step through."))}</span>`;
      } else { say.className = "xbHint"; say.textContent = ""; }
      for (const [sel, box] of [[a, $("xbSetTlFrom-d")], [b, $("xbSetTlTo-d")]]) {
        if (box) box.setAttribute("aria-invalid", String(wrong && sel.value === "DATE"));
        sel.setAttribute("aria-invalid", String(wrong && sel.value === "TODAY"));
      }
    };
    const timeEnd = (kind, date) => (kind === "DATE" ? (Number.isFinite(Date.parse(date)) ? Date.parse(date) : null)
      : kind === "TODAY" ? Date.parse(new Date().toISOString().slice(0, 10)) : null);
    for (const [id, key, edge] of [["xbSetTlFrom", "startTime", "MIN"], ["xbSetTlTo", "endTime", "MAX"]]) {
      const store = () => {
        const kind = $(id).value, ms = Date.parse($(`${id}-d`).value);
        ts()[key] = kind === "DATE" ? (Number.isFinite(ms) ? { value: ms } : { value: edge }) : { value: kind };
        $(`${id}-dh`).hidden = Number.isFinite(ms);
        spanSay();
      };
      on(id, "change", el => { $(`${id}-box`).hidden = el.value !== "DATE"; store(); });
      on(`${id}-d`, "change", store);
    }
    on("xbSetTlBy", "change", el => {
      const count = el.value === "COUNT";
      $("xbTlCountBox").hidden = !count; $("xbTlLengthBox").hidden = count;
      if (count) { ts().stepLength = null; ts().dividedCount = Math.min(1000, Math.max(1, Math.round(Number($("xbSetTlCount").value) || 10))); }
      else { ts().dividedCount = null; ts().stepLength = { val: Math.max(1, Number($("xbSetTlStep").value) || 1), unit: $("xbSetTlUnit").value }; }
    });
    // A number typed is held to 1 to 1,000; only an empty box is the default ten (ux round 95, m15).
    on("xbSetTlCount", "change", el => {
      const v = el.value.trim() === "" ? NaN : Number(el.value);
      const n = Number.isFinite(v) ? Math.min(1000, Math.max(1, Math.round(v))) : 10;
      el.value = n;
      ts().dividedCount = n; ts().stepLength = null;
    });
    spanSay();
    on("xbSetTlUnit", "change", el => { ts().stepLength = { val: Math.max(1, Number($("xbSetTlStep").value) || 1), unit: el.value }; ts().accuracy = el.value; });
    on("xbSetTlShow", "change", el => { ts().timeDisplayStrategy = el.value; });
    on("xbSetTlSpeed", "change", el => { ts().speed = el.value; });
    on("xbSetTlAccuracy", "change", el => { c.enableDisplayAccuracy = !!el.value; if (el.value) c.displayAccuracy = el.value; else delete c.displayAccuracy; });
    on("xbSetTlPlay", "change", el => { c.enablePlayControl = el.checked; if (!el.checked) c.autoPlay = false; const a = $("xbSetTlAuto"); if (a) { a.disabled = !el.checked; if (!el.checked) a.checked = false; } });
    on("xbSetTlAuto", "change", el => { c.autoPlay = el.checked; });
    on("xbSetTlLoop", "change", el => { c.LoopContinuously = el.checked; });
    on("xbSetTlFilter", "change", el => { c.applyFilteringByDefault = el.checked; });
  }

  // ------------------------------------------------------------------------------------------- the date filter

  /**
   * A Date Filter's settings (ADR-361 §5.35 step 3, format §5.29): one day or a range, at once or on Apply, the day it
   * opens on, and its layers — each with the date field it filters by and, for features that last, their end field.
   * One that follows its maps' layers (`addSourceByData: false`), as Portal's builder can make, keeps them as they came.
   */
  function dateFilterFields(c) {
    const range = c.selectionMode === "RANGE";
    const dd = c.defaultDay;
    const opens = range ? (Array.isArray(dd) && dd[1] === "TODAY" ? "TODAY" : "") : dd === "TODAY" ? "TODAY" : "";
    return field("xbSetDfMode", "The reader chooses", `<select id="xbSetDfMode">${options([["SINGLE", t("One day")], ["RANGE", t("A range of days")]], range ? "RANGE" : "SINGLE")}</select>`)
      + field("xbSetDfOpens", "On open, show", `<select id="xbSetDfOpens">${options([["", t("Every day")], ["TODAY", range ? t("Every day up to today") : t("Today only")]], opens)}</select>`)
      + field("xbSetDfStyle", "Shown as", `<select id="xbSetDfStyle">${options([["INPUT", t("Date boxes")], ["INLINE", t("A calendar on the page")]], c.filterStyle === "INLINE" ? "INLINE" : "INPUT")}</select>`)
      + `<label class="xbCheck"><input id="xbSetDfAuto" type="checkbox"${c.autoApply !== false ? " checked" : ""} aria-describedby="xbSetDfAuto-hint"> ${h(t("Filters as soon as a day is chosen"))}</label>`
      + `<p class="xbHint" id="xbSetDfAuto-hint">${h(t("Otherwise the reader presses Apply."))}</p>`
      + (c.addSourceByData === false
        ? `<p class="xbHint">${h(t("Its layers were chosen on its maps in another builder; they are kept as they are."))}</p>`
        : `<fieldset class="xbWhen"><legend>${h(t("Layers to filter"))}</legend><p class="xbHint" id="xbDfLayersHint">${h(t("Give a layer a date field to filter it."))}</p>`
          + `<div id="xbDfLayers"><p class="xbHint">${h(t("Loading the layers…"))}</p></div></fieldset>`);
  }

  function wireDateFilter(w, on) {
    const c = w.config;
    on("xbSetDfMode", "change", el => {
      c.selectionMode = el.value;
      const today = $("xbSetDfOpens") && $("xbSetDfOpens").value === "TODAY";
      c.defaultDay = el.value === "RANGE" ? (today ? ["", "TODAY"] : ["", ""]) : today ? "TODAY" : null;
      drawSettings();
      $("xbSetDfMode")?.focus();
    });
    on("xbSetDfOpens", "change", el => {
      const today = el.value === "TODAY";
      c.defaultDay = c.selectionMode === "RANGE" ? ["", today ? "TODAY" : ""] : today ? "TODAY" : null;
    });
    on("xbSetDfAuto", "change", el => { c.autoApply = el.checked; });
    // A calendar needs about 340 px: a placed widget shorter than that grows to it, as far as the page goes, so the
    // calendar is not drawn cut off in a frame of the date boxes' size (found on its first render).
    on("xbSetDfStyle", "change", el => {
      c.filterStyle = el.value;
      if (el.value !== "INLINE") return;
      const shield = $(`xbShield-${w.id}`);
      const cell = shield && shield.closest(".xbWidget") ? shield.closest(".xbWidget").parentElement : null;
      const at = placeOf(w.id);
      if (!cell || !at || cell.parentElement.dataset.layoutType !== "FIXED") return;
      const host = cell.parentElement.getBoundingClientRect().height;
      if (!host || cell.getBoundingClientRect().height >= 340) return;
      const r = rectOf(cell);
      X.placeAt(at.el, { ...r, h: Math.max(r.h, Math.min((340 / host) * 100, 100 - r.t)) });
    });
    if (c.addSourceByData !== false) dateFilterLayersOf(w);
  }

  /** The web maps' layers, each with a date field and an end field to choose; a change writes the layer list. */
  async function dateFilterLayersOf(w) {
    const c = w.config;
    const host = $("xbDfLayers");
    const choices = await layerChoices({ tables: true });
    if ($("xbDfLayers") !== host) return;
    if (!choices.length) { host.innerHTML = `<p class="xbHint">${h(t("Add a map and choose its web map first"))}</p>`; return; }
    const list = Array.isArray(c.layerConfigList) ? c.layerConfigList : (c.layerConfigList = []);
    const rows = [];
    for (const [i, x] of choices.entries()) {
      const info = await layerInfo(x.url).catch(() => null);
      if ($("xbDfLayers") !== host) return;
      const dates = ((info && info.fields) || []).filter(f => f && fieldKind(f) === "DATE");
      if (!dates.length) continue;
      const dsId = `${x.dsId}-${x.layerId}`;
      const now = list.find(l => isObject(l) && isObject(l.useDataSource) && l.useDataSource.dataSourceId === dsId) || {};
      const opts = [["", t("Not filtered")], ...dates.map(f => [f.name, f.alias || f.name])];
      const ends = [["", t("None")], ...dates.map(f => [f.name, f.alias || f.name])];
      rows.push(`<fieldset class="xbDfLayer" data-ds="${h(dsId)}" data-i="${i}"><legend>${h(x.label)}</legend>`
        + field(`xbDfStart-${i}`, "Date field", `<select id="xbDfStart-${i}" data-df="start">${options(opts, now.startField || "")}</select>`)
        + field(`xbDfEnd-${i}`, "End date field", `<select id="xbDfEnd-${i}" data-df="end"${now.startField ? "" : " disabled"}>${options(ends, now.endField || "")}</select>`, "Leave as None when each feature is a single moment.")
        + `</fieldset>`);
    }
    host.innerHTML = rows.length ? rows.join("") : `<p class="xbHint">${h(t("None of the web map's layers has a date field."))}</p>`;
    for (const fs of host.querySelectorAll(".xbDfLayer")) {
      const v = fs.querySelector('[data-df="start"]').value;
      for (const op of fs.querySelector('[data-df="end"]').options) op.hidden = !!op.value && op.value === v;
    }
    const write = () => {
      snapshot();
      const next = [];
      for (const fs of host.querySelectorAll(".xbDfLayer")) {
        const start = fs.querySelector('[data-df="start"]'), end = fs.querySelector('[data-df="end"]');
        end.disabled = !start.value;
        const keepEnd = end.value !== start.value ? end.value : "";
        for (const op of end.options) op.hidden = !!op.value && op.value === start.value;
        end.value = keepEnd;
        if (!start.value) continue;
        const x = choices[Number(fs.dataset.i)];
        next.push({ useDataSource: useOf(x.dsId, x.layerId), startField: start.value, endField: end.value || null });
      }
      c.layerConfigList = next;
      c.addSourceByData = true;
      w.useDataSources = next.map(l => ({ ...l.useDataSource }));
      changed(`The layers of “${labelOf(w)}” were changed. Not saved yet.`);
    };
    for (const s of host.querySelectorAll("select")) s.addEventListener("change", write);
  }

  // ------------------------------------------------------------------------------------------- languages

  /**
   * The languages Experience Builder writes an experience in (format §5.26), by the names it gives them. Studio's
   * builder offers these; a language an item came with that is not among them is kept and listed.
   */
  const LOCALES = ["ar", "bg", "bs", "ca", "cs", "da", "de", "el", "en", "es", "et", "fi", "fr", "he", "hi", "hr", "hu", "id", "it", "ja",
    "ko", "lt", "lv", "nb", "nl", "pl", "pt-BR", "pt-PT", "ro", "ru", "sk", "sl", "sr", "sv", "th", "tr", "uk", "vi", "zh-CN", "zh-HK", "zh-TW"];

  /** A language's name as Experience Builder lists it, "Español / Spanish": its own name, then English's. */
  function localeLabel(v, forItem = false) {
    let own = v, en = v;
    try { own = new Intl.DisplayNames([v], { type: "language" }).of(v) || v; } catch { /* an old browser */ }
    // Its second name in the page's language, not always English (ux review of §5.35 step 2); written into the item, in English.
    try { en = new Intl.DisplayNames([forItem ? "en" : document.documentElement.lang || "en"], { type: "language" }).of(v) || v; } catch { /* an old browser */ }
    own = own.charAt(0).toLocaleUpperCase(v) + own.slice(1);
    return own === en ? own : `${own} / ${en}`;
  }

  /** The words of each language read or typed in this visit, by locale: `{ key: text }`, and which were changed. */
  const words = new Map();
  const wordsChanged = new Set();

  async function wordsOf(locale) {
    if (words.has(locale)) return words.get(locale);
    const base = `/sharing/rest/content/items/${encodeURIComponent(page.itemId)}/resources/`;
    let w = null;
    for (const where of [`draft/translations/${locale}.json`, `translations/${locale}.json`]) {
      try { w = await page.api(base + where); if (isObject(w)) break; } catch { w = null; }
    }
    words.set(locale, isObject(w) ? w : {});
    return words.get(locale);
  }

  function languageSettings() {
    const langs = X.languagesOf(raw());
    const have = new Set(langs.list.map(l => l.value));
    const all = [...new Set([...LOCALES, ...have])];
    // By the name in the page's language — the second half of "Español / Spanish" (second ux round).
    const uiName = v => { const l = localeLabel(v); return l.includes(" / ") ? l.split(" / ").pop() : l; };
    const byName = (a, b) => uiName(a).localeCompare(uiName(b), document.documentElement.lang || undefined);
    const others = langs.list.filter(l => l.value !== langs.main);
    const box = v => `<label class="xbCheck" translate="no" data-name="${h(localeLabel(v).toLocaleLowerCase())}"><input type="checkbox" data-locale="${h(v)}"${have.has(v) ? " checked" : ""}> ${h(localeLabel(v))}</label>`;
    const chosen = all.filter(v => v !== langs.main && have.has(v)).sort(byName);
    const rest = all.filter(v => v !== langs.main && !have.has(v)).sort(byName);
    return `<fieldset class="xbWhen xbLangSet"><legend>${h(t("The experience's languages"))}</legend>`
      + field("xbSetLangMain", "Written in", `<select id="xbSetLangMain" translate="no">${options([...all].sort(byName).map(v => [v, localeLabel(v)]), langs.main)}</select>`,
        "The language its pages are written in here.")
      + `<p class="xbHint" id="xbSetLangAlso-hint">${h(t("Also offered in: {0} chosen.", chosen.length))}</p>`
      + field("xbSetLangFind", "Find a language", `<input id="xbSetLangFind" type="search" autocomplete="off">`)
      + `<p class="xbHint" id="xbSetLangNone" role="status"></p>`
      + `<div class="xbLangChecks" role="group" aria-labelledby="xbSetLangAlso-hint">`
      + chosen.map(box).join("") + (chosen.length && rest.length ? `<hr class="xbLangRule">` : "") + rest.map(box).join("")
      + `</div></fieldset>`
      + (others.length
        ? `<fieldset class="xbWhen xbLangSet"><legend>${h(t("Its words in another language"))}</legend>`
          + field("xbSetLangWords", "Language", `<select id="xbSetLangWords" translate="no">${options(others.map(l => [l.value, localeLabel(l.value)]), others[0].value)}</select>`)
          + `<div id="xbLangWords" aria-live="polite"><p class="xbHint">${h(t("Loading its words…"))}</p></div></fieldset>`
        : `<p class="xbHint">${h(t("Offer a second language to write the experience's words in it."))}</p>`);
  }

  function wireLanguages(before) {
    const setList = list => { raw().translations = list.map(v => ({ value: v, label: localeLabel(v, true) })); };
    const now = () => X.languagesOf(raw());
    $("xbSetLangMain")?.addEventListener("change", e => {
      before();
      const main = e.target.value;
      raw().mainLocale = main;
      setList([main, ...now().list.map(l => l.value).filter(v => v !== main)]);
      changed(t("The experience is written in {0}. Not saved yet.", localeLabel(main)));
      drawSettings();
      $("xbSetLangMain")?.focus();
    });
    for (const box of $("xbSettings").querySelectorAll("[data-locale]")) box.addEventListener("change", () => {
      before();
      const v = box.dataset.locale;
      const list = now().list.map(l => l.value).filter(x => x !== v);
      if (box.checked) list.push(v);
      setList(list);
      changed(t(box.checked ? "{0} is offered. Not saved yet." : "{0} is no longer offered; its words are kept with the item. Not saved yet.", localeLabel(v)));
      drawSettings();
      $("xbSettings").querySelector(`[data-locale="${CSS.escape(v)}"]`)?.focus();
    });
    $("xbSetLangFind")?.addEventListener("input", e => {
      const q = e.target.value.trim().toLocaleLowerCase();
      let seen = 0;
      for (const l of $("xbSettings").querySelectorAll(".xbLangChecks label")) {
        l.hidden = !!q && !l.dataset.name.includes(q) && !l.querySelector("input").dataset.locale.toLowerCase().startsWith(q);
        if (!l.hidden) seen++;
      }
      $("xbSetLangNone").textContent = seen ? "" : t("No language matches “{0}”.", e.target.value.trim());
    });
    const sel = $("xbSetLangWords");
    if (!sel) return;
    const fill = async () => {
      const locale = sel.value;
      const box = $("xbLangWords");
      const have = await wordsOf(locale);
      if ($("xbSetLangWords") !== sel || sel.value !== locale) return;
      const texts = X.translatableTexts(raw());
      if (!texts.length) { box.innerHTML = `<p class="xbHint">${h(t("Nothing here has words to translate yet."))}</p>`; return; }
      // Grouped by the widget or page they belong to, each with its words as written here above its field (ux review).
      const groups = new Map();
      texts.forEach((x, i) => {
        const g = x.widget || `page:${x.page}`;
        if (!groups.has(g)) groups.set(g, []);
        groups.get(g).push([x, i]);
      });
      const WHAT = { label: "Name", text: "Words", query: "A query's name", page: "Name" };
      box.innerHTML = `<p class="xbHint">${h(t("Left empty, the reader sees the words as they are written here."))}</p>`
        + [...groups.entries()].map(([g, rows]) => {
          const wd = g.startsWith("page:") ? null : raw().widgets[g];
          const kn = wd ? X.kindName(X.kindOf(wd.uri)) : "", wl = wd ? D.stripTags(wd.label || "") : "";
          const title = wd ? (wl && wl !== kn ? `${kn} · ${wl}` : kn) : t("The page “{0}”", D.stripTags((raw().pages[g.slice(5)] || {}).label || "") || g.slice(5));
          return `<fieldset class="xbLangGroup"><legend translate="no"><bdi>${h(title)}</bdi></legend>` + rows.map(([x, i]) => {
            const shown = x.what === "text" ? X.textLines(x.text) : x.text;
            const kept = typeof have[x.key] === "string" ? (x.what === "text" ? X.textLines(have[x.key]) : have[x.key]) : "";
            const id = `xbLangW-${i}`;
            const control = x.what === "text"
              ? `<textarea id="${id}" rows="2" lang="${h(locale)}" data-key="${h(x.key)}" aria-describedby="${id}-was" translate="no">${h(kept)}</textarea>`
              : `<input id="${id}" type="text" lang="${h(locale)}" data-key="${h(x.key)}" value="${h(kept)}" aria-describedby="${id}-was" translate="no">`;
            return `<div class="xbField"><label for="${id}">${h(t(WHAT[x.what] || "Words"))}</label>`
              + `<p class="xbHint xbLangWas" id="${id}-was" translate="no"><bdi>${h(shown.replace(/\s+/g, " ").slice(0, 160))}</bdi></p>${control}</div>`;
          }).join("") + `</fieldset>`;
        }).join("");
      for (const el of box.querySelectorAll("[data-key]")) el.addEventListener("change", () => {
        const x = texts.find(y => y.key === el.dataset.key);
        const value = el.value.trim();
        const map = words.get(locale);
        if (!value) map[x.key] = "";
        else if (x.what === "text") {
          // Its words in the original's paragraphs, size and alignment (format §5.26: a Text's translation is HTML).
          const size = (/font-size:\s*(\d+)px/.exec(x.text) || [])[1] || "";
          const align = (/text-align:\s*(left|center|right|start|end)/.exec(x.text) || [])[1] || "";
          map[x.key] = X.textHtml(value, size, align === "left" ? "start" : align === "right" ? "end" : align);
        } else map[x.key] = value;
        wordsChanged.add(locale);
        changed(t("Words in {0} changed. Not saved yet.", localeLabel(locale)), false);
      });
    };
    sel.addEventListener("change", fill);
    fill();
  }

  /** Each language whose words changed, as the resources Experience Builder keeps them: the draft's, and on publishing the published ones. */
  async function saveWords(published) {
    for (const locale of wordsChanged) {
      const text = JSON.stringify(words.get(locale) || {});
      const path = op => `/sharing/rest/content/users/${encodeURIComponent(owner())}/items/${encodeURIComponent(page.itemId)}/${op}`;
      for (const prefix of published ? ["draft/translations", "translations"] : ["draft/translations"]) {
        const params = { f: "json", resourcesPrefix: prefix, fileName: `${locale}.json`, text };
        try { await page.api(path("updateResources"), params, { method: "POST" }); }
        catch (e) { if (e.status === 404 || e.status === 409 || e.status === 400) await page.api(path("addResources"), params, { method: "POST" }); else throw e; }
      }
    }
    if (published) wordsChanged.clear();
  }

  // ------------------------------------------------------------------------------------------- saving

  const owner = () => (S.item && S.item.owner) || (S.me && S.me.name) || "";

  /** Save: the draft as the resource config/config.json, added the first time and replaced after (format §1). */
  let over = false;       // whether the author was told somebody else changed the draft, and may write over that
  async function save(quiet = false) {
    if (busy) return false;
    busy = true;
    $("xbSave").setAttribute("aria-busy", "true");
    if (!quiet) tell("Saving…");
    const text = JSON.stringify(raw());
    const path = op => `/sharing/rest/content/users/${encodeURIComponent(owner())}/items/${encodeURIComponent(page.itemId)}/${op}`;
    const params = { f: "json", resourcesPrefix: "config", fileName: "config.json", text };
    try {
      // Two people, or two tabs: the second to save is told before the first one's work is written over.
      if (!over) {
        let now = null;
        try { now = await page.api(`/sharing/rest/content/items/${encodeURIComponent(page.itemId)}/resources/config/config.json`); }
        catch (e) { if (e.status !== 404 && e.status !== 400) throw e; }
        if (now && now.pages && !window.GraticulaDashboardPage.same(now, S.draftRead)) {
          over = true;
          tell("Not saved: this experience was changed in another tab or by someone else since you opened it. Press Save again to put yours in its place, or reload the page to go on from theirs.", true);
          return false;
        }
      }
      try { await page.api(path(S.hasDraft ? "updateResources" : "addResources"), params, { method: "POST" }); }
      catch (e) {
        // Another tab may have added it, or a draft may have gone: the other call, once.
        if (e.status === 409 || e.status === 404) await page.api(path(S.hasDraft ? "addResources" : "updateResources"), params, { method: "POST" });
        else throw e;
      }
      await saveWords(false);
      S.hasDraft = true;
      S.draftRead = JSON.parse(text);
      over = false;
      dirty = false;
      sayState();
      if (!quiet) tell("Saved as a draft. Publish it for the people you shared it with to see it.");
      return true;
    } catch (e) {
      tell(`Not saved: ${String(e.message).replace(/\.+$/, "")}. Try again.`, true);
      return false;
    } finally { busy = false; $("xbSave").removeAttribute("aria-busy"); }
  }

  /** Publish: the draft saved, then written as the item's data with the keywords that say it is published (format §1). */
  async function publish() {
    if (!(await save(true))) return;
    busy = true;
    $("xbPublish").setAttribute("aria-busy", "true");
    tell("Publishing…");
    try {
      const v = raw().exbVersion || "1.17.0";
      const keep = (S.item.typeKeywords || []).filter(k => !/^status: /i.test(k) && !/^publishVersion:/i.test(k));
      const keywords = [...new Set([...keep, FORMAT.exb, FORMAT.web, FORMAT.published, FORMAT.version + v])];
      await page.api(`/sharing/rest/content/users/${encodeURIComponent(owner())}/items/${encodeURIComponent(page.itemId)}/update`,
        { f: "json", text: JSON.stringify(raw()), typeKeywords: keywords.join(",") }, { method: "POST" });
      await saveWords(true);
      S.item.typeKeywords = keywords;
      S.published = true;
      S.publishedText = JSON.stringify(raw());
      dirty = false;
      sayState();
      tell("Published. The people you shared it with see this version now.");
    } catch (e) {
      tell(`Not published: ${String(e.message).replace(/\.+$/, "")}. The draft is saved.`, true);
    } finally { busy = false; $("xbPublish").removeAttribute("aria-busy"); }
  }

  window.GraticulaExperienceBuilder = { open, addWidget, removeWidget, get chosen() { return chosen; } };
})();
