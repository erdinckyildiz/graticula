// The web map viewer's behaviour — ADR-079. OpenLayers, vendored; nothing reaches a CDN.
//
// Addressed as `?id=<32 hex>` for a saved map, or `?service=<folder/name>[&layer=<n>]` for a new,
// unsaved map that starts with that service in it.
//
// <b>The document is the state.</b> The page holds the ArcGIS Web Map JSON it was given and edits the
// fields it understands in place — a layer's visibility, opacity, order and filter, the basemap, the
// initial view — so a map saved by ArcGIS Pro and saved again here keeps every field this page never
// reads (ADR-079 §5.2). Nothing is rebuilt from a model of our own.
//
// <b>No name here may repeat one in ground.js</b>, which is loaded first on the same page: two
// top-level declarations of one name in the shared lexical scope is a SyntaxError raised while
// parsing, and the whole file silently does nothing — view.js lost four days to exactly that.

const WM_QUERY = new URLSearchParams(location.search);
const WM_MERCATOR = "EPSG:3857";
const WM_WORLD = [-20037508.342789244, -20037508.342789244, 20037508.342789244, 20037508.342789244];

/** Features drawn per request for a feature layer, per view; more than this is said, not drawn. */
const WM_DRAW_LIMIT = 2000;

/**
 * The most features one layer keeps once it has been moved over: past this the farthest from the view go first. A cut
 * layer is asked again for every view, and what earlier views drew stays until then — ArcGIS Map Viewer keeps what it
 * read in the same way — so panning back finds the map already drawn, and memory has a bound (owner, 2026-11-04).
 */
const WM_KEEP_LIMIT = 50000;

/** Lets go of the features farthest from a view's centre until the source holds at most WM_KEEP_LIMIT. */
function wmKeepNearest(source, extent) {
  const all = source.getFeatures();
  if (all.length <= WM_KEEP_LIMIT) return;
  const [cx, cy] = ol.extent.getCenter(extent);
  const away = feature => {
    const [x, y] = ol.extent.getCenter(feature.getGeometry().getExtent());
    return (x - cx) * (x - cx) + (y - cy) * (y - cy);
  };
  const farthest = all.map(feature => [away(feature), feature]).sort((a, b) => b[0] - a[0]);
  source.removeFeatures(farthest.slice(0, all.length - WM_KEEP_LIMIT).map(([, feature]) => feature));
}

/** How far past a visible range's bound still counts as inside it — rounding, not a wider range. */
const WM_RANGE_SLACK = 1.001;

/** Colours for layers whose document carries no renderer, by position in the map. */
const WM_PALETTE = ["#b8422e", "#1f5fa8", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157", "#a63a6b"];

const wm$ = id => document.getElementById(id);

function wmEscape(value) {
  return String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

// ----------------------------------------------------------------------------- the session
//
// A GET carries the session cookie on its own; a write needs the bearer token the console keeps in
// sessionStorage, because the server honours the cookie for GET and HEAD only.

let wmToken = (() => {
  try { return sessionStorage.getItem("gis-token"); } catch { return null; }
})();

/**
 * Trades the browsing cookie for a token of this tab's own — ADR-023 §4c, as the console does.
 *
 * <b>Because this page is reached from the services directory</b>, often in a new tab, and
 * `sessionStorage` is per tab: a reader signed in there holds the cookie and no token, and would be
 * told to sign in again to save a map they can already see. The server exchanges only for a request
 * the browser marks same-origin.
 */
async function wmExchangeSession() {
  try {
    const response = await fetch("/rest/auth/session", { method: "POST", credentials: "same-origin" });
    if (!response.ok) return false;
    const body = await response.json();
    if (!body || typeof body.token !== "string" || !body.token) return false;
    wmToken = body.token;
    try { sessionStorage.setItem("gis-token", wmToken); } catch { /* private mode: this tab keeps it */ }
    return true;
  } catch {
    return false;
  }
}

/** Who is looking: filled from /rest/whoami before the map is drawn. */
let wmMe = { authenticated: false, name: null, privileges: new Set() };

/**
 * A request to this server, answering the parsed body or throwing an Error with the server's own
 * sentence and the status beside it.
 *
 * <b>ArcGIS refusals arrive inside a 200</b> — `{ error: { code, message } }` — so both shapes are
 * failures here, and the envelope's code becomes the status a caller reads.
 */
async function wmFetch(url, options = {}) {
  const headers = { Accept: "application/json", ...(options.headers || {}) };
  if (wmToken) headers.Authorization = "Bearer " + wmToken;

  const response = await fetch(url, { ...options, headers });
  const text = await response.text();
  let body = null;
  try { body = text ? JSON.parse(text) : null; } catch { /* not JSON */ }

  const envelope = body && typeof body === "object" && body.error;

  if (!response.ok || envelope) {
    const failure = new Error(
      (envelope && envelope.message) || `${response.status} ${response.statusText || ""}`.trim());
    failure.status = (envelope && Number(envelope.code)) || response.status;
    throw failure;
  }

  return body;
}

const wmJson = value => JSON.stringify(value);

// ----------------------------------------------------------------------------- the page state

const wmState = {
  id: null,                 // the saved map's id, or null while unsaved
  meta: { title: "Untitled map", snippet: "", sharing: "private", owner: null, manages: true, mine: true },
  doc: null,                // the Web Map document — the one source of truth for what is drawn
  dirty: false,             // changed since opened or saved
};

/** What the page knows about each operational layer, keyed by the layer's own JSON object. */
const wmRuntime = new WeakMap();

/** ADR-259: the open right-hand tool and the selected layer's id; the layer whose ⋯ menu is open. */
const wmSide = { tool: null, layer: null };
let wmMenuOpen = null;

/** How many times something has been said in the header — see wmOpen. */
let wmSpoken = 0;

/** wmSpoken when the summary was last said, so a late basemap failure can correct it and nothing newer. */
let wmSummarySpoken = -1;

function wmSay(text, bad = false) {
  // Every sentence counts, not only an action's summary: identify's "Asking 1 layer…" was written over by the
  // summary at the end of opening as surely as a removal's line was (CI on main, 2026-10-15).
  wmSpoken++;
  const line = wm$("status");
  line.textContent = text;
  line.style.color = bad ? "var(--alert)" : "";
}

function wmSayIn(id, text, bad = false) {
  const line = wm$(id);
  if (!line) return;
  line.textContent = text;
  line.classList.toggle("bad", bad);
  // A layer tool's sentence is written to the Layers panel's status; while that panel is not shown — closed, or given
  // up for the right panel — a live region there is not read, so the right panel's own region says it (UX review of
  // ADR-313, 2026-11-22, finding 7: what else carries this). That region is beside #layerTool, never redrawn.
  if (id === "layersStatus" && !line.getClientRects().length) {
    const side = wm$("layerToolSays");
    if (side && !side.closest("[hidden]")) side.textContent = text;
  }
}

function wmMarkDirty() {
  wmState.dirty = true;
  wmDrawSaved();
}

function wmDrawSaved() {
  const saved = wm$("saved");
  saved.textContent = !wmState.id
    ? "Not saved"
    : wmState.dirty ? "Unsaved changes" : "Saved";
  saved.classList.toggle("dirty", !wmState.id || wmState.dirty);
  // <b>Not for a reader who cannot save — the UI sweep of 2026-11-02.</b> A signed-out visitor to a public map was told
  // "Not saved" about a map that was never theirs to save; the line is for whoever the Save button is for.
  saved.hidden = !wmState.id && !(typeof wmMe !== "undefined" && wmMe && wmMe.authenticated);
  wm$("title").textContent = wmState.meta.title || "Untitled map";
  document.title = `${wmState.meta.title || "Map"} · Graticula`;

  // <b>Save where the changes are seen, not only in a tab.</b> The review found Save reachable only by
  // opening *Map*, so a reader who filtered a layer had nothing on screen saying how to keep it.
  // Absent for somebody who cannot save; `aria-disabled` rather than `disabled` when there is nothing
  // new, because it is the button that had focus when the save it started finishes.
  const head = wm$("headSave");
  if (!head) return;
  const copy = !!wmState.id && !wmState.meta.manages;
  head.hidden = !!wmMaySave();
  head.textContent = copy ? "Save a copy" : "Save";
  const idle = !!wmState.id && !wmState.dirty && !copy;
  head.setAttribute("aria-disabled", String(idle));
  head.title = idle ? "Nothing has changed since it was saved." : copy
    ? "Save your own copy of this map; it starts private."
    : "Save this map, with the current view as the one it opens at.";
}

// A leave with unsaved changes asks first. The browser writes its own sentence; returning a value
// is what makes it ask.
//
// <b>Only for somebody who could have saved.</b> A reader who may not save — signed out, or with no
// right to create content — can switch layers off and move the view as much as they like; asking them
// to confirm losing changes they had no way to keep would be a question with one answer.
window.addEventListener("beforeunload", event => {
  if (!wmState.dirty || wmMaySave()) return undefined;
  event.preventDefault();
  event.returnValue = "";
  return "";
});

/**
 * Redraws a region and puts the keyboard back where it was.
 *
 * <b>The recurring defect in this repository, answered once here.</b> Replacing `innerHTML` drops the
 * focused element, and the browser sends focus to `<body>` — so a keyboard user who pressed *Move up*
 * lands at the top of the document with no idea where they are. Every control that can be focused
 * carries `data-focus`; after the redraw the same key is focused again, and when that control is now
 * disabled (a layer moved to the top has no *Move up*), its fallback is.
 */
function wmRedraw(container, markup) {
  const active = document.activeElement;
  const key = active && container.contains(active) ? active.dataset.focus : null;
  const fallback = active && container.contains(active) ? active.dataset.focusFallback : null;
  const edits = wmEditsIn(container);

  container.innerHTML = markup;
  wmPutEditsBack(container, edits);

  if (!key) return;

  const again = container.querySelector(`[data-focus="${CSS.escape(key)}"]`);

  if (again && !again.disabled) {
    again.focus();
    return;
  }

  const other = fallback && container.querySelector(`[data-focus="${CSS.escape(fallback)}"]`);
  if (other) other.focus();
}

/** A form control's name across a redraw: its id, or a radio's group and value. */
function wmEditKey(el) {
  if (el.type === "radio" && el.name) return `radio:${el.name}:${el.value}`;
  return el.id ? `id:${el.id}` : null;
}

/**
 * What the reader typed or chose in a container and has not applied: every control whose value differs from the
 * one its markup was drawn with, beside that markup value.
 *
 * <b>Why a redraw has to carry these.</b> The layer list is redrawn from the map's saved state whenever anything
 * about a layer arrives — a thumbnail, a count, a map move — and a redraw drew every open panel from what was saved,
 * so a pop-up's text, a title, a label expression the reader was half-way through went back to the saved value under
 * their hands. CI caught it as a test whose typed text was gone one run in six (2026-10-13); a person loses the
 * sentence they were writing.
 */
function wmEditsIn(container) {
  const edits = [];
  for (const el of container.querySelectorAll("input, textarea, select")) {
    if (el.type === "file" || el.type === "hidden") continue;
    const key = wmEditKey(el);
    if (!key) continue;
    if (el.type === "checkbox" || el.type === "radio") {
      if (el.checked !== el.defaultChecked) edits.push({ key, checked: el.checked, was: el.defaultChecked });
    } else if (el instanceof HTMLSelectElement) {
      const was = [...el.options].map(o => o.defaultSelected).join();
      if ([...el.options].map(o => o.selected).join() !== was) edits.push({ key, value: el.value, was });
    } else if (el.value !== el.defaultValue) {
      edits.push({ key, value: el.value, was: el.defaultValue, start: el.selectionStart, end: el.selectionEnd });
    }
  }
  return edits;
}

/**
 * Puts unapplied edits back after a redraw — but only where the redraw drew the control from the same saved value
 * it was drawn from before. Where that value changed, something was applied or reset and the new markup is the truth.
 */
function wmPutEditsBack(container, edits) {
  for (const edit of edits) {
    const el = [...container.querySelectorAll("input, textarea, select")].find(e => wmEditKey(e) === edit.key);
    if (!el) continue;
    if ("checked" in edit) {
      if (el.defaultChecked === edit.was) el.checked = edit.checked;
    } else if (el instanceof HTMLSelectElement) {
      if ([...el.options].map(o => o.defaultSelected).join() === edit.was) el.value = edit.value;
    } else if (el.defaultValue === edit.was) {
      el.value = edit.value;
      if (edit.start != null && typeof el.setSelectionRange === "function") {
        try { el.setSelectionRange(edit.start, edit.end); } catch { /* a type with no selection */ }
      }
    }
  }

  // A pop-up panel shows the part its chosen content mode uses (ADR-122); a restored choice has to show it too.
  for (const chosen of container.querySelectorAll('input[type=radio][name^="popMode-"]:checked')) {
    const panel = chosen.closest(".lstyle");
    if (!panel) continue;
    panel.classList.toggle("popmode-text", chosen.value === "text");
    panel.classList.toggle("popmode-elements", chosen.value === "elements");
    panel.classList.toggle("popmode-fields", chosen.value === "fields");
  }
}

/** Returns every control in a panel to the value it was drawn with, so a redraw has no edit there to carry. */
function wmForgetEdits(panel) {
  if (!panel) return;
  for (const el of panel.querySelectorAll("input, textarea, select")) {
    if (el.type === "checkbox" || el.type === "radio") el.checked = el.defaultChecked;
    else if (el instanceof HTMLSelectElement) for (const o of el.options) o.selected = o.defaultSelected;
    else if (el.type !== "file") el.value = el.defaultValue;
  }
}

// ----------------------------------------------------------------------------- the map

/** The operator's map ground, drawn in its services' own styles, bottom first — ADR-086. */
const wmGround = new ol.layer.Group({ zIndex: 0, visible: false });

const wmBase = new ol.layer.Tile({
  zIndex: 0,
  source: new ol.source.XYZ({
    url: typeof OSM_TILES === "string" ? OSM_TILES : "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
    crossOrigin: "anonymous",
    maxZoom: 19,
    attributions: '© <a href="https://www.openstreetmap.org/copyright" target="_blank" '
      + 'rel="noreferrer">OpenStreetMap</a> contributors',
  }),
});

/** Search results and identified features, drawn over everything. */
const wmHighlight = new ol.layer.Vector({
  zIndex: 1000,
  source: new ol.source.Vector(),
  style: new ol.style.Style({
    fill: new ol.style.Fill({ color: "rgba(255, 214, 0, 0.28)" }),
    stroke: new ol.style.Stroke({ color: "#e0a800", width: 3 }),
    image: new ol.style.Circle({
      radius: 8,
      fill: new ol.style.Fill({ color: "rgba(255, 214, 0, 0.5)" }),
      stroke: new ol.style.Stroke({ color: "#b07f00", width: 2.5 }),
    }),
  }),
});

/** What has been measured. */
const wmMeasured = new ol.layer.Vector({
  zIndex: 1001,
  source: new ol.source.Vector(),
  // A solid accent line on a white halo: the dashed teal one disappeared over a many-coloured basemap (UX sweep m2).
  style: [
    new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#ffffff", width: 5 }) }),
    new ol.style.Style({
      fill: new ol.style.Fill({ color: "rgba(21, 101, 216, 0.15)" }),
      stroke: new ol.style.Stroke({ color: "#1565d8", width: 3 }),
      image: new ol.style.Circle({ radius: 5, fill: new ol.style.Fill({ color: "#1565d8" }),
        stroke: new ol.style.Stroke({ color: "#ffffff", width: 1.5 }) }),
    }),
  ],
});

const wmMap = new ol.Map({
  target: "map",
  layers: [wmBase, wmGround, wmHighlight, wmMeasured],
  view: new ol.View({ projection: WM_MERCATOR, center: [0, 0], zoom: 2 }),
  // <b>The wheel zooms whether or not the map has focus — 2026-10-04.</b> OpenLayers' own default is
  // `onFocusOnly: true`, which does nothing on a target with no `tabindex` and everything on this one:
  // `#map` carries `tabindex="0"` for the keyboard, so the wheel was ignored on first open and again
  // after every click in the side panel, until a drag gave the map focus back. The owner reported it as
  // *the wheel does not zoom until I pan*. The guard is for a map inside a scrolling page, where the wheel
  // belongs to the page; this map fills the window and nothing behind it scrolls.
  interactions: ol.interaction.defaults.defaults({ onFocusOnly: false }),
  controls: ol.control.defaults.defaults({ attribution: true }).extend([
    new ol.control.ScaleLine({ units: "metric", target: wm$("stripScale") }),
    new ol.control.MousePosition({
      projection: "EPSG:4326",
      className: "ol-mouse-position",
      target: wm$("stripWhere"),
      // Named and in the order people say them (UX sweep m4): "44.87372, 32.44375" was longitude first, unlabelled.
      coordinateFormat: c => (c ? `lat ${c[1].toFixed(4)}, lon ${c[0].toFixed(4)}` : ""),
    }),
  ]),
});

/** The map's box, clamped to the world, as a query's envelope. */
function wmQueryBox(extent) {
  return [
    Math.max(extent[0], WM_WORLD[0]), Math.max(extent[1], WM_WORLD[1]),
    Math.min(extent[2], WM_WORLD[2]), Math.min(extent[3], WM_WORLD[3]),
  ];
}

/**
 * Fits the view to a box once the map has a size; a map with no size yet fits to nothing.
 *
 * <b>`margin` is for framing data, and a saved view takes none — 2026-09-30.</b> The saved viewpoint is
 * the box the author was looking at; fitting it inside a 40-pixel margin zoomed out by that margin, and
 * saving the result stored the larger box. The design review measured zoom 13.77 → 13.63 → 13.49 over
 * three save-and-reopen rounds, on a map Studio promises opens *as you left it*.
 */
function wmFit(extent, frames = 0, margin = 40, done = null) {
  if (!extent || !extent.every(Number.isFinite)) return;

  const size = wmMap.getSize();

  if (!size || !size[0] || !size[1]) {
    if (frames < 60) requestAnimationFrame(() => wmFit(extent, frames + 1, margin, done));
    return;
  }

  const degenerate = extent[2] - extent[0] < 1 && extent[3] - extent[1] < 1;
  const box = degenerate ? ol.extent.buffer(extent, 250) : extent;

  wmMap.getView().fit(box, { padding: [margin, margin, margin, margin], maxZoom: 18 });
  if (done) done();
}

/**
 * Centres the view on a place at a zoom level, once the map has a size — `center=lon,lat&level=n`, the parameters
 * ArcGIS's Map Viewer reads from its own address — 2026-10-11.
 *
 * <b>For a link from somewhere else to land where the data is drawn.</b> A layer of a city's buildings is drawn from
 * 1:72,224 in, and a Map Viewer link opened it framed on the whole city: an empty map under a sentence saying to zoom
 * in, which is what a reviewer walking the showcase from a public post found. Queued after any framing the opening
 * asked for, so it is the last word.
 */
function wmCentreOn(lon, lat, level, frames = 0) {
  const size = wmMap.getSize();
  if (!size || !size[0] || !size[1]) {
    if (frames < 60) requestAnimationFrame(() => wmCentreOn(lon, lat, level, frames + 1));
    return;
  }
  wmMap.getView().setCenter(ol.proj.fromLonLat([lon, lat]));
  wmMap.getView().setZoom(level);
}

// ----------------------------------------------------------------------------- the document

/** A Web Map document with nothing in it yet, in the subset this page writes. */
function wmEmptyDocument() {
  return {
    operationalLayers: [],
    baseMap: wmBaseMapJson("osm"),
    spatialReference: { wkid: 102100, latestWkid: 3857 },
    authoringApp: "Graticula",
    authoringAppVersion: "1",
    version: "2.31",
  };
}

/**
 * The operator's map ground as Web Map basemap layers — ADR-086, 2026-09-30.
 *
 * <b>The same list the portal publishes as `defaultBasemap`</b>, so a map saved with it opens on the same
 * ground in Map Viewer and in Pro. Until 2026-09-30 this page offered OpenStreetMap or nothing, while
 * every other page of the server drew the ground the operator chose on the Settings screen.
 */
function wmGroundBaseMapLayers() {
  const ids = typeof SERVER_GROUND !== "undefined" && Array.isArray(SERVER_GROUND) ? SERVER_GROUND : [];
  return ids.map(id => ({
    id,
    layerType: "VectorTileLayer",
    title: id.split("/").pop(),
    styleUrl: `${location.origin}/rest/services/${id}/VectorTileServer/resources/styles/root.json`,
    visibility: true,
    opacity: 1,
  }));
}

function wmBaseMapJson(which) {
  if (which === "ground") {
    return { baseMapLayers: wmGroundBaseMapLayers(), title: "Map ground" };
  }

  return which === "none"
    ? { baseMapLayers: [], title: "No basemap" }
    : {
      baseMapLayers: [{
        id: "OpenStreetMap",
        layerType: "OpenStreetMap",
        title: "OpenStreetMap",
        visibility: true,
        opacity: 1,
      }],
      title: "OpenStreetMap",
    };
}

/**
 * The basemap gallery the portal names, as `{ id, title, baseMap }` — ADR-184, 2026-10-15.
 *
 * <b>Read the way the Maps SDK reads it</b>: the portal's `basemapGalleryGroupQuery` finds the group, the group's
 * Web Maps are the basemaps, and each one's `baseMap` is its data. A vector tile service shared with the gallery
 * group is answered as one of those Web Maps, so this page and Map Viewer offer the same list.
 */
let wmGallery = [];

async function wmLoadGallery() {
  wmGallery = [];

  try {
    // <b>The gallery is named to a signed-in reader only</b> (ADR-184 §5.4, 2026-11-03), and `ground.js` reads the portal
    // signed out on purpose, so this page asks for the query as itself; the signed-out answer is the fallback.
    const self = await wmFetch("/sharing/rest/portals/self?f=json").catch(() => null);
    const query = typeof self?.basemapGalleryGroupQuery === "string" && self.basemapGalleryGroupQuery
      ? self.basemapGalleryGroupQuery
      : typeof SERVER_GALLERY_QUERY === "string" ? SERVER_GALLERY_QUERY : "";
    if (!query) return wmGallery;

    const groups = await wmFetch(`/sharing/rest/community/groups?q=${encodeURIComponent(query)}&num=1&f=json`);
    const group = groups && Array.isArray(groups.results) ? groups.results[0] : null;
    if (!group) return wmGallery;

    const found = await wmFetch(`/sharing/rest/search?q=${
      encodeURIComponent(`group:${group.id} AND type:"Web Map"`)}&num=100&f=json`);
    const items = ((found && found.results) || []).filter(item => item.type === "Web Map");
    const read = await Promise.all(items.map(item =>
      wmFetch(`/sharing/rest/content/items/${encodeURIComponent(item.id)}/data?f=json`)
        .then(data => data && data.baseMap && Array.isArray(data.baseMap.baseMapLayers) && data.baseMap.baseMapLayers.length
          ? { id: item.id, title: item.title || data.baseMap.title || "Basemap", baseMap: data.baseMap }
          : null)
        .catch(() => null)));

    wmGallery = read.filter(Boolean).sort((a, b) => a.title.localeCompare(b.title));
  } catch {
    // No gallery rather than no map: the list keeps OpenStreetMap and None.
  }

  return wmGallery;
}

/** What a basemap draws, as one string, so two basemaps naming the same layers are the same basemap. */
function wmBaseMapKey(baseMap) {
  return wmJson(((baseMap && baseMap.baseMapLayers) || []).map(l =>
    l.layerType === "VectorTileLayer" ? `vt:${l.styleUrl || l.url || l.id}` : l.layerType));
}

/**
 * Which basemap the document asks for: a gallery entry as `gallery:<id>`, the server's ground, OpenStreetMap,
 * none, or `own` for a basemap of its own that is none of those.
 */
function wmBaseMapOf(doc) {
  const layers = (doc.baseMap && doc.baseMap.baseMapLayers) || [];
  if (layers.length === 0) return "none";

  const key = wmBaseMapKey(doc.baseMap);
  const entry = wmGallery.find(e => wmBaseMapKey(e.baseMap) === key);
  if (entry) return `gallery:${entry.id}`;
  if (!layers.some(l => l.layerType === "VectorTileLayer")) return "osm";
  return wmGroundBaseMapLayers().length && key === wmBaseMapKey({ baseMapLayers: wmGroundBaseMapLayers() })
    ? "ground"
    : "own";
}

/** Fills the basemap list: the gallery, the server's ground when it is not one of them, OpenStreetMap and None. */
function wmDrawBaseMapChoices() {
  const select = wm$("mapBasemap");
  const which = wmState.doc ? wmBaseMapOf(wmState.doc) : "osm";
  const groundKey = wmBaseMapKey({ baseMapLayers: wmGroundBaseMapLayers() });
  const groundOffered = wmGroundBaseMapLayers().length > 0
    && !wmGallery.some(e => wmBaseMapKey(e.baseMap) === groundKey);

  select.innerHTML = [
    ...wmGallery.map(e => `<option value="gallery:${wmEscape(e.id)}">${wmEscape(e.title)}</option>`),
    groundOffered || which === "ground" ? `<option value="ground">This server's map ground</option>` : "",
    `<option value="osm">OpenStreetMap</option>`,
    `<option value="none">None</option>`,
    which === "own" ? `<option value="own">This map's own basemap</option>` : "",
  ].join("");
  select.value = which;
}

/**
 * What this page drew for each basemap layer, keyed by the layer's own JSON object: the OpenLayers layer, the
 * service's address and the colours its style paints with — so the Layers panel can list the basemap's layers and
 * switch them (UX sweep C1, 2026-10-19).
 */
const wmBaseDrawn = new WeakMap();

/** A vector tile basemap layer's service address. */
function wmBaseService(entry) {
  return entry.styleUrl
    ? entry.styleUrl.slice(0, entry.styleUrl.indexOf("/VectorTileServer") + "/VectorTileServer".length)
    : `${location.origin}/rest/services/${entry.id}/VectorTileServer`;
}

/** Builds the ground layers named by a basemap once, from each service's own style. */
function wmDrawGround(baseMapLayers) {
  const drawn = wmGround.getLayers();
  drawn.clear();

  for (const entry of baseMapLayers.filter(l => l.layerType === "VectorTileLayer")) {
    const service = wmBaseService(entry);

    const tiles = new ol.layer.VectorTile({
      declutter: true,
      visible: entry.visibility !== false,
      source: new ol.source.VectorTile({ format: new ol.format.MVT(), url: `${service}/tile/{z}/{y}/{x}.pbf`, maxZoom: 22 }),
      style: wmPlainStyle("#b8c2cc"),
    });
    const held = { layer: tiles, service, swatches: [], failed: null, loaded: 0 };
    wmBaseDrawn.set(entry, held);
    wmWatchBaseTiles(held, tiles.getSource(), service);

    const styleUrl = entry.styleUrl || `${service}/resources/styles/root.json`;
    wmFetch(styleUrl)
      .then(style => {
        if (!style || !Array.isArray(style.layers)) return;
        tiles.setStyle(wmGlStyle(style));
        // The legend swatch: the first plain colours the style paints with, as an operational layer's renderer gives its own.
        const paints = style.layers.map(l => (l.paint || {})[`${l.type}-color`]).filter(c => typeof c === "string");
        held.swatches = [...new Set(paints)].slice(0, 3);
        wmDrawBaseList();
      })
      // A style that cannot be read is said on the layer's row, and the layer is not counted as drawn (UX sweep N1).
      .catch(e => wmBaseFailed(held, styleUrl, e, true));

    drawn.push(tiles);
  }
}

/**
 * Why a basemap layer is not drawn, kept on the layer and said on its row — UX sweep round 2, N1.
 *
 * <b>"5 basemap layers drawn" over an empty map</b> was what dev showed for a map whose basemap lives on another
 * host: the page's own policy refuses every request to it, the style's failure was swallowed and tile failures were
 * not watched, so the line counted the document rather than the picture.
 */
function wmBaseFailed(held, url, error, style = false) {
  let host = "";
  try { host = new URL(url, location.href).host; } catch { /* an address that is not one: said without a host */ }
  const away = host && host !== location.host;
  if (style) {
    // A style that cannot be read leaves the tiles in plain grey: drawn, if they load, and said either way.
    held.styleFailed = away
      ? `Its style could not be read from ${host}: this page reads only from its own server.`
      : `Its style could not be read${error && error.message ? `: ${error.message}` : "."}`;
  } else {
    if (held.failed) return;
    held.failed = away
      ? `Could not load from ${host}. This page reads only from its own server.`
      : "Could not load: its tiles did not come back from this server.";
  }
  wmDrawBaseList();
  if (wmSpoken === wmSummarySpoken) wmSaySummary();
}

/** Whether a basemap layer is on the map: its tiles did not fail, and its style either loaded or its tiles did. */
function wmBaseNotDrawn(held) {
  return !!held && (!!held.failed || (!!held.styleFailed && !held.loaded));
}

/** A tile source that has failed and never loaded a tile is a layer that could not load; one good tile clears it. */
function wmWatchBaseTiles(held, source, url) {
  let errors = 0;
  source.on("tileloadend", () => {
    // The first tile of a layer whose style failed turns "could not load" into "drawn in plain grey".
    if (++held.loaded === 1 && held.styleFailed) {
      wmDrawBaseList();
      if (wmSpoken === wmSummarySpoken) wmSaySummary();
    }
  });
  source.on("tileloaderror", () => {
    errors++;
    // Several, so one missing tile at the edge of a service is not a layer that failed; an empty tile is a 204, not one.
    if (!held.loaded && errors >= 4) wmBaseFailed(held, url, null);
  });
}

/** Shows the basemap a document asks for: its vector tile layers, OpenStreetMap, both, or nothing. */
function wmShowBaseMap(doc) {
  const layers = (doc.baseMap && doc.baseMap.baseMapLayers) || [];
  const tiles = layers.some(l => l.layerType === "VectorTileLayer");
  const osm = layers.find(l => l.layerType === "OpenStreetMap");
  wmOsmHeld = null;
  if (osm) {
    wmOsmHeld = { layer: wmBase, service: null, swatches: [], failed: null, loaded: 0, errors: 0 };
    wmBaseDrawn.set(osm, wmOsmHeld);
  }
  wmBase.setVisible(!!osm && osm.visibility !== false);
  wmGround.setVisible(tiles);
  if (tiles) wmDrawGround(layers);
  wmDrawBaseList();
  wm$("frameAll")?.setAttribute("aria-disabled", String(!wmFramable()));
}

/** The OpenStreetMap entry's state; its one source is watched once, here, whichever basemap entry it now draws. */
let wmOsmHeld = null;

wmBase.getSource().on("tileloadend", () => { if (wmOsmHeld) wmOsmHeld.loaded++; });
wmBase.getSource().on("tileloaderror", () => {
  if (!wmOsmHeld || wmOsmHeld.loaded || ++wmOsmHeld.errors < 4) return;
  wmBaseFailed(wmOsmHeld, typeof OSM_TILES === "string" ? OSM_TILES : "https://tile.openstreetmap.org/", null);
});

/** Whether Zoom to all has anything to zoom to: an operational layer, or a basemap tile service that says where it is. */
function wmFramable() {
  return wmLayers().length > 0 || wmBaseLayers().some(l => l.layerType === "VectorTileLayer");
}

/** The basemap's layers as the document lists them, bottom first. */
function wmBaseLayers() {
  if (!wmState.doc || !wmState.doc.baseMap || !Array.isArray(wmState.doc.baseMap.baseMapLayers)) return [];
  return wmState.doc.baseMap.baseMapLayers;
}

/**
 * The basemap's layers under their own heading — UX sweep C1, 2026-10-19.
 *
 * <b>The showcase's public map keeps all five of its layers in its basemap</b> and none as operational layers, and
 * the panel listed only operational layers: it said the map had no layers over a map full of provinces and roads.
 * A basemap layer is drawn and can be switched off; it is not clicked, searched or filtered, and the list says so.
 */
function wmDrawBaseList() {
  const box = wm$("baseList");
  if (!box) return;
  const layers = wmBaseLayers();
  wm$("opsHead").hidden = layers.length === 0;
  if (layers.length === 0) {
    box.hidden = true;
    return;
  }

  const title = (wmState.doc.baseMap && wmState.doc.baseMap.title) || "";
  box.hidden = false;
  // Only the fixed word is set in capitals: CSS capitals made "Türkiye" TÜRKIYE (UX sweep N5).
  wm$("baseHead").innerHTML = `<span><span class="cap">Basemap</span>${title ? `: ${wmEscape(title)}` : ""}</span> <span class="count">${
    layers.length} layer${layers.length === 1 ? "" : "s"}</span>`;

  const kinds = { VectorTileLayer: "Vector tiles", OpenStreetMap: "OpenStreetMap tiles" };
  // Top of the list is top of the map, as in the operational list above it.
  wmRedraw(wm$("baseLayerList"), layers.map((entry, index) => ({ entry, index })).reverse().map(({ entry, index }) => {
    const on = entry.visibility !== false;
    const held = wmBaseDrawn.get(entry);
    const drawable = !!held;
    const name = entry.title || (entry.id ? String(entry.id).split("/").pop() : "") || "Basemap layer";
    const failed = held && (held.failed || (held.styleFailed && !held.loaded ? held.styleFailed : ""));
    const greyed = held && !failed && held.styleFailed ? `${held.styleFailed} Drawn in plain gray.` : "";
    return `<li class="${on && drawable && !failed ? "" : "off"}">
      <div class="lhead">
        <input type="checkbox" id="base-${index}" data-act="baseVisible" data-base="${index}" data-focus="base:${index}"
          ${on ? "checked" : ""} ${drawable ? "" : "disabled"}>
        ${wmSwatchMarkup(held)}
        <label for="base-${index}">${wmEscape(name)}</label>
        <span class="lkind">${wmEscape(kinds[entry.layerType] || entry.layerType || "")}</span>
      </div>
      ${drawable ? "" : `<div class="lstate">This viewer does not draw this kind of basemap layer.</div>`}
      ${failed ? `<div class="lstate bad">${wmEscape(failed)}</div>` : ""}
      ${greyed ? `<div class="lstate warn">${wmEscape(greyed)}</div>` : ""}
    </li>`;
  }).join(""));
}

wm$("baseLayerList").addEventListener("change", event => {
  const t = event.target;
  if (!wmState.doc || !t.dataset || t.dataset.act !== "baseVisible") return;
  const entry = wmBaseLayers()[Number(t.dataset.base)];
  const held = entry && wmBaseDrawn.get(entry);
  if (!held) return;
  entry.visibility = t.checked;
  held.layer.setVisible(t.checked);
  wmMarkDirty();
  wmDrawBaseList();
});

function wmLayers() {
  // <b>Before the page has read its map, it has no layers — 2026-10-15.</b> The document is set after the sign-in
  // and the portal answer, and Add layer pressed in that moment read `null.operationalLayers`, rejected, and left the
  // panel saying nothing: CI's console run failed on it where a faster machine never pressed early enough.
  if (!wmState.doc) return [];
  if (!Array.isArray(wmState.doc.operationalLayers)) wmState.doc.operationalLayers = [];
  return wmState.doc.operationalLayers;
}

function wmNewId() {
  return "layer-" + Math.random().toString(16).slice(2, 10) + Date.now().toString(16).slice(-4);
}

/** What kind of layer this page takes one to be, or null for a kind it keeps and does not draw. */
function wmKind(layer) {
  switch (layer.layerType) {
    case "ArcGISFeatureLayer": return layer.url ? "feature" : null;
    case "ArcGISMapServiceLayer": return layer.url ? "image" : null;
    // ADR-123: an image service, drawn the way a map image is and asked for its pixel values.
    case "ArcGISImageServiceLayer": return layer.url ? "imagery" : null;
    case "VectorTileLayer": return (layer.styleUrl || layer.url) ? "tiles" : null;
    default: return null;
  }
}

const WM_KIND_LABEL = { feature: "Features", image: "Map image", imagery: "Imagery", tiles: "Vector tiles" };
/** The same kinds inside a sentence: "… is an imagery layer". */
const WM_KIND_ARTICLED = { feature: "a feature layer", image: "a map image layer", imagery: "an imagery layer",
  tiles: "a vector tile layer" };

/** A vector tile layer's service address, from whichever of its two fields it carries. */
function wmTileService(layer) {
  const from = layer.url || layer.styleUrl || "";
  const at = from.indexOf("/VectorTileServer");
  return at < 0 ? from : from.slice(0, at + "/VectorTileServer".length);
}

/** The address to ask whether a layer can be read at all. */
function wmProbeUrl(layer) {
  const kind = wmKind(layer);
  if (kind === "tiles") return wmTileService(layer);
  return layer.url;
}

// ----------------------------------------------------------------------------- symbols

function wmColour(rgba, fallback) {
  if (!Array.isArray(rgba) || rgba.length < 3) return fallback;
  const alpha = rgba.length > 3 ? rgba[3] / 255 : 1;
  return `rgba(${rgba[0]}, ${rgba[1]}, ${rgba[2]}, ${alpha})`;
}

/** Points to pixels, as ArcGIS symbol sizes are points. */
const wmPx = pt => (Number(pt) || 0) * 1.333;

/** One ArcGIS symbol as an OpenLayers style, or null when it names nothing drawable. */
function wmSymbolStyle(symbol, fallback) {
  if (!symbol) return null;

  switch (symbol.type) {
    case "esriSFS": {
      const outline = symbol.outline || {};
      return new ol.style.Style({
        fill: new ol.style.Fill({ color: wmColour(symbol.color, "rgba(0,0,0,0)") }),
        stroke: outline.color === null || symbol.outline === null
          ? undefined
          : new ol.style.Stroke({ color: wmColour(outline.color, fallback), width: Math.max(wmPx(outline.width ?? 0.75), 0.5) }),
      });
    }
    case "esriSLS":
      return new ol.style.Style({
        stroke: new ol.style.Stroke({ color: wmColour(symbol.color, fallback), width: Math.max(wmPx(symbol.width ?? 1), 0.5) }),
      });
    case "esriSMS": {
      const outline = symbol.outline || {};
      return new ol.style.Style({
        image: new ol.style.Circle({
          radius: Math.max(wmPx(symbol.size ?? 6) / 2, 2),
          fill: new ol.style.Fill({ color: wmColour(symbol.color, fallback) }),
          stroke: new ol.style.Stroke({ color: wmColour(outline.color, "#fff"), width: Math.max(wmPx(outline.width ?? 0.75), 0.5) }),
        }),
      });
    }
    case "esriPMS":
      return symbol.imageData
        ? new ol.style.Style({
          image: new ol.style.Icon({
            src: `data:${symbol.contentType || "image/png"};base64,${symbol.imageData}`,
            width: wmPx(symbol.width || 16),
            height: wmPx(symbol.height || 16),
          }),
        })
        : null;
    default:
      return null;
  }
}

/** A plain style in one colour, for a layer whose renderer this page cannot read. */
/**
 * Draws vector tiles the way the service's own style says — the style ArcGIS Pro and the ArcGIS Maps SDK
 * read from `resources/styles/root.json`.
 *
 * <b>2026-09-30, from the design review.</b> A vector tile layer on a web map was drawn in one flat
 * palette colour: this viewer never read the style, so a layer classified orange and blue on its item
 * page was blue here, and the same service looked different in the two places a publisher checks it.
 *
 * <b>The part of the style language this server writes, and nothing more.</b> `VectorTileServerMetadataWriter`
 * emits fill, line and circle layers, each with a `source-layer`, legacy filters (`==`, `!=`, `in`,
 * `!in`, `all`, `any`, comparisons) and paint values that are constants, `stops`, or the expressions
 * `wmGlEval` reads. Symbol layers — labels and icons — are not drawn here, and a filter this does not understand
 * lets the feature through rather than hiding it, so the failure is *drawn without its class* rather
 * than *missing*. A full interpreter is ADR territory (the design review proposed MapLibre); this is
 * the repair that makes today's viewer honest.
 */
function wmGlFilter(filter, feature) {
  if (!Array.isArray(filter) || filter.length === 0) return true;

  const [op, ...args] = filter;
  const value = key => key === "$type"
    ? ({ Point: "Point", MultiPoint: "Point", LineString: "LineString", MultiLineString: "LineString",
         Polygon: "Polygon", MultiPolygon: "Polygon" })[feature.getType ? feature.getType() : ""]
    : feature.get(key);

  switch (op) {
    case "all": return args.every(f => wmGlFilter(f, feature));
    case "any": return args.some(f => wmGlFilter(f, feature));
    case "none": return !args.some(f => wmGlFilter(f, feature));
    case "has": return value(args[0]) !== undefined;
    case "!has": return value(args[0]) === undefined;
    // eslint-disable-next-line eqeqeq
    case "==": return value(args[0]) == args[1];
    // eslint-disable-next-line eqeqeq
    case "!=": return value(args[0]) != args[1];
    case "in": { const v = value(args[0]); return args.slice(1).some(x => x == v); } // eslint-disable-line eqeqeq
    case "!in": { const v = value(args[0]); return !args.slice(1).some(x => x == v); } // eslint-disable-line eqeqeq
    case "<": return value(args[0]) < args[1];
    case "<=": return value(args[0]) <= args[1];
    case ">": return value(args[0]) > args[1];
    case ">=": return value(args[0]) >= args[1];
    default: return true;
  }
}

/**
 * A style expression's value for one feature at a zoom.
 *
 * <b>2026-10-15, from the owner's screenshot of the showcase.</b> A renderer of many classes is written
 * as one `match` — over a field, or over two or three joined with `concat` and `to-string` (ADR-052
 * §3.17) — and a graduated one as `step` or `interpolate`. This viewer read only constants and `stops`,
 * so every such value fell to its default, black: the ground's districts and places were drawn black
 * where the Maps SDK drew them in their classes. The operators are the ones this server writes, read
 * as the style specification defines them: `match` compares strictly, and `to-string` of nothing is "".
 */
function wmGlEval(expr, feature, zoom) {
  // A constant array — a dash pattern — is a value, not an expression.
  if (!Array.isArray(expr) || typeof expr[0] !== "string") return expr;

  const [op, ...args] = expr;
  const ev = e => wmGlEval(e, feature, zoom);
  const text = v => v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v);

  switch (op) {
    case "literal": return args[0];
    case "zoom": return zoom;
    case "get": { const v = feature ? feature.get(ev(args[0])) : undefined; return v === undefined ? null : v; }
    case "has": return feature ? feature.get(ev(args[0])) !== undefined : false;
    case "to-string": return text(ev(args[0]));
    case "to-number": {
      for (const a of args) { const n = Number(ev(a)); if (Number.isFinite(n)) return n; }
      return 0;
    }
    case "concat": return args.map(a => text(ev(a))).join("");
    case "coalesce": {
      for (const a of args) { const v = ev(a); if (v !== null && v !== undefined) return v; }
      return null;
    }
    case "case": {
      for (let i = 0; i + 1 < args.length; i += 2) if (ev(args[i])) return ev(args[i + 1]);
      return ev(args[args.length - 1]);
    }
    case "match": {
      const input = ev(args[0]);
      for (let i = 1; i + 1 < args.length; i += 2) {
        const labels = Array.isArray(args[i]) ? args[i] : [args[i]];
        if (labels.some(l => l === input)) return ev(args[i + 1]);
      }
      return ev(args[args.length - 1]);
    }
    case "step": {
      const input = ev(args[0]);
      let chosen = ev(args[1]);
      for (let i = 2; i + 1 < args.length; i += 2) {
        if (typeof input === "number" && input >= args[i]) chosen = ev(args[i + 1]);
        else break;
      }
      return chosen;
    }
    case "interpolate": {
      const [how, inputExpr, ...stops] = args;
      const input = ev(inputExpr);
      if (stops.length < 2) return null;
      if (typeof input !== "number" || input <= stops[0]) return ev(stops[1]);
      for (let i = 2; i + 1 < stops.length; i += 2) {
        if (input > stops[i]) continue;
        const [x0, x1] = [stops[i - 2], stops[i]];
        const base = Array.isArray(how) && how[0] === "exponential" ? Number(how[1]) || 1 : 1;
        const t = base === 1 ? (input - x0) / (x1 - x0) : (base ** (input - x0) - 1) / (base ** (x1 - x0) - 1);
        return wmGlBetween(ev(stops[i - 1]), ev(stops[i + 1]), t);
      }
      return ev(stops[stops.length - 1]);
    }
    case "==": return ev(args[0]) === ev(args[1]);
    case "!=": return ev(args[0]) !== ev(args[1]);
    case "<": return ev(args[0]) < ev(args[1]);
    case "<=": return ev(args[0]) <= ev(args[1]);
    case ">": return ev(args[0]) > ev(args[1]);
    case ">=": return ev(args[0]) >= ev(args[1]);
    case "!": return !ev(args[0]);
    case "all": return args.every(a => ev(a));
    case "any": return args.some(a => ev(a));
    default: return null;
  }
}

/** A number or a colour a fraction of the way from one to another. */
function wmGlBetween(from, to, t) {
  if (typeof from === "number" && typeof to === "number") return from + (to - from) * t;
  try {
    const [a, b] = [ol.color.asArray(from), ol.color.asArray(to)];
    return a.map((v, i) => i < 3 ? Math.round(v + (b[i] - v) * t) : v + (b[i] - v) * t);
  } catch {
    return t < 0.5 ? from : to;
  }
}

/** A paint value for a feature at a zoom: a constant, an expression, or the last `stops` entry at or below the zoom. */
function wmGlValue(value, zoom, fallback, feature) {
  if (value === undefined || value === null) return fallback;
  if (Array.isArray(value)) {
    const v = wmGlEval(value, feature, zoom);
    return v === null || v === undefined ? fallback : v;
  }
  if (typeof value !== "object") return value;
  const stops = Array.isArray(value.stops) ? value.stops : [];
  let chosen = stops.length ? stops[0][1] : fallback;
  for (const [z, v] of stops) if (zoom >= z) chosen = v;
  return chosen;
}

/** A colour with an opacity folded in. */
function wmGlColour(colour, opacity) {
  try {
    const [r, g, b, a] = ol.color.asArray(colour || "#000");
    return [r, g, b, (a ?? 1) * (Number.isFinite(opacity) ? opacity : 1)];
  } catch {
    return [0, 0, 0, Number.isFinite(opacity) ? opacity : 1];
  }
}

/** An OpenLayers style function for a style document's fill, line and circle layers. */
function wmGlStyle(style) {
  const layers = (style.layers || []).filter(l => ["fill", "line", "circle"].includes(l.type));
  const cache = new Map();

  return (feature, resolution) => {
    const zoom = Math.log2(156543.03392804097 / resolution);
    const sourceLayer = feature.get("layer");
    const out = [];

    for (const l of layers) {
      if (l["source-layer"] && l["source-layer"] !== sourceLayer) continue;
      if (Number.isFinite(l.minzoom) && zoom < l.minzoom) continue;
      if (Number.isFinite(l.maxzoom) && zoom >= l.maxzoom) continue;
      if (!wmGlFilter(l.filter, feature)) continue;

      // <b>Read for this feature, and cached by what was read</b>: a `match` gives each class its own
      // colour, so a style per layer and zoom drew every feature in the first one's.
      const paint = l.paint || {};
      const read = (name, fallback) => wmGlValue(paint[name], zoom, fallback, feature);
      const v = l.type === "fill"
        ? [read("fill-color", "#000"), read("fill-opacity", 1), read("fill-outline-color", null)]
        : l.type === "line"
          ? [read("line-color", "#000"), read("line-opacity", 1), read("line-width", 1), read("line-dasharray", null)]
          : [read("circle-color", "#000"), read("circle-opacity", 1), read("circle-radius", 5),
            read("circle-stroke-width", 0), read("circle-stroke-color", "#fff")];
      const key = `${l.id}|${JSON.stringify(v)}`;
      let drawn = cache.get(key);

      if (!drawn) {
        if (l.type === "fill") {
          const [colour, opacity, outline] = v;
          drawn = new ol.style.Style({
            fill: new ol.style.Fill({ color: wmGlColour(colour, opacity) }),
            stroke: outline ? new ol.style.Stroke({ color: wmGlColour(outline, opacity), width: 1 }) : undefined,
          });
        } else if (l.type === "line") {
          const [colour, opacity, width, dash] = v;
          drawn = new ol.style.Style({
            stroke: new ol.style.Stroke({
              color: wmGlColour(colour, opacity),
              width,
              lineDash: Array.isArray(dash) ? dash.map(d => d * width) : undefined,
            }),
          });
        } else {
          const [colour, opacity, radius, edge, edgeColour] = v;
          drawn = new ol.style.Style({
            image: new ol.style.Circle({
              radius,
              fill: new ol.style.Fill({ color: wmGlColour(colour, opacity) }),
              stroke: edge > 0 ? new ol.style.Stroke({ color: wmGlColour(edgeColour, opacity), width: edge }) : undefined,
            }),
          });
        }

        // A zoom-driven width is a new key at every frame of a zoom; the cache is a cache, not a record.
        if (cache.size > 4096) cache.clear();
        cache.set(key, drawn);
      }

      out.push(drawn);
    }

    return out;
  };
}

function wmPlainStyle(colour) {
  return new ol.style.Style({
    fill: new ol.style.Fill({ color: colour + "44" }),
    stroke: new ol.style.Stroke({ color: colour, width: 2 }),
    image: new ol.style.Circle({
      radius: 5,
      fill: new ol.style.Fill({ color: colour }),
      stroke: new ol.style.Stroke({ color: "#fff", width: 1.3 }),
    }),
  });
}

/**
 * A style function from the layer document's renderer — simple, unique value and class breaks,
 * which is what this server publishes (ADR-033). Anything else draws in one colour and says so.
 */
function wmRendererStyle(info, colour) {
  const plain = wmPlainStyle(colour);
  const renderer = info && info.drawingInfo && info.drawingInfo.renderer;

  if (!renderer) return { style: plain, fields: [], own: false };

  // ADR-121: a symbol whose size follows a number — each size made once and kept.
  const sizeInfo = (renderer.visualVariables || []).find(v => v && v.type === "sizeInfo" && v.field);
  if (renderer.type === "simple" && sizeInfo) {
    const sized = new Map();
    const lo = Number(sizeInfo.minDataValue);
    const hi = Number(sizeInfo.maxDataValue);
    return {
      style: feature => {
        const value = Number(feature.get(sizeInfo.field));
        if (!Number.isFinite(value)) return null;
        const t = hi > lo ? Math.max(0, Math.min(1, (value - lo) / (hi - lo))) : 0;
        const pt = Math.round(Number(sizeInfo.minSize) + t * (Number(sizeInfo.maxSize) - Number(sizeInfo.minSize)));
        if (!sized.has(pt)) {
          const symbol = { ...renderer.symbol, size: pt };
          if (Array.isArray(symbol.color)) symbol.color = [...symbol.color.slice(0, 3), 204];
          const style = wmSymbolStyle(symbol, colour) || plain;
          // The large draw first and the small over them, so no small value is hidden under a large one.
          if (style.setZIndex) style.setZIndex(Number(sizeInfo.maxSize) - pt);
          sized.set(pt, style);
        }
        return sized.get(pt);
      },
      fields: [sizeInfo.field],
      own: true,
    };
  }

  if (renderer.type === "simple") {
    return { style: wmSymbolStyle(renderer.symbol, colour) || plain, fields: [], own: true };
  }

  // A heat map is drawn as its own kind of layer (wmBuildLayer); here it only names the weight it reads.
  if (renderer.type === "heatmap") {
    return { style: plain, fields: renderer.field ? [renderer.field] : [], own: true, heat: renderer };
  }

  const fallbackStyle = wmSymbolStyle(renderer.defaultSymbol, colour);

  if (renderer.type === "uniqueValue" && renderer.field1) {
    const byValue = new Map();
    for (const entry of renderer.uniqueValueInfos || []) {
      const style = wmSymbolStyle(entry.symbol, colour);
      if (style) byValue.set(String(entry.value), style);
    }
    // <b>A missing value is matched as the server matches it — 2026-10-10.</b> `String(null)` is "null", which no
    // class holds, so every building without a subtype went undrawn here while the server's own picture drew them in
    // the "" class; a tile leaves the tag out altogether, which is `undefined`. ArcGIS's "<Null>" class first, then "".
    const missing = byValue.get("<Null>") || byValue.get("");
    return {
      style: feature => {
        const value = feature.get(renderer.field1);
        return (value === null || value === undefined ? missing : byValue.get(String(value))) || fallbackStyle || null;
      },
      fields: [renderer.field1],
      own: true,
    };
  }

  if (renderer.type === "classBreaks" && renderer.field) {
    const breaks = (renderer.classBreakInfos || []).map(entry => ({
      max: Number(entry.classMaxValue),
      style: wmSymbolStyle(entry.symbol, colour),
    })).sort((a, b) => a.max - b.max);
    const minimum = Number(renderer.minValue ?? -Infinity);
    return {
      style: feature => {
        const value = Number(feature.get(renderer.field));
        if (!Number.isFinite(value) || value < minimum) return fallbackStyle || null;
        const hit = breaks.find(b => value <= b.max);
        return (hit && hit.style) || fallbackStyle || null;
      },
      fields: [renderer.field],
      own: true,
    };
  }

  return { style: plain, fields: [], own: false };
}

/** The colour a symbol reads as in a legend: its fill, or its line where the fill is empty. */
function wmSymbolColour(symbol) {
  if (!symbol) return null;
  const opaque = c => Array.isArray(c) && (c.length < 4 || c[3] > 0);
  if (symbol.type === "esriSFS") {
    if (opaque(symbol.color)) return wmColour(symbol.color, null);
    return symbol.outline && opaque(symbol.outline.color) ? wmColour(symbol.outline.color, null) : null;
  }
  return opaque(symbol.color) ? wmColour(symbol.color, null) : null;
}

/**
 * The colours a layer's legend swatch shows, from the same renderer the drawing comes from — so the
 * swatch beside a title and the features on the map cannot disagree. Up to four for a classified
 * layer; the layer's palette colour where there is no renderer this page reads.
 */
function wmSwatches(info, colour) {
  const renderer = info && info.drawingInfo && info.drawingInfo.renderer;
  if (!renderer) return [colour];

  if (renderer.type === "heatmap") return WM_HEAT_STOPS.slice(-3).map(([, c]) => `rgb(${c[0]}, ${c[1]}, ${c[2]})`);

  const symbols = renderer.type === "simple"
    ? [renderer.symbol]
    : renderer.type === "uniqueValue"
      ? (renderer.uniqueValueInfos || []).map(e => e.symbol)
      : renderer.type === "classBreaks"
        ? (renderer.classBreakInfos || []).map(e => e.symbol)
        : [];

  const colours = [...new Set(symbols.map(wmSymbolColour).filter(Boolean))].slice(0, 4);
  return colours.length ? colours : [colour];
}

// ----------------------------------------------------------------------------- layers on the map

const WM_ESRI = new ol.format.EsriJSON();

/** Builds query parameters, leaving out what is empty. */
function wmParams(values) {
  const out = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== null && value !== "") out.set(key, String(value));
  }
  return out.toString();
}

function wmWhere(layer) {
  const expression = layer.layerDefinition && layer.layerDefinition.definitionExpression;
  return expression && String(expression).trim() ? String(expression).trim() : "1=1";
}

/**
 * The OpenLayers layer for one operational layer, built after its document has been read.
 *
 * <b>A feature layer is read by view, not whole.</b> view.js reads a layer in pages up to fifty
 * thousand features, which is right for looking at one layer and wrong for a map of several: each
 * would be read in full before anything drew. Here each view asks for what is in it, up to
 * {@link WM_DRAW_LIMIT}, and a view that holds more says so on the layer's line instead of drawing a
 * silent sample.
 */
function wmBuildLayer(layer, run, index) {
  const kind = wmKind(layer);
  const colour = WM_PALETTE[index % WM_PALETTE.length];

  // <b>The map's own style first, then the layer's — ADR-104.</b> A layer styled in this map carries its renderer
  // in the Web Map document's `layerDefinition.drawingInfo`, where ArcGIS clients look for it too.
  const own = layer.layerDefinition && layer.layerDefinition.drawingInfo;
  const info = own && own.renderer ? { ...run.info, drawingInfo: own } : run.info;

  // A map image is drawn by the server in the service's own symbology, which this page does not read.
  // An image is shown by its own small picture in the list rather than by a colour (design review 2026-10-01).
  run.swatches = kind === "image" ? [] : kind === "imagery" ? null : kind === "feature" ? wmSwatches(info, colour) : [colour];
  if (kind === "imagery") run.thumb = `${layer.url}/exportImage?size=32,32&format=png&f=image`;

  if (kind === "feature") {
    const renderer = wmRendererStyle(info, colour);
    run.ownStyle = renderer.own;

    const idField = (run.info && run.info.objectIdField) || "objectid";
    const label = wmLabelOf(layer);
    const fields = [idField, ...renderer.fields, label && label.field].filter(Boolean);

    const source = new ol.source.Vector({
      strategy: ol.loadingstrategy.bbox,
      loader: (extent, resolution, projection, success, failure) => {
        const box = wmQueryBox(extent);
        const url = `${layer.url}/query?` + wmParams({
          where: wmWhere(layer),
          geometry: box.join(","),
          geometryType: "esriGeometryEnvelope",
          inSR: 3857,
          spatialRel: "esriSpatialRelIntersects",
          outFields: [...new Set(fields)].join(","),
          returnGeometry: true,
          outSR: 3857,
          resultRecordCount: WM_DRAW_LIMIT,
          ...wmTimeParam(layer),
          f: "json",
        });

        (run.extents = run.extents || []).push(extent);
        wmFetch(url).then(payload => {
          const features = WM_ESRI.readFeatures(payload, { featureProjection: WM_MERCATOR });
          // <b>By their object ids</b>, so a feature that an earlier view drew and this one answers again is drawn once:
          // a source skips a feature whose id it already holds.
          for (const feature of features) {
            const id = feature.get(idField);
            if (id !== undefined && id !== null) feature.setId(id);
          }
          // <b>Asked again after a move, and what earlier views drew stays</b> (owner, 2026-11-04: panning a cut layer
          // emptied what had just been on screen). Until then the last view's features were swapped out for the new
          // answer — no blink, but nothing kept — and panning back read the same ground again. Now they stay, up to
          // WM_KEEP_LIMIT, the farthest from this view going first.
          source.addFeatures(features);
          wmKeepNearest(source, extent);
          const truncated = !!payload.exceededTransferLimit;
          const wasError = !!run.error;
          run.error = null;
          // Redrawn when what the list says changes, and only then: a redraw takes the focus with it.
          const recount = truncated && run.shown !== features.length;
          run.shown = features.length;
          const switched = wmShowTwin(layer, run, truncated);
          if (run.truncated !== truncated || wasError || recount || switched) {
            run.truncated = truncated;
            wmDrawLayerList();
          }
          success(features);
        }).catch(e => {
          run.error = e.message || String(e);
          wmDrawLayerList();
          run.extents = (run.extents || []).filter(one => one !== extent);
          source.removeLoadedExtent(extent);
          failure();
        });
      },
    });

    const drawn = renderer.heat ? wmHeatLayer(source, renderer.heat)
      : new ol.layer.Vector({ source, style: renderer.style, declutter: false });

    // <b>The layer's visible range, as ArcGIS clients honour it — 2026-10-10.</b> Outside it a layer is not drawn,
    // and a layer that is not drawn asks for nothing. Without it, 1,270,971 Istanbul buildings opened with one
    // query for the whole city, answered with its first thousand rows.
    // OpenLayers leaves a layer out *at* its maxResolution and ArcGIS draws it at its minScale, so the bound is
    // widened by a hair: the wheel stops on whole zooms, and 1:72,224 is exactly zoom 13.
    const range = wmScaleRange(wmLayerRange(layer, run.info));
    if (range.maxResolution) drawn.setMaxResolution(range.maxResolution * WM_RANGE_SLACK);
    if (range.minResolution) drawn.setMinResolution(range.minResolution / WM_RANGE_SLACK);

    // A heat map is density over the features it has, so it is never drawn from tiles.
    run.features = drawn;
    run.featureStyle = renderer.style;
    // A restyle builds the layer again on the same state, so what the last drawing showed starts over.
    run.fromTiles = undefined;
    run.twinReady = false;
    run.twin = renderer.heat ? null : wmTileTwin(layer, run, renderer.style, renderer.fields);
    if (run.twin && range.maxResolution) run.twin.setMaxResolution(range.maxResolution * WM_RANGE_SLACK);
    if (run.twin && range.minResolution) run.twin.setMinResolution(range.minResolution / WM_RANGE_SLACK);

    if (!label && !run.twin) return drawn;

    // ADR-117: the labels are a second layer over the same source, decluttered among themselves only — in one
    // layer a point's own symbol claimed the space and every label beside it was dropped (design review 2026-10-01).
    run.labels = label
      ? new ol.layer.Vector({ source, style: wmLabelStyle(label), declutter: true, ...wmScaleRange(label) })
      : null;
    // The features and their labels keep their places, first and second; the tiles go last, and are only ever shown
    // when the other two draw nothing.
    const group = new ol.layer.Group({ layers: [drawn, run.labels, run.twin].filter(Boolean) });
    group.getSource = () => source;
    return group;
  }

  if (kind === "image" || kind === "imagery") {
    // OpenLayers asks an ImageServer for `exportImage` and a MapServer for `export`; the image service is asked for a
    // PNG, so the transparency of its no-data shows the map beneath.
    const source = new ol.source.ImageArcGISRest({
      url: layer.url,
      ratio: 1,
      params: kind === "imagery"
        ? { FORMAT: "png", ...(layer.renderingRule ? { RENDERINGRULE: JSON.stringify(layer.renderingRule) } : {}) }
        : { TRANSPARENT: true },
    });

    source.on("imageloaderror", () => {
      run.error = "This layer's picture could not be drawn. Sign in again, or check that it is shared with you.";
      wmDrawLayerList();
    });
    source.on("imageloadend", () => {
      if (run.error) { run.error = null; wmDrawLayerList(); }
    });

    return new ol.layer.Image({ source });
  }

  if (kind === "tiles") {
    const drawn = new ol.layer.VectorTile({
      declutter: true,
      source: new ol.source.VectorTile({
        format: new ol.format.MVT(),
        url: `${wmTileService(layer)}/tile/{z}/{y}/{x}.pbf`,
        maxZoom: 22,
      }),
      // The palette colour until the service's own style has been read, and for good if it cannot be.
      style: wmPlainStyle(colour),
    });

    // <b>The style the layer names, or the service's default</b> — Web Map `styleUrl` first, since an
    // author may have pointed a layer at a named style (ADR-054).
    const styleUrl = layer.styleUrl || `${wmTileService(layer)}/resources/styles/root.json`;

    wmFetch(styleUrl)
      .then(style => {
        if (style && Array.isArray(style.layers)) {
          drawn.setStyle(wmGlStyle(style));
          run.ownStyle = true;
          // The legend swatches from the same style, so the line in the list matches the map.
          // A class's colour may be an output of a `match` rather than the layer's constant.
          const colours = c => typeof c === "string" ? [c] : Array.isArray(c) ? c.flatMap(colours) : [];
          run.swatches = [...new Set(style.layers.flatMap(l => colours((l.paint || {})["fill-color"]
            || (l.paint || {})["line-color"] || (l.paint || {})["circle-color"]))
            .filter(c => /^(#|rgb|hsl)/i.test(c)))].slice(0, 4);
          wmDrawLayerList();
        }
      })
      .catch(() => { /* the palette colour stays, which is what this drew before */ });

    return drawn;
  }

  return null;
}

/** Applies a layer's visibility, opacity and place in the stack to what is drawn. */
function wmApply(layer, index) {
  const run = wmRuntime.get(layer);
  if (!run || !run.ol) return;
  run.ol.setVisible(layer.visibility !== false);
  run.ol.setOpacity(Number.isFinite(Number(layer.opacity)) ? Number(layer.opacity) : 1);
  run.ol.setZIndex(10 + index);
}

function wmApplyAll() {
  wmLayers().forEach(wmApply);
}

/**
 * Reads one layer's document and puts it on the map, or records why it cannot be.
 *
 * <b>A layer the viewer cannot read is kept and named, not dropped</b> (ADR-079 §3): the map's
 * author can then see why a colleague sees less. 401, 403, 404 and 499 all mean *not yours to read*
 * to the person looking, and saying which would tell them whether an unreadable service exists.
 */
async function wmLoadLayer(layer) {
  const run = { status: "loading", info: null, ol: null, error: null, truncated: false, ownStyle: false };
  wmRuntime.set(layer, run);

  const kind = wmKind(layer);

  if (!kind) {
    run.status = "unsupported";
    return;
  }

  try {
    run.info = await wmFetch(`${wmProbeUrl(layer)}?f=json`);
  } catch (e) {
    run.status = [401, 403, 404, 499].includes(e.status) ? "unavailable" : "error";
    run.error = e.message || String(e);
    return;
  }

  if (!layer.title) layer.title = run.info.name || run.info.mapName || "Layer";

  const index = wmLayers().indexOf(layer);
  run.ol = wmBuildLayer(layer, run, Math.max(index, 0));

  if (run.ol) {
    wmMap.addLayer(run.ol);
    wmApply(layer, index);
    run.status = "ok";
    // Its service's credits in the map's own attribution, as ArcGIS's Map Viewer shows an item's — they were read only
    // when the map was printed (ux review, 2026-10-13). Escaped: OpenLayers draws an attribution as HTML.
    const credit = run.info && run.info.copyrightText;
    const source = typeof run.ol.getSource === "function" ? run.ol.getSource() : null;
    if (credit && source && typeof source.setAttributions === "function") source.setAttributions(wmEscape(credit));
    // A layer with time, added to a map that had none, brings the time slider (ADR-132).
    if (run.info && run.info.timeInfo) wmDrawTime();
    // ADR-154: a classified image's legend is its classes, read once from the service (ux review 9).
    if (kind === "imagery" && run.info && run.info.hasRasterAttributeTable) {
      wmFetch(`${layer.url}/legend?f=json`).then(said => {
        run.classLegend = ((said.layers || [])[0] || {}).legend || [];
        wmDrawLayerList();
      }).catch(() => {});
    }
  } else {
    run.status = "unsupported";
  }
}

/** A layer's box in Web Mercator, from its document, or null. */
function wmExtentOf(layer) {
  const run = wmRuntime.get(layer);
  const info = run && run.info;
  const box = info && (info.extent || info.fullExtent || info.initialExtent);

  if (!box || !Number.isFinite(box.xmin)) return null;

  const reference = box.spatialReference || {};
  const wkid = reference.latestWkid || reference.wkid || 4326;

  try {
    return ol.proj.transformExtent(
      [box.xmin, box.ymin, box.xmax, box.ymax],
      wkid === 102100 ? WM_MERCATOR : `EPSG:${wkid}`,
      WM_MERCATOR);
  } catch {
    return null;
  }
}

function wmRemoveFromMap(layer) {
  const run = wmRuntime.get(layer);
  if (run && run.ol) wmDropDrawn(run.ol);
  wmRuntime.delete(layer);
}

/**
 * Takes a drawn layer off the map and disposes it. <b>Disposed, not only removed</b>: a heat map draws with WebGL, and
 * one that was only removed went on answering its source's loads and threw while drawing (ADR-121).
 */
function wmDropDrawn(drawn) {
  wmMap.removeLayer(drawn);
  const parts = drawn instanceof ol.layer.Group ? drawn.getLayers().getArray().slice() : [drawn];
  for (const part of parts) {
    try { part.dispose(); } catch { /* already gone */ }
  }
}

// ----------------------------------------------------------------------------- the Layers tab

function wmLayerState(layer) {
  const run = wmRuntime.get(layer);
  if (!run) return { text: "Waiting to load…", tone: "" };

  switch (run.status) {
    case "loading": return { text: "Loading…", tone: "" };
    case "unavailable":
      return {
        text: "Not available to you. It is not shared with you, or it no longer exists; "
          + "it stays in the map for whoever can read it.",
        tone: "bad",
      };
    case "unsupported":
      return {
        text: `Kept in the map, not drawn here: ${layer.layerType || "this kind of layer"} is not one this viewer draws.`,
        tone: "warn",
      };
    case "error":
      return { text: `Could not be read: ${run.error}`, tone: "bad" };
    default:
      if (run.error) return { text: run.error, tone: "bad" };
      if (run.info && wmKind(layer) === "feature" && !wmInRange(layer, run.info)) {
        return { text: wmRangeNote(wmLayerRange(layer, run.info)), tone: "" };
      }
      if (run.truncated && run.fromTiles) {
        return {
          text: `More than ${(run.shown || WM_DRAW_LIMIT).toLocaleString()} features in this view, so all of them are drawn from the service's tiles. A click still opens each one's pop-up.`,
          tone: "",
        };
      }
      if (run.truncated) {
        return {
          text: `Showing the first ${(run.shown || WM_DRAW_LIMIT).toLocaleString()} features in this view. Zoom in, or filter, for the rest.`,
          tone: "warn",
        };
      }
      return { text: "", tone: "" };
  }
}

/** Field types a filter can compare, and whether a value is written quoted. */
const WM_FILTER_TYPES = {
  esriFieldTypeString: "text",
  esriFieldTypeInteger: "number",
  esriFieldTypeSmallInteger: "number",
  esriFieldTypeBigInteger: "number",
  esriFieldTypeDouble: "number",
  esriFieldTypeSingle: "number",
  esriFieldTypeDate: "date",
};

/** A layer's fields a person would filter on: not the identity, not the global id, not geometry. */
function wmUserFields(info) {
  if (!info || !Array.isArray(info.fields)) return [];
  const hidden = new Set([info.objectIdField, info.globalIdField].filter(Boolean).map(n => n.toLowerCase()));
  return info.fields.filter(f => f && f.name
    && WM_FILTER_TYPES[f.type]
    && !hidden.has(f.name.toLowerCase())
    && f.type !== "esriFieldTypeOID" && f.type !== "esriFieldTypeGlobalID");
}

/** An example clause written from the layer's own first text or number field, not from an invented one. */
function wmFilterExample(info) {
  const field = wmUserFields(info).find(f => WM_FILTER_TYPES[f.type] !== "date");
  if (!field) return "";
  return WM_FILTER_TYPES[field.type] === "text" ? `e.g. ${field.name} = 'value'` : `e.g. ${field.name} > 0`;
}

/** The swatch before a layer's title, in the colours its renderer draws with. */
function wmSwatchMarkup(run) {
  // An image's own picture, fetched with the reader's credential — an <img> carries only the cookie — once.
  if (run && run.thumbUrl) return `<img class="swatch" alt="" aria-hidden="true" src="${wmEscape(run.thumbUrl)}">`;
  if (run && run.thumb && !run.thumbAsked) {
    run.thumbAsked = true;
    const headers = wmToken ? { Authorization: "Bearer " + wmToken } : {};
    fetch(run.thumb, { headers })
      .then(r => r.ok ? r.blob() : null)
      .then(blob => { if (blob) { run.thumbUrl = URL.createObjectURL(blob); wmDrawLayerList(); } })
      .catch(() => { /* the slot stays plain */ });
  }
  const colours = (run && run.swatches) || [];
  if (!colours.length) return `<span class="swatch none" aria-hidden="true"></span>`;
  const fill = colours.length === 1
    ? colours[0]
    : `linear-gradient(90deg, ${colours.map((c, i) => `${c} ${Math.round((i / colours.length) * 100)}% ${Math.round(((i + 1) / colours.length) * 100)}%`).join(", ")})`;
  return `<span class="swatch" aria-hidden="true" style="background:${wmEscape(fill)}"></span>`;
}

function wmDrawLayerList() {
  // A removed layer is not selected; an open layer tool with nothing selected takes the top layer.
  if (wmSide.layer && !wmSelectedLayer()) wmSide.layer = null;
  if (wmMenuOpen && !wmLayerById(wmMenuOpen)) wmMenuOpen = null;
  if (!wmSide.layer && WM_LAYER_TOOLS.includes(wmSide.tool) && wmLayers().length) {
    wmSide.layer = wmLayers()[wmLayers().length - 1].id;
  }
  wmDrawLayerRows();
  wmDrawSide();
}

function wmDrawLayerRows() {
  const list = wm$("layerList");
  const layers = wmLayers();

  // Nothing to zoom to on an empty map (ADR-079's review); aria-disabled, so the button keeps its place in the tab order.
  wm$("frameAll")?.setAttribute("aria-disabled", String(!wmFramable()));
  wmDrawBaseList();
  wmDrawSearchState();
  // Said until the map is saved, beside the list it is about: the status line is replaced by the next thing said, and a
  // warning about Save has to be there when Save is pressed (design review, 2026-11-05).
  const groupNote = wm$("groupNote");
  if (groupNote) {
    groupNote.hidden = !wmState.liftedGroups;
    groupNote.textContent = wmState.liftedGroups ? "Saving this map replaces its group layers with the layers inside them." : "";
  }
  const opsHead = wm$("opsHead");
  if (opsHead) opsHead.innerHTML = `<span class="cap">Operational layers</span> <span class="count">${layers.length ? layers.length : "none"}</span>`;

  if (layers.length === 0) {
    // Said once: while Add layer is open its own line says what there is to add. Only to somebody who has the
    // button: a reader of a public map was told to use one they were not shown (UX sweep C1).
    const reader = document.body.classList.contains("reader");
    const based = wmBaseLayers().length > 0;
    const lead = based
      ? "No operational layers yet. Clicking, searching and filtering work on those; the basemap is drawn, not read."
      : "This map has no layers yet.";
    wmRedraw(list, `<li class="hint" style="border:0;padding:0">${lead}${reader ? ""
      : ` <b>Add layer</b> lists the services you can read.`}</li>`);
    return;
  }

  // Top of the list is top of the map: the document's last layer is drawn last. ADR-259: a layer is a row — show it,
  // select it by its name, and ⋯ for what is done to it; what it is given is in the right toolbar's panel.
  const selected = wmSelectedLayer();
  const markup = layers.map((layer, index) => ({ layer, index })).reverse().map(({ layer, index }) => {
    const key = layer.id;
    const k = wmEscape(key);
    const kind = wmKind(layer);
    const state = wmLayerState(layer);
    const run = wmRuntime.get(layer);
    const on = layer.visibility !== false;
    const title = layer.title || "Untitled layer";
    const readable = run && run.status === "ok";
    const top = index === layers.length - 1;
    const bottom = index === 0;
    const mine = layer === selected;
    const menu = wmMenuOpen === key;
    const tabled = wmTable.layer === layer;

    return `<li class="${on ? "" : "off"}${mine ? " sel" : ""}" data-layer="${k}">
      <div class="lhead">
        <input type="checkbox" id="vis-${k}" data-act="visible" data-layer="${k}"
          data-focus="vis:${k}" aria-label="Show ${wmEscape(title)}" ${on ? "checked" : ""}>
        ${wmSwatchMarkup(run)}
        <button type="button" class="lname" data-act="select" data-layer="${k}" data-focus="sel:${k}"
          aria-pressed="${mine ? "true" : "false"}"><span class="ltitle">${wmEscape(title)}</span>
          <span class="lkind">${wmEscape(kind ? WM_KIND_LABEL[kind] : layer.layerType || "Unknown")}</span></button>
        <button type="button" class="lmore" data-act="menu" data-layer="${k}" data-focus="menu:${k}"
          aria-expanded="${menu ? "true" : "false"}" aria-controls="menu-${k}" aria-label="Actions for ${wmEscape(title)}">&hellip;</button>
      </div>
      ${state.text ? `<div class="lstate ${state.tone}">${wmEscape(state.text)}</div>` : ""}
      ${readable && wmTimeNarrowed(layer) ? `<div class="lstate">Time: only features ${wmEscape(wmTimeBetween())}.</div>` : ""}
      ${readable && kind === "feature" && (layer.layerDefinition || {}).definitionExpression
        ? `<div class="lstate">Filtered: ${wmEscape(layer.layerDefinition.definitionExpression)}</div>` : ""}
      <div class="lmenu" id="menu-${k}" role="group" aria-label="Actions for ${wmEscape(title)}"${menu ? "" : " hidden"}>
        ${readable && wmExtentOf(layer) ? `<button type="button" data-act="zoom" data-layer="${k}"
          data-focus="zoom:${k}">Zoom to</button>` : ""}
        ${readable && kind === "feature" ? `<button type="button" data-act="table" data-layer="${k}" data-focus="table:${k}"
          aria-pressed="${tabled ? "true" : "false"}">${tabled ? "Hide table" : "Show table"}</button>` : ""}
        ${readable && kind === "feature" && wmEditable(layer, "Create") ? `<button type="button" data-act="addFeature"
          data-layer="${k}" data-focus="addFeature:${k}" aria-pressed="${wmAdding.layer === layer ? "true" : "false"}">Add feature</button>` : ""}
        <button type="button" data-act="up" data-layer="${k}" data-focus="up:${k}"
          data-focus-fallback="down:${k}" ${top ? "disabled" : ""}>Move up</button>
        <button type="button" data-act="down" data-layer="${k}" data-focus="down:${k}"
          data-focus-fallback="up:${k}" ${bottom ? "disabled" : ""}>Move down</button>
        <hr>
        <button type="button" class="danger" data-act="remove" data-layer="${k}" data-focus="remove:${k}">Remove</button>
      </div>
    </li>`;
  }).join("");

  wmRedraw(list, markup);
}

/**
 * A feature layer's filter: the clause, the layer's own fields to insert into it, and its error.
 *
 * <b>The fields are the layer's, because a where clause is written in its column names</b> and the
 * first version offered an invented `population > 10000` on a layer of buildings. <b>The error sits
 * beside the input</b>, tied to it with `aria-describedby`, rather than in the panel's status line
 * where it read as being about the whole map.
 */
function wmFilterMarkup(layer, run, key, title, filter) {
  const k = wmEscape(key);
  const fields = run && run.status === "ok" ? wmUserFields(run.info) : [];
  const draft = run && typeof run.filterDraft === "string" ? run.filterDraft : filter;
  const error = run && run.filterError;

  return `<div class="lfilter">
    <label class="lkind" for="flt-${k}">Filter (a where clause)</label>
    <div class="row">
      <input type="text" id="flt-${k}" value="${wmEscape(draft)}" placeholder="${wmEscape(wmFilterExample(run && run.info))}"
        data-filter="${k}" data-focus="flt:${k}" style="flex:1;width:auto" autocomplete="off" spellcheck="false"
        ${error ? `aria-invalid="true" aria-describedby="flt-err-${k}"` : ""}>
      <button class="tiny" data-act="filter" data-layer="${k}" data-focus="apply:${k}">Apply</button>
      ${filter ? `<button class="tiny" data-act="unfilter" data-layer="${k}"
        data-focus="unfilter:${k}" data-focus-fallback="flt:${k}">Clear</button>` : ""}
    </div>
    ${fields.length ? `<select class="lfields" data-insert="${k}" data-focus="fld:${k}"
        aria-label="Insert a field of ${wmEscape(title)} into its filter">
        <option value="">Insert a field…</option>
        ${fields.map(f => `<option value="${wmEscape(f.name)}">${wmEscape(f.alias && f.alias !== f.name ? `${f.name} (${f.alias})` : f.name)}</option>`).join("")}
      </select>` : ""}
    ${error ? `<p class="lerr" id="flt-err-${k}">${wmEscape(error)}</p>` : ""}
  </div>`;
}

/**
 * A feature layer's style in this map — ADR-104, Portal's *Styles* in its simple form.
 *
 * <b>Which level it changes is said on it.</b> *Apply* styles the layer in this map only and is saved with the map;
 * *Save as the layer's default* changes it everywhere, and is offered only to a role that may publish — the server
 * decides whether this user owns the layer.
 */
function wmStyleMarkup(layer, run, key, title) {
  const k = wmEscape(key);
  const draft = { ...wmDraftFromRenderer(layer), ...(run.styleDraft || {}) };
  const how = draft.how;
  const fields = wmUserFields(run.info);
  const texts = fields.filter(f => WM_FILTER_TYPES[f.type] !== "date");
  const numbers = fields.filter(f => WM_FILTER_TYPES[f.type] === "number");
  const geometry = (run.info && run.info.geometryType) || "";
  const own = !!(layer.layerDefinition && layer.layerDefinition.drawingInfo);
  const option = (value, label, chosen) => `<option value="${wmEscape(value)}"${value === chosen ? " selected" : ""}>${wmEscape(label)}</option>`;

  return `<div class="lstyle" id="sty-${k}">
    <p class="lsnote">${own
      ? (wmState.dirty ? "Styled in this map — not saved yet. Save the map to keep it." : "Styled in this map.")
      : "Drawn in the layer's own style, as every map draws it."}</p>
    <label class="lkind" for="styHow-${k}">Style</label>
    <select id="styHow-${k}" data-style-how="${k}" data-focus="styHow:${k}">
      ${option("default", "The layer's own style", how)}
      ${option("single", "One color", how)}
      ${texts.length ? option("unique", "A color per value", how) : ""}
      ${numbers.length ? option("breaks", "Counts and amounts (color)", how) : ""}
      ${numbers.length && /Point/.test(geometry) ? option("size", "Counts and amounts (size)", how) : ""}
      ${/Point/.test(geometry) ? option("heat", "Heat map", how) : ""}
    </select>
    ${how === "single" ? `<div class="row">
      <label class="lkind" for="styColour-${k}">Color</label>
      <input type="color" id="styColour-${k}" value="${wmEscape(draft.colour || "#1f5fa8")}">
      <label class="lkind" for="stySize-${k}">${/Point/.test(geometry) ? "Size" : "Width"}</label>
      <input type="number" id="stySize-${k}" min="0.5" max="40" step="0.5" style="width:5em"
        value="${wmEscape(String(draft.size || (/Point/.test(geometry) ? 8 : 1.5)))}">
    </div>` : ""}
    ${how === "unique" ? `<div class="row">
      <label class="lkind" for="styField-${k}">Field</label>
      <select id="styField-${k}">${texts.map(f => option(f.name, f.alias || f.name, draft.field)).join("")}</select>
    </div>` : ""}
    ${how === "breaks" ? `<div class="row">
      <label class="lkind" for="styField-${k}">Field</label>
      <select id="styField-${k}">${numbers.map(f => option(f.name, f.alias || f.name, draft.field)).join("")}</select>
      <label class="lkind" for="styClasses-${k}">Classes</label>
      <input type="number" id="styClasses-${k}" min="2" max="9" step="1" style="width:4em" value="${wmEscape(String(draft.classes || 5))}">
    </div>
    <div class="row">
      <label class="lkind" for="styMethod-${k}">Method</label>
      <select id="styMethod-${k}">
        ${option("esriClassifyNaturalBreaks", "Natural breaks", draft.method)}
        ${option("esriClassifyEqualInterval", "Equal interval", draft.method)}
        ${option("esriClassifyQuantile", "Quantile", draft.method)}
      </select>
      <label class="lkind" for="styRamp-${k}">Colors</label>
      <select id="styRamp-${k}">
        ${Object.entries(WM_RAMPS).map(([name, ramp]) => option(name, ramp.label, draft.ramp)).join("")}
      </select>
    </div>` : ""}
    ${how === "size" ? `<div class="row">
      <label class="lkind" for="styField-${k}">Field</label>
      <select id="styField-${k}">${numbers.map(f => option(f.name, f.alias || f.name, draft.field)).join("")}</select>
      <label class="lkind" for="styColour-${k}">Color</label>
      <input type="color" id="styColour-${k}" value="${wmEscape(draft.colour || "#1f5fa8")}">
    </div>
    <div class="row">
      <label class="lkind" for="styMin-${k}">Smallest (pt)</label>
      <input type="number" id="styMin-${k}" min="1" max="40" step="1" style="width:4em" value="${wmEscape(String(draft.minSize || 6))}">
      <label class="lkind" for="styMax-${k}">Largest (pt)</label>
      <input type="number" id="styMax-${k}" min="2" max="80" step="1" style="width:4em" value="${wmEscape(String(draft.maxSize || 30))}">
    </div>` : ""}
    ${how === "heat" ? `<div class="row">
      <label class="lkind" for="styRadius-${k}">Area of influence (px)</label>
      <input type="number" id="styRadius-${k}" min="2" max="60" step="1" style="width:4em" value="${wmEscape(String(draft.radius || 24))}">
      <label class="lkind" for="styWeight-${k}">Weight by</label>
      <select id="styWeight-${k}">${option("", "Every point the same", draft.field || "")}${numbers.map(f => option(f.name, f.alias || f.name, draft.field)).join("")}</select>
    </div>
    <p class="lsnote">Hot where points are dense. A heat map shows density, so you can't click it for one point.</p>` : ""}
    <div class="row">
      <button class="tiny" data-act="styleApply" data-layer="${k}" data-focus="styleApply:${k}">Apply to this map</button>
    </div>
    ${own ? wmStyleLegend(layer) : ""}
    ${wmMe.privileges.has("content:publishFeatures") && own && !["size", "heat"].includes(how)
      ? `<div class="lsdefault">
          <button class="tiny" data-act="styleDefault" data-layer="${k}" data-focus="styleDefault:${k}">Make default everywhere…</button>
          <p class="lkind">Changes ${wmEscape(title)} in every map that has not styled it itself.</p>
        </div>` : ""}
    ${run.styleError ? `<p class="lerr" role="alert">${wmEscape(run.styleError)}</p>` : ""}
  </div>`;
}

/**
 * What the panel shows first: the style the map already has, read back from its renderer — a map reopened with a
 * colour per value opens on *A colour per value* and its field, not on *One colour* in blue, where one press of
 * Apply would have replaced it (design review 2026-10-01).
 */
function wmDraftFromRenderer(layer) {
  const renderer = layer.layerDefinition && layer.layerDefinition.drawingInfo && layer.layerDefinition.drawingInfo.renderer;
  if (!renderer) return { how: "default" };

  const hex = colour => Array.isArray(colour)
    ? "#" + colour.slice(0, 3).map(n => Math.max(0, Math.min(255, Number(n) || 0)).toString(16).padStart(2, "0")).join("")
    : undefined;

  if (renderer.type === "heatmap") {
    return { how: "heat", radius: renderer.blurRadius, field: renderer.field || "" };
  }
  const sizeInfo = (renderer.visualVariables || []).find(v => v && v.type === "sizeInfo");
  if (renderer.type === "simple" && sizeInfo) {
    return { how: "size", field: sizeInfo.field, minSize: sizeInfo.minSize, maxSize: sizeInfo.maxSize,
      colour: hex((renderer.symbol || {}).color) };
  }
  if (renderer.type === "simple") {
    const symbol = renderer.symbol || {};
    return { how: "single", colour: hex(symbol.color), size: symbol.size || symbol.width || (symbol.outline || {}).width };
  }
  if (renderer.type === "uniqueValue") return { how: "unique", field: renderer.field1 };
  if (renderer.type === "classBreaks") {
    return { how: "breaks", field: renderer.field, classes: (renderer.classBreakInfos || []).length || 5 };
  }
  return { how: "default" };
}

/** What the colours mean: the values or class ranges of the map's own renderer, the first eight. */
function wmStyleLegend(layer) {
  const renderer = layer.layerDefinition && layer.layerDefinition.drawingInfo && layer.layerDefinition.drawingInfo.renderer;
  if (!renderer) return "";
  if (renderer.type === "heatmap") {
    return `<p class="lslegend heatlegend"><span class="heatramp" aria-hidden="true"></span> Sparse to dense${
      renderer.field ? `, weighted by ${wmEscape(renderer.field)} (low values fade)` : ""}</p>`;
  }
  const sizeInfo = (renderer.visualVariables || []).find(v => v && v.type === "sizeInfo");
  if (sizeInfo) {
    // Three circles, largest first, each labelled with the value it stands for — as ArcGIS shows it.
    const lo = Number(sizeInfo.minDataValue);
    const hi = Number(sizeInfo.maxDataValue);
    const a = Number(sizeInfo.minSize);
    const b = Number(sizeInfo.maxSize);
    const colour = wmSymbolColour(renderer.symbol) || "#1f5fa8";
    const steps = [[b, hi], [(a + b) / 2, (lo + hi) / 2], [a, lo]];
    return `<ul class="lslegend sizelegend"><li class="lkind">${wmEscape(sizeInfo.field)}</li>${steps.map(([pt, value]) => {
      const px = Math.round(wmPx(pt));
      return `<li><span class="sizedot" aria-hidden="true" style="width:${px}px;height:${px}px;background:${wmEscape(colour)}"></span>${
        wmEscape(Number(value).toLocaleString("en-US", { maximumFractionDigits: 2 }))}</li>`;
    }).join("")}</ul>`;
  }
  const rows = renderer.type === "uniqueValue" ? (renderer.uniqueValueInfos || [])
    : renderer.type === "classBreaks" ? (renderer.classBreakInfos || []) : [];
  if (!rows.length) return "";
  const shown = rows.slice(0, 8);
  return `<ul class="lslegend">${shown.map(row => `<li><span class="swatch" aria-hidden="true"
      style="background:${wmEscape(wmSymbolColour(row.symbol) || "transparent")}"></span>${wmEscape(String(row.label ?? row.value ?? ""))}</li>`).join("")}
    ${rows.length > shown.length ? `<li class="lkind">and ${rows.length - shown.length} more</li>` : ""}</ul>`;
}

/**
 * A layer's pop-up in this map — ADR-110, Portal's *Configure pop-ups* in its plain form: shown or not, a title with
 * `{field}` in it, and which fields appear under what label. Saved in the Web Map as `popupInfo`, where ArcGIS
 * clients read it.
 */
function wmPopupPanel(layer, run, key, title) {
  const k = wmEscape(key);
  const fields = wmUserFields(run.info);
  const popup = layer.popupInfo || null;
  const shown = new Map(((popup && popup.fieldInfos) || []).map(f => [f.fieldName, f]));
  const enabled = layer.popupEnabled !== false;

  // D-569: a pop-up Map Viewer wrote as `popupElements` is drawn from them, and the panel keeps them unless the reader
  // chooses a list of fields or text in their place (webmap-popup-panel.js).
  const elementsMode = typeof wmpeUses === "function" && wmpeUses(popup);
  const textMode = !elementsMode && !!(popup && popup.description);
  // D-552: the map's Arcade expressions are listed beside the fields — shown or not, labelled, a number one
  // formatted — and can be put in the text; D-569: the panel writes them too, and lists what it holds.
  const held = typeof wmppList === "function" ? wmppList(layer) : ((popup && popup.expressionInfos) || []);
  const expressions = held.filter(e => e && typeof e.name === "string")
    .map(e => ({ name: `expression/${e.name}`, title: e.title || e.name,
      type: e.returnType === "number" ? "esriFieldTypeDouble" : "esriFieldTypeString" }));

  return `<div class="lstyle ${elementsMode ? "popmode-elements" : textMode ? "popmode-text" : "popmode-fields"}" id="pop-${k}">
    <p class="lsnote">${popup ? "Customized for this map." : "Showing every field (the default)."}</p>
    <label class="check"><input type="checkbox" id="popOn-${k}"${enabled ? " checked" : ""}> Show a pop-up when a feature is clicked</label>
    <label class="lkind" for="popTitle-${k}">Title — a field in braces is its value, as {${wmEscape((fields[0] || {}).name || "name")}}</label>
    <input type="text" id="popTitle-${k}" value="${wmEscape((popup && popup.title) || "")}" placeholder="${wmEscape(title)}">
    <fieldset class="popcontent"><legend>Content</legend>
      ${elementsMode ? `<label class="check"><input type="radio" name="popMode-${k}" value="elements" checked> The Map Viewer elements</label>` : ""}
      <label class="check"><input type="radio" name="popMode-${k}" value="fields"${elementsMode || textMode ? "" : " checked"}> A list of fields</label>
      <label class="check"><input type="radio" name="popMode-${k}" value="text"${textMode ? " checked" : ""}> Text</label>
    </fieldset>
    ${elementsMode && typeof wmppElementsMarkup === "function" ? wmppElementsMarkup(popup, k) : ""}
    <div class="poptextpart">
      <label class="lkind" for="popText-${k}">Text</label>
      <textarea id="popText-${k}" rows="4" data-pop-text="${k}"
        placeholder="${wmEscape(`{${(fields[0] || {}).name || "field"}}: {${(fields[1] || fields[0] || {}).name || "field"}}`)}&#10;Written here, with a field in braces filled in.">${wmEscape((popup && popup.description) || "")}</textarea>
      <p class="lkind popinsert">Insert a field: ${fields.map(f => `<button type="button" class="tiny" data-act="popInsert"
        data-layer="${k}" data-field="${wmEscape(f.name)}">{${wmEscape(f.name)}}</button>`).join(" ")}</p>
      ${expressions.length ? `<p class="lkind popinsert">Insert an expression: ${expressions.map(e => `<button type="button" class="tiny" data-act="popInsert"
        data-layer="${k}" data-field="${wmEscape(e.name)}" title="{${wmEscape(e.name)}}">${wmEscape(e.title)}</button>`).join(" ")}</p>` : ""}
    </div>
    <div class="popimagepart">
    <label class="lkind" for="popImage-${k}">Image — a field holding its web address (https://…)</label>
    <select id="popImage-${k}">
      <option value="">No image</option>
      ${fields.filter(f => WM_FILTER_TYPES[f.type] === "text").map(f => `<option value="${wmEscape(f.name)}"${wmPopupImageField(popup) === f.name ? " selected" : ""}>${wmEscape(f.alias || f.name)}</option>`).join("")}
    </select>
    <p class="lkind">Shown only for features whose value starts with http:// or https://.</p>
    </div>
    <table class="popfields"><thead><tr><th class="popshow">Show</th><th>Field</th>
      <th><span class="popfieldshead">Label and format</span><span class="poptexthead">Format of {field} in the text</span></th></tr></thead><tbody>
      ${fields.map(f => {
        const at = shown.get(f.name);
        const visible = popup ? !!(at && at.visible !== false) : true;
        return `<tr><td><input type="checkbox" data-pop-field="${wmEscape(f.name)}"${visible ? " checked" : ""}
            aria-label="Show ${wmEscape(f.name)}"></td><td>${wmEscape(f.name)}</td>
          <td><input type="text" data-pop-label="${wmEscape(f.name)}" value="${wmEscape((at && at.label) || f.alias || f.name)}"
            aria-label="Label of ${wmEscape(f.name)}">${(() => {
              const control = wmFormatControl(f, at && at.format);
              return control ? `<div class="popfmt">${control}</div>` : "";
            })()}</td></tr>`;
      }).join("")}
      ${expressions.map(e => {
        const at = shown.get(e.name);
        const visible = !!(at && at.visible !== false);
        return `<tr><td><input type="checkbox" data-pop-field="${wmEscape(e.name)}"${visible ? " checked" : ""}
            aria-label="Show the expression ${wmEscape(e.title)}"></td><td>${wmEscape(e.title)}<br><span class="lkind">Arcade expression</span></td>
          <td><input type="text" data-pop-label="${wmEscape(e.name)}" value="${wmEscape((at && at.label) || e.title)}"
            aria-label="Label of the expression ${wmEscape(e.title)}">${(() => {
              const control = wmFormatControl(e, at && at.format);
              return control ? `<div class="popfmt">${control}</div>` : "";
            })()}</td></tr>`;
      }).join("")}
    </tbody></table>
    ${typeof wmppMarkup === "function" ? wmppMarkup(layer, k) : ""}
    <div class="row">
      <button class="tiny" data-act="popupApply" data-layer="${k}" data-focus="popupApply:${k}">Apply to this map</button>
      ${popup ? `<button class="tiny" data-act="popupReset" data-layer="${k}" data-focus="popupReset:${k}">Every field again</button>` : ""}
    </div>
    <p class="lsnote" id="popSays-${k}">${wmEscape(run.popupSaid || "")}</p>
  </div>`;
}

/**
 * A pop-up for every feature layer that has none and has not had pop-ups turned off, written when the map is saved —
 * ADR-077 condition 5, 2026-11-08. ArcGIS's map viewer saves one for each feature layer it adds, and ArcGIS Field Maps
 * builds its collection form from it: measured on an emulator, a map whose layer had no `popupInfo` offered Collect and
 * then refused every form with *The form contains unsupported data*, and the same layer with one collected a point.
 * Every field the layer reports, shown, editable where the layer says it is; the display field as the title.
 */
function wmDefaultPopups() {
  for (const layer of wmState.doc.operationalLayers || []) {
    if (layer.layerType !== "ArcGISFeatureLayer" || layer.popupInfo || layer.popupEnabled === false) continue;
    const run = wmRuntime.get(layer);
    const info = run && run.info;
    const fields = wmUserFields(info);
    if (!fields.length) continue;
    layer.popupInfo = {
      title: info.displayField ? `{${info.displayField}}` : (layer.title || ""),
      showAttachments: true,
      fieldInfos: fields.map(f => ({ fieldName: f.name, label: f.alias || f.name, visible: true, isEditable: f.editable !== false })),
    };
  }
}

/** Reads a layer's Pop-up panel into the Web Map's `popupInfo` and `popupEnabled`. */
function wmApplyPopup(layer, reset = false) {
  const k = layer.id;
  const panel = wm$(`pop-${k}`);
  if (!panel) return;

  layer.popupEnabled = wm$(`popOn-${k}`).checked;
  if (layer.popupEnabled) delete layer.popupEnabled;

  const run = wmRuntime.get(layer);
  const known = new Set(wmUserFields(run && run.info).map(f => f.name));
  // D-552: an expression of the map's pop-up is named as {expression/name}, its name read without regard to case.
  const before = layer.popupInfo || {};
  // D-569: the expressions the panel holds — the map's, with those written or deleted here.
  const heldExpressions = (typeof wmppList === "function" ? wmppList(layer) : (before.expressionInfos || []))
    .filter(e => e && typeof e.name === "string");
  const expressionNames = new Set(heldExpressions.map(e => e.name.toLowerCase()));
  const isKnown = n => known.has(n) || (/^expression\//i.test(n) && expressionNames.has(n.slice(11).trim().toLowerCase()));
  const mode = (panel.querySelector(`input[name="popMode-${k}"]:checked`) || {}).value;
  const textMode = mode === "text";
  const elementsMode = mode === "elements";
  const text = textMode ? (wm$(`popText-${k}`).value || "").trim() : "";
  const unknown = [...(`${wm$(`popTitle-${k}`).value} ${text}`.matchAll(/\{([^}]+)\}/g))]
    .map(m => m[1].trim()).filter(n => !isKnown(n));

  if (!reset && unknown.length) {
    if (run) run.popupSaid = `${unknown.map(n => `{${n}}`).join(", ")} ${unknown.length === 1 ? "is not a field or an expression" : "are not fields or expressions"} of this layer; nothing was applied.`;
    wmDrawLayerList();
    wmSayIn("layersStatus", run ? run.popupSaid : "", true);
    return;
  }

  if (reset) {
    delete layer.popupInfo;
  } else {
    // D-552, D-569: what the panel does not write — `layerOptions`, `relatedRecordsInfo`, `showLastEditInfo` and the
    // like — is kept as the map had it; with the Map Viewer elements chosen, the elements and what they read are too.
    const kept = { ...before };
    for (const name of ["expressionInfos", "title", "fieldInfos", "showAttachments", ...(elementsMode ? [] : ["popupElements", "description", "mediaInfos"])]) {
      delete kept[name];
    }
    layer.popupInfo = {
      ...kept,
      ...(heldExpressions.length ? { expressionInfos: heldExpressions.map(e => ({ ...e })) } : {}),
      title: wm$(`popTitle-${k}`).value.trim() || undefined,
      // A pop-up that does not say so hides a feature's attachments in ArcGIS clients (Field Maps among them); the
      // map's pop-up chooses fields, not whether photos stay visible (ArcGIS review, 2026-10-01).
      showAttachments: true,
      // ADR-122: text in place of the field list, and an image from a field holding its address.
      ...(text ? { description: text } : {}),
      ...(!elementsMode && wm$(`popImage-${k}`).value
        ? { mediaInfos: [{ type: "image", title: "", caption: "", value: { sourceURL: `{${wm$(`popImage-${k}`).value}}` } }] }
        : {}),
      fieldInfos: [...panel.querySelectorAll("[data-pop-field]")].map(box => {
        const name = box.dataset.popField;
        const format = wmReadFormat(panel, name);
        return {
          fieldName: name,
          label: (panel.querySelector(`[data-pop-label="${CSS.escape(name)}"]`) || {}).value || name,
          visible: box.checked,
          ...(format ? { format } : {}),
        };
      }),
    };
  }

  if (typeof wmppForget === "function") wmppForget(layer);
  const said = reset
    ? `${layer.title} shows every field again. Save the map to keep it.`
    : `The pop-up of ${layer.title} is set in this map. Save the map to keep it.`;
  if (run) run.popupSaid = said;
  wmMarkDirty();
  wmDrawLayerList();
  wmSayIn("layersStatus", said);
}

/** The colour ramps the classes panel offers, light to strong. */
const WM_RAMPS = {
  reds: { label: "Yellow to red", from: [255, 255, 178, 255], to: [189, 0, 38, 255] },
  blues: { label: "Light to dark blue", from: [222, 235, 247, 255], to: [8, 81, 156, 255] },
  greens: { label: "Light to dark green", from: [229, 245, 224, 255], to: [0, 109, 44, 255] },
  purples: { label: "Light to dark purple", from: [239, 237, 245, 255], to: [84, 39, 143, 255] },
};

/** One symbol of a colour, in the shape the layer's geometry takes. */
function wmSimpleSymbol(geometry, hex, size) {
  const rgb = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));
  if (/Point/.test(geometry)) {
    return { type: "esriSMS", style: "esriSMSCircle", color: [...rgb, 255], size,
      outline: { type: "esriSLS", style: "esriSLSSolid", color: [255, 255, 255, 255], width: 0.75 } };
  }
  if (/Polyline/.test(geometry)) {
    return { type: "esriSLS", style: "esriSLSSolid", color: [...rgb, 255], width: size };
  }
  return { type: "esriSFS", style: "esriSFSSolid", color: [...rgb, 150],
    outline: { type: "esriSLS", style: "esriSLSSolid", color: [...rgb, 255], width: size } };
}

/** Draws a layer again after its style changed: the source's fields may have changed with it. */
function wmRestyle(layer) {
  const run = wmRuntime.get(layer);
  if (!run) return;
  // Only the drawn layer goes: `wmRemoveFromMap` also forgets the layer's state, which this keeps.
  if (run.ol) wmDropDrawn(run.ol);
  const index = wmLayers().indexOf(layer);
  run.ol = wmBuildLayer(layer, run, Math.max(index, 0));
  if (run.ol) {
    wmMap.addLayer(run.ol);
    wmApply(layer, index);
  }
}

/** Reads the panel, builds the renderer — here or with the layer's `generateRenderer` — and puts it on the map. */
async function wmApplyStyle(layer) {
  const run = wmRuntime.get(layer);
  const k = layer.id;
  const how = (wm$(`styHow-${k}`) || {}).value || "default";
  const geometry = (run.info && run.info.geometryType) || "";
  run.styleError = null;

  if (!layer.layerDefinition || typeof layer.layerDefinition !== "object") layer.layerDefinition = {};

  try {
    if (how === "default") {
      delete layer.layerDefinition.drawingInfo;
    } else if (how === "single") {
      const colour = wm$(`styColour-${k}`).value;
      const size = Number(wm$(`stySize-${k}`).value) || 1;
      run.styleDraft = { ...(run.styleDraft || {}), how, colour, size };
      layer.layerDefinition.drawingInfo = { renderer: { type: "simple", symbol: wmSimpleSymbol(geometry, colour, size) } };
    } else if (how === "heat") {
      // ADR-121: ArcGIS's heatmap renderer, as Map Viewer writes one.
      const radius = Math.max(2, Math.min(60, Number(wm$(`styRadius-${k}`).value) || 24));
      const field = wm$(`styWeight-${k}`).value;
      run.styleDraft = { ...(run.styleDraft || {}), how, radius, field };
      layer.layerDefinition.drawingInfo = { renderer: {
        type: "heatmap", blurRadius: radius, ...(field ? { field } : {}), maxPixelIntensity: 100, minPixelIntensity: 0,
        colorStops: WM_HEAT_STOPS.map(([ratio, color]) => ({ ratio, color })),
      } };
    } else if (how === "size") {
      // ADR-121: one symbol whose size follows a number, the range read from the layer's own statistics.
      const field = wm$(`styField-${k}`).value;
      const colour = wm$(`styColour-${k}`).value;
      const minSize = Math.max(1, Number(wm$(`styMin-${k}`).value) || 6);
      const maxSize = Math.max(minSize + 1, Number(wm$(`styMax-${k}`).value) || 30);
      const stats = await wmFetch(`${layer.url}/query?` + wmParams({
        where: "1=1", returnGeometry: false, f: "json",
        outStatistics: JSON.stringify([
          { statisticType: "min", onStatisticField: field, outStatisticFieldName: "lo" },
          { statisticType: "max", onStatisticField: field, outStatisticFieldName: "hi" }]),
      }));
      const row = (((stats || {}).features || [])[0] || {}).attributes || {};
      const lo = Number(row.lo ?? row.LO);
      const hi = Number(row.hi ?? row.HI);
      if (!Number.isFinite(lo) || !Number.isFinite(hi)) throw new Error(`the layer has no values of ${field} to size by`);
      run.styleDraft = { ...(run.styleDraft || {}), how, field, colour, minSize, maxSize };
      layer.layerDefinition.drawingInfo = { renderer: {
        type: "simple", symbol: wmSimpleSymbol(geometry, colour, minSize),
        visualVariables: [{ type: "sizeInfo", field, minDataValue: lo, maxDataValue: hi, minSize, maxSize }],
      } };
    } else {
      const field = wm$(`styField-${k}`).value;
      const base = wmSimpleSymbol(geometry, "#888888", /Point/.test(geometry) ? 8 : 1);
      let definition;

      if (how === "unique") {
        run.styleDraft = { ...(run.styleDraft || {}), how, field };
        definition = { type: "uniqueValueDef", uniqueValueFields: [field], baseSymbol: base };
      } else {
        const classes = Math.min(9, Math.max(2, Number(wm$(`styClasses-${k}`).value) || 5));
        const method = wm$(`styMethod-${k}`).value;
        const rampName = wm$(`styRamp-${k}`).value;
        const ramp = WM_RAMPS[rampName] || WM_RAMPS.reds;
        run.styleDraft = { ...(run.styleDraft || {}), how, field, classes, method, ramp: rampName };
        definition = {
          type: "classBreaksDef", classificationField: field, classificationMethod: method, breakCount: classes,
          baseSymbol: base,
          colorRamp: { type: "algorithmic", fromColor: ramp.from, toColor: ramp.to, algorithm: "esriCIELabAlgorithm" },
        };
      }

      const renderer = await wmFetch(`${layer.url}/generateRenderer?` + wmParams({
        classificationDef: JSON.stringify(definition), f: "json" }));
      layer.layerDefinition.drawingInfo = { renderer };
    }
  } catch (e) {
    run.styleError = `Not applied: ${e.message || e}`;
    wmDrawLayerList();
    wmSayIn("layersStatus", `The style of ${layer.title} was not applied.`, true);
    return;
  }

  wmRestyle(layer);
  wmMarkDirty();
  wmDrawLayerList();
  wmSayIn("layersStatus", how === "default"
    ? `${layer.title} is drawn in its own style again.`
    : `${layer.title} is styled in this map. Save the map to keep it.`);
}

/** Sends this map's style of a layer to the layer as its default, then lets the map follow it. */
async function wmSaveStyleAsDefault(layer) {
  const run = wmRuntime.get(layer);
  const drawing = layer.layerDefinition && layer.layerDefinition.drawingInfo;
  if (!run || !drawing) return;

  // The catalogue name is the address; `name` is the label a titled layer is called by (2026-10-18).
  const name = (run.info && (run.info.catalogName || run.info.name)) || layer.title;
  if (!confirm(`Make this the default style of '${name}'? Every map and client that has not styled it itself will draw it this way.`)) return;

  try {
    await wmFetch(`/admin/layers/${encodeURIComponent(name)}/symbology`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(drawing),
    });
  } catch (e) {
    run.styleError = `Not saved as the default: ${e.message || e}`;
    wmDrawLayerList();
    wmSayIn("layersStatus", `The default style of ${name} was not changed.`, true);
    return;
  }

  // The default now is what this map drew; the map's copy is dropped so it follows the layer from here on.
  delete layer.layerDefinition.drawingInfo;
  run.info = await wmFetch(`${wmProbeUrl(layer)}?f=json`).catch(() => run.info);
  run.styleError = null;
  run.styleDraft = { how: "default" };
  wmRestyle(layer);
  wmMarkDirty();
  wmDrawLayerList();
  wmSayIn("layersStatus", `The default style of ${name} is now this one.`);
}

function wmLayerById(id) {
  return wmLayers().find(layer => layer.id === id);
}

/** Moves a layer one step up or down the stack. */
function wmMove(layer, direction) {
  const layers = wmLayers();
  const at = layers.indexOf(layer);
  const to = at + direction;
  if (at < 0 || to < 0 || to >= layers.length) return;
  layers.splice(at, 1);
  layers.splice(to, 0, layer);
  wmApplyAll();
  wmMarkDirty();
  wmDrawLayerList();
  wmSayIn("layersStatus", `${layer.title} moved ${direction > 0 ? "up" : "down"}.`);
}

/** Applies a where clause to a feature layer, after asking the layer whether it reads it. */
async function wmSetFilter(layer, expression) {
  const clause = String(expression || "").trim();
  const run = wmRuntime.get(layer);

  if (clause) {
    try {
      await wmFetch(`${layer.url}/query?` + wmParams({ where: clause, returnCountOnly: true, f: "json" }));
    } catch (e) {
      // Beside the input, and the draft kept, so the reader corrects what they typed.
      if (run) {
        run.filterError = `Not applied: ${e.message}`;
        run.filterDraft = clause;
      }
      wmDrawLayerList();
      wmSayIn("layersStatus", `The filter on ${layer.title} was not applied.`, true);
      return;
    }
  }

  if (run) {
    run.filterError = null;
    run.filterDraft = undefined;
  }

  if (!layer.layerDefinition || typeof layer.layerDefinition !== "object") layer.layerDefinition = {};

  if (clause) layer.layerDefinition.definitionExpression = clause;
  else delete layer.layerDefinition.definitionExpression;

  if (run && run.ol && run.ol.getSource && run.ol.getSource().refresh) {
    run.truncated = false;
    run.ol.getSource().refresh();
  }

  // The table shows the filtered layer too, from its first page (design review 2026-10-01).
  if (wmTable.layer === layer && !wmTableChanges().length) {
    wmTable.page = 0;
    wmLoadTable();
  }

  wmMarkDirty();
  wmDrawLayerList();
  wmSayIn("layersStatus", clause ? `${layer.title} is filtered.` : `${layer.title} shows every feature.`);
}

function wmLayerOnChange(event) {
  const t = event.target;

  // ADR-136: an imagery layer shown through a raster function — the Web Map's own `renderingRule`.
  // ADR-158: a band function's argument changed — the rule rebuilt and the layer drawn again.
  if (t.dataset && t.dataset.act === "ruleArg") {
    const layer = wmLayerById(t.dataset.layer);
    if (!layer || !layer.renderingRule) return;
    const args = { ...(layer.renderingRule.rasterFunctionArguments || {}) };
    if (layer.renderingRule.rasterFunction === "ExtractBand") {
      const ids = [...(args.BandIDs || [0, 1, 2])];
      ids[{ R: 0, G: 1, B: 2 }[t.dataset.arg]] = Number(t.value);
      args.BandIDs = ids;
    } else if (t.dataset.arg === "BandIndexes") {
      args.BandIndexes = t.value.trim();
    } else {
      args[t.dataset.arg] = Number(t.value);
    }
    if (args.VisibleBandID != null && args.VisibleBandID === args.InfraredBandID) {
      // The select put back to the band still drawn, so what is shown is what the map uses.
      t.value = String(layer.renderingRule.rasterFunctionArguments[t.dataset.arg]);
      wmSayIn("layersStatus", "Not applied: choose two different bands for red and infrared.", true);
      return;
    }
    wmApplyRuleArgs(layer, args);
    return;
  }

  if (t.dataset && t.dataset.act === "renderingRule") {
    const layer = wmLayerById(t.dataset.layer);
    const run = layer && wmRuntime.get(layer);
    if (!layer) return;
    // ADR-158: a band function starts with its arguments — false colour, NDVI's red and near infrared, an expression.
    const defaults = wmRuleDefaults(t.value, ((run && run.info) || {}).bandCount || 1);
    if (t.value) layer.renderingRule = defaults ? { rasterFunction: t.value, rasterFunctionArguments: defaults } : { rasterFunction: t.value };
    else delete layer.renderingRule;
    const source = run && run.ol && run.ol.getSource && run.ol.getSource();
    if (source && source.updateParams) source.updateParams({ RENDERINGRULE: layer.renderingRule ? JSON.stringify(layer.renderingRule) : undefined });
    wmMarkDirty();
    wmDrawLayerList();
    if (run) { run.ruleError = null; run.ruleDraft = undefined; }
    wmSayIn("layersStatus", t.value === "None" ? `${layer.title} is shown as its raw values.`
      : t.value ? `${layer.title} is shown as ${t.value === "NDVI" ? "NDVI" : wmFunctionLabel(t.value).toLowerCase()}.`
      : `${layer.title} is back to the service default.`);
    return;
  }

  if (t.dataset && t.dataset.styleHow) {
    const layer = wmLayerById(t.dataset.styleHow);
    const run = layer && wmRuntime.get(layer);
    if (run) {
      run.styleDraft = { ...(run.styleDraft || {}), how: t.value };
      wmDrawLayerList();
    }
    return;
  }

  // Insert a field name where the cursor is in that layer's filter, and go back to the filter.
  if (t.dataset && t.dataset.insert) {
    const input = wm$(`flt-${t.dataset.insert}`);
    const name = t.value;
    t.value = "";
    if (!input || !name) return;
    const at = input.selectionStart ?? input.value.length;
    const end = input.selectionEnd ?? at;
    const before = input.value.slice(0, at);
    const spaced = before && !/\s$/.test(before) ? " " : "";
    input.value = `${before}${spaced}${name} ${input.value.slice(end)}`.replace(/\s+$/, " ");
    const run = wmRuntime.get(wmLayerById(t.dataset.insert));
    if (run) run.filterDraft = input.value;
    input.focus();
    const caret = before.length + spaced.length + name.length + 1;
    input.setSelectionRange(caret, caret);
    return;
  }

  const layer = t.dataset && t.dataset.layer && wmLayerById(t.dataset.layer);
  if (!layer) return;

  if (t.dataset.act === "visible") {
    layer.visibility = t.checked;
    wmApply(layer, wmLayers().indexOf(layer));
    wmMarkDirty();
    wmDrawLayerList();
  }

  if (t.dataset.act === "opacity") {
    layer.opacity = Math.max(0, Math.min(1, (100 - Number(t.value)) / 100));
    wmApply(layer, wmLayers().indexOf(layer));
    wmMarkDirty();
  }

  // ADR-123, ADR-259: whether a click on this image answers its pixel, from its Properties.
  if (t.dataset.act === "pixelsCheck") {
    layer.popupEnabled = t.checked;
    wmMarkDirty();
    wmDrawLayerList();
  }

  // ADR-117: a label setting takes effect as it is changed, as ArcGIS Map Viewer's do (design review 2026-10-01).
  if (t.dataset.act === "labelsApply") wmApplyLabels(layer);
}

function wmLayerOnInput(event) {
  const t = event.target;

  // What is typed survives a redraw of the list — a view that loads more features redraws it.
  if (t.dataset.filter) {
    const run = wmRuntime.get(wmLayerById(t.dataset.filter));
    if (run) run.filterDraft = t.value;
    return;
  }

  if (t.dataset.act !== "opacity") return;
  const layer = wmLayerById(t.dataset.layer);
  if (!layer) return;
  // The slider is transparency, as its label says: right is more see-through (ADR-259's desktop review, 2026-11-04).
  layer.opacity = Math.max(0, Math.min(1, (100 - Number(t.value)) / 100));
  t.setAttribute("aria-valuetext", `${t.value}% transparent`);
  const said = wm$(`opSaid-${layer.id}`);
  if (said) said.textContent = `${t.value}%`;
  wmApply(layer, wmLayers().indexOf(layer));
}

function wmLayerOnKeydown(event) {
  const t = event.target;
  if (event.key === "Enter" && t.dataset.filter) {
    event.preventDefault();
    const layer = wmLayerById(t.dataset.filter);
    if (layer) wmSetFilter(layer, t.value);
  }
}

function wmLayerOnClick(event) {
  const t = event.target.closest("button[data-act]");
  if (!t) return;
  const layer = wmLayerById(t.dataset.layer);
  if (!layer) return;

  // A reset asks for the saved state, so what was typed in its panel is let go before the redraw would keep it.
  if (/Reset$/.test(t.dataset.act)) wmForgetEdits(t.closest(".lstyle"));

  // A menu's action other than moving closes the menu (ADR-259).
  if (["zoom", "table", "addFeature", "remove"].includes(t.dataset.act)) wmMenuOpen = null;

  switch (t.dataset.act) {
    case "select": wmSelectLayer(layer, `sel:${layer.id}`); break;
    case "menu": {
      wmMenuOpen = wmMenuOpen === layer.id ? null : layer.id;
      wmDrawLayerRows();
      if (wmMenuOpen) wm$(`menu-${layer.id}`)?.scrollIntoView({ block: "nearest" });
      const first = wmMenuOpen && wm$(`menu-${layer.id}`)?.querySelector("button:not(:disabled)");
      if (first) first.focus(); else wm$("layerList").querySelector(`[data-act=menu][data-layer="${CSS.escape(layer.id)}"]`)?.focus();
      break;
    }
    case "up": wmMove(layer, +1); break;
    case "down": wmMove(layer, -1); break;
    case "zoom": wmFit(wmExtentOf(layer)); break;
    case "filter": {
      const input = wm$(`flt-${layer.id}`);
      wmSetFilter(layer, input ? input.value : "");
      break;
    }
    case "unfilter": wmSetFilter(layer, ""); break;
    case "style": wmSide.layer = layer.id; wmOpenTool("style"); break;
    case "styleApply": wmApplyStyle(layer); break;
    case "table":
      if (!wmMayLeaveTable()) break;
      wmTable.layer === layer ? wmCloseTable() : wmOpenTable(layer);
      wmDrawLayerList();
      break;
    case "addFeature": wmAdding.layer === layer ? wmStopAdding() : wmStartAdding(layer); wmDrawLayerList(); break;
    // ADR-123: whether a click on this image answers its pixel — `popupEnabled`, as ArcGIS saves it.
    case "pixels":
      layer.popupEnabled = layer.popupEnabled === false;
      wmMarkDirty();
      wmDrawLayerList();
      break;
    case "popup": wmSide.layer = layer.id; wmOpenTool("popup"); break;
    case "labels": wmSide.layer = layer.id; wmOpenTool("labels"); break;
    case "labelsReset": wmApplyLabels(layer, true); break;
    case "popInsert": {
      // Puts `{field}` where the cursor is in the text, and goes back to it.
      const area = wm$(`popText-${layer.id}`);
      const button = event.target.closest("[data-field]");
      if (!area || !button) break;
      const token = `{${button.dataset.field}}`;
      const at = area.selectionStart ?? area.value.length;
      const end = area.selectionEnd ?? at;
      area.value = area.value.slice(0, at) + token + area.value.slice(end);
      area.focus();
      area.setSelectionRange(at + token.length, at + token.length);
      break;
    }
    case "popupApply": wmApplyPopup(layer); break;
    case "popupReset": wmApplyPopup(layer, true); break;
    case "styleDefault": wmSaveStyleAsDefault(layer); break;
    case "remove": {
      const layers = wmLayers();
      const at = layers.indexOf(layer);
      wmRemoveFromMap(layer);
      layers.splice(at, 1);
      wmApplyAll();
      wmMarkDirty();
      if (wmTable.layer === layer) wmCloseTable();
      wmDrawTime();
      wmDrawLayerList();
      // Said in the header, with what is left: it went on counting the removed layers (ADR-079's review, 2026-10-14),
      // and saying it in the list's own line as well announced it twice.
      wmSaySummary(`${layer.title} was removed.`);
      // Focus the neighbour the reader was next to, or the Add button when nothing is left.
      const next = layers[Math.min(at, layers.length - 1)];
      const target = next ? wm$("layerList").querySelector(`[data-act=select][data-layer="${CSS.escape(next.id)}"]`) : wm$("addLayer");
      if (target) target.focus();
      break;
    }
    default: break;
  }
}

for (const region of [wm$("layerList"), wm$("layerTool")]) {
  region.addEventListener("change", wmLayerOnChange);
  region.addEventListener("input", wmLayerOnInput);
  region.addEventListener("keydown", wmLayerOnKeydown);
  region.addEventListener("click", wmLayerOnClick);
}

// The empty panel's way to Add, which names no layer.
wm$("layerTool").addEventListener("click", event => {
  if (!event.target.closest("[data-act=openAdd]")) return;
  wm$("addLayer").click();
});

// A ⋯ menu closes on Escape, giving the keyboard back to its button, and on a click anywhere outside it.
wm$("layerList").addEventListener("keydown", event => {
  if (event.key !== "Escape" || !wmMenuOpen || !event.target.closest(".lmenu")) return;
  event.stopPropagation();
  const key = wmMenuOpen;
  wmMenuOpen = null;
  wmDrawLayerRows();
  wm$("layerList").querySelector(`[data-act=menu][data-layer="${CSS.escape(key)}"]`)?.focus();
});
document.addEventListener("click", event => {
  if (!wmMenuOpen || event.target.closest(".lmenu, .lmore")) return;
  wmMenuOpen = null;
  wmDrawLayerRows();
});

wm$("frameAll").addEventListener("click", async () => {
  if (wm$("frameAll").getAttribute("aria-disabled") === "true" || !wmState.doc) return;
  const boxes = wmLayers().map(wmExtentOf).filter(Boolean);

  // A map whose layers are all in its basemap is framed on the basemap's tile services (UX sweep C1).
  if (!boxes.length) {
    const tiles = wmBaseLayers().filter(l => l.layerType === "VectorTileLayer" && l.visibility !== false);
    const read = await Promise.all(tiles.map(entry => wmFetch(`${wmBaseService(entry)}?f=json`).catch(() => null)));
    for (const doc of read) {
      const box = doc && doc.fullExtent;
      if (!box || !Number.isFinite(box.xmin)) continue;
      const reference = box.spatialReference || {};
      const wkid = reference.latestWkid || reference.wkid || 102100;
      try {
        boxes.push(ol.proj.transformExtent([box.xmin, box.ymin, box.xmax, box.ymax],
          wkid === 102100 || wkid === 3857 ? WM_MERCATOR : `EPSG:${wkid}`, WM_MERCATOR));
      } catch {
        // A reference this page does not know frames nothing rather than the wrong place.
      }
    }
  }

  if (!boxes.length) {
    wmSayIn("layersStatus", "No layer on this map says where it is.");
    return;
  }
  wmFit(boxes.reduce((all, box) => ol.extent.extend(all, box), ol.extent.createEmpty()));
});

// ----------------------------------------------------------------------------- Add layer

let wmServices = null;   // [{ name, type }] once read: every face the directory lists
let wmAddItems = null;   // [{ id, title, kind, name, type, owner, modified }] once read: the layer items
let wmAddShown = 50;     // how many entries the list draws before "Show more"

/** Every service this reader can see, walking the directory's folders. */
async function wmReadServices() {
  const found = [];
  const root = await wmFetch("/rest/services?f=json");

  const take = directory => {
    for (const service of directory.services || []) {
      if (["FeatureServer", "MapServer", "VectorTileServer", "ImageServer"].includes(service.type)) {
        found.push({ name: service.name, type: service.type });
      }
    }
  };

  take(root);

  for (const folder of root.folders || []) {
    try {
      take(await wmFetch(`/rest/services/${folder.split("/").map(encodeURIComponent).join("/")}?f=json`));
    } catch {
      // A folder that will not list is a folder with nothing this reader may see.
    }
  }

  return found.sort((a, b) => a.name.localeCompare(b.name) || a.type.localeCompare(b.type));
}

/** The portal item types Add lists, and the face each is drawn through. */
const WM_ITEM_FACE = {
  "Feature Service": "FeatureServer",
  "Vector Tile Service": "VectorTileServer",
  "Image Service": "ImageServer",
  "Map Service": "MapServer",
};

const WM_TYPE_LABEL = { FeatureServer: "Features", MapServer: "Map image", VectorTileServer: "Vector tiles", ImageServer: "Imagery" };

/** What an entry's meta line calls its kind, as ArcGIS Map Viewer's Browse layers does. */
const WM_KIND_NAME = { FeatureServer: "Feature layer", MapServer: "Map image layer", VectorTileServer: "Vector tile layer", ImageServer: "Imagery layer" };

/** The kinds a service is added as, the one a person almost always wants first. */
const WM_TYPE_ORDER = ["FeatureServer", "ImageServer", "VectorTileServer", "MapServer"];

/**
 * The layer items this reader may see, from the portal's search, page by page.
 *
 * <b>Items, not the directory</b> (UX review 2026-11-04): the directory knows a service's name and its protocols, so the
 * list was 29 identifiers with 70 equal buttons under them. An item has a title, a kind, an owner and a date, and is one
 * thing to add, as in ArcGIS Map Viewer's Browse layers. Its service and face come from its URL.
 */
async function wmReadAddItems() {
  const items = [];
  let start = 1;

  for (let page = 0; page < 20 && start > 0; page++) {
    const found = await wmFetch(`/sharing/rest/search?f=json&q=&num=100&start=${start}&sortField=title&sortOrder=asc`);

    for (const item of found.results || []) {
      const face = WM_ITEM_FACE[item.type];
      const at = /\/rest\/services\/(.+)\/(FeatureServer|MapServer|VectorTileServer|ImageServer)\/?$/i.exec(String(item.url || ""));
      if (!face || !at) continue;

      let name = at[1];
      try { name = decodeURIComponent(name); } catch { /* an address with a stray % is kept as written */ }
      items.push({
        id: item.id, title: item.title || name.split("/").pop(), type: face, name,
        owner: item.owner || "", modified: item.modified || item.created || 0,
      });
    }

    start = found.nextStart;
  }

  return items;
}

/** Whether the map already holds this service in this form. */
function wmOnMap(name, type) {
  const needle = `/rest/services/${name}/${type}`.toLowerCase();
  return wmLayers().some(layer => {
    let at = String(layer.url || layer.styleUrl || "");
    try { at = decodeURIComponent(at); } catch { /* an address with a stray % is compared as written */ }
    return at.toLowerCase().includes(needle);
  });
}

/**
 * An entry's control: *Add*, or *On map* where the map already has it.
 *
 * <b>*On map* carries the Add button's focus key and can take focus</b>, so the keyboard lands on the
 * sentence that replaced the button it pressed, rather than falling to the page.
 */
function wmAddControl(name, type, title) {
  const key = `add:${type}:${name}`;
  const kind = WM_TYPE_LABEL[type] || type;
  return wmOnMap(name, type)
    ? `<span class="onmap" tabindex="-1" data-focus="${wmEscape(key)}"><svg class="i" aria-hidden="true" viewBox="0 0 24 24"><path d="m5 12 5 5 9-10"/></svg>On map</span>`
    : `<button class="addone" data-add="${wmEscape(name)}" data-type="${wmEscape(type)}" data-focus="${wmEscape(key)}"
        data-title="${wmEscape(title)}" aria-label="Add ${wmEscape(title)} as ${wmEscape(kind)}"><svg class="i" aria-hidden="true" viewBox="0 0 24 24"><path d="M12 5v14M5 12h14"/></svg>Add</button>`;
}

/** A kind's small picture, so the kind is said by shape as well as by the words beside it. */
function wmKindIcon(type) {
  const path = {
    FeatureServer: "M5 6h.01M4 20l5-6 4 3 6-7M13 4h7v6h-7z",
    VectorTileServer: "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z",
    ImageServer: "M4 5h16v14H4zM4 16l5-5 4 4 3-3 4 4",
    MapServer: "M3 6l6-2 6 2 6-2v14l-6 2-6-2-6 2zM9 4v14M15 6v14",
  }[type] || "M4 4h16v16H4z";
  return `<span class="kindicon" aria-hidden="true"><svg viewBox="0 0 24 24"><path d="${path}"/></svg></span>`;
}

/** A date as an entry's meta line says it: Updated 3 Oct 2026. */
function wmShortDate(ms) {
  if (!ms) return "";
  try {
    return `Updated ${new Date(ms).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" })}`;
  } catch {
    return "";
  }
}

/**
 * The list: one entry per layer item, one Add each.
 *
 * <b>One choice per entry</b> (UX review 2026-11-04): each service offered every protocol as an equal button, 70 of them
 * for 29 services, and nothing said which to press. An item is already one kind — a feature layer, a vector tile layer —
 * so its Add needs no question. A feature layer that can also be drawn as one map image offers that behind its ⋯, as
 * ArcGIS keeps other ways to add a layer out of the list.
 * <b>No folder headings</b>: Browse layers does not group by folder. The folder is said only where it tells two entries of
 * the same title apart.
 */
function wmDrawAddList(sayCount = true) {
  const list = wm$("addList");
  if (!wmAddItems) return;

  const faces = new Set((wmServices || []).map(s => `${s.name}\n${s.type}`));
  const needle = wm$("addFilter").value.trim().toLowerCase();
  const kind = wm$("addKinds").querySelector("[aria-pressed=true]")?.dataset.kind || "";
  const mine = wm$("addSource").querySelector("[aria-pressed=true]")?.dataset.source === "mine";
  const all = wmAddItems;

  const shown = all.filter(item =>
    (!needle || item.title.toLowerCase().includes(needle) || item.name.toLowerCase().includes(needle))
    && (!kind || item.type === kind)
    && (!mine || (wmMe.name && item.owner.toLowerCase() === String(wmMe.name).toLowerCase())));

  // <b>Nothing to filter, and the way out is a link</b> (ADR-079 condition 2's review, 2026-10-14): a first run put the
  // keyboard in a filter with nothing under it and named *My content* without a way to reach it.
  const none = all.length === 0;
  wm$("addFind").hidden = none;
  wm$("addSource").hidden = !wmMe.authenticated;
  for (const chip of wm$("addKinds").querySelectorAll("button[data-kind]")) {
    if (chip.dataset.kind) chip.hidden = !all.some(item => item.type === chip.dataset.kind) && chip.getAttribute("aria-pressed") !== "true";
  }

  if (none) {
    wmRedraw(list, "");
    const said = wm$("addStatus");
    said.classList.remove("bad");
    said.innerHTML = `There are no layers you can read yet. Publish one from
      <a href="/studio/content">My content</a> in Studio, or ask for one to be shared with you; then press
      <b>Add layer</b> again.`;
    said.tabIndex = -1;
    if (document.activeElement === wm$("addFilter") || document.activeElement === document.body) said.focus();
    return;
  }

  if (sayCount) {
    wmSayIn("addStatus", needle || kind || mine ? `${shown.length} of ${all.length} layers match.`
      : `${all.length} layer${all.length === 1 ? "" : "s"}.`);
  }

  if (!shown.length) {
    wmRedraw(list, `<li class="empty"><button type="button" class="tiny" id="addClear" data-focus="addClear">Clear the filters</button></li>`);
    return;
  }

  // The folder only where two entries of one kind share a title (the root `deneme` and `deneme/deneme`).
  const same = item => `${item.type}:${item.title.toLowerCase()}`;
  const titles = new Map();
  for (const item of shown) titles.set(same(item), (titles.get(same(item)) || 0) + 1);

  const entry = item => {
    const cut = item.name.lastIndexOf("/");
    const where = titles.get(same(item)) > 1 ? (cut < 0 ? "Top folder" : `Folder: ${item.name.slice(0, cut)}`) : "";
    const meta = [WM_KIND_NAME[item.type], item.owner, wmShortDate(item.modified), where].filter(Boolean);
    const asImage = item.type === "FeatureServer" && faces.has(`${item.name}\nMapServer`) && !wmOnMap(item.name, "MapServer");
    return `<li>
      ${wmKindIcon(item.type)}
      <div class="addtext">
        <span class="name" title="${wmEscape(item.title)}">${wmEscape(item.title)}</span>
        <span class="meta">${meta.map(part => `<span>${wmEscape(part)}</span>`).join(" · ")}</span>
      </div>
      <div class="addact">
        ${wmAddControl(item.name, item.type, item.title)}
        ${asImage ? `<details class="addmore"><summary aria-label="More ways to add ${wmEscape(item.title)}" title="More ways to add">
            <svg class="i" aria-hidden="true" viewBox="0 0 24 24"><path d="M6 12h.01M12 12h.01M18 12h.01"/></svg></summary>
            <button type="button" data-add="${wmEscape(item.name)}" data-type="MapServer" data-title="${wmEscape(item.title)}"
              data-focus="add:MapServer:${wmEscape(item.name)}" data-focus-fallback="add:FeatureServer:${wmEscape(item.name)}">Add as one map image</button>
          </details>` : `<span class="addslot" aria-hidden="true"></span>`}
      </div>
    </li>`;
  };

  const more = shown.length - wmAddShown;
  wmRedraw(list, shown.slice(0, wmAddShown).map(entry).join("")
    + (more > 0 ? `<li class="empty"><button type="button" class="tiny" id="addMore" data-focus="addMore">Show ${Math.min(more, 50)} more</button></li>` : ""));
}


// Layers' own way to Add. The keyboard goes to the filter, unless Add has already said there is nothing to filter and
// given it to that sentence (ADR-079's review).
wm$("addLayer").addEventListener("click", () => {
  wmShowTab("add");
  wmOpenSheet(true);
  const filter = wm$("addFilter");
  if (filter.getClientRects().length) filter.focus();
  else if (wm$("addStatus").hasAttribute("tabindex")) wm$("addStatus").focus();
});

wm$("addFilter").addEventListener("input", () => { wmAddShown = 50; wmDrawAddList(); });

/** Closes every open ⋯ menu in Add but one. */
function wmCloseAddMenus(except = null) {
  for (const open of wm$("addList").querySelectorAll(".addmore[open]")) if (open !== except) open.open = false;
}

wm$("addList").addEventListener("toggle", event => {
  const menu = event.target;
  if (!menu.classList?.contains("addmore") || !menu.open) return;
  wmCloseAddMenus(menu);
  menu.querySelector("button")?.scrollIntoView({ block: "nearest" });
}, true);

// Escape closes the menu and gives the keyboard back to its ⋯, and nothing else: the sheet's own Escape skips a handled one.
wm$("addList").addEventListener("keydown", event => {
  const menu = event.key === "Escape" && event.target.closest(".addmore[open]");
  if (!menu) return;
  event.preventDefault();
  menu.open = false;
  menu.querySelector("summary").focus();
});

document.addEventListener("pointerdown", event => {
  if (!event.target.closest?.(".addmore")) wmCloseAddMenus();
});

/** One pressed button in a group of choices: the source, or the kind. */
function wmPressOne(group, pressed) {
  for (const b of group.querySelectorAll("button")) b.setAttribute("aria-pressed", String(b === pressed));
}

for (const id of ["addSource", "addKinds"]) {
  wm$(id).addEventListener("click", event => {
    const b = event.target.closest("button");
    if (!b || b.getAttribute("aria-pressed") === "true") return;
    wmPressOne(wm$(id), b);
    wmAddShown = 50;
    wmDrawAddList();
  });
}

wm$("addList").addEventListener("click", event => {
  if (event.target.closest("#addClear")) {
    wm$("addFilter").value = "";
    wmPressOne(wm$("addKinds"), wm$("addKinds").querySelector("button"));
    wmPressOne(wm$("addSource"), wm$("addSource").querySelector("button"));
    wmAddShown = 50;
    wmDrawAddList();
    wm$("addFilter").focus();
    return;
  }

  // Show more: the keyboard goes to the first entry it drew, not back to the top of the list.
  if (event.target.closest("#addMore")) {
    const first = wmAddShown;
    wmAddShown += 50;
    wmDrawAddList(false);
    wm$("addList").children[first]?.querySelector("button, [tabindex]")?.focus();
  }
});

/*
  <b>Busy, not disabled.</b> Disabling the pressed button dropped the keyboard to `<body>` — a disabled
  element cannot hold focus — so a keyboard user who pressed *Add* was sent to the top of the page. The
  button says it is busy with `aria-disabled` and ignores a second press instead, keeps focus, and the
  redraw after it hands focus to the *On map* that replaced it.
*/
wm$("addList").addEventListener("click", async event => {
  const t = event.target.closest("button[data-add]");
  if (!t || t.getAttribute("aria-disabled") === "true") return;
  t.setAttribute("aria-disabled", "true");

  const name = t.dataset.add;
  const title = t.dataset.title || name;
  const kind = (WM_KIND_NAME[t.dataset.type] || "").toLowerCase();

  try {
    const added = await wmAddService(name, t.dataset.type);
    wmSayIn("addStatus", added === 0
      ? `${title} has no layer to add.`
      : added === 1 ? `Added ${title} as ${/^[aeiou]/.test(kind) ? "an" : "a"} ${kind}.` : `Added ${added} layers from ${title}.`);
    if (added > 0) wmMarkDirty();
  } catch (e) {
    // A service of tables alone is not a failure to add; it is a service with nothing to draw (ADR-213).
    wmSayIn("addStatus", e.tablesOnly ? e.message : `${title} could not be added: ${e.message}`, !e.tablesOnly);
  } finally {
    t.removeAttribute("aria-disabled");
    // Not the count: it wrote over what the Add did, failures included, before anybody could read it (UX review
    // 2026-11-03).
    wmDrawAddList(false);
  }
});

function wmServiceUrl(name, type) {
  return `${location.origin}/rest/services/${name.split("/").map(encodeURIComponent).join("/")}/${type}`;
}

/**
 * Puts a service's layers on the map: each feature layer as its own entry, a map service and a
 * tile service as one. Answers how many were added.
 */
async function wmAddService(name, type, onlyLayer = null) {
  const url = wmServiceUrl(name, type);
  const entries = [];

  if (type === "FeatureServer") {
    const document_ = await wmFetch(`${url}?f=json`);
    const layers = (document_.layers || []).filter(l => l.type !== "Group Layer" && (l.subLayerIds || []).length === 0);

    // <b>A table is never drawn (ADR-213)</b>: a service of tables alone, or a link naming one of its tables, has
    // nothing for a map. Said, rather than falling through to the next face, which drew an empty map image.
    const tables = document_.tables || [];
    const askedTable = onlyLayer !== null && tables.some(t => String(t.id) === String(onlyLayer));
    if (askedTable || (layers.length === 0 && tables.length > 0)) {
      const refused = new Error(askedTable
        ? `${tables.find(t => String(t.id) === String(onlyLayer)).name} is a table: rows without a location, so there is nothing to draw.`
        : `${name.split("/").pop()} holds only tables: rows without a location, so there is nothing to draw.`);
      refused.tablesOnly = true;
      throw refused;
    }

    // <b>Last layer first, so layer 0 is drawn on top</b> — the order ArcGIS draws a service in, and
    // the order its layer list reads. A web map's operational layers are bottom first.
    for (const one of [...layers].reverse()) {
      if (onlyLayer !== null && String(one.id) !== String(onlyLayer)) continue;
      entries.push({
        id: wmNewId(),
        layerType: "ArcGISFeatureLayer",
        url: `${url}/${one.id}`,
        title: layers.length === 1 ? name.split("/").pop() : `${one.name}`,
        visibility: true,
        opacity: 1,
      });
    }
  } else if (type === "MapServer") {
    await wmFetch(`${url}?f=json`);
    entries.push({
      id: wmNewId(), layerType: "ArcGISMapServiceLayer", url, title: name.split("/").pop(),
      visibility: true, opacity: 1,
    });
  } else if (type === "ImageServer") {
    await wmFetch(`${url}?f=json`);
    entries.push({
      id: wmNewId(), layerType: "ArcGISImageServiceLayer", url, title: name.split("/").pop(),
      visibility: true, opacity: 1,
    });
  } else if (type === "VectorTileServer") {
    await wmFetch(`${url}?f=json`);
    entries.push({
      id: wmNewId(), layerType: "VectorTileLayer", styleUrl: `${url}/resources/styles/root.json`,
      title: name.split("/").pop(), visibility: true, opacity: 1,
    });
  }

  for (const entry of entries) {
    wmLayers().push(entry);
  }

  wmDrawLayerList();
  await Promise.all(entries.map(wmLoadLayer));
  wmApplyAll();
  wmDrawLayerList();

  // A map that was empty is framed on what was just added; one that was not keeps its view.
  if (wmLayers().length === entries.length) {
    const boxes = entries.map(wmExtentOf).filter(Boolean);
    // <b>Drawn at the first screen, after the fit — the UI sweep of 2026-11-02, verification round.</b> `?service=` arrives
    // here, not through wmOpen, and the zoom-in ran only there; the fit may also wait for the map's size, so the zoom
    // is the fit's callback rather than the line after it.
    if (boxes.length) {
      wmFit(boxes.reduce((all, box) => ol.extent.extend(all, box), ol.extent.createEmpty()), 0, 40,
        () => { wmDrawnZoom(); wmDrawRangeNotice(); });
    }
  }

  wmSaySummary();
  wmCheckSharing();
  return entries.length;
}

// ----------------------------------------------------------------------------- identify

/** The feature layers a click or a search reads: drawn here, readable, and switched on. */
function wmQueryable({ visibleOnly }) {
  return wmLayers().filter(layer => {
    const run = wmRuntime.get(layer);
    return wmKind(layer) === "feature" && run && run.status === "ok"
      && (!visibleOnly || layer.visibility !== false);
  });
}

/**
 * Whether an attribute is the database's bookkeeping rather than something about the feature — the
 * object id, the global id, and the area and length a geodatabase keeps beside the shape. ArcGIS's
 * pop-ups leave them out by default, and a card that leads with `objectid 1` and a GUID reads as a
 * database row rather than as a place.
 */
function wmSystemField(name, info) {
  const lower = String(name).toLowerCase();
  if (info) {
    if ([info.objectIdField, info.globalIdField].filter(Boolean).some(n => n.toLowerCase() === lower)) return true;
    const field = (info.fields || []).find(f => f.name && f.name.toLowerCase() === lower);
    if (field && ["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry"].includes(field.type)) return true;
  }
  return /^(objectid|fid|globalid|shape__?(area|length)|shape_(area|length)|st_(area|length)\(.*\))$/i.test(lower);
}

/**
 * A field's value as a person reads it: a coded value's name from the field's domain — the subtype's own when the
 * feature's subtype gives the field one — and otherwise the value itself. A feature was named "AIR" in its card, its
 * pop-up and the table while its list said "Airbus" (ADR-312 design re-review 2026-11-23, N5).
 */
function wmCodedName(info, name, value, attributes = null) {
  if (value === null || value === undefined || !info) return value;
  const field = (info.fields || []).find(f => f.name && f.name.toLowerCase() === String(name).toLowerCase());
  if (!field) return value;
  let domain = field.domain;
  const typeField = info.subtypeField || info.typeIdField;
  const typeCode = typeField && attributes ? attributes[typeField] : null;
  if (typeCode !== null && typeCode !== undefined) {
    const kind = (info.types || []).find(t => String(t.id) === String(typeCode));
    const own = kind && kind.domains && kind.domains[field.name];
    if (own && own.type === "codedValue") domain = own;
  }
  if (!domain || domain.type !== "codedValue") return value;
  const coded = (domain.codedValues || []).find(c => String(c.code) === String(value));
  return coded ? coded.name : value;
}

/**
 * One feature's pop-up: the map's own for the layer when it has one — ADR-110, the Web Map's `popupInfo`, a title
 * written with `{field}` and the fields shown, in order, under their labels — otherwise every attribute, as before.
 */
function wmPopupMarkup(layer, attributes, info, feature = null, key = null) {
  const popup = layer.popupInfo;
  // D-569: a pop-up Map Viewer wrote as `popupElements` is drawn from them (popup-elements.js, webmap-popup-elements.js).
  const byElements = typeof wmpeUses === "function" && wmpeUses(popup);

  if (!popup || (!byElements && !Array.isArray(popup.fieldInfos))) {
    return `<table class="feature">${wmAttributeRows(attributes, info)
      || `<tr><td>No attributes besides its identifiers.</td></tr>`}</table>`;
  }

  // ADR-118: a field's value in the format the map's pop-up gives it.
  const formats = new Map((popup.fieldInfos || []).filter(f => f && f.format).map(f => [f.fieldName, f.format]));
  const types = new Map(((info && info.fields) || []).map(f => [f.name, f.type]));
  // D-552: `{expression/name}` and an `expression/name` field are the pop-up's Arcade (webmap-popup-arcade.js).
  const expressions = typeof wmpaEvaluate === "function" ? wmpaEvaluate(layer, attributes, info, feature, key) : null;
  const value = name => {
    const said = expressions ? expressions.get(name) : undefined;
    if (said) {
      if (said.pending) return "…";
      if (said.error || said.value === null || said.value === undefined) return "—";
      return typeof said.value === "number" ? wmFormatValue(said.value, formats.get(name), "esriFieldTypeDouble") : String(said.value);
    }
    const v = (attributes || {})[name];
    if (v === null || v === undefined) return "—";
    const named = wmCodedName(info, name, v, attributes);
    return named !== v ? String(named) : wmFormatValue(v, formats.get(name), types.get(name));
  };
  const title = popup.title ? String(popup.title).replace(/\{([^}]+)\}/g, (_, name) => value(name.trim())) : "";
  if (byElements) {
    const body = wmpeMarkup(layer, popup, { attributes, info, feature, key, value, formats, types, expressions });
    return `${title ? `<h4 class="ptitle">${wmEscape(title)}</h4>` : ""}${body}${expressions ? expressions.notes() : ""}`;
  }
  const rows = popup.fieldInfos.filter(f => f && f.visible !== false && f.fieldName)
    .map(f => `<tr><th scope="row">${wmEscape(f.label || (expressions && expressions.title(f.fieldName)) || f.fieldName)}</th><td>${wmEscape(value(f.fieldName))}</td></tr>`).join("");

  // ADR-122: text with its fields filled in — drawn as text, whatever markup it holds — and an image from a field.
  const body = popup.description
    ? `<p class="ptext">${wmEscape(String(popup.description).replace(/\{([^}]+)\}/g, (_, name) => value(name.trim())))
        .replace(/\n/g, "<br>")}</p>`
    : `<table class="feature">${rows || `<tr><td>This map's pop-up shows no fields for this layer.</td></tr>`}</table>`;
  const imageField = wmPopupImageField(popup);
  const source = imageField ? String((attributes || {})[imageField] ?? "") : "";
  const image = /^https?:\/\//i.test(source)
    ? `<img class="pimage" src="${wmEscape(source)}" alt="${wmEscape(title || "Image")}" loading="lazy" referrerpolicy="no-referrer">`
    : "";

  return `${title ? `<h4 class="ptitle">${wmEscape(title)}</h4>` : ""}${body}${image}${expressions ? expressions.notes() : ""}`;
}

function wmAttributeRows(attributes, info) {
  const aliases = new Map(((info && info.fields) || []).map(f => [f.name, f.alias || f.name]));
  const types = new Map(((info && info.fields) || []).map(f => [f.name, f.type]));
  return Object.keys(attributes || {}).filter(key => !wmSystemField(key, info)).map(key => `<tr><th scope="row">${wmEscape(aliases.get(key) || key)}</th>
    <td>${wmEscape(attributes[key] === null ? "—" : wmCodedName(info, key, attributes[key], attributes) !== attributes[key]
      ? String(wmCodedName(info, key, attributes[key], attributes)) : wmFormatValue(attributes[key], null, types.get(key)))}</td></tr>`).join("");
}

let wmIdentifyTurn = 0;

/** The Draw interaction while measuring; a click then adds a point instead of identifying. */
let wmMeasuring = null;

/**
 * What a click on the map found, across every feature layer that is switched on.
 *
 * <b>A card only when there is something to show.</b> The first version opened *What is here* on
 * every click and then said *nothing here* in it — a panel over the map that the reader then had to
 * close. Asking, finding nothing, and failing to ask are said in the header's status line instead;
 * a card appears for features, or for a layer that could not be asked.
 */
async function wmIdentify(coordinate) {
  wmLastClick = coordinate;
  wmIdentified.clear();
  const card = wm$("identify");
  const turn = ++wmIdentifyTurn;
  // A layer whose pop-up the map switched off is not asked (ADR-110, `popupEnabled`).
  const isHeat = layer => ((((layer.layerDefinition || {}).drawingInfo || {}).renderer) || {}).type === "heatmap";
  const candidates = wmQueryable({ visibleOnly: true }).filter(layer => layer.popupEnabled !== false);
  // ADR-121: a heat map shows density, so it is not asked for one feature.
  const layers = candidates.filter(layer => !isHeat(layer));
  // ADR-123: an imagery layer switched on answers what its pixel is there.
  const pixels = wmLayers().filter(layer => wmKind(layer) === "imagery" && layer.visibility !== false
    && layer.popupEnabled !== false && (wmRuntime.get(layer) || {}).status === "ok");
  if (layers.length === 0 && pixels.length === 0 && candidates.length > 0) {
    const heat = candidates[0];
    wmSay(`${heat.title} is a heat map, which shows density, not single features. To click one, set its Style to One color.`);
    return;
  }

  wmHighlight.getSource().clear();
  card.hidden = true;

  if (layers.length === 0 && pixels.length === 0) {
    // "Switched on" told a reader of a map whose layers are all in its basemap to switch on something there was not.
    wmSay(wmLayers().length === 0 && wmBaseLayers().length > 0
      ? "No feature or imagery layer on this map to ask: its layers are all in the basemap, which is drawn, not identified."
      : "No feature or imagery layer is switched on, so a click has nothing to ask. Map image and tile layers are drawn, not identified.");
    return;
  }

  const tolerance = wmMap.getView().getResolution() * 6;
  const box = [coordinate[0] - tolerance, coordinate[1] - tolerance, coordinate[0] + tolerance, coordinate[1] + tolerance];

  wmSay(`Asking ${layers.length + pixels.length} layer${layers.length + pixels.length === 1 ? "" : "s"} what is here…`);

  const pixelAnswers = Promise.all(pixels.map(async layer => {
    try {
      const said = await wmFetch(`${layer.url}/identify?` + wmParams({
        geometry: JSON.stringify({ x: coordinate[0], y: coordinate[1], spatialReference: { wkid: 102100, latestWkid: 3857 } }),
        geometryType: "esriGeometryPoint",
        ...(layer.renderingRule ? { renderingRule: JSON.stringify(layer.renderingRule) } : {}),
        f: "json",
      }));
      // ADR-154: a classified pixel's class name comes beside its value.
      return { layer, value: said && said.value, fn: said && said.rasterFunction, className: said?.attributes?.ClassName };
    } catch (e) {
      return { layer, error: e.message || String(e) };
    }
  }));

  const answers = await Promise.all(layers.map(async layer => {
    try {
      const payload = await wmFetch(`${layer.url}/query?` + wmParams({
        where: wmWhere(layer),
        geometry: box.join(","),
        geometryType: "esriGeometryEnvelope",
        inSR: 3857,
        spatialRel: "esriSpatialRelIntersects",
        outFields: "*",
        returnGeometry: true,
        outSR: 3857,
        resultRecordCount: 10,
        ...wmTimeParam(layer),
        f: "json",
      }));
      return { layer, payload };
    } catch (e) {
      return { layer, error: e.message || String(e) };
    }
  }));

  const pixelFound = await pixelAnswers;
  if (turn !== wmIdentifyTurn) return;

  let count = 0;
  let valued = 0;
  let failed = 0;
  const pixelSections = pixelFound.map(({ layer, value, error, fn, className }) => {
    if (error) {
      failed++;
      return { layer, html: `<h3>${wmEscape(layer.title)}</h3><p>Could not be asked: ${wmEscape(error)}</p>` };
    }
    if (value === null || value === undefined || value === "" || value === "NoData") return { layer, html: "" };
    valued++;
    return { layer, html: `<h3>${wmEscape(layer.title)}</h3>${wmPixelMarkup(layer, value, fn, className)}` };
  });
  const featureSections = answers.map(({ layer, payload, error }) => {
    const info = (wmRuntime.get(layer) || {}).info;
    if (error) {
      failed++;
      return `<h3>${wmEscape(layer.title)}</h3><p>Could not be asked: ${wmEscape(error)}</p>`;
    }

    const features = (payload && payload.features) || [];
    if (!features.length) return "";

    count += features.length;
    wmHighlight.getSource().addFeatures(WM_ESRI.readFeatures(payload, { featureProjection: WM_MERCATOR }));

    return `<h3>${wmEscape(layer.title)} <span class="lkind">${features.length}${payload.exceededTransferLimit ? "+" : ""}</span></h3>`
      + features.map(f => {
        const key = wmRemember(layer, f);
        // Each record is headed by its name when the map's pop-up gives it no title of its own (UX sweep round 2, m3).
        const named = count > 1 && !(layer.popupInfo && layer.popupInfo.title)
          ? `<h4 class="ptitle">${wmEscape(wmFeatureTitle(wmIdentified.get(key)))}</h4>` : "";
        const body = wmPopupMarkup(layer, f.attributes, info, f, key);
        const waits = typeof wmpaWaiting !== "undefined" && wmpaWaiting.has(key);
        return `<div class="feat" data-feat="${wmEscape(key)}">${named}<div class="pbody" data-pbody="${wmEscape(key)}" aria-busy="${waits}">${body}</div>${wmEditable(layer)
          ? `<div class="row featacts"><button type="button" class="tiny" data-edit="${wmEscape(key)}"
              aria-label="Edit ${wmEscape(wmFeatureName(wmIdentified.get(key)))}">Edit</button>${wmEditable(layer, "Delete")
              ? `<button type="button" class="tiny danger" data-delete="${wmEscape(key)}"
              aria-label="Delete ${wmEscape(wmFeatureName(wmIdentified.get(key)))}">Delete</button>` : ""}</div>` : ""}</div>`;
      }).join("");
  }).map((html, i) => ({ layer: answers[i].layer, html }));

  // <b>In the layer list's order — the top of the map first</b>, so an image drawn under a feature layer answers
  // after it, and of two images the one on top first (design review 2026-10-01).
  const order = wmLayers();
  const sections = [...pixelSections, ...featureSections]
    .sort((a, b) => order.indexOf(b.layer) - order.indexOf(a.layer))
    .map(one => one.html).join("");

  const asked = layers.length + pixels.length;
  if (!sections) {
    wmSay(asked === 1 && pixels.length === 1
      ? `${pixels[0].title} has no pixel here.`
      : `Nothing here on the ${asked} layer${asked === 1 ? "" : "s"} switched on${
        layers.some(wmTimeNarrowed) ? ` ${wmTimeBetween()}` : ""}.`);
    return;
  }

  // Where the click was asked about, which a pixel has no outline to show.
  if (valued) wmHighlight.getSource().addFeature(new ol.Feature(new ol.geom.Point(coordinate)));

  // One feature is named by its display field, as an ArcGIS pop-up is titled (UX sweep m3); several are "what is here".
  const single = count === 1 && !valued ? [...wmIdentified.values()][0] : null;
  const heading = single ? wmFeatureTitle(single) : "What is here";
  card.innerHTML = `<div class="top"><b>${wmEscape(heading)}</b>
      <button class="tiny" data-close aria-label="Close">&times;</button></div>${sections}`;
  card.hidden = false;
  // D-552: a pop-up expression that reads a layer is drawn again once that layer has been read.
  if (typeof wmpaSettle === "function") wmpaSettle(card);
  // D-569: a pop-up's attachments and related records elements are drawn again once they have been read.
  if (typeof wmpeSettle === "function") wmpeSettle(card);

  const found = [count ? `${count} feature${count === 1 ? "" : "s"}` : "", valued ? `${valued} pixel value${valued === 1 ? "" : "s"}` : ""]
    .filter(Boolean).join(" and ");
  wmSay(found
    ? `${found} here${failed ? `; ${failed} layer${failed === 1 ? "" : "s"} could not be asked` : ""}.`
    : `${failed} layer${failed === 1 ? "" : "s"} could not be asked.`);
}

/**
 * A pixel's value as a reader reads it — ADR-123: one row a band, named red, green and blue for a colour image,
 * and each a number to the precision its type holds rather than the seventeen digits a double prints.
 */
function wmPixelMarkup(layer, value, fn = null, className = null) {
  const parts = String(value).trim().split(/\s+/);
  const info = (wmRuntime.get(layer) || {}).info || {};
  const colour = parts.length >= 3;
  const names = parts.map((_, i) => colour && i < 3 ? ["Red", "Green", "Blue"][i]
    : String((info.bandNames || [])[i] || `Band ${i + 1}`).replace(/_/g, " "));
  const shown = text => {
    const number = Number(text);
    return Number.isFinite(number) ? number.toLocaleString(undefined, { maximumSignificantDigits: 7 }) : text;
  };
  if (className && parts.length === 1 && !fn) {
    return `<table class="feature pixel"><tr><th scope="row">Class</th><td>${wmEscape(className)} (value ${wmEscape(shown(parts[0]))})</td></tr></table>`;
  }
  return `<table class="feature pixel">${parts.map((part, i) => `<tr><th scope="row">${
    wmEscape(parts.length === 1 ? (fn ? wmFunctionLabel(fn) : "Pixel value") : names[i])}</th><td>${
    wmEscape(fn ? wmFunctionValue(fn, part) : shown(part))}</td></tr>`).join("")}</table>`;
}

wm$("identify").addEventListener("click", event => {
  if (event.target.closest("[data-close]")) wmCloseIdentify();
});

function wmCloseIdentify() {
  if (wmEditing.key) {
    if (!wmMayLeaveEdit()) return;
    const held = wmIdentified.get(wmEditing.key) || {};
    wmEditing.key = null;
    wmEditing.dirty = false;
    if (held.isNew) {
      wmSketch.getSource().clear();
      wmSay("Nothing was added.");
    }
  }
  wm$("identify").hidden = true;
  wmHighlight.getSource().clear();
  wm$("map").focus();
}

document.addEventListener("keydown", event => {
  if (event.key === "Escape" && wmAdding.draw) {
    const layer = wmAdding.layer;
    wmStopAdding();
    wmSketch.getSource().clear();
    wmDrawLayerList();
    wmSay("Adding stopped; nothing was added.");
    if (layer) document.querySelector(`[data-act="addFeature"][data-layer="${CSS.escape(layer.id)}"]`)?.focus();
    return;
  }
  if (event.key !== "Escape" || wm$("identify").hidden) return;
  // In the form, Escape goes back to the card — asking first when something has been typed (ADR-134).
  // One Escape closes one thing: the panel's handler leaves a handled key alone.
  event.preventDefault();
  if (wmEditing.key) {
    if (wmMayLeaveEdit()) wmCancelEdit();
    return;
  }
  wmCloseIdentify();
});

/** Asks what is at a point, as a click does — unless the map is measuring, drawing or holding an unsaved edit. */
function wmIdentifyAt(coordinate) {
  if (wmMeasuring || wmAdding.draw) return;
  // The click that placed a new point arrives here too, a moment after the form it opened (design review 2026-10-01).
  if (wmEditing.key && (wmIdentified.get(wmEditing.key) || {}).isNew) return;
  if (!wmMayLeaveEdit()) return;
  wmEditing.key = null;
  wmEditing.dirty = false;
  wmIdentify(coordinate);
}

wmMap.on("singleclick", event => wmIdentifyAt(event.coordinate));

// <b>And from the keyboard, at the map's centre</b> (ADR-079 condition 2's review, 2026-10-14): the map could be focused
// and panned with the arrows, and nothing let a keyboard ask what was under it — the Table gives attributes, but not an
// image's pixel values. Enter or Space on the map itself asks at the centre, where the arrows have brought it.
wm$("map").addEventListener("keydown", event => {
  if (event.target !== wm$("map") || (event.key !== "Enter" && event.key !== " ")) return;
  event.preventDefault();
  wmIdentifyAt(wmMap.getView().getCenter());
});

// ----------------------------------------------------------------------------- search

/** The features the last search found, by the index their result button carries. */
let wmSearchHits = [];

wm$("searchForm").addEventListener("submit", async event => {
  event.preventDefault();

  const text = wm$("searchText").value.trim();
  const results = wm$("searchResults");

  if (!text) {
    wmSayIn("searchStatus", "Type something to look for.");
    results.innerHTML = "";
    return;
  }

  const layers = wmQueryable({ visibleOnly: false });

  if (!layers.length) {
    wmSayIn("searchStatus", wmLayers().length === 0 && wmBaseLayers().length > 0
      ? "Search reads the map's feature layers, and this map has none: its layers are all in the basemap, which is drawn, not searched."
      : "This map has no feature layer you can read, so there is nothing to search.");
    results.innerHTML = "";
    return;
  }

  wmSayIn("searchStatus", `Searching ${layers.length} layer${layers.length === 1 ? "" : "s"}…`);
  results.innerHTML = "";

  // UPPER(field) LIKE '%TEXT%', which this server's where clause reads (WhereClause.cs) and which is
  // how the Maps SDK's own search asks.
  const quoted = text.toUpperCase().replace(/'/g, "''");

  const answers = await Promise.all(layers.map(async layer => {
    const info = wmRuntime.get(layer).info || {};
    const fields = (info.fields || []).filter(f => f.type === "esriFieldTypeString").map(f => f.name);
    if (!fields.length) return { layer, skipped: true };

    const match = fields.map(name => `UPPER(${name}) LIKE '%${quoted}%'`).join(" OR ");
    const where = wmWhere(layer) === "1=1" ? match : `(${wmWhere(layer)}) AND (${match})`;

    try {
      const payload = await wmFetch(`${layer.url}/query?` + wmParams({
        where, outFields: "*", returnGeometry: true, outSR: 3857, resultRecordCount: 25, f: "json",
      }));
      return { layer, payload, info, fields };
    } catch (e) {
      return { layer, error: e.message || String(e) };
    }
  }));

  wmSearchHits = [];
  const blocks = [];

  for (const answer of answers) {
    if (answer.skipped || !answer.payload && !answer.error) continue;
    if (answer.error) {
      blocks.push(`<li class="group">${wmEscape(answer.layer.title)}</li><li class="said bad">${wmEscape(answer.error)}</li>`);
      continue;
    }

    const features = WM_ESRI.readFeatures(answer.payload, { featureProjection: WM_MERCATOR });
    if (!features.length) continue;

    const labelField = answer.info.displayField || answer.fields[0];
    blocks.push(`<li class="group">${wmEscape(answer.layer.title)}</li>`
      + features.map(feature => {
        const at = wmSearchHits.push({ feature, layer: answer.layer }) - 1;
        const label = feature.get(labelField) ?? answer.fields.map(f => feature.get(f)).find(Boolean) ?? `#${feature.getId()}`;
        return `<li><button data-hit="${at}" data-focus="hit:${at}">${wmEscape(label)}</button></li>`;
      }).join(""));
  }

  const found = wmSearchHits.length;
  results.innerHTML = blocks.join("");
  wmSayIn("searchStatus", found
    ? `${found} match${found === 1 ? "" : "es"} for “${text}”.`
    : `Nothing matches “${text}” in the text fields of ${layers.length} layer${layers.length === 1 ? "" : "s"}.`);
});

wm$("searchResults").addEventListener("click", event => {
  const t = event.target.closest("button[data-hit]");
  if (!t) return;
  const hit = wmSearchHits[Number(t.dataset.hit)];
  if (!hit) return;

  wmHighlight.getSource().clear();
  wmHighlight.getSource().addFeature(hit.feature.clone());

  const geometry = hit.feature.getGeometry();
  if (geometry) wmFit(geometry.getExtent());

  const info = (wmRuntime.get(hit.layer) || {}).info;
  const attributes = { ...hit.feature.getProperties() };
  delete attributes[hit.feature.getGeometryName()];

  const card = wm$("identify");
  card.innerHTML = `<div class="top"><b>${wmEscape(hit.layer.title)}</b>
    <button class="tiny" data-close aria-label="Close">&times;</button></div>
    <table class="feature">${wmAttributeRows(attributes, info)}</table>`;
  card.hidden = false;
  wmSay(`Showing ${t.textContent.trim()} from ${hit.layer.title}.`);
});

// ----------------------------------------------------------------------------- measure

// Three significant figures from 10 km and 10 km² up: "825.979 km" claimed a metre on a line drawn by hand (UX sweep m2).
function wmFormatLength(metres) {
  if (metres >= 10000) return `${(metres / 1000).toLocaleString(undefined, { maximumSignificantDigits: 3 })} km`;
  return metres >= 1000 ? `${(metres / 1000).toLocaleString(undefined, { maximumFractionDigits: 2 })} km`
    : `${metres.toLocaleString(undefined, { maximumFractionDigits: 1 })} m`;
}

function wmFormatArea(square) {
  if (square >= 1e7) return `${(square / 1e6).toLocaleString(undefined, { maximumSignificantDigits: 3 })} km²`;
  if (square >= 1e6) return `${(square / 1e6).toLocaleString(undefined, { maximumFractionDigits: 3 })} km²`;
  if (square >= 1e4) return `${(square / 1e4).toLocaleString(undefined, { maximumFractionDigits: 2 })} ha`;
  return `${square.toLocaleString(undefined, { maximumFractionDigits: 1 })} m²`;
}

function wmMeasureOf(geometry) {
  return geometry.getType() === "Polygon"
    ? wmFormatArea(ol.sphere.getArea(geometry, { projection: WM_MERCATOR }))
      + ` · perimeter ${wmFormatLength(ol.sphere.getLength(geometry, { projection: WM_MERCATOR }))}`
    : wmFormatLength(ol.sphere.getLength(geometry, { projection: WM_MERCATOR }));
}

function wmStopMeasuring() {
  const live = wm$("measureLive");
  if (live) live.textContent = "";
  if (wmMeasuring) wmMap.removeInteraction(wmMeasuring);
  wmMeasuring = null;
  wm$("measureLine").setAttribute("aria-pressed", "false");
  wm$("measureArea").setAttribute("aria-pressed", "false");
}

function wmStartMeasuring(type) {
  const already = wmMeasuring && wmMeasuring.get("kind") === type;
  wmStopMeasuring();
  wm$("identify").hidden = true;
  wmHighlight.getSource().clear();
  if (already) {
    wmSayIn("measureStatus", "Measuring stopped.");
    return;
  }

  const draw = new ol.interaction.Draw({ source: wmMeasured.getSource(), type });
  draw.set("kind", type);

  // <b>The running figure goes to a line that is not announced.</b> It changes on every pointer move,
  // and a live region that does would read a number out for each pixel; the result is announced once,
  // when the shape is finished.
  draw.on("drawstart", event => {
    event.feature.getGeometry().on("change", change => {
      wm$("measureLive").textContent = wmMeasureOf(change.target);
    });
  });

  draw.on("drawend", event => {
    const said = wmMeasureOf(event.feature.getGeometry());
    wm$("measureLive").textContent = "";
    // Shown once, in the list, and spoken once: the status line and the list both printed it (UX sweep round 2, m2).
    const result = `${type === "Polygon" ? "Area" : "Distance"}: ${said}`;
    wmSayIn("measureStatus", "");
    wm$("measureSaid").textContent = result;
    const item = document.createElement("li");
    item.textContent = result;
    wm$("measureList").prepend(item);
  });

  wmMap.addInteraction(draw);
  wmMeasuring = draw;
  wm$(type === "Polygon" ? "measureArea" : "measureLine").setAttribute("aria-pressed", "true");
  wmSayIn("measureStatus", type === "Polygon"
    ? "Tap or click the corners of the area; double-tap or double-click the last one."
    : "Tap or click along the line; double-tap or double-click the last point.");
}

wm$("measureLine").addEventListener("click", () => wmStartMeasuring("LineString"));
wm$("measureArea").addEventListener("click", () => wmStartMeasuring("Polygon"));
wm$("measureClear").addEventListener("click", () => {
  wmStopMeasuring();
  wmMeasured.getSource().clear();
  wm$("measureList").innerHTML = "";
  wmSayIn("measureStatus", "Measurements cleared.");
});

/**
 * Search says before it is used when there is nothing it could search — UX sweep round 2, N7: a map whose layers are
 * all in its basemap offered an empty box and said "none" only after a submit.
 */
function wmDrawSearchState() {
  const empty = !!wmState.doc && wmLayers().length === 0 && wmBaseLayers().length > 0;
  wm$("searchText").disabled = empty;
  wm$("searchForm").querySelector("button[type=submit]").disabled = empty;
  if (empty) {
    wmSayIn("searchStatus", "Nothing to search on this map yet: search reads its operational feature layers, and it has none.");
  } else if (/^Nothing to search on this map/.test(wm$("searchStatus").textContent)) {
    wmSayIn("searchStatus", "");
  }
}

// ----------------------------------------------------------------------------- analysis (ADR-222 condition 7)

/**
 * The feature layers of this map the Spatial Analysis Service can read: this server's hosted layers, drawn and readable.
 * A registered or another server's layer is left out, because the service refuses it by name (ADR-222 condition 4).
 */
function wmAnalysable() {
  return wmLayers().filter(layer => {
    const run = wmRuntime.get(layer);
    if (wmKind(layer) !== "feature" || !run || run.status !== "ok" || !layer.url) return false;
    try {
      const url = new URL(layer.url, location.href);
      return url.origin === location.origin && /\/rest\/services\/hosted\/[^/]+\/FeatureServer\/\d+$/.test(url.pathname);
    } catch {
      return false;
    }
  });
}

/** The panel: which of the map's layers to analyse, and the tools on it — or why there is nothing to analyse. */
function wmDrawAnalysis() {
  const pick = wm$("azLayer");
  const none = wm$("azNone");
  const layers = wmAnalysable();

  if (!wmToken || layers.length === 0) {
    wm$("azPick").hidden = true;
    wm$("analyzeBody").innerHTML = "";
    wm$("analyzeFoot").innerHTML = "";
    none.hidden = false;
    none.textContent = !wmToken
      ? "Sign in to analyze: a result is a hosted layer of your own."
      : "This map has no hosted layer of this server to analyze. Use Add to put one on it.";
    return;
  }

  none.hidden = true;
  wm$("azPick").hidden = false;
  const was = pick.value;
  pick.innerHTML = layers.map(layer => `<option value="${wmEscape(layer.url)}">${wmEscape(layer.title || "Untitled layer")}</option>`).join("");
  if (layers.some(layer => layer.url === was)) pick.value = was;
  if (pick.value !== was || !wm$("azName")) wmOpenAnalysis();
}

/** Opens the shared tools on the layer chosen; a result is added to this map. */
function wmOpenAnalysis() {
  const layer = wmAnalysable().find(one => one.url === wm$("azLayer").value);
  if (!layer) return;

  GraticulaAnalysis.open({ url: new URL(layer.url, location.href).href, name: layer.title || "layer" }, {
    fetch: wmFetch,
    notify: (text, tone) => wmSay(text, tone === false),
    body: wm$("analyzeBody"),
    foot: wm$("analyzeFoot"),
    lead: name => `Runs on <b>${name}</b>. The result is a new hosted layer of yours, private until you share it, and is added to this map.`,
    // A panel beside the map, not a dialog: opening it leaves the keyboard where it was, as the other tools do.
    focus: false,
    close: () => { wmCloseTool(); wm$("tool-analysis").focus(); },
    succeeded: async (run, value, open) => {
      let added = 0;
      try {
        added = await wmAddService(`hosted/${run.name}`, "FeatureServer");
        if (added) wmMarkDirty();
      } catch (e) {
        if (!open) wmSay(`${run.name} is ready, in Content; it could not be added to the map: ${e.message}`, true);
        return { html: `Done: ${wmEscape(run.name)} is in Content; it could not be added to the map: ${wmEscape(e.message)}` };
      }
      if (!open) {
        wmSay(`${run.name} is ready and was added to the map.`);
        return {};
      }
      // Focus on the link, not on Run, where Enter would start a second run (design review).
      return { html: `Done: ${wmEscape(run.name)} was added to the map. <a href="/studio/#/item/${wmEscape(value.itemId)}" id="analyzeResult">Open it in Content</a>.`,
        focus: "analyzeResult" };
    },
  });
}

wm$("azLayer")?.addEventListener("change", wmOpenAnalysis);

// ----------------------------------------------------------------------------- tabs

// ADR-259: ArcGIS Map Viewer's two toolbars. The left one holds what the map has; the right one, #rtools, what the
// selected layer can be given and the map tools.
const WM_TABS = ["add", "layers", "basemap", "bookmarks", "print", "map"];

/** The tool whose panel is shown, or would be when its panel opens. */
let wmTabShown = "layers";

/** What the left panel is called while a tool has it: the tool's own name, as ArcGIS Map Viewer heads its panels. */
const WM_TAB_TITLES = { add: "Add layers", layers: "Layers", basemap: "Basemap", bookmarks: "Bookmarks", print: "Print",
  map: "Map properties" };

function wmShowTab(name, focus = false) {
  wmTabShown = name;
  for (const tab of WM_TABS) {
    const button = wm$(`tab-${tab}`);
    const on = tab === name;
    button.setAttribute("aria-selected", String(on));
    button.tabIndex = on ? 0 : -1;
    wm$(`pane-${tab}`).hidden = !on;
    if (on && focus) button.focus();
  }

  wm$("panelTitle").textContent = name === "map" && document.body.classList.contains("reader") ? "About this map" : WM_TAB_TITLES[name];
  if (name === "map") wmDrawMapForm();
  if (name === "add") wmOpenAdd();
  if (name === "print" && !wm$("printTitle").value) wm$("printTitle").value = wmState.meta.title || "";
}

/**
 * Whether the left panel is open. On a phone it is a sheet over the map, opened by a tool and closed by the same tool
 * or its own button — UX sweep M5, 2026-10-19; on a wider screen it is a column, and ADR-259 lets the open tool close
 * it, as ArcGIS Map Viewer's does, to give the map the room.
 */
const WM_PHONE = window.matchMedia("(max-width: 760px)");
let wmLeftOpen = !WM_PHONE.matches;

/** Whether opening Forms closed the Layers panel, so closing Forms opens it again (ADR-313 re-review N8). */
let wmFormTookLeft = false;

function wmOpenSheet(open) {
  wmLeftOpen = open;
  // Opened or closed by the reader, the Layers panel is theirs again: Forms does not reopen it later.
  wmFormTookLeft = false;
  document.body.classList.toggle("sheet", open && WM_PHONE.matches);
  document.body.classList.toggle("lclosed", !open);
  // One sheet at a time on a phone: the left one covers the right one's place. Below 1,000 px a window cannot hold both
  // panels, their rails and any map either — Layers opened beside a tool left the map 0 px wide and the page scrolling
  // sideways, whatever the tool (ADR-313 third review, 2026-11-23) — so the tool gives way, as Layers does when a tool
  // opens below 1,100 px.
  if (open && (WM_PHONE.matches || window.innerWidth < 1000) && wmSide.tool) wmCloseTool();
  // <b>No tool is selected while its panel is closed</b> (UX sweep round 2, N6): a selected tab whose panel is not
  // there is what a screen reader announced. The roving tabindex stays on the last one, so Tab still lands on it.
  for (const tab of WM_TABS) {
    const button = wm$(`tab-${tab}`);
    const current = tab === wmTabShown;
    button.setAttribute("aria-selected", String(open && current));
    button.setAttribute("aria-expanded", String(open && current));
  }
  wmResized();
}

/** The map is told its size changed, after the grid has given a column to a panel or taken one back. */
function wmResized() {
  requestAnimationFrame(() => wmMap.updateSize());
}

wm$("tabs").addEventListener("click", event => {
  const tab = event.target.closest("[role=tab]");
  if (!tab) return;
  const name = tab.id.replace("tab-", "");
  if (wmLeftOpen && name === wmTabShown && (event.detail > 0 || WM_PHONE.matches)) {
    wmOpenSheet(false);
    return;
  }
  if (wmLeftOpen && name === wmTabShown) return;
  wmShowTab(name);
  wmOpenSheet(true);
});

wm$("sheetClose").addEventListener("click", () => {
  wmOpenSheet(false);
  wm$(`tab-${wmTabShown}`).focus();
});

WM_PHONE.addEventListener("change", () => {
  // Turning a phone into a wide window, or the other way: the wide one starts with its panel, the phone with the map.
  if (wmSide.tool && WM_PHONE.matches) wmCloseTool();
  wmOpenSheet(!WM_PHONE.matches);
});
wmOpenSheet(wmLeftOpen);

// Up and down along the rail, left and right along the phone's bottom bar.
wm$("tabs").addEventListener("keydown", event => {
  const shown = WM_TABS.filter(tab => wm$(`tab-${tab}`).offsetParent !== null);
  const at = shown.indexOf((document.activeElement.id || "").replace("tab-", ""));
  if (at < 0) return;
  const step = { ArrowRight: 1, ArrowLeft: -1, ArrowDown: 1, ArrowUp: -1 }[event.key];
  let next = null;
  if (step) next = shown[(at + step + shown.length) % shown.length];
  else if (event.key === "Home" || event.key === "End") next = shown[event.key === "Home" ? 0 : shown.length - 1];
  if (!next) return;
  event.preventDefault();
  wmShowTab(next, true);
  wmOpenSheet(wmLeftOpen);
});

// Escape closes an open sheet when nothing over the map wants it first.
document.addEventListener("keydown", event => {
  if (event.key !== "Escape" || event.defaultPrevented) return;
  if (!wm$("identify").hidden || wmAdding.draw) return;
  if (wmSide.tool) {
    const from = wmSide.tool;
    wmCloseTool();
    wm$(`tool-${WM_PHONE.matches && WM_LAYER_TOOLS.includes(from) ? "properties" : from}`).focus();
    return;
  }
  if (!WM_PHONE.matches || !document.body.classList.contains("sheet")) return;
  wmOpenSheet(false);
  wm$(`tab-${wmTabShown}`).focus();
});

// ----------------------------------------------------------------------------- the right toolbar (ADR-259)

/** The tools that act on the selected layer, and the map tools under the divider. */
// ADR-313: Forms writes the layer's formInfo; its panel and actions are webmap-form.js's.
const WM_LAYER_TOOLS = ["properties", "style", "filter", "popup", "form", "labels"];
const WM_MAP_TOOLS = ["search", "measure", "analysis"];
const WM_TOOL_NAMES = {
  properties: "Properties", style: "Styles", filter: "Filter", popup: "Pop-ups", form: "Forms", labels: "Labels",
  search: "Search", measure: "Measure", analysis: "Analysis",
};

function wmSelectedLayer() {
  return wmSide.layer ? wmLayerById(wmSide.layer) : null;
}

/**
 * Which layer tools the layer can take. Styles, pop-ups, labels and a filter are written in a feature layer's fields;
 * every layer has Properties. A tool that does not apply is drawn disabled rather than hidden, so the toolbar keeps its
 * shape and the tool can still say why.
 */
function wmToolApplies(tool, layer) {
  if (!layer) return false;
  if (tool === "properties") return true;
  const run = wmRuntime.get(layer);
  return wmKind(layer) === "feature" && !!run && run.status === "ok";
}

function wmSelectLayer(layer, focus) {
  wmSide.layer = layer ? layer.id : null;
  // Selecting a layer shows what it is, as ArcGIS Map Viewer opens Properties; an open layer tool follows the selection.
  if (layer && !WM_LAYER_TOOLS.includes(wmSide.tool) && !WM_PHONE.matches) wmOpenTool("properties");
  wmDrawLayerList();
  if (focus) wm$(focus)?.focus();
}

function wmOpenTool(tool, focus = false) {
  if (WM_LAYER_TOOLS.includes(tool) && !wmSelectedLayer()) {
    // A layer tool with nothing selected takes the top layer: the one a reader sees first in the list.
    const top = wmLayers()[wmLayers().length - 1];
    wmSide.layer = top ? top.id : null;
  }
  wmSide.tool = tool;
  document.body.classList.add("ropen");
  // ADR-313: Forms is drawn wide, and full height on a phone (webmap-form.css), as Map Viewer's form builder takes the page.
  document.body.classList.toggle("rform", tool === "form");
  wm$("side").hidden = false;
  // One sheet at a time on a phone; a wide window that cannot hold both panels and a map gives up the left one.
  if (WM_PHONE.matches || window.innerWidth < 1100 || tool === "form") {
    if (wmLeftOpen) {
      wmOpenSheet(false);
      // Forms gave up the Layers panel only for itself: leaving Forms gives it back (ADR-313 re-review N8).
      wmFormTookLeft = tool === "form" && !WM_PHONE.matches;
    }
  } else if (wmFormTookLeft) {
    wmFormTookLeft = false;
    wmOpenSheet(true);
  }

  const layerTool = WM_LAYER_TOOLS.includes(tool);
  wm$("pane-layer").hidden = !layerTool;
  for (const name of WM_MAP_TOOLS) wm$(`pane-${name}`).hidden = name !== tool;

  // Measuring belongs to its tool; leaving it puts the map back to identifying.
  if (tool !== "measure") wmStopMeasuring();
  if (tool === "search") wmDrawSearchState();
  if (tool === "analysis") wmDrawAnalysis();

  wmDrawLayerList();
  wmResized();
  if (focus) wm$(`tool-${tool}`).focus();
}

function wmCloseTool() {
  if (wmSide.tool === "measure") wmStopMeasuring();
  if (wmFormTookLeft) {
    wmFormTookLeft = false;
    if (!WM_PHONE.matches) wmOpenSheet(true);
  }
  wmSide.tool = null;
  document.body.classList.remove("ropen", "rform");
  wm$("side").hidden = true;
  wmDrawSide();
  wmResized();
}

wm$("rtools").addEventListener("click", event => {
  const button = event.target.closest("button[data-tool]");
  if (!button) return;
  const tool = button.dataset.tool;
  const same = wmSide.tool === tool || (WM_PHONE.matches && tool === "properties" && WM_LAYER_TOOLS.includes(wmSide.tool));
  if (same) wmCloseTool(); else wmOpenTool(tool);
});

wm$("rtools").addEventListener("keydown", event => {
  const buttons = [...wm$("rtools").querySelectorAll("button[data-tool]")].filter(b => b.getClientRects().length > 0);
  const at = buttons.indexOf(document.activeElement);
  const step = { ArrowDown: 1, ArrowUp: -1, ArrowRight: 1, ArrowLeft: -1 }[event.key];
  let next = null;
  if (at >= 0 && step) next = buttons[(at + step + buttons.length) % buttons.length];
  else if (at >= 0 && (event.key === "Home" || event.key === "End")) next = buttons[event.key === "Home" ? 0 : buttons.length - 1];
  if (!next) return;
  event.preventDefault();
  for (const b of buttons) b.tabIndex = b === next ? 0 : -1;
  next.focus();
});

wm$("layerSwitch").addEventListener("click", event => {
  const button = event.target.closest("button[data-tool]");
  if (!button || button.dataset.tool === wmSide.tool) return;
  wmOpenTool(button.dataset.tool);
  wm$("layerSwitch").querySelector(`[data-tool="${button.dataset.tool}"]`).focus();
});

wm$("sideClose").addEventListener("click", () => {
  const from = wmSide.tool;
  wmCloseTool();
  // On a phone Properties stands for every layer tool, and the others' buttons are not shown to take the focus.
  if (from) wm$(`tool-${WM_PHONE.matches && WM_LAYER_TOOLS.includes(from) ? "properties" : from}`).focus();
});

/**
 * The right panel's head and, for a layer tool, its body: the selected layer's settings drawn by the same functions
 * that drew them under the layer's card before ADR-259, so what they write is unchanged.
 */
function wmDrawSide() {
  const layer = wmSelectedLayer();
  for (const tool of [...WM_LAYER_TOOLS, ...WM_MAP_TOOLS]) {
    const button = wm$(`tool-${tool}`);
    button.setAttribute("aria-expanded", String(wmSide.tool === tool));
    if (WM_LAYER_TOOLS.includes(tool)) {
      // Properties always opens: on an empty map it says how to add a layer, so it is not announced as dimmed.
      const applies = tool === "properties" || wmToolApplies(tool, layer || wmLayers()[wmLayers().length - 1]);
      button.setAttribute("aria-disabled", String(!applies));
    }
  }

  // The run flags the editors and their redraws still read: one panel, for the selected layer.
  for (const other of wmLayers()) {
    const run = wmRuntime.get(other);
    if (!run) continue;
    const mine = other === layer;
    run.styleOpen = mine && wmSide.tool === "style";
    run.popupOpen = mine && wmSide.tool === "popup";
    run.labelOpen = mine && wmSide.tool === "labels";
  }

  // On a phone Properties stands for every layer setting.
  if (WM_PHONE.matches && WM_LAYER_TOOLS.includes(wmSide.tool)) wm$("tool-properties").setAttribute("aria-expanded", "true");
  const stops = [...wm$("rtools").querySelectorAll("button[data-tool]")];
  const stop = stops.find(b => b.getAttribute("aria-expanded") === "true" && b.getClientRects().length)
    || stops.find(b => b.tabIndex === 0 && b.getClientRects().length) || stops[0];
  for (const b of stops) b.tabIndex = b === stop ? 0 : -1;
  const switcher = wm$("layerSwitch");
  // A reader has Properties alone, and an empty map has no layer to set: the switch would open empty sheets (ADR-259's
  // phone review, 2026-11-04).
  switcher.hidden = !(WM_PHONE.matches && WM_LAYER_TOOLS.includes(wmSide.tool) && layer
    && !document.body.classList.contains("reader"));
  for (const b of switcher.querySelectorAll("button")) b.setAttribute("aria-pressed", String(b.dataset.tool === wmSide.tool));

  const tool = wmSide.tool;
  if (!tool) return;
  wm$("sideTitle").textContent = WM_LAYER_TOOLS.includes(tool) && layer
    ? `${WM_TOOL_NAMES[tool]} · ${layer.title || "Untitled layer"}` : WM_TOOL_NAMES[tool];
  if (!WM_LAYER_TOOLS.includes(tool)) return;
  wmRedraw(wm$("layerTool"), wmLayerToolMarkup(tool, layer));
}

function wmLayerToolMarkup(tool, layer) {
  if (!layer) {
    const reader = document.body.classList.contains("reader");
    return `<p class="lnone">This map has no layers yet${reader ? "." : `. <button type="button" class="linkbtn" data-act="openAdd"
      data-focus="openAdd">Add a layer</button>, then select it in Layers to change it here.`}</p>`;
  }
  const key = layer.id;
  const run = wmRuntime.get(layer);
  const title = layer.title || "Untitled layer";
  const kind = wmKind(layer);
  const readable = run && run.status === "ok";

  if (tool === "properties") return wmPropertiesMarkup(layer, run, key, title, kind, readable);

  if (!wmToolApplies(tool, layer)) {
    return `<p class="lnone">This setting needs a feature layer's fields. ${wmEscape(title)} is ${
      readable ? wmEscape(kind ? WM_KIND_ARTICLED[kind] : `a ${layer.layerType || "layer"}`) : "not loaded"}, so it has none here.</p>`;
  }
  if (tool === "style") return wmStyleMarkup(layer, run, key, title);
  if (tool === "popup") return wmPopupPanel(layer, run, key, title);
  if (tool === "form") return typeof wmfPanel === "function" ? wmfPanel(layer, run, key) : "";
  if (tool === "labels") return wmLabelPanel(layer, run, key);
  if (tool === "filter") return wmFilterMarkup(layer, run, key, title, (layer.layerDefinition && layer.layerDefinition.definitionExpression) || "");
  return "";
}

/** Properties: what the layer is, how opaque it is drawn and, for imagery, how it is shown and whether a click reads it. */
function wmPropertiesMarkup(layer, run, key, title, kind, readable) {
  const k = wmEscape(key);
  const opacity = Math.round((Number.isFinite(Number(layer.opacity)) ? Number(layer.opacity) : 1) * 100);
  const state = wmLayerState(layer);
  return `<div class="lprops">
    <p class="lkind">${wmEscape(kind ? WM_KIND_LABEL[kind] : layer.layerType || "Unknown")}${layer.url && !document.body.classList.contains("reader")
      ? ` · <span class="lsrc">${wmEscape(String(layer.url).replace(/^https?:\/\/[^/]+/, ""))}</span>` : ""}</p>
    ${state.text ? `<div class="lstate ${state.tone}">${wmEscape(state.text)}</div>` : ""}
    <div>
      <label class="field" for="op-${k}">Transparency: <span id="opSaid-${k}">${100 - opacity}%</span></label>
      <input type="range" id="op-${k}" min="0" max="100" step="5" value="${100 - opacity}"
        data-act="opacity" data-layer="${k}" data-focus="op:${k}" aria-valuetext="${100 - opacity}% transparent">
    </div>
    ${readable && kind === "imagery" && wmFunctionsOffered(run.info) ? `<div class="lrule">
      <label class="lkind" for="rule-${k}">Shown as</label>
      <select id="rule-${k}" data-act="renderingRule" data-layer="${k}" data-focus="rule:${k}">
        ${[["", `Service default${run.info.defaultRasterFunction ? ` (${wmFunctionLabel(run.info.defaultRasterFunction)})` : ""}`],
          ["None", "Raw values (no function)"], ...wmFunctionOptions(run.info)].map(([v, n]) =>
          `<option value="${v}"${((layer.renderingRule || {}).rasterFunction || "") === v ? " selected" : ""}>${wmEscape(n)}</option>`).join("")}
      </select>
      ${wmRuleArgsMarkup(layer, key, run.info)}
      ${wmFunctionKey(wmShownFunction(layer, run.info))}</div>` : ""}
    ${readable && kind === "imagery" && run.classLegend && run.classLegend.length && !layer.renderingRule ? `<ul class="lslegend">${
      run.classLegend.slice(0, 8).map(row => `<li><img class="swatch" alt="" src="data:${wmEscape(row.contentType || "image/png")};base64,${wmEscape(row.imageData || "")}">${wmEscape(row.label || "")}</li>`).join("")}
      ${run.classLegend.length > 8 ? `<li class="lkind">and ${run.classLegend.length - 8} more</li>` : ""}</ul>` : ""}
    ${readable && kind === "imagery" ? `<label class="check"><input type="checkbox" data-act="pixelsCheck" data-layer="${k}"
      data-focus="pixels:${k}"${layer.popupEnabled === false ? "" : " checked"}> Show pixel values when the map is clicked</label>` : ""}
    ${readable && kind === "feature" && run.ownStyle ? "" : readable && kind === "feature"
      ? `<div class="lstate">Drawn in one color: its document names no renderer this viewer reads.</div>` : ""}
  </div>`;
}

/** Add is a tool of its own (ADR-259 §3.4): the services are read the first time it opens. */
async function wmOpenAdd() {
  if (wmAddItems) {
    wmDrawAddList();
    return;
  }
  wmSayIn("addStatus", "Reading the layers you can see…");
  try {
    // The items are the list; the directory only says which feature layers can also be drawn as one map image, so a
    // directory that will not read costs that and nothing else.
    const [services, items] = await Promise.all([wmReadServices().catch(() => []), wmReadAddItems()]);
    wmServices = services;
    wmAddItems = items;
    wmDrawAddList();
  } catch (e) {
    wmSayIn("addStatus", `The layers you can see could not be read: ${e.message}`, true);
  }
}

// ----------------------------------------------------------------------------- the Map tab

function wmMaySave() {
  if (!wmToken || !wmMe.authenticated) return "Sign in to Studio to save this map.";
  if (!wmMe.privileges.has("content:create")) return "Your role cannot create content, so it cannot save maps.";
  return null;
}

function wmDrawMapForm() {
  const meta = wmState.meta;
  const blocked = wmMaySave();
  const ownsIt = !wmState.id || meta.manages;

  wm$("mapTitle").value = meta.title || "";
  wm$("mapSnippet").value = meta.snippet || "";

  // A signed-out reader reads the map's title and summary rather than a form they cannot save (ADR-079's review).
  const reading = document.body.classList.contains("reader");
  wm$("mapReadOnly").hidden = !reading;
  wm$("mapReadOnly").innerHTML = reading
    ? `<h3>${wmEscape(meta.title || "Untitled map")}</h3>${meta.snippet ? `<p>${wmEscape(meta.snippet)}</p>` : ""}`
    : "";
  wm$("tab-map").querySelector(".tl").textContent = reading ? "About" : "Map";
  wmOfferAllOrganizations(meta.sharing);
  wm$("mapSharing").value = meta.sharing || "private";
  wmDrawBaseMapChoices();

  // <b>Not changed while saving</b> — see wmSave — so these only say whether saving is possible.
  wm$("mapSave").disabled = !!blocked || !ownsIt;
  wm$("mapSaveAs").disabled = !!blocked || !wmState.id;
  wm$("mapDelete").hidden = !wmState.id || !meta.manages;

  // Editable for somebody who may not save over it: what they type is what *Save as* keeps.
  for (const id of ["mapTitle", "mapSnippet"]) {
    wm$(id).disabled = !!blocked;
  }

  // <b>Who can open it is a control only for somebody who can save it.</b> A reader who cannot was
  // shown a disabled select, which reads as a setting they are being refused rather than as a fact.
  wm$("sharingField").hidden = !!blocked;

  const owner = meta.owner ? `<b>${wmEscape(meta.owner)}</b>` : "somebody else";
  const scope = { private: "only its owner", organization: "its organization's members",
    allorganizations: "the members of every organization on this server", public: "anyone with the link" };

  wm$("mapOwner").innerHTML = (!wmState.id
    ? "This map has not been saved yet."
    : meta.mine
      ? `Yours. Last saved ${wmEscape(new Date(meta.modified).toLocaleString())}.`
      : `Owned by ${owner}; ${wmEscape(scope[meta.sharing] || meta.sharing)} can open it. ${blocked
        ? ""
        : meta.manages
          ? "You can change it because you administer content."
          : "You can change what you see and <b>Save as new map</b> to keep your own copy."}`)
    + (blocked ? ` ${wmEscape(blocked)} <a href="/studio/">Open Studio</a>` : "");

  wmDrawSharingNote();
}

// ----------------------------------------------------------------------------- sharing reach

/** Each service's scope by qualified name, from Studio's content listing; null until read. */
let wmServiceScopes = null;

/** Layers whose services are shared more narrowly than the map, and layers nobody here can check. */
let wmNarrower = { narrow: [], unknown: [] };

const WM_SCOPE_RANK = { private: 0, group: 1, organization: 2, allorganizations: 3, public: 4 };

/** Each level as the select says it, for the sentences that name one. */
const WM_SCOPE_WORDS = { private: "Owner", group: "Groups", organization: "Organization",
  allorganizations: "All organizations", public: "Everyone (public)" };

/**
 * ADR-220's level, in the select only where it means something and may be set: several organizations and
 * `sharing:shareToAllOrganizations` — or a map already at it, shown and not choosable, so the select is never left
 * naming no level. Console's `allOrganizationsOffer` is the same rule.
 */
function wmOfferAllOrganizations(current) {
  const select = wm$("mapSharing");
  if (!select) return;
  select.querySelector('option[value="allorganizations"]')?.remove();

  const holds = wmMe.several && wmMe.privileges.has("sharing:shareToAllOrganizations");
  if (!holds && current !== "allorganizations") return;

  const option = document.createElement("option");
  option.value = "allorganizations";
  option.textContent = "All organizations — every organization on this server, signed in";
  option.disabled = !holds;
  select.insertBefore(option, select.querySelector('option[value="public"]'));
}

/** The qualified service name a layer on this server comes from, or null for another server's. */
function wmServiceOf(layer) {
  let address;
  try { address = new URL(layer.url || layer.styleUrl || "", location.href); } catch { return null; }
  if (address.origin !== location.origin) return null;
  let path = address.pathname;
  try { path = decodeURIComponent(path); } catch { /* compared as written */ }
  const match = /\/rest\/services\/(.+?)\/(FeatureServer|MapServer|VectorTileServer|ImageServer)(\/|$)/.exec(path);
  return match ? match[1] : null;
}

/**
 * Works out which of the map's layers people it is shared with would not see.
 *
 * <b>From what this page can learn cheaply, and it says where that runs out.</b> Studio's own content
 * listing — `/content/items`, which a signed-in reader already has — carries each service's scope. A
 * layer from a service this reader cannot see at all, or from another server, cannot be checked and is
 * counted as such rather than assumed fine. A group-shared service reaches fewer people than an
 * organisation map, so it counts as narrower too.
 */
async function wmCheckSharing() {
  if (!wmMe.authenticated) return;

  if (wmServiceScopes === null) {
    try {
      const answer = await wmFetch("/content/items");
      wmServiceScopes = new Map((answer.items || []).map(i => [String(i.name).toLowerCase(), i.sharing]));
    } catch {
      wmServiceScopes = new Map();
    }
  }

  const narrow = [];
  const unknown = [];
  const mapRank = WM_SCOPE_RANK[wmState.meta.sharing] ?? 0;

  for (const layer of wmLayers()) {
    const service = wmServiceOf(layer);
    const scope = service ? wmServiceScopes.get(service.toLowerCase()) : undefined;
    if (!scope) {
      if (mapRank > 0) unknown.push(layer);
      continue;
    }
    if ((WM_SCOPE_RANK[scope] ?? 0) < mapRank) narrow.push({ layer, scope });
  }

  wmNarrower = { narrow, unknown };
  wmDrawSharingNote();
}

function wmSharingWarning() {
  const { narrow, unknown } = wmNarrower;
  if (!narrow.length && !unknown.length) return "";

  const reach = wmState.meta.sharing === "public" ? "people you share it with"
    : wmState.meta.sharing === "allorganizations" ? "members of other organizations" : "others in your organization";
  const parts = [];

  if (narrow.length === 1) {
    const { layer, scope } = narrow[0];
    parts.push(`1 layer is from a ${scope === "group" ? "group-only" : (WM_SCOPE_WORDS[scope] || scope).toLowerCase()} service; ${reach} won't see it: ${layer.title}.`);
  } else if (narrow.length) {
    const byScope = {};
    for (const { scope } of narrow) byScope[scope] = (byScope[scope] || 0) + 1;
    const said = Object.entries(byScope).map(([scope, n]) =>
      `${n} ${scope === "group" ? "group-only" : (WM_SCOPE_WORDS[scope] || scope).toLowerCase()}`).join(", ");
    parts.push(`${narrow.length} layers are from services shared more narrowly (${said}); `
      + `${reach} won't see them: ${narrow.map(n => n.layer.title).join(", ")}.`);
  }

  if (unknown.length) {
    parts.push(`${unknown.length} layer${unknown.length === 1 ? "" : "s"} could not be checked, because the service is not one you can see or is on another server.`);
  }

  return parts.join(" ");
}

function wmDrawSharingNote() {
  const note = wm$("sharingNote");
  if (!note) return;
  const text = (wmState.meta.sharing || "private") === "private" ? "" : wmSharingWarning();
  note.textContent = text;
  note.hidden = !text;
}

wm$("mapTitle").addEventListener("input", () => {
  wmState.meta.title = wm$("mapTitle").value;
  wmMarkDirty();
});
wm$("mapSnippet").addEventListener("input", () => {
  wmState.meta.snippet = wm$("mapSnippet").value;
  wmMarkDirty();
});
wm$("mapSharing").addEventListener("change", () => {
  wmState.meta.sharing = wm$("mapSharing").value;
  wmMarkDirty();
  wmCheckSharing();
});
wm$("mapBasemap").addEventListener("change", () => {
  const which = wm$("mapBasemap").value;
  if (which === "own") return;
  const entry = which.startsWith("gallery:") ? wmGallery.find(e => `gallery:${e.id}` === which) : null;
  wmState.doc.baseMap = entry ? JSON.parse(wmJson(entry.baseMap)) : wmBaseMapJson(which);
  wmShowBaseMap(wmState.doc);
  wmMarkDirty();
});

/** Writes the current view into the document, as ArcGIS's map viewer does on save. */
function wmCaptureView() {
  const extent = wmMap.getView().calculateExtent(wmMap.getSize());
  const box = wmQueryBox(extent);

  if (!wmState.doc.initialState || typeof wmState.doc.initialState !== "object") wmState.doc.initialState = {};
  if (!wmState.doc.initialState.viewpoint || typeof wmState.doc.initialState.viewpoint !== "object") {
    wmState.doc.initialState.viewpoint = {};
  }

  wmState.doc.initialState.viewpoint.targetGeometry = {
    xmin: box[0], ymin: box[1], xmax: box[2], ymax: box[3],
    spatialReference: { wkid: 102100, latestWkid: 3857 },
  };

  if (!wmState.doc.spatialReference) wmState.doc.spatialReference = { wkid: 102100, latestWkid: 3857 };
  if (!wmState.doc.version) wmState.doc.version = "2.31";
}

/** True while a save is in flight; a second press is ignored rather than the button disabled. */
let wmSaving = false;

/**
 * Saves the map, or a copy of it.
 *
 * <b>Read from the page's state, not from the Map tab's inputs</b>, because the header's Save works
 * without that tab ever having been opened. <b>No button is disabled while it runs</b>: the one pressed
 * had focus, and a disabled button drops it to `<body>`. They say `aria-busy` instead, a second press
 * is ignored, and focus is put back on the button pressed if anything took it away.
 */
async function wmSave(asNew, invoker = null) {
  if (wmSaving) return;

  const blocked = wmMaySave();
  if (blocked) {
    wmSayIn("mapStatus", blocked, true);
    wmSay(blocked, true);
    return;
  }

  const title = String(wmState.meta.title || "").trim();
  if (!title) {
    wmShowTab("map");
    wmOpenSheet(true);
    wmSayIn("mapStatus", "A map needs a title.", true);
    wm$("mapTitle").focus();
    return;
  }

  // <b>A first save asks for a name, once — 2026-09-30.</b> A new map saved from the header became
  // *Untitled map* without a word, and a list of those is a list nobody can tell apart. The title box is
  // shown with the placeholder name selected; pressing Save again keeps it, if that is what was meant.
  if (!wmState.id && !asNew && title === "Untitled map" && !wmState.named) {
    wmState.named = true;
    wmShowTab("map");
    wmOpenSheet(true);
    wmSayIn("mapStatus", "Give the map a name, then press Save again.");
    wm$("mapTitle").focus();
    wm$("mapTitle").select();
    return;
  }

  const creating = asNew || !wmState.id;

  // <b>A copy starts private.</b> Save as makes something new of one's own; it inherited the
  // original's scope, so copying a public map published a second public map nobody chose to publish.
  const sharing = asNew ? "private" : (wmState.meta.sharing || "private");

  if (!asNew && sharing !== "private" && (creating || sharing !== wmState.meta.savedSharing)) {
    await wmCheckSharing();
    const warning = wmSharingWarning();
    if (warning && !confirm(`${warning}\n\nSave it shared with ${(WM_SCOPE_WORDS[sharing] || sharing).toLowerCase()} anyway?`)) {
      wmSayIn("mapStatus", "Not saved. Change who can open it, or the layers, first.");
      if (invoker) invoker.focus();
      return;
    }
  }

  wmCaptureView();
  wmDefaultPopups();

  const body = {
    title: asNew && title === wmState.meta.savedTitle ? `${title} (copy)` : title,
    snippet: String(wmState.meta.snippet || "").trim(),
    sharing,
    document: wmState.doc,
  };

  wmSaving = true;
  const buttons = ["mapSave", "mapSaveAs", "headSave"].map(wm$).filter(Boolean);
  for (const b of buttons) b.setAttribute("aria-busy", "true");

  const said = creating ? "Saving a new map…" : "Saving…";
  wmSayIn("mapStatus", said);
  wmSay(said);

  try {
    const saved = await wmFetch(creating ? "/content/webmaps" : `/content/webmaps/${wmState.id}`, {
      method: creating ? "POST" : "PUT",
      headers: { "Content-Type": "application/json" },
      body: wmJson(body),
    });

    wmAdopt(saved);
    wmState.dirty = false;
    wmState.liftedGroups = 0;
    if (wm$("groupNote")) wm$("groupNote").hidden = true;
    history.replaceState(null, "", `?id=${encodeURIComponent(saved.id)}`);
    // ADR-119: the map's picture, as it looks now — Portal's Map Viewer does the same on save.
    const picture = await wmSendThumbnail(saved.id);
    wmDrawSaved();
    wmDrawMapForm();
    // An open Style panel said *not saved yet*; it is now.
    if (wmLayers().some(l => (wmRuntime.get(l) || {}).styleOpen)) wmDrawLayerList();
    const done = (creating ? `Saved as “${saved.title}”${asNew ? ", private" : ""}.` : "Saved.")
      + (picture === "taken" ? " Its picture is the view you saved."
        : picture === "empty" ? " The view was empty, so it has no new picture." : " Its picture could not be taken.");
    wmSaySaving(done);
  } catch (e) {
    wmDrawMapForm();
    wmSaySaving(`Not saved: ${e.message}`, true);
  } finally {
    wmSaving = false;
    for (const b of buttons) b.removeAttribute("aria-busy");
    const lost = !document.activeElement || document.activeElement === document.body;
    if (invoker && lost && !invoker.hidden && !invoker.disabled) invoker.focus();
  }
}

/**
 * Says how a save went in one live region: the Map tab's own line while it is open, the header otherwise. Both were
 * written, and a screen reader read the sentence twice (ADR-079 condition 2's review, 2026-10-14). The other is cleared
 * so it does not go on describing an earlier save.
 */
function wmSaySaving(text, bad = false) {
  const onTab = !wm$("pane-map").hidden;
  wmSayIn("mapStatus", onTab ? text : "", bad);
  if (onTab) wm$("status").textContent = "";
  else wmSay(text, bad);
}

/** Takes the server's answer about a saved map as the page's own. */
function wmAdopt(saved) {
  wmState.id = saved.id;
  wmState.meta = {
    title: saved.title,
    savedTitle: saved.title,
    snippet: saved.snippet || "",
    sharing: saved.sharing,
    owner: saved.owner,
    manages: saved.manages,
    mine: saved.mine,
    modified: saved.modified,
    savedSharing: saved.sharing,
    thumbnail: saved.thumbnail || null,
  };
}

wm$("mapForm").addEventListener("submit", event => {
  event.preventDefault();
  wmSave(false, wm$("mapSave"));
});
wm$("mapSaveAs").addEventListener("click", () => wmSave(true, wm$("mapSaveAs")));

// The header's Save: a copy, for somebody who can read the map and not change it.
wm$("headSave").addEventListener("click", () => {
  const button = wm$("headSave");
  if (button.getAttribute("aria-disabled") === "true") return;
  wmSave(!!wmState.id && !wmState.meta.manages, button);
});

wm$("mapDelete").addEventListener("click", async () => {
  if (!wmState.id) return;
  if (!confirm(`Delete “${wmState.meta.title}”? Anybody it was shared with loses it too. It waits in the recycle bin for 14 days and can be restored there.`)) return;

  wmSayIn("mapStatus", "Deleting…");

  try {
    await wmFetch(`/content/webmaps/${wmState.id}`, { method: "DELETE" });
    wmState.dirty = false;
    location.href = "/studio/content";
  } catch (e) {
    wmSayIn("mapStatus", `Not deleted: ${e.message}`, true);
  }
});

// ----------------------------------------------------------------------------- start

/** Draws a document: basemap, layers, view. */
async function wmOpen(doc) {
  wmState.doc = doc && typeof doc === "object" ? doc : wmEmptyDocument();
  const lifted = wmLiftGroups(wmState.doc);
  wmState.liftedGroups = lifted.count;

  for (const layer of wmLayers()) {
    if (!layer.id) layer.id = wmNewId();
  }

  wmShowBaseMap(wmState.doc);

  const target = wmState.doc.initialState && wmState.doc.initialState.viewpoint
    && wmState.doc.initialState.viewpoint.targetGeometry;

  if (target && Number.isFinite(target.xmin)) {
    const reference = target.spatialReference || {};
    const wkid = reference.latestWkid || reference.wkid || 102100;
    try {
      wmFit(ol.proj.transformExtent([target.xmin, target.ymin, target.xmax, target.ymax],
        wkid === 102100 || wkid === 3857 ? WM_MERCATOR : `EPSG:${wkid}`, WM_MERCATOR), 0, 0);
    } catch {
      // A view in a reference this page does not know opens at the world instead.
    }
  }

  wmDrawBookmarks();
  wmTime.span = null;
  wmDrawLayerList();
  const spoken = wmSpoken;
  await Promise.all(wmLayers().map(wmLoadLayer));
  wmApplyAll();
  wmDrawLayerList();
  wmDrawTime();

  // Nothing said where to look: frame what could be read.
  if (!target) {
    const boxes = wmLayers().map(wmExtentOf).filter(Boolean);
    if (boxes.length) {
      wmFit(boxes.reduce((all, box) => ol.extent.extend(all, box), ol.extent.createEmpty()));
      wmDrawnZoom();
    }
  }
  wmDrawRangeNotice();

  // <b>Not over what was said meanwhile — 2026-10-15.</b> The list is drawn before the layers load, so a reader can
  // act while they do: a removal's "was removed." and identify's "Asking 1 layer…" were both replaced by this summary
  // when the loads finished, each caught once by CI. What was said since the loads began is newer than this.
  if (wmSpoken === spoken) wmSaySummary(lifted.count === 0 ? ""
    : lifted.count === 1
      ? `Group layer “${lifted.title}” is shown as its ${lifted.children === 1 ? "layer" : `${lifted.children} layers`}, and saving the map replaces the group with ${lifted.children === 1 ? "it" : "them"}.`
      : `${lifted.count} group layers are shown as their layers, and saving the map replaces each group with its layers.`);
  wmCheckSharing();
}

/**
 * <b>A group layer is opened as the layers in it — ADR-079, 2026-11-05.</b> ArcGIS Pro's <i>Share › Web Map</i> writes
 * every hosted service as a <c>GroupLayer</c> holding its feature layers, so a map saved from Pro opened here with
 * nothing drawn and a note that a group is not a kind this viewer draws. Each child takes the group's place in order,
 * with the group's visibility and opacity folded into its own; groups inside groups are opened the same way. The
 * document changes only if the map is saved, and until then the layer list says what saving will do.
 */
function wmLiftGroups(doc) {
  // Counted at the top only, as a reader saved them: a service's group holding two groups is one group to them
  // (design review). An empty group is left as it was, a row that says it is not drawn, rather than vanishing.
  const said = { count: 0, title: "", children: 0 };
  const open = (layers, visible, opacity, top) => layers.flatMap(layer => {
    if (layer && layer.layerType === "GroupLayer" && Array.isArray(layer.layers) && layer.layers.length) {
      const inside = open(layer.layers,
        visible && layer.visibility !== false,
        opacity * (typeof layer.opacity === "number" ? layer.opacity : 1), false);
      if (top) {
        said.count++;
        said.title = layer.title || "Untitled group";
        said.children = inside.length;
      }
      return inside;
    }
    if (!layer || (visible && opacity === 1)) return [layer];
    const child = { ...layer };
    if (!visible) child.visibility = false;
    if (opacity !== 1) child.opacity = (typeof child.opacity === "number" ? child.opacity : 1) * opacity;
    return [child];
  });
  if (Array.isArray(doc.operationalLayers)) doc.operationalLayers = open(doc.operationalLayers, true, 1, true);
  return said;
}

/** The header's line about the map as it now is, so it is never left describing an earlier state. */
function wmSaySummary(lead = "") {
  const layers = wmLayers();
  const unavailable = layers.filter(l => (wmRuntime.get(l) || {}).status === "unavailable").length;
  const based = wmBaseLayers().length;
  // Drawn is what loaded, not what the document lists (UX sweep N1): a refused layer is counted apart.
  const failed = wmBaseLayers().filter(l => wmBaseNotDrawn(wmBaseDrawn.get(l))).length;
  const drawn = wmBaseLayers().filter(l => wmBaseDrawn.has(l) && !wmBaseNotDrawn(wmBaseDrawn.get(l))).length;
  const baseSaid = failed
    ? `${drawn} of ${based} basemap layer${based === 1 ? "" : "s"} drawn; ${failed} could not load`
    : `${drawn} basemap layer${drawn === 1 ? "" : "s"} drawn`;
  wmSay((lead ? `${lead} ` : "") + (layers.length === 0
    ? based
      // UX sweep C1: over a map full of basemap layers, "no layers" contradicted the picture.
      ? `${baseSaid}. Clicking identifies operational layers; this map has none yet.`
      : "This map has no layers yet."
    : `${layers.length} layer${layers.length === 1 ? "" : "s"}`
      + (unavailable ? `, ${unavailable} not available to you` : "")
      + (failed ? `; ${failed} basemap layer${failed === 1 ? "" : "s"} could not load.` : ".")));
  wmSummarySpoken = wmSpoken;
}

/**
 * Nothing to work on, so no tools to work with: the map, or the service a new map was to start from, is not there.
 * The tabs, Add layer and Save offered to edit a map that is not there. Said in the header, and in full in the panel
 * with the ways on — the header is one line and cuts a long sentence short.
 */
function wmShowNotFound(title, said, markup, bad = true) {
  wmDrawSaved();
  wm$("title").textContent = title;
  wmSay(said, bad);
  wm$("tabs").hidden = true;
  wm$("rtools").hidden = true;
  wmCloseTool();
  for (const tab of WM_TABS) wm$(`pane-${tab}`).hidden = true;
  wm$("headSave").hidden = true;
  wm$("saved").textContent = "";
  const gone = wm$("notFound");
  gone.hidden = false;
  gone.innerHTML = markup;
  wmOpenSheet(true);
}

async function wmStart() {
  // The portal's answer first, so a map's basemap choices include the operator's ground (ADR-086).
  if (typeof SERVER_GROUND_READY !== "undefined") await SERVER_GROUND_READY.catch(() => null);

  try {
    let me = await wmFetch("/rest/whoami");

    if (me.authenticated && !wmToken && await wmExchangeSession()) {
      me = await wmFetch("/rest/whoami");
    }

    wmMe = {
      authenticated: !!me.authenticated,
      name: me.name,
      privileges: new Set(me.privileges || []),
      // ADR-220: whether the server holds several organizations, which is when *All organizations* means anything.
      several: !!me.organisation?.multiTenant,
    };
  } catch {
    // Anonymous, or the server is not answering; the map will say which when it loads.
  }

  // ADR-184: the gallery, read as the signed-in reader may see it, without holding up the map.
  wmLoadGallery().then(() => { if (wmState.doc) wmDrawBaseMapChoices(); });

  // <b>A reader who is not signed in reads the map; nothing about it is theirs to change — 2026-09-30.</b>
  // The design review opened a public map signed out and was offered Add layer, Remove, a filter box and
  // a *My content* link that led to a sign-in. Moving the view and switching layers stay: those are
  // reading. The Studio link becomes the way to sign in.
  document.body.classList.toggle("reader", !wmMe.authenticated);
  // The tab is named for what a reader finds in it before they open it (ADR-079 condition 2's review).
  wm$("tab-map").querySelector(".tl").textContent = wmMe.authenticated ? "Map" : "About";
  // Studio's bar: Sign in for a reader who is not, and Organization for the readers the console shows it to.
  if (wm$("studio")) wm$("studio").hidden = !!wmMe.authenticated;
  const organization = ["admin:manageMembers", "admin:manageRoles", "admin:manageSecurity", "admin:manageServer"];
  if (wm$("navOrganization")) wm$("navOrganization").hidden = !organization.some(p => wmMe.privileges.has(p));

  const id = WM_QUERY.get("id");
  const service = WM_QUERY.get("service");

  if (id) {
    try {
      const saved = await wmFetch(`/content/webmaps/${encodeURIComponent(id)}`);
      wmAdopt(saved);
      wmDrawSaved();
      await wmOpen(saved.document);

      // <b>A map with no picture gets one the first time somebody who may change it opens it</b> (owner, 2026-10-18:
      // a map published from Pro said "Saved" here while its item page said to save it for a picture, and Save had
      // nothing to save). The view it opens on is the one it was saved with, so that is the picture.
      if (wmState.meta.manages && !wmState.meta.thumbnail) {
        wmSendThumbnail(saved.id).then(said => {
          if (said === "taken") wmState.meta.thumbnail = true;
        });
      }
    } catch (e) {
      wmState.doc = wmEmptyDocument();
      wmShowNotFound("Map not found", e.status === 404
        ? "This map does not exist, or it is not shared with you."
        : `The map could not be read: ${e.message}`, e.status === 404
        ? `<p>No map <code>${wmEscape(id)}</code> that you can open.</p><p>${wmMe.authenticated
          ? "It may have been deleted, or its owner has not shared it with you."
          : `If it is shared with your organization, it opens once you <a href="/studio/">sign in to Studio</a>.`}</p>
          <p><a href="/studio/content">Your maps</a></p>`
        : `<p>${wmEscape(e.message)}</p>`);
      return;
    }
    return;
  }

  wmState.doc = wmEmptyDocument();

  // <b>A new map starts on the portal's default basemap</b>, as a new map in Map Viewer starts on the
  // organisation's: the gallery's chosen one (ADR-184), else the server's ground (ADR-086 §5.3), else OpenStreetMap.
  const startOn = typeof SERVER_BASEMAP !== "undefined" ? SERVER_BASEMAP : null;
  if (startOn && Array.isArray(startOn.baseMapLayers) && startOn.baseMapLayers.length) {
    wmState.doc.baseMap = JSON.parse(wmJson(startOn));
  } else if (wmGroundBaseMapLayers().length > 0) {
    wmState.doc.baseMap = wmBaseMapJson("ground");
  }

  if (service) {
    wmState.meta.title = service.split("/").pop();
    wmDrawSaved();
    await wmOpen(wmState.doc);

    const layer = WM_QUERY.get("layer");
    let added = 0;
    const failures = [];

    // <b>The face the link came from, when it named one — 2026-10-10.</b> A service page's Map Viewer link opened
    // the FeatureServer whatever face it was on, so MapServer's showed features and VectorTileServer had no link.
    // `face` puts that face first; the rest stay behind it, for a service that does not have it.
    const FACES = ["FeatureServer", "VectorTileServer", "MapServer", "ImageServer"];
    const named = FACES.find(f => f.toLowerCase() === (WM_QUERY.get("face") || "").toLowerCase());
    for (const type of named ? [named, ...FACES.filter(f => f !== named)] : FACES) {
      try {
        added = await wmAddService(service, type, type === "FeatureServer" ? layer : null);
        if (added > 0) break;
      } catch (e) {
        failures.push(e);
        if (e.tablesOnly) break;
      }
    }

    const [lon, lat] = (WM_QUERY.get("center") || "").split(",").map(Number);
    const level = Number(WM_QUERY.get("level"));
    if (added > 0 && Number.isFinite(lon) && Number.isFinite(lat) && Number.isFinite(level)
      && Math.abs(lon) <= 180 && Math.abs(lat) <= 90 && level >= 0 && level <= 22) {
      requestAnimationFrame(() => wmCentreOn(lon, lat, level));
    }

    if (added > 0) {
      wmSay(`${added} layer${added === 1 ? "" : "s"} from ${service}.${wmMe && wmMe.authenticated ? " Not saved yet." : ""}`);
      return;
    }

    // <b>A service that is not there is said as the map's own not-found is</b> — UX sweep round 2, N2. This said the
    // last face tried ("No image service…") with the server's rationale, cut off in the one-line header, and offered
    // nothing. Every face answering 404 is one answer; any other failure is the first face's, the one the link named.
    // 499 is the same answer said to a reader with no credential (D-347): absent and unshared answer it alike.
    const missing = failures.length > 0 && failures.every(e => e.status === 404 || e.status === 499);
    const first = failures[0];
    wmState.meta.title = service;
    const tablesOnly = failures.find(e => e.tablesOnly);
    if (tablesOnly) {
      const item = `/studio/service/${service.split("/").map(encodeURIComponent).join("/")}?tab=data`;
      // A state, not a failure: said in the neutral colour, once in the header and in full in the panel.
      wmShowNotFound("Nothing to draw", "Tables are not drawn on a map.",
        `<p>${wmEscape(tablesOnly.message)}</p><p>Its rows are read and edited on the item's
          <a href="${wmEscape(item)}">Data</a> tab.</p>`, false);
      return;
    }
    wmShowNotFound("Service not found", missing
      ? `No service ${service} that you can open.`
      : `${service} could not be opened.`, missing
      ? `<p>No service <code>${wmEscape(service)}</code> that you can open.</p>
          <p>It may not exist, or it may not be shared with you.${wmMe.authenticated ? ""
            : ` If it is shared with your organization, it opens once you <a href="/studio/">sign in to Studio</a>.`}</p>
          <p><a href="/rest/services">Services directory</a></p>`
      : `<p>${wmEscape(first ? first.message : "No layer of it could be drawn here.")}</p>
          <p><a href="/rest/services">Services directory</a></p>`);
    return;
  }

  wmDrawSaved();
  await wmOpen(wmState.doc);
  wmSay(document.body.classList.contains("reader")
    ? "A new, empty map. Sign in to Studio to add layers to it."
    // On a phone the Layers sheet is closed, so the sentence names the way to it (design review 2026-10-31).
    : WM_PHONE.matches
    ? "A new, empty map. Use Add to put a layer on it."
    : "A new, empty map. Add layer lists the layers you can read.");
}

wmStart().catch(e => wmSay(`The map could not start: ${e.message || e}`, true));


// ---------------------------------------------------------------- labels (ADR-117)

/** Where ArcGIS puts a label, by the geometry the layer holds. */
function wmLabelPlacement(geometryType) {
  return /Point/.test(geometryType || "") ? "esriServerPointLabelPlacementAboveRight"
    : /Polyline/.test(geometryType || "") ? "esriServerLinePlacementAboveAlong"
    : "esriServerPolygonPlacementAlwaysHorizontal";
}

/**
 * The label a layer shows in this map, read from the Web Map's `labelingInfo` — the field, the size and the colours —
 * or null when it shows none. Only a label that is one field's value is read: `$feature["name"]`, `$feature.name`
 * or the older `[name]`; anything else is an expression this viewer does not run, and the layer draws without one.
 */
function wmLabelOf(layer) {
  if (!layer.showLabels) return null;
  const info = ((layer.layerDefinition || {}).drawingInfo || {}).labelingInfo;
  const one = Array.isArray(info) ? info[0] : null;
  if (!one) return null;
  const text = (one.labelExpressionInfo && one.labelExpressionInfo.expression) || one.labelExpression || "";
  const m = /^\s*\$feature\[\s*["']([^"']+)["']\s*\]\s*$/.exec(text) || /^\s*\$feature\.([A-Za-z_][\w]*)\s*$/.exec(text)
    || /^\s*\[([^\]]+)\]\s*$/.exec(text);
  if (!m) return null;
  const symbol = one.symbol || {};
  return {
    minScale: Number(one.minScale) || 0,
    maxScale: Number(one.maxScale) || 0,
    field: m[1],
    size: Number((symbol.font || {}).size) || 10,
    colour: wmColour(symbol.color, "#1f2933"),
    halo: Number(symbol.haloSize) > 0 ? wmColour(symbol.haloColor, "#ffffff") : null,
  };
}

/**
 * The scales a map's labels are drawn between, as OpenLayers resolutions — ADR-131. ArcGIS's `minScale` is the most
 * zoomed-out scale they show at and `maxScale` the most zoomed-in, zero meaning no limit; a Web Mercator metre at the
 * equator is 1 / (96 dpi × 39.37 in/m) of a scale's denominator, which is how ArcGIS converts them.
 */
function wmScaleRange(label) {
  const perScale = 1 / (96 * 39.37);
  return {
    ...(label.minScale > 0 ? { maxResolution: label.minScale * perScale } : {}),
    ...(label.maxScale > 0 ? { minResolution: label.maxScale * perScale } : {}),
  };
}

/**
 * The scales a feature layer is drawn between: the map's own, when its author set one, else the layer's — the order
 * ArcGIS reads a web map's `layerDefinition` over the service.
 */
function wmLayerRange(layer, info) {
  const own = (layer && layer.layerDefinition) || {};
  const has = value => Number(value) > 0;
  return has(own.minScale) || has(own.maxScale)
    ? { minScale: Number(own.minScale) || 0, maxScale: Number(own.maxScale) || 0 }
    : { minScale: Number((info || {}).minScale) || 0, maxScale: Number((info || {}).maxScale) || 0 };
}

/** Whether the map is now inside a feature layer's range. */
function wmInRange(layer, info) {
  const range = wmLayerRange(layer, info);
  const now = wmMap.getView().getResolution() * 96 * 39.37;
  return (!range.minScale || now <= range.minScale * WM_RANGE_SLACK)
    && (!range.maxScale || now >= range.maxScale / WM_RANGE_SLACK);
}

/**
 * The same layer as its service's vector tiles, drawn in its place when a view holds more features than one answer
 * carries — 2026-10-10.
 *
 * <b>Why, and why only for drawing.</b> A feature layer is read a page at a time, and the server's page is a thousand:
 * over a city's buildings the view showed a thousand scattered ones, and filled in only once zoomed close enough for a
 * thousand to be all. The service draws every one of them as tiles. The features are still asked for — a click's
 * pop-up and the table read the FeatureServer, not the drawing — and whether the answer was cut short is what decides
 * which of the two is shown.
 *
 * <b>Not when the map narrows the layer.</b> A tile knows nothing of a filter or the time slider, so a filtered layer
 * drawn from tiles would show what the filter took out; it keeps its features and says they are a first page.
 *
 * <b>Only when the tiles carry what the style reads.</b> A tile holds a capped set of columns, and a style coloured by
 * one it lacks would paint nothing. The service's TileJSON names the columns each tile layer carries, so that is asked
 * rather than guessed — the Istanbul buildings are coloured by `subtype`, and their tiles carry it.
 */
function wmTileTwin(layer, run, style, fields) {
  const match = /^(.*)\/rest\/services\/(.+)\/FeatureServer\/\d+$/.exec(layer.url || "");
  // A tile layer is named by the catalogue name, which `name` no longer is for a layer with a title.
  const tileLayer = run.info && (run.info.catalogName || run.info.name);
  if (!match || !tileLayer) return null;

  const service = `${match[1]}/rest/services/${match[2]}/VectorTileServer`;
  const tileJson = `${match[1]}/ogc/tiles/v1/collections/${encodeURIComponent(match[2].split("/").join("."))}`
    + "/tiles/WebMercatorQuad?f=tilejson";
  const twin = new ol.layer.VectorTile({
    visible: false,
    source: new ol.source.VectorTile({
      format: new ol.format.MVT({ layers: [tileLayer] }),
      url: `${service}/tile/{z}/{y}/{x}.pbf`,
      maxZoom: 22,
    }),
    style,
  });

  // Only a service whose tiles carry this layer and every column its style reads is drawn from them; the answer may
  // come after the first page did.
  wmFetch(tileJson)
    .then(said => {
      const carried = ((said && said.vector_layers) || []).find(l => l.id === tileLayer);
      const named = (carried && carried.fields) || {};
      const has = new Set(Array.isArray(named) ? named : Object.keys(named));
      if (!carried || !(fields || []).every(field => has.has(field))) return;
      run.twinReady = true;
      if (wmShowTwin(layer, run, run.truncated)) wmDrawLayerList();
    })
    .catch(() => { /* no tiles: the features stay, as they were drawn before */ });

  return twin;
}

/** Shows the tiles or the features, by whether the view's answer was cut short. Says whether that changed. */
function wmShowTwin(layer, run, truncated) {
  if (!run.twin) return false;
  const narrowed = wmWhere(layer) !== "1=1" || Object.keys(wmTimeParam(layer)).length > 0;
  const tiles = !!(run.twinReady && truncated && !narrowed);
  run.twin.setVisible(tiles);
  // <b>Unstyled, not hidden</b>: a hidden layer stops loading, and the next view's answer is what says whether the
  // tiles are still the drawing to show.
  if (tiles !== run.fromTiles) run.features.setStyle(tiles ? null : run.featureStyle);
  if (run.labels) run.labels.setVisible(!tiles);
  if (run.fromTiles === tiles) return false;
  run.fromTiles = tiles;
  return true;
}

/**
 * Zooms in from a framing that drew nothing, to the scale where the first layer that has a limit is drawn — the UI sweep
 * of 2026-11-02.
 *
 * <b>Why.</b> `?service=` framed the layer's whole extent, which for a city's buildings is far outside their 1:72,224
 * limit: the first screen was a basemap, and at 390 px the sentence that explained it was in a closed panel. Only when
 * every layer with a limit is outside it, and only toward the zoomed-in side — a map already drawing something is left
 * where its author framed it. The fit is retried after the layers' info arrives, which is when the limits are known.
 */
function wmDrawnZoom() {
  const limited = wmLayers().filter(layer => {
    const run = wmRuntime.get(layer);
    return run && run.info && wmKind(layer) === "feature" && wmLayerRange(layer, run.info).minScale;
  });
  if (!limited.length) return;
  if (wmLayers().some(layer => {
    const run = wmRuntime.get(layer);
    return run && run.info && wmKind(layer) === "feature" && wmInRange(layer, run.info);
  })) return;

  // The layer with the largest minScale draws soonest; 2% inside it so the slack of a rounding is not the margin.
  const scale = Math.max(...limited.map(layer => wmLayerRange(layer, wmRuntime.get(layer).info).minScale));
  const view = wmMap.getView();
  const resolution = (scale * 0.98) / (96 * 39.37);
  if (view.getResolution() > resolution) view.setResolution(view.getConstrainedResolution(resolution, 1) || resolution);
}

/**
 * Says on the map itself that a layer is not drawn at this scale — the UI sweep of 2026-11-02. The sentence used to
 * live only in the layer list, which at 390 px is a closed panel; an empty map under a closed panel explains nothing.
 */
function wmDrawRangeNotice() {
  const note = wm$("rangeNote");
  if (!note || !wmState.doc) return;
  const out = wmLayers().filter(layer => {
    const run = wmRuntime.get(layer);
    return layer.visibility !== false && run && run.info && wmKind(layer) === "feature" && !wmInRange(layer, run.info);
  });
  if (!out.length) { note.hidden = true; note.textContent = ""; return; }
  const first = out[0];
  const text = wmRangeNote(wmLayerRange(first, wmRuntime.get(first).info));
  const said = out.length === 1 ? text : `${out.length} layers are not drawn at this scale. ${text}`;
  note.hidden = false;
  if (note.textContent !== said) note.textContent = said;
}

/** What the layer list says about a layer the map is outside the range of. */
function wmRangeNote(range) {
  const scale = value => `1:${Math.round(value).toLocaleString()}`;
  const now = wmMap.getView().getResolution() * 96 * 39.37;
  return range.minScale && now > range.minScale * WM_RANGE_SLACK
    ? `Not drawn at this scale. Zoom in past ${scale(range.minScale)} to see it.`
    : `Not drawn at this scale. Zoom out past ${scale(range.maxScale)} to see it.`;
}

/*
  <b>A layer whose last answer was cut short is asked again when the view moves — 2026-10-10.</b> OpenLayers' `bbox`
  strategy remembers every extent it loaded, so the city-wide first read — a thousand of 1,270,971 buildings — made
  every view inside the city count as loaded, and zooming in to a street asked for nothing: the owner zoomed to the
  ground and the same thousand stayed. Marking the extent unloaded in the loader instead would ask again on the next
  frame of the same view, forever; a refresh per move asks once per view.

  The layer list is redrawn when a layer crosses its range, so its sentence follows the map.
*/
wmMap.on("moveend", () => {
  // Before a map is open there are no layers to ask about, and `wmLayers` reads the open map's document.
  if (!wmState.doc) return;
  let crossed = false;
  for (const layer of wmLayers()) {
    const run = wmRuntime.get(layer);
    if (!run || !run.ol || !run.info || wmKind(layer) !== "feature") continue;

    const inside = wmInRange(layer, run.info);
    if (run.inRange !== inside) {
      crossed = true;
      run.inRange = inside;
    }

    // Not `refresh()`: that empties the layer at once and leaves it empty until the answer comes, so every pan over a
    // large layer blinked. The extents are let go instead, the source asks for the view again on the next frame, and
    // the loader adds the new answer to what is drawn, keeping the nearest WM_KEEP_LIMIT (2026-11-04).
    const source = run.ol.getSource && run.ol.getSource();
    if (run.truncated && inside && source && source.removeLoadedExtent) {
      run.truncated = false;
      for (const extent of run.extents || []) source.removeLoadedExtent(extent);
      run.extents = [];
      source.changed();
    }
  }
  if (crossed) wmDrawLayerList();
  wmDrawRangeNotice();
});

/** The scales a Labels panel offers, ArcGIS's named ones, from the world down to a building. */
const WM_SCALES = [
  [0, "No limit"], [50000000, "Continent"], [10000000, "Country"], [5000000, "Region"], [1000000, "County"],
  [300000, "City"], [150000, "Town"], [75000, "Neighborhood"], [40000, "Streets"], [20000, "Street"],
  [10000, "Buildings"], [5000, "Building"],
];

/**
 * A scale choice's options, with the one the map already has selected — and kept as its own option when it is not one
 * of the named scales, so a range set in ArcGIS at another scale survives a change made here.
 */
function wmScaleOptions(current, side, other) {
  const now = Number(current) || 0;
  const limit = Number(other) || 0;
  const named = WM_SCALES.filter(([v]) => v > 0);
  // *Zoomed out to* runs from no limit inward; *zoomed in to* runs outward to no limit — the order a slider has.
  const list = side === "out"
    ? [[0, "No limit"], ...named]
    : [...named, [0, "No limit"]];
  if (now && !named.some(([v]) => v === now)) list.unshift([now, "Custom"]);
  // The two cannot cross: a choice that would leave no scale between them is not offered (design review 2026-10-01).
  const crosses = v => v && limit && (side === "out" ? v <= limit : v >= limit);
  return list.map(([v, n]) => `<option value="${v}"${v === now ? " selected" : ""}${crosses(v) ? " disabled" : ""}>${
    v ? `${n} (1:${v.toLocaleString()})` : n}</option>`).join("");
}

/** The map's scale now, as ArcGIS writes it: the denominator of 1:n. */
function wmCurrentScale() {
  return Math.round((wmMap.getView().getResolution() || 0) * 96 * 39.37);
}

/** The Labels panel's line under the range: where the map is now, and whether its labels show there. */
function wmScaleNote(layer) {
  const label = wmLabelOf(layer);
  const now = wmCurrentScale();
  const shown = !label || ((!label.minScale || now <= label.minScale) && (!label.maxScale || now >= label.maxScale));
  return `Current map scale 1:${now.toLocaleString()}${label && !shown ? " — labels are hidden at this scale" : ""}.`;
}

/** A feature's label alone, as the label layer draws it. */
function wmLabelStyle(label) {
  const font = `${Math.round(label.size * 1.33)}px sans-serif`;
  return feature => {
    const value = feature.get(label.field);
    if (value === null || value === undefined || value === "") return null;
    return new ol.style.Style({
      text: new ol.style.Text({
        text: String(value),
        font,
        fill: new ol.style.Fill({ color: label.colour }),
        stroke: label.halo ? new ol.style.Stroke({ color: label.halo, width: 3 }) : undefined,
        offsetY: /Point/.test(feature.getGeometry()?.getType() || "") ? -12 : 0,
        placement: /LineString/.test(feature.getGeometry()?.getType() || "") ? "line" : "point",
        overflow: false,
      }),
    });
  };
}

/** A colour as the colour input wants it. */
function wmHex(rgba, fallback) {
  if (!Array.isArray(rgba)) return fallback;
  return "#" + rgba.slice(0, 3).map(v => Math.max(0, Math.min(255, Number(v) || 0)).toString(16).padStart(2, "0")).join("");
}

function wmLabelPanel(layer, run, key) {
  const k = wmEscape(key);
  // A date would print as milliseconds, so it is not offered; the rest are, the layer's display field first.
  const fields = wmUserFields(run.info).filter(f => !/Date/.test(f.type || ""));
  const label = wmLabelOf(layer);
  const raw = (((layer.layerDefinition || {}).drawingInfo || {}).labelingInfo || [])[0];
  const symbol = (raw && raw.symbol) || {};
  const unread = layer.showLabels && raw && !label;
  const display = (run.info && run.info.displayField) || (fields.find(f => /String/.test(f.type || "")) || fields[0] || {}).name;
  const chosen = label ? label.field : display;
  // A layer without labels is shown unticked: ticking it is what labels it (ADR-259's desktop review, 2026-11-04).
  const on = raw ? !!layer.showLabels : false;

  return `<div class="lstyle" id="lab-${k}">
    <label class="check"><input type="checkbox" id="labOn-${k}" data-act="labelsApply" data-layer="${k}"
      data-focus="labOn:${k}"${on ? " checked" : ""}> Show labels</label>
    <label class="lkind" for="labField-${k}">Label field</label>
    <select id="labField-${k}" data-act="labelsApply" data-layer="${k}" data-focus="labField:${k}">${fields.map(f =>
      `<option value="${wmEscape(f.name)}"${chosen === f.name ? " selected" : ""}>${wmEscape(f.alias || f.name)}</option>`).join("")}</select>
    <div class="row">
      <label class="lkind" for="labSize-${k}">Size (pt)</label>
      <input type="number" id="labSize-${k}" min="6" max="36" step="1" value="${label ? label.size : 10}" style="width:5em"
        data-act="labelsApply" data-layer="${k}" data-focus="labSize:${k}">
      <label class="lkind" for="labColour-${k}">Color</label>
      <input type="color" id="labColour-${k}" value="${wmHex(symbol.color, "#1f2933")}"
        data-act="labelsApply" data-layer="${k}" data-focus="labColour:${k}">
      <label class="check"><input type="checkbox" id="labHalo-${k}"${!raw || Number(symbol.haloSize) > 0 ? " checked" : ""}
        data-act="labelsApply" data-layer="${k}" data-focus="labHalo:${k}"> Halo</label>
    </div>
    <fieldset class="lrange"><legend class="lkind">Visible range</legend>
      <div class="row">
        <label class="lkind" for="labFrom-${k}">Zoomed out to</label>
        <select id="labFrom-${k}" data-act="labelsApply" data-layer="${k}" data-focus="labFrom:${k}">${
          wmScaleOptions((raw || {}).minScale, "out", (raw || {}).maxScale)}</select>
        <label class="lkind" for="labTo-${k}">Zoomed in to</label>
        <select id="labTo-${k}" data-act="labelsApply" data-layer="${k}" data-focus="labTo:${k}">${
          wmScaleOptions((raw || {}).maxScale, "in", (raw || {}).minScale)}</select>
      </div>
      <p class="lsnote" id="labScale-${k}">${wmEscape(wmScaleNote(layer))}</p>
    </fieldset>
    ${raw ? `<div class="row"><button class="tiny" data-act="labelsReset" data-layer="${k}" data-focus="labelsReset:${k}"
      data-focus-fallback="labOn:${k}">Remove labels</button></div>` : ""}
    <p class="lsnote" id="labSays-${k}">${wmEscape(run.labelSaid
      || (label ? `Labels: ${label.field}, ${label.size} pt.` : unread
        ? "This map labels the layer with an expression this viewer does not draw; a change here replaces it."
        : "Choose a field to label with."))} Labels that would overlap are hidden.</p>
  </div>`;
}

/** The Labels panel's scale range, the wider first whichever way round it was chosen; zero is no limit. */
function wmReadScales(k) {
  const from = Number(wm$(`labFrom-${k}`)?.value) || 0;
  const to = Number(wm$(`labTo-${k}`)?.value) || 0;
  // The options cannot cross; a range read from elsewhere that does is no range rather than labels never drawn.
  return from && to && to >= from ? { minScale: 0, maxScale: 0 } : { minScale: from, maxScale: to };
}

/**
 * Reads a layer's Labels panel into the Web Map — `showLabels` and `layerDefinition.drawingInfo.labelingInfo`, where
 * ArcGIS Pro and Field Maps read a map's labels. A layer with no style of its own in this map gets the service's
 * renderer beside the labels, so a client that takes `drawingInfo` whole does not lose its symbols.
 */
function wmApplyLabels(layer, reset = false) {
  const k = layer.id;
  const run = wmRuntime.get(layer);
  const drawing = ((layer.layerDefinition = layer.layerDefinition || {}).drawingInfo = layer.layerDefinition.drawingInfo || {});

  if (reset) {
    delete drawing.labelingInfo;
    delete layer.showLabels;
    if (!drawing.renderer && Object.keys(drawing).length === 0) delete layer.layerDefinition.drawingInfo;
  } else {
    const field = wm$(`labField-${k}`).value;
    if (!field) return;
    // A layer with no labels yet is shown unticked, and its first change labels it, as ticking does: the change takes
    // effect at once (ADR-117) without the box saying labels are drawn before they are.
    if (!drawing.labelingInfo) wm$(`labOn-${k}`).checked = true;
    const size = Math.max(6, Math.min(36, Number(wm$(`labSize-${k}`).value) || 10));
    const hex = wm$(`labColour-${k}`).value || "#1f2933";
    const rgb = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));
    const halo = wm$(`labHalo-${k}`).checked;
    // A halo is the opposite of the text, so pale text keeps its edge too.
    const pale = (0.299 * rgb[0] + 0.587 * rgb[1] + 0.114 * rgb[2]) > 160;

    if (!drawing.renderer && run && run.info && run.info.drawingInfo && run.info.drawingInfo.renderer) {
      drawing.renderer = run.info.drawingInfo.renderer;
    }

    drawing.labelingInfo = [{
      labelExpressionInfo: { expression: `$feature["${field.replace(/"/g, '\\"')}"]` },
      labelExpression: `[${field}]`,
      useCodedValues: true,
      labelPlacement: wmLabelPlacement(run && run.info && run.info.geometryType),
      symbol: {
        type: "esriTS",
        color: [...rgb, 255],
        haloColor: pale ? [31, 41, 51, 255] : [255, 255, 255, 255],
        haloSize: halo ? 1 : 0,
        font: { family: "Arial", size },
      },
      // ADR-131: the scales the labels show between — zoomed out no further than *from*, in no further than *to*.
      ...wmReadScales(k),
    }];
    layer.showLabels = wm$(`labOn-${k}`).checked;
  }

  const now = wmLabelOf(layer);
  const scale = v => `1:${v.toLocaleString()}`;
  const range = !now || (!now.minScale && !now.maxScale) ? ""
    : now.minScale && now.maxScale ? `, from ${scale(now.minScale)} to ${scale(now.maxScale)}`
    : now.minScale ? `, once zoomed in past ${scale(now.minScale)}`
    : `, until zoomed in past ${scale(now.maxScale)}`;
  const said = reset
    ? `No labels on ${layer.title}. Save the map to keep it.`
    : layer.showLabels
      ? `Labels: ${now ? `${now.field}, ${now.size} pt${range}` : "set"}. Save the map to keep them.`
      : `Labels for ${layer.title} are off. Turn on Show labels to see them.`;
  if (run) run.labelSaid = said;
  wmMarkDirty();
  wmRestyle(layer);
  wmDrawLayerList();
  wmSayIn("layersStatus", said);
}


// ---------------------------------------------------------------- pop-up formats (ADR-118)

const WM_NUMBER_TYPES = new Set(["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeBigInteger",
  "esriFieldTypeSingle", "esriFieldTypeDouble"]);

/** ArcGIS's date formats a pop-up names, with how each reads. */
const WM_DATE_FORMATS = [
  ["shortDate", "12/21/1997"],
  ["dayShortMonthYear", "21 Dec 1997"],
  ["longMonthDayYear", "December 21, 1997"],
  ["longDate", "Sunday, December 21, 1997"],
  ["shortDateShortTime", "12/21/1997 6:00 PM"],
  ["shortDateLE", "21/12/1997"],
  ["shortDateLEShortTime", "21/12/1997 6:00 PM"],
];

/** The Format cell of one field: decimal places and thousands for a number, a date format for a date. */
function wmFormatControl(field, format) {
  const n = wmEscape(field.name);
  if (WM_NUMBER_TYPES.has(field.type)) {
    const places = format && Number.isFinite(Number(format.places)) ? String(format.places) : "";
    return `<select data-pop-places="${n}" aria-label="Decimal places of ${n}">
        <option value=""${places === "" ? " selected" : ""}>Default places</option>
        ${[0, 1, 2, 3, 4].map(p => `<option value="${p}"${places === String(p) ? " selected" : ""}>${p} decimal places</option>`).join("")}
      </select>
      <label class="check"><input type="checkbox" data-pop-sep="${n}" aria-label="Thousands separator for ${n}"${
        format && format.digitSeparator ? " checked" : ""}> 1,000 separator</label>`;
  }
  if (field.type === "esriFieldTypeDate") {
    const chosen = (format && format.dateFormat) || "";
    return `<select data-pop-date="${n}" aria-label="Date format of ${n}">
        <option value=""${chosen ? "" : " selected"}>Default (12/21/1997 6:00 PM)</option>
        ${WM_DATE_FORMATS.map(([key, shown]) => `<option value="${key}"${chosen === key ? " selected" : ""}>${shown}</option>`).join("")}
      </select>`;
  }
  return "";
}

/** A field's format as ArcGIS writes it, from its Format cell, or null for none. */
function wmReadFormat(panel, name) {
  const places = panel.querySelector(`[data-pop-places="${CSS.escape(name)}"]`);
  if (places) {
    const separator = !!panel.querySelector(`[data-pop-sep="${CSS.escape(name)}"]`)?.checked;
    if (places.value === "" && !separator) return null;
    return { ...(places.value === "" ? {} : { places: Number(places.value) }), digitSeparator: separator };
  }
  const date = panel.querySelector(`[data-pop-date="${CSS.escape(name)}"]`);
  return date && date.value ? { dateFormat: date.value } : null;
}

/** A value in its format: a number with its places and separators, a date in the format named. */
function wmFormatValue(value, format, type) {
  if (type === "esriFieldTypeDate" && Number.isFinite(Number(value))) {
    const d = new Date(Number(value));
    const months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October",
      "November", "December"];
    const days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    const [day, month, year] = [d.getDate(), d.getMonth(), d.getFullYear()];
    const h12 = d.getHours() % 12 || 12;
    const time = `${h12}:${String(d.getMinutes()).padStart(2, "0")} ${d.getHours() < 12 ? "AM" : "PM"}`;
    const us = `${month + 1}/${day}/${year}`;
    const le = `${day}/${month + 1}/${year}`;
    return ({
      shortDate: us,
      dayShortMonthYear: `${day} ${months[month].slice(0, 3)} ${year}`,
      longMonthDayYear: `${months[month]} ${day}, ${year}`,
      longDate: `${days[d.getDay()]}, ${months[month]} ${day}, ${year}`,
      shortDateShortTime: `${us} ${time}`,
      shortDateLE: le,
      shortDateLEShortTime: `${le} ${time}`,
    })[(format && format.dateFormat) || "shortDateShortTime"] || `${us} ${time}`;
  }
  if (WM_NUMBER_TYPES.has(type) && format && Number.isFinite(Number(value))) {
    const places = Number.isFinite(Number(format.places)) ? Number(format.places) : undefined;
    return Number(value).toLocaleString("en-US", {
      minimumFractionDigits: places, maximumFractionDigits: places ?? 20, useGrouping: !!format.digitSeparator,
    });
  }
  return String(value);
}


// ---------------------------------------------------------------- the map's picture (ADR-119)

/**
 * The view as a 600 × 400 PNG, sent as the map's picture — composed the way OpenLayers' own export example does it,
 * after the map has finished drawing, the whole view fitted inside the frame rather than cropped. <b>Not sent when it
 * cannot be read</b> (a basemap from another origin taints the canvas) <b>or when it is one colour</b> — a picture of
 * nothing is worse than none. Answers what happened, for the save's status line.
 */
function wmSendThumbnail(id) {
  return new Promise(resolve => {
    // <b>At most three seconds' wait</b>: a layer that never finishes loading — one the map cannot read — means
    // `rendercomplete` never comes, and a save must not wait on its picture for ever. What is drawn by then is taken.
    let done = false;
    const take = () => { if (!done) { done = true; resolve(wmTakeThumbnail(id)); } };
    try {
      wmMap.once("rendercomplete", take);
      setTimeout(take, 3000);
      wmMap.renderSync();
    } catch {
      if (!done) { done = true; resolve("not taken"); }
    }
  });
}

/**
 * The map as one picture: every layer's canvas drawn in order onto one, as OpenLayers' own export example does — the
 * thumbnail's and the print's (ADR-133), so the two cannot disagree about what the map looks like. Null with no size.
 */
function wmComposeMap() {
  const size = wmMap.getSize();
  if (!size || !size[0] || !size[1]) return null;
  const whole = document.createElement("canvas");
  whole.width = size[0];
  whole.height = size[1];
  const context = whole.getContext("2d");
  const ground = getComputedStyle(wmMap.getViewport()).backgroundColor;
  context.fillStyle = ground && ground !== "rgba(0, 0, 0, 0)" ? ground : "#ffffff";
  context.fillRect(0, 0, whole.width, whole.height);

  for (const canvas of wmMap.getViewport().querySelectorAll(".ol-layer canvas, canvas.ol-layer")) {
    if (!(canvas.width > 0)) continue;
    const opacity = canvas.parentNode.style.opacity || canvas.style.opacity;
    context.globalAlpha = opacity === "" ? 1 : Number(opacity);
    const transform = canvas.style.transform;
    const matrix = transform
      ? transform.match(/^matrix\(([^(]*)\)$/)[1].split(",").map(Number)
      : [parseFloat(canvas.style.width) / canvas.width, 0, 0, parseFloat(canvas.style.height) / canvas.height, 0, 0];
    context.setTransform(...matrix);
    const background = canvas.parentNode.style.backgroundColor;
    if (background) {
      context.fillStyle = background;
      context.fillRect(0, 0, canvas.width, canvas.height);
    }
    context.drawImage(canvas, 0, 0);
  }

  context.globalAlpha = 1;
  context.setTransform(1, 0, 0, 1, 0, 0);
  return whole;
}

async function wmTakeThumbnail(id) {
  try {
    const whole = wmComposeMap();
    if (!whole) return "not taken";
    const context = whole.getContext("2d");

    const out = document.createElement("canvas");
    out.width = 600;
    out.height = 400;
    const frame = out.getContext("2d");
    frame.fillStyle = context.fillStyle;
    frame.fillRect(0, 0, 600, 400);
    const scale = Math.min(600 / whole.width, 400 / whole.height);
    const w = whole.width * scale;
    const h = whole.height * scale;
    frame.drawImage(whole, (600 - w) / 2, (400 - h) / 2, w, h);

    // One colour throughout is a picture of nothing.
    const pixels = frame.getImageData(0, 0, 600, 400).data;
    let varied = false;
    for (let i = 4; i < pixels.length && !varied; i += 4 * 37) {
      varied = pixels[i] !== pixels[0] || pixels[i + 1] !== pixels[1] || pixels[i + 2] !== pixels[2];
    }
    if (!varied) return "empty";

    const blob = await new Promise(done => out.toBlob(done, "image/png"));
    if (!blob) return "not taken";
    await wmFetch(`/content/webmaps/${encodeURIComponent(id)}/thumbnail`, {
      method: "PUT", headers: { "Content-Type": "image/png" }, body: blob,
    });
    return "taken";
  } catch {
    // A tainted canvas, or a refused upload: the picture stays as it was.
    return "not taken";
  }
}

// ADR-119: a view the reader moved is a change — the saved view and the picture come from it — but a view the page
// moved itself (opening, zooming to a layer) is not.
let wmMovedByHand = false;
for (const kind of ["pointerdown", "wheel", "keydown"]) {
  wmMap.getViewport().addEventListener(kind, () => { wmMovedByHand = true; }, { passive: true });
}
wmMap.on("moveend", () => {
  if (wmMovedByHand && wmState.doc) {
    wmMovedByHand = false;
    if (!wmState.dirty) wmMarkDirty();
  }
});


// ---------------------------------------------------------------- editing (ADR-134)

/** The features the open card shows, by `layerId:objectId`, so an edit works on what was read. */
const wmIdentified = new Map();

/** Where the card was asked about, so it can be asked again after a save or a cancel. */
let wmLastClick = null;

/** The form open in the card — which feature, whether it has been typed in, and where the card was scrolled. */
const wmEditing = { key: null, dirty: false, scroll: 0, saving: false };

function wmRemember(layer, feature) {
  const info = (wmRuntime.get(layer) || {}).info || {};
  const oid = (feature.attributes || {})[info.objectIdField || "objectid"];
  const key = `${layer.id}:${oid}`;
  wmIdentified.set(key, { layer, feature, oid });
  return key;
}

/**
 * A feature's title in the card: its display field's value, else its first text attribute that is not bookkeeping,
 * else "Feature <id>" — a pop-up titled "What is here" over one province named nothing (UX sweep m3).
 */
function wmFeatureTitle(held) {
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const attributes = held.feature.attributes || {};
  const shown = info.displayField && attributes[info.displayField];
  if (shown !== null && shown !== undefined && shown !== "") return String(wmCodedName(info, info.displayField, shown, attributes));
  const texts = new Set((info.fields || []).filter(f => f.type === "esriFieldTypeString").map(f => f.name));
  const first = Object.keys(attributes).find(k => texts.has(k) && !wmSystemField(k, info)
    && attributes[k] !== null && String(attributes[k]).trim() !== "");
  return first ? String(attributes[first]) : `Feature ${held.oid}`;
}

/** A feature as a person names it: its display field's value, or its id. */
function wmFeatureName(held) {
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const shown = info.displayField && (held.feature.attributes || {})[info.displayField];
  return shown !== null && shown !== undefined && shown !== ""
    ? String(wmCodedName(info, info.displayField, shown, held.feature.attributes)) : `feature ${held.oid}`;
}

/**
 * Whether the reader may try to change this layer's features — ADR-134: a signed-in reader, on a layer whose service
 * offers the operation. The server decides the rest (ownership, ADR-075 and ADR-115), and its refusal is shown as said.
 */
function wmEditable(layer, operation = "Update") {
  const info = (wmRuntime.get(layer) || {}).info || {};
  return !!(wmMe.authenticated && wmToken && String(info.capabilities || "").split(",").map(c => c.trim()).includes(operation));
}

/** The fields an attribute form offers: the layer's editable ones, not its bookkeeping or editor tracking. */
function wmEditFields(info) {
  const tracking = new Set(Object.values(info.editFieldsInfo || {}).filter(v => typeof v === "string").map(v => v.toLowerCase()));
  return (info.fields || []).filter(f => f.editable !== false && !wmSystemField(f.name, info)
    && !["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry", "esriFieldTypeBlob", "esriFieldTypeRaster"].includes(f.type)
    && !tracking.has(String(f.name).toLowerCase()));
}

/** A date's milliseconds as a `datetime-local` value to the second, in the reader's own time. */
function wmLocalInput(ms) {
  if (ms === null || ms === undefined || !Number.isFinite(Number(ms))) return "";
  const d = new Date(Number(ms));
  const pad = n => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

/**
 * A typed number, by the one rule every Studio screen reads numbers with (number-text.js, ADR-312 §5.6): "90,5" and
 * "90.5" are ninety and a half — the form's `<input type="number">` once read "90,5" as 905 (re-review N4) — and
 * "1,500" or "1.500" is refused with a sentence. `{value}` (NaN when it is not a number) or `{ambiguous}`.
 */
function wmParseNumber(raw, whole = false) {
  const read = ntParseNumber(raw, whole);
  if (read.ambiguous) return { ambiguous: read.ambiguous };
  return { value: "value" in read ? read.value : NaN };
}

/** The whole-number limits ArcGIS's integer types hold. */
const WM_INT_RANGE = { esriFieldTypeSmallInteger: [-32768, 32767], esriFieldTypeInteger: [-2147483648, 2147483647] };

/** One field's control, as its type and domain ask: a list for coded values, a number, a date, a line or a box of text. */
function wmFieldControl(field, value, cell = null) {
  const id = wmEscape(cell ? `cell-${field.name}-${cell.row}` : `edit-${field.name}`);
  const name = wmEscape(field.name);
  const common = `id="${id}" data-field="${name}"${cell
    ? ` data-cell="${cell.row}" aria-label="${wmEscape(cell.label)}"`
    : ` aria-describedby="${id}-says"`}${field.nullable === false ? " required aria-required=\"true\"" : ""}`;
  const domain = field.domain || {};
  if (domain.type === "codedValue") {
    return `<select ${common}>
      ${field.nullable === false ? "" : `<option value=""${value === null || value === undefined ? " selected" : ""}>—</option>`}
      ${(domain.codedValues || []).map(c => `<option value="${wmEscape(String(c.code))}"${String(c.code) === String(value) ? " selected" : ""}>${
        wmEscape(c.name)}</option>`).join("")}</select>`;
  }
  if (WM_NUMBER_TYPES.has(field.type)) {
    const whole = /Integer/.test(field.type);
    const range = domain.type === "range" && Array.isArray(domain.range) ? ` min="${domain.range[0]}" max="${domain.range[1]}"` : "";
    // A number is typed as text, in a cell and in the form: arrows move between rows and the wheel scrolls (design
    // review), and a decimal comma reaches wmParseNumber instead of being dropped by the browser (N4).
    return `<input type="text" inputmode="${whole ? "numeric" : "decimal"}" ${common}${range}
        value="${value === null || value === undefined ? "" : wmEscape(String(value))}">`;
  }
  if (field.type === "esriFieldTypeDate") {
    return `<input type="datetime-local" step="1" ${common} value="${wmEscape(wmLocalInput(value))}">`;
  }
  const text = value === null || value === undefined ? "" : String(value);
  // A long value, or a field with no limit, gets a box rather than a line.
  return !cell && (field.length > 255 || text.length > 80)
    ? `<textarea ${common} rows="3"${field.length ? ` maxlength="${field.length}"` : ""}>${wmEscape(text)}</textarea>`
    : `<input type="text" ${common}${field.length ? ` maxlength="${field.length}"` : ""} value="${wmEscape(text)}">`;
}

/** Turns the card into one feature's attribute form. */
function wmOpenEdit(key) {
  const held = wmIdentified.get(key);
  if (!held) return;
  // ADR-313: a layer whose map holds a form is edited through it (webmap-form.js); otherwise, as before.
  if (typeof wmfOpenEdit === "function" && wmfOpenEdit(key)) return;
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const fields = wmEditFields(info);
  const card = wm$("identify");
  wmEditing.key = key;
  wmEditing.dirty = false;
  wmEditing.scroll = card.scrollTop;
  const required = fields.some(f => f.nullable === false);
  card.innerHTML = `<div class="top"><b>${held.isNew ? "New feature" : `Edit ${wmEscape(wmFeatureName(held))}`} <span class="lkind">${
      wmEscape(held.layer.title)}</span></b>
      <button class="tiny" data-close aria-label="Close">&times;</button></div>
    <form class="editform" data-editing="${wmEscape(key)}" novalidate>
      ${held.isNew ? `<p class="hint">${wmEscape(wmShapeSaid(held.geometry))}</p>` : ""}
      ${required ? `<p class="hint">* required</p>` : ""}
      ${fields.length ? fields.map(f => `<div class="editfield">
        <label class="field" for="${wmEscape(`edit-${f.name}`)}">${wmEscape(f.alias || f.name)}${
          f.nullable === false ? " <span aria-hidden=\"true\">*</span>" : ""}</label>
        ${wmFieldControl(f, (held.feature.attributes || {})[f.name])}
        <p class="fieldsays" id="${wmEscape(`edit-${f.name}-says`)}"></p></div>`).join("")
        : `<p class="hint">This layer has no attribute that can be changed.</p>`}
      <p class="said cvwarn" id="editCv" aria-live="polite" hidden></p>
      <p class="said" id="editSays" role="status" aria-live="polite" tabindex="-1"></p>
      <div class="row editacts">
        ${fields.length || held.isNew ? `<button type="submit" class="primary">${held.isNew ? "Create" : "Save"}</button>` : ""}
        <button type="button" data-edit-cancel>Cancel</button>
      </div>
    </form>`;
  card.hidden = false;
  card.scrollTop = 0;
  card.querySelector("[data-field]")?.focus();
  // ADR-312: a combination the layer's contingent values do not allow is said as it is typed (contingent-editor.js).
  if (typeof cveCheckForm === "function") cveCheckForm(card.querySelector("form.editform"));
}

/**
 * One control's value, typed as its field is, against what the feature held: `same` when it has not changed (a date
 * compared at the control's own precision, so a date not touched is not rewritten), or the problem to say.
 */
function wmReadControl(control, field, was) {
  const label = field.alias || field.name;
  const raw = control.value;
  if (raw === "") return field.nullable === false ? { problem: `${label} is required.` } : { value: null, same: was === null };
  if (field.type === "esriFieldTypeDate") {
    if (raw === wmLocalInput(was)) return { same: true };
    const value = new Date(raw).getTime();
    return Number.isFinite(value) ? { value } : { problem: `${label} is not a date.` };
  }
  if (WM_NUMBER_TYPES.has(field.type) || ((field.domain || {}).type === "codedValue"
    && typeof ((field.domain.codedValues || [])[0] || {}).code === "number")) {
    const parsed = wmParseNumber(raw, /Integer/.test(field.type));
    if (parsed.ambiguous) return { problem: `${label} — ${parsed.ambiguous}` };
    const value = parsed.value;
    const limits = WM_INT_RANGE[field.type];
    if (!Number.isFinite(value)) return { problem: `${label} takes a number, such as 10 or 10,5.` };
    if (/Integer/.test(field.type) && !Number.isInteger(value)) return { problem: `${label} takes a whole number.` };
    if (limits && (value < limits[0] || value > limits[1])) {
      return { problem: `${label} takes a whole number from ${limits[0].toLocaleString()} to ${limits[1].toLocaleString()}.` };
    }
    const min = control.getAttribute("min");
    const max = control.getAttribute("max");
    if (min !== null && min !== "" && value < Number(min)) return { problem: `${label} is at least ${min}.` };
    if (max !== null && max !== "" && value > Number(max)) return { problem: `${label} is at most ${max}.` };
    return { value, same: value === was };
  }
  return { value: raw, same: raw === (was === null ? null : String(was)) };
}

/** Reads the form's changed values, typed as their fields are; a problem is said under its field. */
function wmReadEdit(form, held) {
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const before = held.feature.attributes || {};
  const changed = {};
  let first = null;
  for (const control of form.querySelectorAll("[data-field]")) {
    const field = (info.fields || []).find(f => f.name === control.dataset.field);
    if (!field) continue;
    const read = wmReadControl(control, field, before[field.name] === undefined ? null : before[field.name]);
    control.setAttribute("aria-invalid", read.problem ? "true" : "false");
    wm$(`${control.id}-says`).textContent = read.problem || "";
    if (read.problem && !first) first = control;
    if (!read.problem && !read.same) changed[field.name] = read.value;
  }
  return { changed, first };
}

/** Sends one feature's changed attributes through the layer's applyEdits, and says what the server said. */
async function wmSaveEdit(form) {
  const key = form.dataset.editing;
  const held = wmIdentified.get(key);
  if (!held || wmEditing.saving) return;
  const says = wm$("editSays");
  const { changed, first } = wmReadEdit(form, held);
  if (first) {
    says.textContent = "Not saved: correct the field marked below it.";
    first.focus();
    return;
  }
  if (!Object.keys(changed).length && !held.isNew) {
    says.textContent = "Nothing has changed.";
    return;
  }
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  wmEditing.saving = true;
  says.textContent = "Saving…";
  // ADR-312: said again with the save, which goes ahead — the server does not refuse it, and neither does this form.
  const warned = typeof cveWarnFor === "function"
    ? await cveWarnFor(held.layer, { ...(held.feature.attributes || {}), ...(held.preset || {}), ...changed },
      held.isNew ? null : (held.feature.attributes || {}), true).catch(() => "")
    : "";
  try {
    const edit = held.isNew
      ? { adds: JSON.stringify([{ geometry: held.geometry, attributes: { ...(held.preset || {}), ...changed } }]) }
      : { updates: JSON.stringify([{ attributes: { [info.objectIdField || "objectid"]: held.oid, ...changed } }]) };
    const answer = await wmFetch(`${held.layer.url}/applyEdits`, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ ...edit, rollbackOnFailure: "true", f: "json" }),
    });
    const result = ((answer || {})[held.isNew ? "addResults" : "updateResults"] || [])[0];
    if (result && result.success === false) {
      says.textContent = `Not saved: ${((result.error || {}).description) || "the server refused the change."}`;
      says.focus();
      return;
    }
    const name = held.isNew ? `A new feature in ${held.layer.title}` : wmFeatureName(held);
    if (!held.isNew) wmTableTakeSaved(held.layer, held.oid, changed, name);
    const focusKey = held.isNew && result && result.objectId !== undefined ? `${held.layer.id}:${result.objectId}` : key;
    wmEditing.key = null;
    wmEditing.dirty = false;
    wmSketch.getSource().clear();
    wmRefreshLayer(held.layer);
    if (wmLastClick) await wmIdentify(wmLastClick);
    // After the card is asked again, so its own "… here" does not speak over it.
    const shownNow = !!document.querySelector(`#identify [data-edit="${CSS.escape(focusKey)}"]`);
    wmSay((held.isNew
      ? (shownNow ? `${name} created.` : `${name} created, but the layer's filter or the time window hides it here.`)
      : `${name} saved.`) + (warned ? ` ${warned}` : ""));
    (document.querySelector(`#identify [data-edit="${CSS.escape(focusKey)}"]`) || wm$("identify").querySelector("button"))?.focus();
  } catch (e) {
    says.textContent = `Not saved: ${e.message || e}`;
    says.focus();
  } finally {
    wmEditing.saving = false;
  }
}

/** Leaves the form for the card it came from, where it was scrolled, on the feature's Edit. */
async function wmCancelEdit() {
  const key = wmEditing.key;
  if (key && (wmIdentified.get(key) || {}).isNew) {
    wmEditing.key = null;
    wmEditing.dirty = false;
    wmSketch.getSource().clear();
    wm$("identify").hidden = true;
    wmSay("Nothing was added.");
    const layer = wmIdentified.get(key).layer;
    document.querySelector(`[data-act="addFeature"][data-layer="${CSS.escape(layer.id)}"]`)?.focus();
    return;
  }
  const scroll = wmEditing.scroll;
  wmEditing.key = null;
  wmEditing.dirty = false;
  if (wmLastClick) await wmIdentify(wmLastClick);
  wm$("identify").scrollTop = scroll;
  if (key) document.querySelector(`#identify [data-edit="${CSS.escape(key)}"]`)?.focus();
}

/** Whether a form typed in may be left: asked, rather than dropped without a word (design review 2026-10-01). */
function wmMayLeaveEdit() {
  return !wmEditing.key || !wmEditing.dirty || confirm("Discard your changes to this feature?");
}

/** Deletes one feature through its layer's applyEdits, once the reader has said yes. */
async function wmDeleteFeature(key) {
  const held = wmIdentified.get(key);
  if (!held) return;
  const name = wmFeatureName(held);
  if (!confirm(`Delete ${name} from ${held.layer.title}? This cannot be undone.`)) return;
  try {
    const answer = await wmFetch(`${held.layer.url}/applyEdits`, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ deletes: String(held.oid), rollbackOnFailure: "true", f: "json" }),
    });
    const result = ((answer || {}).deleteResults || [])[0];
    if (result && result.success === false) {
      wmSay(`${name} was not deleted: ${((result.error || {}).description) || "the server refused."}`, true);
      return;
    }
    wmRefreshLayer(held.layer);
    if (wmLastClick) await wmIdentify(wmLastClick);
    wmSay(`${name} deleted.`);
    (wm$("identify").hidden ? wm$("map") : wm$("identify").querySelector("button"))?.focus();
  } catch (e) {
    wmSay(`${name} was not deleted: ${e.message || e}`, true);
  }
}

// ---- adding a feature: draw its shape, then its attributes in the card's form

/** The layer a feature is being added to, and the drawing in progress. */
const wmAdding = { layer: null, draw: null };

/** What is drawn for a new feature until it is saved or given up. */
const wmSketch = new ol.layer.Vector({
  source: new ol.source.Vector(),
  zIndex: 1000,
  style: new ol.style.Style({
    fill: new ol.style.Fill({ color: "rgba(21, 101, 216, .2)" }),
    stroke: new ol.style.Stroke({ color: "#1565d8", width: 2, lineDash: [6, 4] }),
    image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color: "#1565d8" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }),
  }),
});
wmMap.addLayer(wmSketch);

/** The shape OpenLayers draws for a layer's geometry type. */
function wmDrawType(layer) {
  const type = String(((wmRuntime.get(layer) || {}).info || {}).geometryType || "");
  return /Polygon/.test(type) ? "Polygon" : /Polyline/.test(type) ? "LineString" : /Multipoint/.test(type) ? "MultiPoint" : "Point";
}

function wmStopAdding() {
  if (wmAdding.draw) wmMap.removeInteraction(wmAdding.draw);
  wmAdding.draw = null;
  wmAdding.layer = null;
  wm$("sketchBar").hidden = true;
  wm$("mapWrap").classList.remove("sketching");
}

/** What a drawn shape is, in words, for the new feature's form. */
function wmShapeSaid(esri) {
  if (!esri) return "";
  if (Number.isFinite(esri.x)) {
    const [lon, lat] = ol.proj.toLonLat([esri.x, esri.y]);
    return `A point at ${lat.toFixed(5)}, ${lon.toFixed(5)}.`;
  }
  if (esri.paths) return `A line of ${esri.paths[0].length} points.`;
  if (esri.rings) return `An area of ${Math.max(0, esri.rings[0].length - 1)} corners.`;
  if (esri.points) return `${esri.points.length} points.`;
  return "";
}

/** Places a point, or a vertex of a line or area, at the map's centre — how a keyboard or touch reader draws. */
function wmPlaceAtCentre() {
  const draw = wmAdding.draw;
  if (!draw) return;
  const centre = wmMap.getView().getCenter();
  if (wmDrawType(wmAdding.layer) === "Point") {
    const feature = new ol.Feature(new ol.geom.Point(centre));
    wmSketch.getSource().addFeature(feature);
    draw.dispatchEvent({ type: "drawend", feature });
    return;
  }
  draw.appendCoordinates([centre]);
}

/** Counts the sketch's points as it is drawn, says each, and lets Finish go only once the shape can be one. */
function wmSketchCount(type, geometry) {
  const coordinates = type === "Polygon" ? (geometry.getCoordinates()[0] || []) : geometry.getCoordinates();
  // OpenLayers keeps the moving pointer as the sketch's last point; placed points are the ones before it.
  const placed = Math.max(0, coordinates.length - (type === "Polygon" ? 2 : 1));
  const least = type === "Polygon" ? 3 : 2;
  wm$("sketchFinish").disabled = placed < least;
  if (placed !== wmAdding.placed) {
    wmSay(placed > (wmAdding.placed || 0) ? `Point ${placed} placed.` : `Point removed; ${placed} left.`);
    wmAdding.placed = placed;
  }
}

/** Starts drawing a new feature for a layer; the form opens when the shape is finished. */
function wmStartAdding(layer) {
  if (!wmMayLeaveEdit()) return;
  wmStopAdding();
  wmStopMeasuring();
  wmEditing.key = null;
  wm$("identify").hidden = true;
  wmSketch.getSource().clear();
  const type = wmDrawType(layer);
  const draw = new ol.interaction.Draw({ source: wmSketch.getSource(), type, style: wmSketch.getStyle() });
  wmAdding.layer = layer;
  wmAdding.draw = draw;
  wmMap.addInteraction(draw);
  // The sketch bar: placing at the centre, undoing and finishing without a mouse (design review 2026-10-01).
  const bar = wm$("sketchBar");
  bar.hidden = false;
  wm$("sketchSays").textContent = type === "Point"
    ? `New feature of ${layer.title}: click the map, or place it at the center.`
    : `New feature of ${layer.title}: click the map for each point, or place them at the center; Finish when done.`;
  wm$("sketchUndo").hidden = type === "Point";
  wm$("sketchFinish").hidden = type === "Point";
  wm$("sketchFinish").disabled = true;
  wmAdding.placed = 0;
  wm$("mapWrap").classList.add("sketching");
  draw.on("drawstart", event => {
    const geometry = event.feature.getGeometry();
    geometry.on("change", () => wmSketchCount(type, geometry));
  });
  wm$("sketchPlace").focus();
  wmSay(wm$("sketchSays").textContent);
  draw.on("drawend", event => {
    const geometry = event.feature.getGeometry();
    const esri = WM_ESRI.writeGeometryObject(geometry, { featureProjection: WM_MERCATOR, dataProjection: WM_MERCATOR });
    esri.spatialReference = { wkid: 102100, latestWkid: 3857 };
    const at = geometry.getType() === "Polygon" ? geometry.getInteriorPoint().getCoordinates().slice(0, 2)
      : geometry.getType() === "LineString" ? geometry.getCoordinateAt(0.5)
      : ol.extent.getCenter(geometry.getExtent());
    // The interaction is done with; removed after this event so it does not take the next click.
    setTimeout(() => { wmStopAdding(); wmDrawLayerList(); }, 0);
    wmLastClick = at;
    const key = `${layer.id}:new`;
    // On a layer with time, the new feature starts at the end of the time window, so the slider does not hide it the
    // moment it is created (design review 2026-10-01); the reader may change it.
    const timeField = (((wmRuntime.get(layer) || {}).info || {}).timeInfo || {}).startTimeField;
    const attributes = timeField ? { [timeField]: wmTime.span ? Math.round(wmTimeAt(wmTime.end)) : Date.now() } : {};
    wmIdentified.set(key, { layer, feature: { attributes }, oid: null, isNew: true, geometry: esri, preset: { ...attributes } });
    wmOpenEdit(key);
    wmSay(`Shape drawn. Fill in the new feature of ${layer.title}, then choose Create in the card.`);
  });
}

wm$("sketchBar").addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("button") : null;
  if (!t || !wmAdding.draw) return;
  if (t.id === "sketchPlace") wmPlaceAtCentre();
  else if (t.id === "sketchUndo") wmAdding.draw.removeLastPoint();
  else if (t.id === "sketchFinish") wmAdding.draw.finishDrawing();
  else if (t.id === "sketchCancel") {
    const layer = wmAdding.layer;
    wmStopAdding();
    wmSketch.getSource().clear();
    wmDrawLayerList();
    wmSay("Adding stopped; nothing was added.");
    if (layer) document.querySelector(`[data-act="addFeature"][data-layer="${CSS.escape(layer.id)}"]`)?.focus();
  }
});

/** Draws a layer again from the server, and the open table with it. */
function wmRefreshLayer(layer, mapOnly = false) {
  const run = wmRuntime.get(layer) || {};
  const source = run.ol && run.ol.getSource && run.ol.getSource();
  if (source && source.refresh) source.refresh();
  if (mapOnly || wmTable.layer !== layer) return;
  // Unsaved cells are not read over; the table says the card saved (design review 2026-10-01).
  if (wmTableChanges().length) {
    if (!wmTable.keepSaid) wmSayIn("tableStatus", "Saved from the card; the table still has unsaved changes.");
    return;
  }
  wmLoadTable();
}

wm$("identify").addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("button") : null;
  if (!t) return;
  if (t.dataset.edit !== undefined) { wmOpenEdit(t.dataset.edit); return; }
  if (t.dataset.delete !== undefined) { wmDeleteFeature(t.dataset.delete); return; }
  if (t.dataset.editCancel !== undefined && wmMayLeaveEdit()) wmCancelEdit();
});
/**
 * A field's own problem — text that is not a number, "1,500" — is said under it as it is typed and cleared as soon as
 * what is typed is right again, rather than only when Save is pressed (ADR-312 third review R4; the forms reviewer's
 * fourth render, item 4).
 */
function wmCheckField(control, settle) {
  const form = control.closest("form.editform");
  const held = form && wmIdentified.get(form.dataset.editing);
  const says = control.id && document.getElementById(`${control.id}-says`);
  if (!held || !says || control.dataset.cell !== undefined) return;
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const field = (info.fields || []).find(f => f.name === control.dataset.field);
  if (!field) return;
  const was = (held.feature.attributes || {})[field.name];
  const read = wmReadControl(control, field, was === undefined ? null : was);
  // A required field left empty is the save's to say, not the keyboard's. While typing only an ambiguous number is said
  // ("1,500"), since "a" or a lone "-" is a number not yet finished; anything else wrong is said when the field is left
  // (fourth render, m2). A problem is cleared as soon as it is gone, either way.
  const problem = read.problem && control.value.trim() !== "" ? read.problem : "";
  if (problem && (settle || ntAmbiguous(control.value))) {
    control.setAttribute("aria-invalid", "true");
    if (says.textContent !== problem) says.textContent = problem;
  } else if (!problem && control.getAttribute("aria-invalid") === "true") {
    control.setAttribute("aria-invalid", "false");
    says.textContent = "";
  }
  wmClearNotSaved(form);
}

/**
 * Takes "Not saved: correct the field marked below it." away once no field of the form is marked any more, in the
 * plain card and the form's card alike (the forms reviewer's fourth render, item 4: it stayed after the field was right).
 */
function wmClearNotSaved(form) {
  const says = form && form.querySelector("#editSays");
  if (says && /^Not saved: correct the field/.test(says.textContent) && !form.querySelector('[aria-invalid="true"]')) {
    says.textContent = "";
  }
}
wm$("identify").addEventListener("change", event => {
  if (event.target instanceof Element && event.target.matches("form.editform [data-field]")) wmCheckField(event.target, true);
});

wm$("identify").addEventListener("input", event => {
  if (event.target instanceof Element && event.target.matches("form.editform [data-field]")) wmCheckField(event.target, false);
  if (event.target instanceof Element && event.target.closest("form.editform")) wmEditing.dirty = true;
});
wm$("identify").addEventListener("submit", event => {
  const form = event.target instanceof HTMLFormElement ? event.target : null;
  if (!form || !form.dataset.editing) return;
  event.preventDefault();
  wmSaveEdit(form);
});


// ---------------------------------------------------------------- raster functions on an imagery layer (ADR-136)

/** Whether an image service may be shown through a raster function: one it declares, on one band of measurements. */
function wmFunctionsOffered(info) {
  return wmFunctionOptions(info).length > 0;
}

/**
 * The functions a layer may be shown through: the surface three on one band of measurements (ADR-136), the band
 * functions on an image of several (ADR-151, ADR-158) — band combination from three bands, NDVI from four.
 */
function wmFunctionOptions(info) {
  if (!info || !info.allowRasterFunction) return [];
  const names = new Set((info.rasterFunctionInfos || []).map(f => f.name));
  const bands = info.bandCount || 1;
  const options = [];
  if (bands < 3 && info.pixelType !== "U8" && names.has("Slope")) {
    options.push(["Hillshade", "Hillshade"], ["Slope", "Slope (degrees)"], ["Aspect", "Aspect (direction)"]);
  }
  if (bands >= 3 && names.has("ExtractBand")) options.push(["ExtractBand", "Band combination"]);
  if (bands >= 4 && names.has("NDVI")) options.push(["NDVI", "NDVI"]);
  if (bands >= 2 && names.has("BandArithmetic")) options.push(["BandArithmetic", "Band arithmetic"]);
  return options;
}

/** A band function's arguments as first chosen: false colour, NDVI from red and near infrared, its expression. */
function wmRuleDefaults(fn, bands) {
  if (fn === "ExtractBand") return { BandIDs: bands >= 4 ? [3, 2, 1] : [0, 1, 2] };
  if (fn === "NDVI") return { VisibleBandID: bands >= 4 ? 2 : 0, InfraredBandID: bands >= 4 ? 3 : 1, Scientific: true };
  if (fn === "BandArithmetic") return { Method: 0, BandIndexes: bands >= 4 ? "(B4 - B3) / (B4 + B3)" : "(B2 - B1) / (B2 + B1)" };
  return null;
}

/**
 * A band function's arguments applied — after the service has read them, so an expression it cannot read is said
 * beside the input, with the draft kept, rather than drawn as a broken picture (ux review, ADR-158).
 */
async function wmApplyRuleArgs(layer, args) {
  const run = wmRuntime.get(layer);
  const rule = { ...layer.renderingRule, rasterFunctionArguments: args };
  try {
    await wmFetch(`${layer.url}/exportImage?` + wmParams({ f: "json", size: "1,1", renderingRule: JSON.stringify(rule) }));
  } catch (e) {
    if (run) {
      run.ruleError = `Not applied: ${e.message}`;
      run.ruleDraft = args.BandIndexes;
    }
    wmDrawLayerList();
    wmSayIn("layersStatus", `The expression on ${layer.title} was not applied.`, true);
    return;
  }
  const hadError = run && run.ruleError;
  if (run) { run.ruleError = null; run.ruleDraft = undefined; }
  layer.renderingRule = rule;
  const source = run && run.ol && run.ol.getSource && run.ol.getSource();
  if (source && source.updateParams) source.updateParams({ RENDERINGRULE: JSON.stringify(rule) });
  wmMarkDirty();
  if (hadError) wmDrawLayerList();
  wmSayIn("layersStatus", rule.rasterFunction === "BandArithmetic"
    ? `${layer.title} is drawn as ${args.BandIndexes}.`
    : `${layer.title} is drawn again with the bands chosen.`);
}

/** A band function's controls under the layer's Shown as, each sending its change as `ruleArg`. */
function wmRuleArgsMarkup(layer, key, info) {
  const rule = layer.renderingRule || {};
  const args = rule.rasterFunctionArguments || {};
  const bands = info.bandCount || 1;
  const run = wmRuntime.get(layer) || {};
  const title = wmEscape(layer.title || "");
  const pick = (name, label, selected) => `<label class="lkind">${label}<select data-act="ruleArg" data-arg="${name}" data-layer="${wmEscape(key)}"
      data-focus="ruleArg:${name}:${wmEscape(key)}" aria-label="${label} of ${title}">${Array.from({ length: bands }, (_, i) =>
        `<option value="${i}"${i === selected ? " selected" : ""}>Band ${i + 1}</option>`).join("")}</select></label>`;
  if (rule.rasterFunction === "ExtractBand") {
    const ids = args.BandIDs || [0, 1, 2];
    return `<div class="ruleargs">${pick("R", "Red", ids[0])}${pick("G", "Green", ids[1])}${pick("B", "Blue", ids[2])}</div>`;
  }
  if (rule.rasterFunction === "NDVI") {
    return `<div class="ruleargs">${pick("VisibleBandID", "Red band", args.VisibleBandID ?? 0)}${pick("InfraredBandID", "Infrared band", args.InfraredBandID ?? 1)}</div>`;
  }
  if (rule.rasterFunction === "BandArithmetic") {
    const error = run.ruleError;
    return `<div class="ruleargs"><label class="lkind">Expression <input type="text" data-act="ruleArg" data-arg="BandIndexes"
      data-layer="${wmEscape(key)}" data-focus="ruleArg:BandIndexes:${wmEscape(key)}" spellcheck="false" aria-label="Expression of ${title}"
      value="${wmEscape(run.ruleDraft ?? args.BandIndexes ?? "")}"${error ? ` aria-invalid="true"` : ""}
      aria-describedby="ruleArgHint-${wmEscape(key)}${error ? ` ruleArgError-${wmEscape(key)}` : ""}"></label>
      <span class="lkind" id="ruleArgHint-${wmEscape(key)}">Use B1–B${bands} with + − * / and ( ). Example: (B${Math.min(4, bands)} − B${Math.min(3, bands - 1) || 1}) / (B${Math.min(4, bands)} + B${Math.min(3, bands - 1) || 1})</span>
      ${error ? `<span class="lkind bad" id="ruleArgError-${wmEscape(key)}">${wmEscape(error)}</span>` : ""}</div>`;
  }
  return "";
}

/** A function's name as the viewer says it. */
function wmFunctionLabel(name) {
  return ({ Hillshade: "Hillshade", Slope: "Slope", Aspect: "Aspect", None: "Value", ExtractBand: "Band combination",
    BandArithmetic: "Band arithmetic", NDVI: "NDVI" })[name] || name;
}

/** What a layer is drawn through now: its own rule, else the service's default, else none. */
function wmShownFunction(layer, info) {
  const asked = (layer.renderingRule || {}).rasterFunction;
  return asked ? (asked === "None" ? null : asked) : (info && info.defaultRasterFunction) || null;
}

/** A function's key under the layer's row: its colours and their ends. */
function wmFunctionKey(fn) {
  if (!fn) return "";
  const key = {
    Hillshade: ["linear-gradient(to right, #000, #fff)", ["Shadow", "Lit"]],
    Slope: ["linear-gradient(to right, #38a800, #a8d400, #ffff00, #ff8000, #ff0000)", ["0°", "15°", "30°", "45°+"]],
    Aspect: ["linear-gradient(to right, #ff0000, #ffa600, #ffff00, #00ff00, #00ffff, #00a6ff, #0000ff, #ff00ff, #ff0000)", ["N", "E", "S", "W", "N"]],
    // ADR-151: a service shown through NDVI by its owner, as Studio stores it, −1 to 1.
    NDVI: ["linear-gradient(to right, #8c510a 0%, #d8b365 45%, #f6e8c3 55%, #a6d96a 70%, #1a9641 85%, #00441b 100%)", ["−1", "0", "1"]],
  }[fn];
  return key ? `<div class="rulekey" aria-hidden="true"><div class="rulebar" style="background:${key[0]}"></div>
    <div class="ruleticks">${key[1].map(t => `<span>${t}</span>`).join("")}</div></div>` : "";
}

/** A function's value as a reader reads it: degrees for slope, a compass word beside an aspect. */
function wmFunctionValue(fn, text) {
  const n = Number(text);
  if (!Number.isFinite(n)) return text === "NoData" ? "none here" : text;
  if (fn === "Slope") return `${n.toLocaleString(undefined, { maximumFractionDigits: 1 })}°`;
  if (fn === "Aspect") {
    const words = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
    return `${Math.round(n)}° (${words[Math.round(n / 45) % 8]})`;
  }
  if (fn === "Hillshade") return `${Math.round(n)} of 255`;
  if (fn === "NDVI") return n.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  return n.toLocaleString(undefined, { maximumSignificantDigits: 7 });
}


// ---------------------------------------------------------------- the attribute table (ADR-130)

/** The table under the map: which layer, which page, and whether it follows the map's extent. */
const wmTable = { layer: null, page: 0, total: 0, byExtent: true, turn: 0, rows: [], chosen: -1, selfMove: false, editing: false };
const WM_TABLE_PAGE = 50;

/**
 * Opens a layer's attribute table under the map — ADR-130, as ArcGIS Map Viewer's *Show table*: its features in the
 * map's filter, by default only those in view and following the map as it moves, fifty to a page; a row takes the
 * map to its feature.
 */
function wmOpenTable(layer) {
  wmTable.layer = layer;
  wmTable.page = 0;
  wmTable.chosen = -1;
  wmTable.editing = false;
  // On a phone the sheet would cover all but the table's first row.
  if (WM_PHONE.matches) wmOpenSheet(false);
  wm$("tablePanel").hidden = false;
  wm$("mapWrap").classList.add("withtable");
  wmMap.updateSize();
  wmLoadTable();
  // The heading first, so a screen reader hears whose table this is and how many rows it has.
  wm$("tableTitle").focus();
}

function wmCloseTable() {
  const layer = wmTable.layer;
  wmTable.layer = null;
  wm$("tablePanel").hidden = true;
  wm$("mapWrap").classList.remove("withtable");
  wmMap.updateSize();
  wmHighlight.getSource().clear();
  if (layer) document.querySelector(`[data-act="table"][data-layer="${CSS.escape(layer.id)}"]`)?.focus();
}

async function wmLoadTable() {
  const layer = wmTable.layer;
  if (!layer) return;
  const turn = ++wmTable.turn;
  const info = (wmRuntime.get(layer) || {}).info || {};
  const oid = info.objectIdField || "objectid";
  const box = wmQueryBox(wmMap.getView().calculateExtent(wmMap.getSize()));
  const where = { where: wmWhere(layer), ...wmTimeParam(layer) };
  const spatial = wmTable.byExtent
    ? { geometry: box.join(","), geometryType: "esriGeometryEnvelope", inSR: 3857, spatialRel: "esriSpatialRelIntersects" }
    : {};

  wm$("tableTitle").textContent = layer.title || "Layer";
  wmSayIn("tableStatus", "Reading…");

  try {
    const [counted, page] = await Promise.all([
      wmFetch(`${layer.url}/query?` + wmParams({ ...where, ...spatial, returnCountOnly: true, f: "json" })),
      wmFetch(`${layer.url}/query?` + wmParams({
        ...where, ...spatial, outFields: "*", returnGeometry: true, outSR: 3857, orderByFields: oid,
        resultOffset: wmTable.page * WM_TABLE_PAGE, resultRecordCount: WM_TABLE_PAGE, f: "json",
      })),
    ]);
    if (turn !== wmTable.turn || wmTable.layer !== layer) return;

    wmTable.total = Number(counted && counted.count) || 0;
    wmTable.rows = (page && page.features) || [];
    // The pop-up's choice of fields, when the map has made one — ArcGIS's table hides what the pop-up hides.
    const hidden = new Set(((layer.popupInfo && layer.popupInfo.fieldInfos) || [])
      .filter(f => f.visible === false).map(f => String(f.fieldName).toLowerCase()));
    const fields = (info.fields || []).filter(f => f.type !== "esriFieldTypeGeometry" && !wmSystemField(f.name, info)
      && !hidden.has(String(f.name).toLowerCase()));
    const shownFields = fields.length ? fields
      : Object.keys((wmTable.rows[0] || {}).attributes || {}).map(name => ({ name, alias: name }));

    // ADR-134 condition 3: in edit mode a cell of an editable field is its control, as the card's form makes it.
    const editable = new Set(wmTable.editing ? wmEditFields(info).map(f => f.name) : []);
    // D-478: per row, the fields the layer's form calculates or keeps read-only are its values, not controls.
    const formLocked = wmTable.editing && typeof wmtfLocked === "function" ? wmtfLocked(layer, info, wmTable.rows) : null;
    const named = feature => {
      const shown = info.displayField && (feature.attributes || {})[info.displayField];
      return shown !== null && shown !== undefined && shown !== ""
        ? String(wmCodedName(info, info.displayField, shown, feature.attributes)) : `feature ${(feature.attributes || {})[oid]}`;
    };
    wmTable.keepSaid = false;
    // M7: a column the form sets in every row says so in its header, and a table with nothing left to edit says it.
    const columnTag = name => (formLocked && editable.has(name) ? GraticulaTableForm.tfColumnTag(formLocked, name) : "");
    const allLocked = !!formLocked && wmTable.rows.length > 0 && editable.size > 0
      && shownFields.filter(f => editable.has(f.name)).every(f => columnTag(f.name));
    wm$("tableGrid").innerHTML = `<thead><tr>${shownFields.map(f =>
      `<th scope="col"${WM_NUMBER_TYPES.has(f.type) && !(f.domain && f.domain.type === "codedValue") ? ' class="num"' : ""}>${
        wmEscape(f.alias || f.name)}${columnTag(f.name) ? ` <span class="wmtf-tag">${wmEscape(columnTag(f.name))}</span>` : ""}</th>`).join("")}</tr></thead>
      <tbody>${wmTable.rows.map((feature, i) => `<tr tabindex="${!wmTable.editing && i === Math.max(0, wmTable.chosen) ? 0 : -1}" data-row="${i}"
        aria-selected="${i === wmTable.chosen ? "true" : "false"}">${shownFields.map(f => {
        const value = (feature.attributes || {})[f.name];
        const number = WM_NUMBER_TYPES.has(f.type) && !(f.domain && f.domain.type === "codedValue");
        if (editable.has(f.name) && formLocked && formLocked[i] && formLocked[i].has(f.name)) {
          const shownValue = value === null || value === undefined ? "" : String(wmCodedName(info, f.name, value, feature.attributes) !== value
            ? wmCodedName(info, f.name, value, feature.attributes) : wmFormatValue(value, null, f.type));
          // Why the cell is not a control, and whether it is required, in words: a cell takes no aria-required (M6).
          const words = GraticulaTableForm.tfLockWords(formLocked[i].get(f.name));
          return `<td class="wmtf-locked${number ? " num" : ""}" title="${wmEscape(`${shownValue} — ${words}`)}">${
            wmEscape(shownValue)}<span class="sr"> (${wmEscape(words)})</span></td>`;
        }
        if (editable.has(f.name)) {
          return `<td class="celledit${number ? " num" : ""}">${wmFieldControl(f, value, { row: i, label: `${f.alias || f.name} of ${named(feature)}` })}</td>`;
        }
        const coded = wmCodedName(info, f.name, value, feature.attributes);
        const text = value === null || value === undefined ? "" : coded !== value ? String(coded) : wmFormatValue(value, null, f.type);
        return `<td title="${wmEscape(text)}"${number ? ' class="num"' : ""}>${wmEscape(text)}</td>`;
      }).join("")}</tr>`).join("")}</tbody>`;
    wm$("tableEdit").hidden = !wmEditable(layer);
    wm$("tableEdit").textContent = wmTable.editing ? "Stop editing" : "Edit in table";
    wm$("tableEdit").setAttribute("aria-pressed", String(wmTable.editing));
    wmTable.named = named;
    wmTableCount();

    const first = wmTable.page * WM_TABLE_PAGE;
    const last = first + wmTable.rows.length;
    const pages = Math.max(1, Math.ceil(wmTable.total / WM_TABLE_PAGE));
    const lockedSaid = allLocked ? " This layer's form sets every column here, so nothing is edited in the table." : "";
    wmTable.countSaid = wmTable.total === 0 ? "" : `${first + 1}–${last} of ${wmTable.total.toLocaleString()}${wmTable.byExtent ? " in view" : ""}${
        wmWhere(layer) !== "1=1" ? ", filtered" : ""}.${pages > 1 ? ` Page ${wmTable.page + 1} of ${pages}.` : ""}${lockedSaid}`;
    wmSayIn("tableStatus", wmTable.total === 0
      ? (wmTimeNarrowed(layer)
        ? `No feature ${wmTable.byExtent ? "in view " : ""}${wmTimeBetween()}. Widen the time window or choose Show all time.`
        : wmTable.byExtent ? "No feature in view." : "No feature matches this layer's filter.")
      : wmTable.countSaid);
    wm$("tablePrev").disabled = wmTable.page === 0;
    wm$("tableNext").disabled = last >= wmTable.total;
  } catch (e) {
    if (turn === wmTable.turn) wmSayIn("tableStatus", `The table could not be read: ${e.message || e}`, true);
  }
}

/** The table's changed cells, by row: what the feature held and what is typed now. */
function wmTableChanges() {
  if (!wmTable.editing || !wmTable.layer) return [];
  const info = (wmRuntime.get(wmTable.layer) || {}).info || {};
  const rows = new Map();
  for (const control of document.querySelectorAll("#tableGrid [data-cell]")) {
    const field = (info.fields || []).find(f => f.name === control.dataset.field);
    const feature = wmTable.rows[Number(control.dataset.cell)];
    if (!field || !feature) continue;
    const was = (feature.attributes || {})[field.name];
    const read = wmReadControl(control, field, was === undefined ? null : was);
    control.closest("td").classList.toggle("changed", !read.same);
    // A cell the server refused stays marked until it is typed in again (design review 2026-10-01).
    control.setAttribute("aria-invalid", read.problem || control.dataset.refused ? "true" : "false");
    control.title = read.problem || control.dataset.refused || "";
    if (read.same) continue;
    const row = rows.get(control.dataset.cell) || { index: Number(control.dataset.cell), changed: {}, problems: [], first: null };
    const of = wmTable.named ? ` of ${wmTable.named(feature)}` : "";
    if (read.problem) { row.problems.push(read.problem.replace(field.alias || field.name, `${field.alias || field.name}${of}`)); row.first = row.first || control; }
    else row.changed[field.name] = read.value;
    rows.set(control.dataset.cell, row);
  }
  const changes = [...rows.values()];
  // D-478: each changed row checked by the layer's form — a required field left empty, and the values it calculates.
  if (typeof wmtfCheck === "function") wmtfCheck(wmTable.layer, info, changes, wmTable.rows, wmTable.named);
  return changes;
}

/** Says how many rows have changed, and offers Save and Discard while any has. */
function wmTableCount() {
  const changes = wmTableChanges();
  const n = changes.length;
  wm$("tableSave").hidden = !wmTable.editing;
  wm$("tableDiscard").hidden = !wmTable.editing;
  // A cell whose value is wrong keeps Save unavailable until it is right (fourth render, m1).
  wm$("tableSave").disabled = n === 0 || changes.some(c => c.problems.length);
  wm$("tableDiscard").disabled = n === 0;
  wm$("tableSave").textContent = n ? `Save ${n} ${n === 1 ? "row" : "rows"}` : "Save changes";
  // D-478: a row the form refuses says why where the table speaks, since its Save is unavailable until it is right.
  const formRefused = changes.find(c => c.formProblem);
  if (formRefused && wmTable.formSaid !== formRefused.formProblem) {
    wmTable.formSaid = formRefused.formProblem;
    wmSayIn("tableStatus", `Not ready to save: ${formRefused.formProblem}`, true);
  } else if (!formRefused && wmTable.formSaid) {
    wmTable.formSaid = null;
    wmSayIn("tableStatus", wmTable.countSaid || "");
  }
}

/**
 * Takes a feature saved from the card into its table row: a cell not typed in shows the saved value, a typed one is
 * compared against it — so Save in the table cannot overwrite the card's save unnoticed (design review 2026-10-01).
 * Whether the row still has typed cells that differ.
 */
function wmTableTakeSaved(layer, oid, changed, name) {
  if (wmTable.layer !== layer || !wmTable.editing) return false;
  const info = (wmRuntime.get(layer) || {}).info || {};
  const index = wmTable.rows.findIndex(f => String((f.attributes || {})[info.objectIdField || "objectid"]) === String(oid));
  if (index < 0) return false;
  const before = { ...wmTable.rows[index].attributes };
  Object.assign(wmTable.rows[index].attributes, changed);
  let clash = false;
  for (const control of document.querySelectorAll(`#tableGrid [data-cell="${index}"]`)) {
    if (!(control.dataset.field in changed)) continue;
    const field = (info.fields || []).find(f => f.name === control.dataset.field);
    const typed = !wmReadControl(control, field, before[field.name] === undefined ? null : before[field.name]).same;
    const shown = changed[field.name] === null ? "" : field.type === "esriFieldTypeDate" ? wmLocalInput(changed[field.name]) : String(changed[field.name]);
    if (typed) clash = true;
    else control.value = shown;
    control.defaultValue = shown;
  }
  wmTableCount();
  if (clash) {
    wmTable.keepSaid = true;
    wmSayIn("tableStatus", `${name} was saved from the card; its table cells still differ. Save the table to replace the card's values, or Discard.`, true);
  }
  return clash;
}

/** Whether the table may be left or moved: asked when cells have changed, rather than dropped. */
function wmMayLeaveTable() {
  return !wmTableChanges().length || confirm("Discard your changes in the table?");
}

function wmToggleTableEdit() {
  if (wmTable.editing && !wmMayLeaveTable()) return;
  wmTable.editing = !wmTable.editing;
  wmLoadTable().then(() => {
    (wmTable.editing ? document.querySelector("#tableGrid [data-cell]") : wm$("tableEdit"))?.focus();
  });
}

/** Ends an edit of the table — after a save, or discarding what was typed — and reads it again. */
async function wmTableEditDone(saved) {
  if (!saved && !confirm("Discard your changes in the table?")) return;
  await wmLoadTable();
  if (!saved) wmSayIn("tableStatus", "Changes discarded.");
  document.querySelector("#tableGrid [data-cell]")?.focus();
}

/** Sends every changed row in one applyEdits, and says which rows the server refused. */
async function wmSaveTable() {
  wmTable.keepSaid = false;
  const layer = wmTable.layer;
  const info = (wmRuntime.get(layer) || {}).info || {};
  const oid = info.objectIdField || "objectid";
  const changes = wmTableChanges();
  const wrong = changes.find(c => c.problems.length);
  if (wrong) {
    wmSayIn("tableStatus", `Not saved: ${wrong.problems[0]}`, true);
    wrong.first.focus();
    return;
  }
  if (!changes.length) return;
  wm$("tableSave").disabled = true;
  wmSayIn("tableStatus", "Saving…");
  // ADR-312: rows whose values break a restrictive field group are named with the save, which goes ahead.
  const warned = typeof cveTableWarning === "function" ? await cveTableWarning(layer, changes).catch(() => "") : "";
  try {
    const updates = changes.map(c => ({ attributes: { [oid]: (wmTable.rows[c.index].attributes || {})[oid], ...c.changed } }));
    const answer = await wmFetch(`${layer.url}/applyEdits`, {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ updates: JSON.stringify(updates), rollbackOnFailure: "false", f: "json" }),
    });
    const refused = ((answer || {}).updateResults || []).filter(r => r.success === false);
    if (refused.length) {
      // The rows that saved take their new values as what they hold; the refused ones stay typed and marked, and the
      // table is not read again over them (design review 2026-10-01: the report was erased within 100 ms).
      const no = new Set(refused.map(r => String(r.objectId)));
      for (const c of changes) {
        const feature = wmTable.rows[c.index];
        const id = String((feature.attributes || {})[oid]);
        const controls = document.querySelectorAll(`#tableGrid [data-cell="${c.index}"]`);
        if (no.has(id)) {
          const why = ((refused.find(r => String(r.objectId) === id) || {}).error || {}).description || "refused";
          controls.forEach(control => { if (control.closest("td").classList.contains("changed")) control.dataset.refused = why; });
          continue;
        }
        Object.assign(feature.attributes, c.changed);
        controls.forEach(control => { control.defaultValue = control.value; });
      }
      const source = (wmRuntime.get(layer) || {}).ol;
      if (source && source.getSource && source.getSource().refresh) source.getSource().refresh();
      wmTableCount();
      wmTable.keepSaid = true;
      wmSayIn("tableStatus", `${updates.length - refused.length} of ${updates.length} saved. Not saved: ${refused.map(r => {
        const c = changes.find(x => String((wmTable.rows[x.index].attributes || {})[oid]) === String(r.objectId));
        return `${c ? wmTable.named(wmTable.rows[c.index]) : `feature ${r.objectId}`} (${((r.error || {}).description) || "refused"})`;
      }).join(", ")}.${warned ? ` ${warned}` : ""}`, true);
      document.querySelector('#tableGrid [aria-invalid="true"]')?.focus();
      return;
    }
    wmRefreshLayer(layer, true);
    await wmLoadTable();
    wmSayIn("tableStatus", `${updates.length} ${updates.length === 1 ? "row" : "rows"} saved.${warned ? ` ${warned}` : ""}`);
    // Focus returns to the row that was saved, found again by its object id — the rows may come back in another order (M11).
    const savedId = String(updates[0].attributes[oid]);
    const at = wmTable.rows.findIndex(r => String((r.attributes || {})[oid]) === savedId);
    (at >= 0 && document.querySelector(`#tableGrid [data-cell="${at}"]`) || document.querySelector("#tableGrid [data-cell]"))?.focus();
  } catch (e) {
    wmSayIn("tableStatus", `Not saved: ${e.message || e}`, true);
    wm$("tableSave").disabled = false;
  }
}

wm$("tablePanel").addEventListener("input", event => {
  if (!(event.target instanceof Element && event.target.matches("[data-cell]"))) return;
  delete event.target.dataset.refused;
  wmTableCount();
  // The cell's own problem is said in the table's status as it is typed (the forms reviewer's fourth render, item 4);
  // the lines below put the row count back once no cell has one.
  const feature = wmTable.rows[Number(event.target.dataset.cell)];
  const mine = event.target.getAttribute("aria-invalid") === "true" && event.target.value.trim() !== "" ? event.target.title : "";
  // Nothing has been saved or refused yet, so no "Not saved:" while typing (fourth render, m1); and only an ambiguous
  // number is said as it is typed — the rest when the cell is left (m2, the change listener below). Once a cell's
  // sentence is showing, though, it follows the typing, so "1.500 could mean…" does not stand beside "abc" until
  // the cell is left (fifth render, P2).
  if (mine && (ntAmbiguous(event.target.value) || wm$("tableStatus").dataset.cellSaid)) {
    wmSayIn("tableStatus", `${mine}${feature && wmTable.named ? ` (${wmTable.named(feature)})` : ""}`, true);
    wm$("tableStatus").dataset.cellSaid = "1";
  } else if (wm$("tableStatus").dataset.cellSaid && !wmTableChanges().some(c => c.problems.length)) {
    // A cell's sentence goes as soon as no cell is wrong, and the line says the rows again.
    delete wm$("tableStatus").dataset.cellSaid;
    wmSayIn("tableStatus", wmTable.countSaid || "");
  }
  // A problem said for a cell goes once the cells have none, and the line says the rows again.
  if (/^Not saved: /.test(wm$("tableStatus").textContent) && !wmTableChanges().some(c => c.problems.length)) {
    wmSayIn("tableStatus", wmTable.countSaid || "");
  }
});
wm$("tablePanel").addEventListener("change", event => {
  if (!(event.target instanceof Element && event.target.matches("[data-cell]"))) return;
  wmTableCount();
  // A cell left with a value that is wrong says so in the status, by its row (m2); nothing is "Not saved" until Save.
  const t = event.target;
  const feature = wmTable.rows[Number(t.dataset.cell)];
  if (t.getAttribute("aria-invalid") === "true" && t.value.trim() !== "" && t.title && !t.dataset.refused) {
    wmSayIn("tableStatus", `${t.title}${feature && wmTable.named ? ` (${wmTable.named(feature)})` : ""}`, true);
    wm$("tableStatus").dataset.cellSaid = "1";
  }
});

/**
 * Chooses a row: outlines its feature and takes the map to it, and the table stays where it was — the move is the
 * table's own, so it does not start the table over from page one (design review 2026-10-01).
 */
function wmTableGo(index) {
  const feature = wmTable.rows[index];
  if (!feature || !feature.geometry) return;
  wmTable.chosen = index;
  for (const row of document.querySelectorAll("#tableGrid tr[data-row]")) {
    const on = Number(row.dataset.row) === index;
    row.setAttribute("aria-selected", String(on));
    row.tabIndex = on ? 0 : -1;
  }
  document.querySelector(`#tableGrid tr[data-row="${index}"]`)?.focus();
  const read = WM_ESRI.readFeature(feature, { featureProjection: WM_MERCATOR });
  wmHighlight.getSource().clear();
  wmHighlight.getSource().addFeature(read);
  wmTable.selfMove = true;
  wmFit(read.getGeometry().getExtent());
}

wm$("tablePanel").addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target : null;
  if (!t) return;
  if (t.closest("#tableClose") && wmMayLeaveTable()) { wmTable.editing = false; wmCloseTable(); wmDrawLayerList(); return; }
  if (t.closest("#tablePrev") && wmMayLeaveTable()) { wmTable.page = Math.max(0, wmTable.page - 1); wmTable.chosen = -1; wmLoadTable(); return; }
  if (t.closest("#tableNext") && wmMayLeaveTable()) { wmTable.page++; wmTable.chosen = -1; wmLoadTable(); return; }
  if (t.closest("#tableEdit")) { wmToggleTableEdit(); return; }
  if (t.closest("#tableSave")) { wmSaveTable(); return; }
  if (t.closest("#tableDiscard")) { wmTableEditDone(false); return; }
  if (t.closest("input, select, textarea")) return;
  const row = t.closest("tr[data-row]");
  if (row) wmTableGo(Number(row.dataset.row));
});
// One Tab stop for the rows: the arrows move between them, Home and End to the ends, Enter chooses (roving tabindex).
wm$("tablePanel").addEventListener("keydown", event => {
  const cell = event.target instanceof Element && event.target.matches("[data-cell]") ? event.target : null;
  if (event.key === "Escape") {
    event.preventDefault();
    event.stopPropagation();
    // In a cell, Escape puts back what the cell held, as ArcGIS's table does; the table stays.
    if (cell) {
      if (cell.tagName === "SELECT") [...cell.options].forEach(o => { o.selected = o.defaultSelected; });
      else cell.value = cell.defaultValue;
      wmTableCount();
      return;
    }
    if (!wmMayLeaveTable()) return;
    wmTable.editing = false;
    wmCloseTable();
    wmDrawLayerList();
    return;
  }
  // Up and Down in a text cell move to the same field in the row above or below.
  if (cell && (event.key === "ArrowUp" || event.key === "ArrowDown") && cell.tagName === "INPUT" && cell.type === "text") {
    const next = document.querySelector(`#tableGrid [data-field="${CSS.escape(cell.dataset.field)}"][data-cell="${
      Number(cell.dataset.cell) + (event.key === "ArrowDown" ? 1 : -1)}"]`);
    if (next) { event.preventDefault(); next.focus(); next.select?.(); }
    return;
  }
  const row = event.target instanceof Element && event.target.matches("tr[data-row]") ? event.target : null;
  if (!row) return;
  const rows = [...document.querySelectorAll("#tableGrid tr[data-row]")];
  const at = rows.indexOf(row);
  const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: rows.length - 1 }[event.key];
  if (to !== undefined) {
    event.preventDefault();
    const next = rows[Math.max(0, Math.min(rows.length - 1, to))];
    rows.forEach(r => { r.tabIndex = r === next ? 0 : -1; });
    next.focus();
    return;
  }
  if (event.key === "Enter" || event.key === " ") {
    event.preventDefault();
    wmTableGo(Number(row.dataset.row));
  }
});
wm$("tableByExtent").addEventListener("change", () => {
  if (!wmMayLeaveTable()) {
    wm$("tableByExtent").checked = wmTable.byExtent;
    wmSayIn("tableStatus", wmTable.countSaid || "");
    return;
  }
  wmTable.byExtent = wm$("tableByExtent").checked;
  wmTable.page = 0;
  wmLoadTable();
});
// In view means what is in view now: the table follows the map, from its first page.
// The Labels panel's current scale follows the map.
wmMap.on("moveend", () => {
  if (!wmState.doc) return;
  for (const layer of wmLayers()) {
    const note = wm$(`labScale-${layer.id}`);
    if (note) note.textContent = wmScaleNote(layer);
  }
});

wmMap.on("moveend", () => {
  if (wmTable.selfMove) {
    wmTable.selfMove = false;
    return;
  }
  if (wmTable.layer && wmTable.byExtent) {
    // Unsaved cells are not thrown away because the map moved; the table follows once they are saved or discarded.
    if (wmTableChanges().length) {
      wmSayIn("tableStatus", "The map moved; save or discard your changes to see the features now in view.");
      return;
    }
    wmTable.page = 0;
    wmTable.chosen = -1;
    wmLoadTable();
  }
});


// ---------------------------------------------------------------- the time slider (ADR-132)

/**
 * The map's time window — ADR-132, as ArcGIS Map Viewer's time slider: shown when a layer on the map has time, over
 * the span its layers cover, cut into time stops of a unit that suits the span, and sent to every such layer as
 * `time=start,end` so what is drawn, clicked and tabled is what falls in the window. Kept with the map in the Web Map's
 * own `widgets.timeSlider`.
 */
const wmTime = { span: null, unit: 0, stops: 0, start: 0, end: 0, playing: null };

/** Time-stop units, smallest first, as ArcGIS names them. */
const WM_TIME_UNITS = [
  [60000, "esriTimeUnitsMinutes"], [3600000, "esriTimeUnitsHours"], [86400000, "esriTimeUnitsDays"],
  [7 * 86400000, "esriTimeUnitsWeeks"], [30 * 86400000, "esriTimeUnitsMonths"], [365 * 86400000, "esriTimeUnitsYears"],
];

/** The `time` a layer is asked with: the window, for a layer that has time; nothing otherwise. */
function wmTimeParam(layer) {
  const info = (wmRuntime.get(layer) || {}).info;
  if (!wmTime.span || !info || !info.timeInfo) return {};
  return { time: `${Math.round(wmTimeAt(wmTime.start))},${Math.round(wmTimeAt(wmTime.end))}` };
}

/** Whether the window is narrower than the whole span — what an empty answer should be blamed on. */
function wmTimeNarrowed(layer) {
  return !!(wmTime.span && ((wmRuntime.get(layer) || {}).info || {}).timeInfo && !wmTimeWhole());
}

function wmTimeWhole() {
  return wmTime.start <= 0 && wmTime.end >= wmTime.stops;
}

/** The window in words, for an empty answer: "between … and …". */
function wmTimeBetween() {
  return `between ${wmTimeSaid(wmTimeAt(wmTime.start))} and ${wmTimeSaid(wmTimeAt(wmTime.end))}`;
}

/** The layers with time, loaded. */
function wmTimeLayers() {
  return wmLayers().filter(layer => wmKind(layer) === "feature" && ((wmRuntime.get(layer) || {}).info || {}).timeInfo);
}

/** A stop's moment: the span's start plus so many units, the last stop being the span's end. */
function wmTimeAt(stop) {
  return stop >= wmTime.stops ? wmTime.span[1] : wmTime.span[0] + stop * wmTime.unit;
}

/** A moment as a person reads it: with the time of day when the stops are shorter than a day. */
function wmTimeSaid(ms) {
  const d = new Date(ms);
  // No seconds: they were noise on a daily series and pushed the two ends of the bar into each other (UX review 2026-11-03).
  return wmTime.unit < 86400000 ? d.toLocaleString(undefined, { dateStyle: "short", timeStyle: "short" }) : d.toLocaleDateString();
}

/** Works out the span the map's layers cover and shows the slider, or hides it when none has time. */
function wmDrawTime() {
  const bar = wm$("timeBar");
  if (!bar || !wmState.doc) return;
  let low = Infinity;
  let high = -Infinity;
  for (const layer of wmTimeLayers()) {
    const [from, until] = (wmRuntime.get(layer).info.timeInfo.timeExtent || []);
    if (Number.isFinite(from)) low = Math.min(low, from);
    if (Number.isFinite(until)) high = Math.max(high, until);
  }

  if (!(high > low)) {
    wmStopPlaying();
    wmTime.span = null;
    bar.hidden = true;
    wm$("mapWrap").classList.remove("withtime");
    return;
  }

  const first = !wmTime.span;
  wmTime.span = [low, high];
  // The unit that cuts the span into no more than about two hundred stops.
  const [unit] = WM_TIME_UNITS.find(([ms]) => (high - low) / ms <= 200) || WM_TIME_UNITS[WM_TIME_UNITS.length - 1];
  wmTime.unit = unit;
  wmTime.stops = Math.max(1, Math.ceil((high - low) / unit));
  for (const id of ["timeStart", "timeEnd"]) wm$(id).max = String(wmTime.stops);

  if (first) {
    // The window the map was saved with, or the whole span.
    const saved = (((wmState.doc.widgets || {}).timeSlider || {}).properties || {}).currentTimeExtent;
    const toStop = ms => Math.max(0, Math.min(wmTime.stops, Math.round((ms - low) / unit)));
    [wmTime.start, wmTime.end] = Array.isArray(saved) && saved.every(Number.isFinite)
      ? [toStop(saved[0]), Math.max(toStop(saved[0]), toStop(saved[1]))]
      : [0, wmTime.stops];
  }
  wm$("timeFirst").textContent = wmTimeSaid(low);
  wm$("timeLast").textContent = wmTimeSaid(high);
  bar.hidden = false;
  wm$("mapWrap").classList.add("withtime");
  wmDrawTimeControls();
}

function wmDrawTimeControls() {
  if (!wmTime.span) return;
  const start = wm$("timeStart");
  const end = wm$("timeEnd");
  start.value = String(wmTime.start);
  end.value = String(wmTime.end);
  start.setAttribute("aria-valuetext", wmTimeSaid(wmTimeAt(wmTime.start)));
  end.setAttribute("aria-valuetext", wmTimeSaid(wmTimeAt(wmTime.end)));
  // One track: the window is the part between the thumbs.
  const at = v => `${(v / wmTime.stops) * 100}%`;
  wm$("timeTrack").style.setProperty("--from", at(wmTime.start));
  wm$("timeTrack").style.setProperty("--to", at(wmTime.end));
  wm$("timeSaid").textContent = wmTimeWhole() ? "All time"
    : `${wmTimeSaid(wmTimeAt(wmTime.start))} – ${wmTimeSaid(wmTimeAt(wmTime.end))}`;
  wm$("timePlay").textContent = wmTime.playing ? "Pause" : "Play";
}

/** Says the window to a screen reader once a move is over, not at every step of it. */
function wmAnnounceTime() {
  wm$("timeAnnounce").textContent = wmTimeWhole() ? "Time window: all time."
    : `Time window: ${wmTimeSaid(wmTimeAt(wmTime.start))} to ${wmTimeSaid(wmTimeAt(wmTime.end))}.`;
}

/** Asks every layer with time again for the window, and the open table with it; the open card is closed. */
let wmTimeRefresh = null;
function wmApplyTime() {
  wmDrawTimeControls();
  clearTimeout(wmTimeRefresh);
  wmTimeRefresh = setTimeout(() => {
    for (const layer of wmTimeLayers()) {
      const run = wmRuntime.get(layer);
      const source = run.ol && run.ol.getSource && run.ol.getSource();
      if (source && source.refresh) source.refresh();
    }
    if (wmTable.layer && wmTimeLayers().includes(wmTable.layer)) {
      wmTable.page = 0;
      wmLoadTable();
    }
    // A card about a feature the window has just hidden would answer a question nobody is asking now.
    if (!wm$("identify").hidden) {
      wm$("identify").hidden = true;
      wmHighlight.getSource().clear();
    }
    wmDrawLayerList();
  }, 150);
}

/** Keeps the window in the map's document — once a move is over, not at every step. */
function wmKeepTime() {
  const widgets = (wmState.doc.widgets = wmState.doc.widgets || {});
  widgets.timeSlider = {
    properties: {
      startTime: wmTime.span[0], endTime: wmTime.span[1], thumbCount: 2, thumbMovingRate: 2000,
      timeStopInterval: { interval: 1, units: (WM_TIME_UNITS.find(([ms]) => ms === wmTime.unit) || [0, "esriTimeUnitsDays"])[1] },
      currentTimeExtent: [Math.round(wmTimeAt(wmTime.start)), Math.round(wmTimeAt(wmTime.end))],
    },
  };
  wmMarkDirty();
}

function wmStopPlaying() {
  if (wmTime.playing) clearInterval(wmTime.playing);
  wmTime.playing = null;
}

/** Moves the window by whole stops, keeping its width; the step buttons and Play. */
function wmTimeShift(by) {
  const width = wmTime.end - wmTime.start;
  const start = Math.max(0, Math.min(wmTime.stops - width, wmTime.start + by));
  wmTime.start = start;
  wmTime.end = start + width;
}

for (const id of ["timeStart", "timeEnd"]) {
  wm$(id).addEventListener("input", () => {
    // The reader has taken the window: Play lets go of it.
    if (wmTime.playing) wmStopPlaying();
    let a = Number(wm$("timeStart").value);
    let b = Number(wm$("timeEnd").value);
    // The thumbs do not cross: the one moved stops at the other.
    if (a > b) {
      if (id === "timeStart") a = b; else b = a;
    }
    wmTime.start = a;
    wmTime.end = b;
    wmApplyTime();
  });
  wm$(id).addEventListener("change", () => {
    wmKeepTime();
    wmAnnounceTime();
  });
}

wm$("timeBar").addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("button") : null;
  if (!t || !wmTime.span) return;

  if (t.id === "timePlay") {
    if (wmTime.playing) {
      wmStopPlaying();
      wmDrawTimeControls();
      wmKeepTime();
      wmAnnounceTime();
      return;
    }
    // From the whole span, Play walks a window of a twentieth of it from the start; a window already at the end
    // starts again from the beginning (design review 2026-10-01: Play from the whole span did nothing).
    if (wmTimeWhole()) {
      wmTime.start = 0;
      wmTime.end = Math.max(1, Math.round(wmTime.stops / 20));
    } else if (wmTime.end >= wmTime.stops) {
      wmTimeShift(-wmTime.stops);
    }
    wmTime.playing = setInterval(() => {
      if (!wmTime.span || wmTime.end >= wmTime.stops) {
        wmStopPlaying();
        wmDrawTimeControls();
        if (wmTime.span) { wmKeepTime(); wmAnnounceTime(); }
        return;
      }
      wmTimeShift(1);
      wmApplyTime();
    }, 2000);
    wmApplyTime();
    return;
  }

  if (t.id === "timeBack" || t.id === "timeForward") {
    wmStopPlaying();
    wmTimeShift(t.id === "timeBack" ? -1 : 1);
    wmApplyTime();
    wmKeepTime();
    wmAnnounceTime();
    return;
  }

  if (t.id === "timeAll") {
    wmStopPlaying();
    wmTime.start = 0;
    wmTime.end = wmTime.stops;
    wmApplyTime();
    wmKeepTime();
    wmAnnounceTime();
  }
});


// ---------------------------------------------------------------- print (ADR-133)

/**
 * The map as a page — ADR-133, as ArcGIS Map Viewer's Print: the area in view drawn again at the page's own resolution
 * (150 dpi on A4, as OpenLayers' export example does — a screenshot stretched to the page was blurred and its scale
 * false), with a title, a legend of what is drawn class by class, a scale bar and the true scale of the paper, a north
 * arrow, the date, the time window when there is one, and the credits. Downloaded as a PNG, or opened as a page to
 * print or save as PDF from the browser.
 */
const WM_PRINT_DPI = 150;

/** The legend rows of one layer: one per class, each with its label and colour, or one for a single symbol. */
function wmLegendRows(layer) {
  const run = wmRuntime.get(layer) || {};
  const renderer = ((layer.layerDefinition || {}).drawingInfo || {}).renderer
    || (((run.info || {}).drawingInfo || {}).renderer);
  // An image is listed by what it is drawn through (ADR-136), its function's ends as its classes.
  if (wmKind(layer) === "imagery") {
    const fn = wmShownFunction(layer, run.info);
    return fn === "Slope" ? [{ label: "Slope, 0° to 45° and steeper", colour: null, shape: "ramp:slope" }]
      : fn === "Aspect" ? [{ label: "Aspect: N, E, S, W, N left to right", colour: null, shape: "ramp:aspect" }]
      : fn === "Hillshade" ? [{ label: "Hillshade, shadow to lit", colour: null, shape: "ramp:hillshade" }]
      : [{ label: "", colour: "#9aa5a0", shape: "area" }];
  }
  const geometry = String((run.info || {}).geometryType || "");
  const shape = /Point/.test(geometry) ? "point" : /Polyline/.test(geometry) ? "line" : "area";
  if (!renderer || renderer.type === "simple") {
    return [{ label: "", colour: (renderer && wmSymbolColour(renderer.symbol)) || (run.swatches || [])[0], shape }];
  }
  if (renderer.type === "heatmap") return [{ label: "Density, low to high", colour: null, shape: "heat" }];
  const classes = renderer.type === "uniqueValue" ? renderer.uniqueValueInfos || []
    : renderer.type === "classBreaks" ? renderer.classBreakInfos || [] : [];
  return classes.map(entry => ({ label: String(entry.label ?? entry.value ?? ""), colour: wmSymbolColour(entry.symbol), shape }));
}

/** Draws a legend swatch: a circle for points, a stroke for lines, a filled and outlined square for areas. */
function wmDrawSwatch(c, shape, colour, x, y) {
  c.save();
  c.fillStyle = colour || "#cccccc";
  c.strokeStyle = "#576a66";
  c.lineWidth = 1.5;
  if (shape === "point") {
    c.beginPath(); c.arc(x + 11, y + 11, 8, 0, Math.PI * 2); c.fill(); c.stroke();
  } else if (shape === "line") {
    c.strokeStyle = colour || "#576a66"; c.lineWidth = 4;
    c.beginPath(); c.moveTo(x, y + 11); c.lineTo(x + 22, y + 11); c.stroke();
  } else if (String(shape).startsWith("ramp:")) {
    // A raster function's continuous colours, as its key on screen draws them (ADR-136).
    const stops = { slope: ["#38a800", "#a8d400", "#ffff00", "#ff8000", "#ff0000"],
      aspect: ["#ff0000", "#ffa600", "#ffff00", "#00ff00", "#00ffff", "#00a6ff", "#0000ff", "#ff00ff", "#ff0000"],
      hillshade: ["#000000", "#ffffff"] }[shape.slice(5)] || ["#000", "#fff"];
    const g = c.createLinearGradient(x, 0, x + 22, 0);
    stops.forEach((colour, i) => g.addColorStop(i / (stops.length - 1), colour));
    c.fillStyle = g; c.fillRect(x, y, 22, 22); c.strokeRect(x, y, 22, 22);
  } else if (shape === "heat") {
    const g = c.createLinearGradient(x, 0, x + 22, 0);
    g.addColorStop(0, "rgb(144,161,190)"); g.addColorStop(0.5, "rgb(250,197,113)"); g.addColorStop(1, "rgb(255,84,35)");
    c.fillStyle = g; c.fillRect(x, y, 22, 22);
  } else {
    c.fillRect(x, y, 22, 22); c.strokeRect(x, y, 22, 22);
  }
  c.restore();
}

/** Text cut to a width with an ellipsis, measured, rather than squeezed by the canvas. */
function wmEllipsize(c, text, width) {
  if (c.measureText(text).width <= width) return text;
  let t = text;
  while (t.length > 1 && c.measureText(`${t}…`).width > width) t = t.slice(0, -1);
  return `${t}…`;
}

/** Text over at most two lines of a width, the second ellipsized. */
function wmWrap(c, text, width) {
  if (c.measureText(text).width <= width) return [text];
  const words = text.split(/\s+/);
  let first = "";
  while (words.length && c.measureText(`${first} ${words[0]}`.trim()).width <= width) first = `${first} ${words.shift()}`.trim();
  return first ? [first, wmEllipsize(c, words.join(" "), width)] : [wmEllipsize(c, text, width)];
}

/** A round length for a scale bar: 1, 2 or 5 times a power of ten, no longer than `most` metres. */
function wmNiceLength(most) {
  const power = Math.pow(10, Math.floor(Math.log10(most)));
  return [5, 2, 1].map(n => n * power).find(n => n <= most) || power;
}

/**
 * Draws the area in view at a size, and gives back the picture and the ground metres a pixel of it covers at its
 * centre. The map is set to that size and resolution for one render, then put back as it was.
 */
async function wmRenderAt(width, height) {
  const view = wmMap.getView();
  const size = wmMap.getSize();
  const resolution = view.getResolution();
  const extent = view.calculateExtent(size);
  const printed = Math.max((extent[2] - extent[0]) / width, (extent[3] - extent[1]) / height);
  try {
    await new Promise(done => {
      const timer = setTimeout(done, 8000);
      wmMap.once("rendercomplete", () => { clearTimeout(timer); done(); });
      wmMap.setSize([width, height]);
      view.setResolution(printed);
      wmMap.renderSync();
    });
    const picture = wmComposeMap();
    const metres = ol.proj.getPointResolution(view.getProjection(), printed, view.getCenter(), "m");
    return { picture, metres };
  } finally {
    wmMap.setSize(size);
    view.setResolution(resolution);
  }
}

async function wmComposePage() {
  if (!wmMap.getSize()) return null;
  const portrait = wm$("printLayout").value === "portrait";
  const [W, H] = portrait ? [1240, 1754] : [1754, 1240];
  const pad = 48;
  const page = document.createElement("canvas");
  page.width = W;
  page.height = H;
  const c = page.getContext("2d");
  c.fillStyle = "#ffffff";
  c.fillRect(0, 0, W, H);

  const title = wm$("printTitle").value.trim() || wmState.meta.title || "Map";
  c.fillStyle = "#0f1e1b";
  c.font = "600 44px sans-serif";
  const titleLines = wmWrap(c, title, W - 2 * pad);
  titleLines.forEach((line, i) => c.fillText(line, pad, pad + 40 + i * 52));
  const top = pad + 40 + titleLines.length * 52;

  // What the legend lists: layers switched on that draw something in view, top of the map first, class by class.
  const extent = wmMap.getView().calculateExtent(wmMap.getSize());
  const shown = wmLayers().slice().reverse().filter(layer => {
    const run = wmRuntime.get(layer) || {};
    if (layer.visibility === false || run.status !== "ok") return false;
    const source = wmKind(layer) === "feature" && run.ol && run.ol.getSource && run.ol.getSource();
    return !source || !source.getFeaturesInExtent || source.getFeaturesInExtent(extent).length > 0;
  });
  const rows = shown.flatMap(layer => {
    const classes = wmLegendRows(layer);
    return classes.length === 1 && !classes[0].label
      ? [{ ...classes[0], label: layer.title || "Layer", heading: false }]
      : [{ label: layer.title || "Layer", heading: true }, ...classes.map(r => ({ ...r, indent: true }))];
  });

  const footer = 124;
  const legendW = portrait ? W - 2 * pad : 420;
  const rowH = 32;
  const legendRowsFit = portrait ? Math.min(rows.length, 12) : Math.floor((H - top - footer - 40) / rowH);
  const legendH = portrait ? 48 + Math.min(rows.length, legendRowsFit) * rowH : 0;
  const box = portrait
    ? { x: pad, y: top, w: W - 2 * pad, h: H - top - footer - legendH - 24 }
    : { x: pad, y: top, w: W - 3 * pad - legendW, h: H - top - footer };

  // The area in view, drawn again at the paper's pixels.
  const { picture, metres } = await wmRenderAt(Math.round(box.w), Math.round(box.h));
  if (!picture) return null;
  c.drawImage(picture, box.x, box.y, box.w, box.h);
  c.strokeStyle = "#d7e0dc";
  c.lineWidth = 2;
  c.strokeRect(box.x, box.y, box.w, box.h);

  // A north arrow in the map's corner: Web Mercator's north is up.
  const nx = box.x + box.w - 44;
  const ny = box.y + 20;
  c.fillStyle = "rgba(255,255,255,.85)";
  c.fillRect(nx - 18, ny - 8, 40, 70);
  c.fillStyle = "#0f1e1b";
  c.beginPath(); c.moveTo(nx + 2, ny); c.lineTo(nx + 14, ny + 36); c.lineTo(nx + 2, ny + 28); c.lineTo(nx - 10, ny + 36); c.closePath(); c.fill();
  c.font = "600 18px sans-serif";
  c.fillText("N", nx - 4, ny + 56);

  // The legend.
  const lx = portrait ? pad : box.x + box.w + pad;
  let ly = portrait ? box.y + box.h + 40 : top + 24;
  c.fillStyle = "#0f1e1b";
  c.font = "600 26px sans-serif";
  c.fillText("Legend", lx, ly);
  ly += 12;
  c.font = "21px sans-serif";
  const drawn = rows.slice(0, legendRowsFit);
  for (const row of drawn) {
    ly += rowH;
    const x = lx + (row.indent ? 24 : 0);
    if (row.heading) {
      c.font = "600 21px sans-serif";
      c.fillStyle = "#0f1e1b";
      c.fillText(wmEllipsize(c, row.label, legendW - 8), x, ly);
      c.font = "21px sans-serif";
      continue;
    }
    wmDrawSwatch(c, row.shape, row.colour, x, ly - 18);
    c.fillStyle = "#0f1e1b";
    c.fillText(wmEllipsize(c, row.label, legendW - (x - lx) - 40), x + 34, ly);
  }
  if (rows.length > drawn.length) {
    ly += rowH;
    c.fillStyle = "#576a66";
    c.fillText(`+${rows.length - drawn.length} more`, lx, ly);
  }

  // The scale bar and the paper's own scale: ground metres a page pixel covers, over the page pixel's length.
  const barMetres = wmNiceLength(metres * box.w / 4);
  const barPx = barMetres / metres;
  const by = H - pad - 52;
  c.fillStyle = "#0f1e1b";
  c.fillRect(pad, by, barPx, 6);
  c.fillRect(pad, by - 8, 2, 14);
  c.fillRect(pad + barPx - 2, by - 8, 2, 14);
  c.font = "18px sans-serif";
  c.fillText(barMetres >= 1000 ? `${barMetres / 1000} km` : `${barMetres} m`, pad + barPx + 10, by + 6);
  const scale = Math.round(metres / (0.0254 / WM_PRINT_DPI));

  const parts = [`Scale 1:${scale.toLocaleString()} on A4`, `Printed ${new Date().toLocaleDateString(undefined, { dateStyle: "long" })}`];
  if (wmTime.span && !wmTimeWhole()) parts.push(`Time ${wmTimeSaid(wmTimeAt(wmTime.start))} – ${wmTimeSaid(wmTimeAt(wmTime.end))}`);
  const credits = [...new Set(shown.map(l => ((wmRuntime.get(l) || {}).info || {}).copyrightText).filter(Boolean))];
  const ground = ((wmState.doc.baseMap || {}).title || "");
  if (/openstreetmap/i.test(ground) || wm$("mapBasemap").value === "osm") credits.push("Map data © OpenStreetMap contributors");
  c.fillStyle = "#576a66";
  c.font = "20px sans-serif";
  c.fillText(wmEllipsize(c, parts.join("   ·   "), W - 2 * pad), pad, H - pad);
  if (credits.length) c.fillText(wmEllipsize(c, credits.join(" · "), W - 2 * pad), pad, H - pad + 26 > H - 8 ? H - 8 : H - pad + 26);
  return { page, title, scale };
}

/** A file name from the title: letters, digits and dashes, cut before the dashes are trimmed. */
function wmPrintName(title) {
  return (title.replace(/[^\p{L}\p{N}]+/gu, "-").slice(0, 60).replace(/^-+|-+$/g, "") || "map");
}

wm$("printPng").addEventListener("click", async () => {
  const button = wm$("printPng");
  button.disabled = true;
  wmSayIn("printStatus", "Drawing the page…");
  try {
    const made = await wmComposePage();
    if (!made) { wmSayIn("printStatus", "The map has no size yet; try again once it has drawn.", true); return; }
    const blob = await new Promise(done => made.page.toBlob(done, "image/png"));
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = `${wmPrintName(made.title)}.png`;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(link.href), 10000);
    wmSayIn("printStatus", `${link.download} downloaded, at 1:${made.scale.toLocaleString()} on A4.`);
  } catch (e) {
    wmSayIn("printStatus", `The map could not be made into a picture: ${e.message || e}`, true);
  } finally {
    button.disabled = false;
  }
});

wm$("printPdf").addEventListener("click", async () => {
  // The page is opened before the drawing, while the click still allows a new window.
  const sheet = window.open("", "_blank");
  if (!sheet) { wmSayIn("printStatus", "The browser blocked the print page. Allow pop-ups for this site, or download the PNG.", true); return; }
  sheet.document.write("<!doctype html><title>Preparing the print…</title><p style=\"font:16px sans-serif\">Preparing the print…</p>");
  wmSayIn("printStatus", "Drawing the page…");
  try {
    const made = await wmComposePage();
    if (!made) { sheet.close(); wmSayIn("printStatus", "The map has no size yet; try again once it has drawn.", true); return; }
    const portrait = wm$("printLayout").value === "portrait";
    sheet.document.open();
    sheet.document.write(`<!doctype html><html><head><meta charset="utf-8"><title>${wmEscape(made.title)}</title>
      <style>@page { size: A4 ${portrait ? "portrait" : "landscape"}; margin: 0; } html, body { margin: 0; }
      img { width: 100%; height: auto; display: block; }</style></head>
      <body><img alt="${wmEscape(made.title)}" src="${made.page.toDataURL("image/png")}"></body></html>`);
    sheet.document.close();
    sheet.onafterprint = () => sheet.close();
    sheet.onload = () => { sheet.focus(); sheet.print(); };
    wmSayIn("printStatus", "Print page opened. To get a PDF, choose Save as PDF as the printer.");
  } catch (e) {
    sheet.close();
    wmSayIn("printStatus", `The map could not be printed: ${e.message || e}`, true);
  }
});


// ---------------------------------------------------------------- bookmarks (ADR-130)

/** The map's bookmarks — the Web Map's own `bookmarks`, each a name and an extent. */
function wmBookmarks() {
  if (!Array.isArray(wmState.doc.bookmarks)) wmState.doc.bookmarks = [];
  return wmState.doc.bookmarks;
}

function wmDrawBookmarks() {
  const list = wm$("bookmarkList");
  if (!list || !wmState.doc) return;
  const marks = Array.isArray(wmState.doc.bookmarks) ? wmState.doc.bookmarks : [];
  list.innerHTML = marks.length
    ? marks.map((mark, i) => `<li><button type="button" class="linkbtn" data-bookmark="${i}">${wmEscape(mark.name || "Bookmark")}</button>
        <button type="button" class="tiny ghost" data-unbookmark="${i}" aria-label="Remove the bookmark ${wmEscape(mark.name || "")}">Remove</button></li>`).join("")
    : `<li class="hint">No bookmarks yet. Move the map to a place, name it below and add it.${document.body.classList.contains("reader") ? "" : " Saving the map keeps its bookmarks."}</li>`;
}

wm$("bookmarkName").addEventListener("keydown", event => {
  if (event.key === "Enter") {
    event.preventDefault();
    wm$("bookmarkAdd").click();
  }
});

wm$("bookmarkAdd").addEventListener("click", () => {
  const name = wm$("bookmarkName").value.trim();
  if (!name) {
    wmSayIn("bookmarkStatus", "Give the bookmark a name.", true);
    wm$("bookmarkName").focus();
    return;
  }
  const box = wmQueryBox(wmMap.getView().calculateExtent(wmMap.getSize()));
  wmBookmarks().push({
    name,
    extent: { xmin: box[0], ymin: box[1], xmax: box[2], ymax: box[3], spatialReference: { wkid: 102100, latestWkid: 3857 } },
  });
  wm$("bookmarkName").value = "";
  wmDrawBookmarks();
  wmMarkDirty();
  wmSayIn("bookmarkStatus", `“${name}” added. Save the map to keep it.`);
});

wm$("bookmarkList").addEventListener("click", event => {
  const t = event.target instanceof Element ? event.target.closest("button") : null;
  if (!t) return;
  const marks = wmBookmarks();
  if (t.dataset.bookmark !== undefined) {
    const e = (marks[Number(t.dataset.bookmark)] || {}).extent;
    if (!e) return;
    const reference = e.spatialReference || {};
    const wkid = reference.latestWkid || reference.wkid || 102100;
    try {
      wmFit(ol.proj.transformExtent([e.xmin, e.ymin, e.xmax, e.ymax],
        wkid === 102100 || wkid === 3857 ? WM_MERCATOR : `EPSG:${wkid}`, WM_MERCATOR), 0, 0);
    } catch {
      wmSayIn("bookmarkStatus", "This bookmark is in a reference this page cannot draw.", true);
    }
    return;
  }
  if (t.dataset.unbookmark !== undefined) {
    const at = Number(t.dataset.unbookmark);
    const [gone] = marks.splice(at, 1);
    wmDrawBookmarks();
    wmMarkDirty();
    wmSayIn("bookmarkStatus", `“${gone ? gone.name : "The bookmark"}” removed. Save the map to keep the change.`);
    // To the bookmark that took its place, or the one before; the name box when none is left.
    (document.querySelector(`[data-bookmark="${Math.min(at, marks.length - 1)}"]`) || wm$("bookmarkName")).focus();
  }
});


// ---------------------------------------------------------------- heat maps (ADR-121)

/** The colour stops a heat map is written with: transparent where sparse, through blue and yellow to red. */
const WM_HEAT_STOPS = [
  [0, [133, 193, 200, 0]], [0.01, [144, 161, 190, 0]], [0.0925, [144, 161, 190, 180]], [0.17875, [162, 145, 192, 210]],
  [0.265, [176, 150, 175, 200]], [0.53, [250, 197, 113, 230]], [0.795, [252, 155, 85, 245]], [1, [255, 84, 35, 255]],
];

/**
 * A heat map over the layer's source, from ArcGIS's `heatmap` renderer — its blur radius and its colour stops; the
 * weight field, when there is one, scaled by the largest value drawn.
 */
function wmHeatLayer(source, renderer) {
  const radius = Math.max(2, Number(renderer.blurRadius) || 24);
  const stops = Array.isArray(renderer.colorStops) && renderer.colorStops.length
    ? renderer.colorStops.map(s => [Number(s.ratio), s.color])
    : WM_HEAT_STOPS;
  // OpenLayers takes an evenly spaced gradient, so the stops are sampled at ten even ratios.
  const gradient = Array.from({ length: 10 }, (_, i) => {
    const at = i / 9;
    const next = stops.findIndex(([r]) => r >= at);
    const [r1, c1] = stops[Math.max(0, next)] || stops[stops.length - 1];
    const [r0, c0] = stops[Math.max(0, next - 1)] || stops[0];
    const t = r1 > r0 ? (at - r0) / (r1 - r0) : 0;
    const mix = j => Math.round(c0[j] + (c1[j] - c0[j]) * t);
    return `rgba(${mix(0)}, ${mix(1)}, ${mix(2)}, ${(mix(3) / 255).toFixed(3)})`;
  });
  let largest = 1;
  if (renderer.field) {
    source.on("change", () => {
      largest = Math.max(1, ...source.getFeatures().map(f => Number(f.get(renderer.field)) || 0));
    });
  }
  return new ol.layer.Heatmap({
    source,
    radius: Math.round(radius * 0.6),
    blur: radius,
    gradient,
    weight: renderer.field ? f => Math.max(0, Math.min(1, (Number(f.get(renderer.field)) || 0) / largest)) : () => 1,
  });
}


/** The field a pop-up's image comes from — `mediaInfos[0]` of type image whose address is one `{field}` — or null. */
function wmPopupImageField(popup) {
  const media = popup && Array.isArray(popup.mediaInfos) ? popup.mediaInfos.find(m => m && m.type === "image") : null;
  const url = media && media.value && media.value.sourceURL;
  const m = /^\s*\{([^}]+)\}\s*$/.exec(url || "");
  return m ? m[1].trim() : null;
}


// ADR-122: the pop-up panel shows the part its content mode uses, and typing text chooses Text.
wm$("layerTool").addEventListener("change", event => {
  const t = event.target;
  if (!(t instanceof HTMLInputElement) || !/^popMode-/.test(t.name)) return;
  const panel = t.closest(".lstyle");
  if (!panel) return;
  panel.classList.toggle("popmode-text", t.value === "text");
  panel.classList.toggle("popmode-elements", t.value === "elements");
  panel.classList.toggle("popmode-fields", t.value === "fields");
});
wm$("layerTool").addEventListener("input", event => {
  const t = event.target;
  if (!(t instanceof HTMLTextAreaElement) || t.dataset.popText === undefined || !t.value) return;
  const panel = t.closest(".lstyle");
  const text = panel && panel.querySelector(`input[name="popMode-${CSS.escape(t.dataset.popText)}"][value="text"]`);
  if (text && !text.checked) {
    text.checked = true;
    panel.classList.add("popmode-text");
    panel.classList.remove("popmode-fields", "popmode-elements");
  }
});
