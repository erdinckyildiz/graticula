/*
  Studio's dashboard runtime — ADR-320. The page around dashboard-core.js: it reads the item, draws the layout and each
  widget, asks each widget's layer through the layer's own REST with the viewer's own token, and carries selections from
  sources to targets. Everything is inside one function, leaving one global (GraticulaDashboardPage) for the designer,
  because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const D = window.GraticulaDashboard;
  const Arcade = window.GraticulaArcade || null;
  const $ = id => document.getElementById(id);
  const h = D.escapeHtml;
  const QUERY = new URLSearchParams(location.search);
  const ITEM_ID = (QUERY.get("id") || "").trim();
  const PHONE = window.matchMedia("(max-width: 760px)");
  /**
   * <b>Embedded, for the Experience runtime (ADR-361).</b> A page that marks its root `data-dashboard-embed` has no
   * dashboard of its own: nothing starts, and the page asks for widgets one at a time through `embed` and `drawInto`,
   * written in this runtime's own JSON. An experience's map, table, list and chart are drawn by the code that draws a
   * dashboard's, rather than by a second copy of it.
   */
  const EMBEDDED = document.documentElement.hasAttribute("data-dashboard-embed");

  // --------------------------------------------------------------------------------------------- the session

  let token = (() => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } })();

  /** Trades the browsing cookie for a token of this tab's own, as the map viewer does (ADR-023 §4c). */
  async function exchangeSession() {
    try {
      const r = await fetch("/rest/auth/session", { method: "POST", credentials: "same-origin" });
      if (!r.ok) return false;
      const body = await r.json();
      if (!body || typeof body.token !== "string" || !body.token) return false;
      token = body.token;
      try { sessionStorage.setItem("gis-token", token); } catch { /* private mode */ }
      return true;
    } catch { return false; }
  }

  /** An OpenLayers image fetched by `api`, so it carries this tab's token to this server; a failure is the image's error. */
  function imageThroughApi(img, src) {
    const el = img.getImage();
    api(src, null, { blob: true }).then(blob => {
      if (!(blob instanceof Blob)) throw new TypeError();
      const url = URL.createObjectURL(blob);
      el.addEventListener("load", () => URL.revokeObjectURL(url), { once: true });
      el.src = url;
    }).catch(() => { el.src = "data:,"; });
  }

  /** A vector tile's bytes, asked with this tab's token: a private service refuses the browser's own request. */
  const tileBytes = async url => (await api(url, null, { blob: true })).arrayBuffer();

  /**
   * A request to this server, answering the parsed body or throwing an Error carrying the server's sentence and status.
   * ArcGIS refusals arrive inside a 200 as `{ error }`, so both shapes fail here. A long query goes as a POST.
   */
  async function api(url, params = null, options = {}) {
    const headers = { Accept: "application/json" };
    // The session token is this server's and goes nowhere else. A dashboard's layer can name another server, and every
    // request used to carry the token there; only the page's connect-src kept it home (2026-12-15).
    let where = null;
    try { where = new URL(url, location.href); } catch { /* not an address */ }
    const own = !where || where.origin === location.origin;
    if (token && own) headers.Authorization = "Bearer " + token;
    let target = url;
    let init = { headers, method: options.method || "GET", credentials: own ? "same-origin" : "omit" };
    // A file sent to the server (an attachment, ADR-361 §5.35 step 30) goes as the multipart body it is.
    if (typeof FormData !== "undefined" && params instanceof FormData) { init.method = "POST"; init.body = params; params = null; }
    if (params) {
      const body = new URLSearchParams();
      for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null) body.set(k, String(v));
      const text = body.toString();
      if (init.method === "GET" && text.length + url.length < 1800) target = `${url}${url.includes("?") ? "&" : "?"}${text}`;
      else { init.method = "POST"; init.body = body; headers["Content-Type"] = "application/x-www-form-urlencoded"; }
    }
    let response;
    try {
      response = await fetch(target, init);
    } catch (e) {
      if (own) throw e;
      const failure = new Error(`its layer is on another server (${where.host})`);
      failure.elsewhere = where.host;
      throw failure;
    }
    if (options.blob && response.ok) return await response.blob();
    const raw = await response.text();
    let body = null;
    try { body = raw ? JSON.parse(raw) : null; } catch { /* not JSON */ }
    const envelope = body && typeof body === "object" && body.error;
    if (!response.ok || envelope) {
      const failure = new Error((envelope && envelope.message) || `${response.status} ${response.statusText || ""}`.trim());
      failure.status = (envelope && Number(envelope.code)) || response.status;
      throw failure;
    }
    return body;
  }

  // --------------------------------------------------------------------------------------------- the page state

  const state = {
    item: null,           // the portal item
    raw: null,            // the dashboard's JSON, which the designer edits in place
    model: null,          // D.read(raw)
    wiring: null,
    me: null,             // /rest/whoami
    manages: false,       // may change the item
    selections: {},       // source widget id -> selection
    extents: {},          // map widget id -> its visible area in WGS84, for `extentChanged` filters
    drawn: new Map(),     // widget id -> { widget, body, frame, draw }
    maps: new Map(),      // map widget id -> map context (promise)
    timers: [],
    designing: false,
    onSelectWidget: null, // the designer's hook: a widget frame clicked while designing
    onRendered: null,     // the designer's hook: the canvas was drawn again, to put its controls on it (ADR-354)
    onAddFirst: null,     // the designer's hook: Add on an empty canvas
  };

  /**
   * Record sets the page makes itself (ADR-361 §5.35): an experience's chart statistics, Search result, route, profile
   * statistics or track, by output id — `{ features: [{ attributes, geometry }], fields, idField, geometryType }`. A
   * widget whose dataset names `{ type: "xbPage", itemId }` reads them as it would read a layer.
   */
  const pageData = new Map();

  /** Holds a page output's records and redraws what reads them; the same records again redraw nothing. */
  function putPageData(id, data) {
    const next = { features: (data && data.features) || [], fields: (data && data.fields) || [], idField: (data && data.idField) || "OBJECTID",
      geometryType: (data && data.geometryType) || null };
    let key;
    try { key = JSON.stringify(next); } catch { key = String(Math.random()); }
    const held = pageData.get(id);
    if (held && held.key === key) return 0;
    pageData.set(id, { ...next, key });
    window.dispatchEvent(new CustomEvent("graticula-page-data", { detail: { id } }));
    if (!state.model) return 0;
    const readers = [...state.model.widgets.values()].filter(w => w.type !== "mapWidget" && state.drawn.has(w.id)
      && (w.datasets || []).some(d => d.source && d.source.type === "xbPage" && d.source.itemId === id));
    for (const w of readers) drawWidget(w);
    return readers.length;
  }

  /** A page output as a layer: its fields, and no address, since nothing is asked of a server for it. */
  function pageLayer(id) {
    const got = pageData.get(id) || { features: [], fields: [], idField: "OBJECTID" };
    const fields = got.fields.some(f => f.name === got.idField) ? got.fields : [{ name: got.idField, alias: got.idField, type: "esriFieldTypeOID" }, ...got.fields];
    return { got, layer: { url: "", page: id, info: { fields, objectIdField: got.idField, geometryType: got.geometryType }, definitionExpression: "", refreshInterval: 0, title: "" } };
  }

  /** A widget's dataset over a page output: as answerArcade answers a data expression's rows. */
  function answerPage(widget, entry) {
    const ds = entry.dataset;
    const { got, layer } = pageLayer(ds.source.itemId);
    const condition = D.datasetCondition(state.model, widget.id, ds.name, state.selections, { wiring: state.wiring, extents: state.extents });
    if (condition.waiting) return { waiting: condition.waiting, layer };
    const get = row => name => { const k = Object.keys(row).find(x => x.toLowerCase() === String(name).toLowerCase()); return k === undefined ? null : row[k]; };
    const test = FS && condition.where ? r => FS.sqlTest(condition.where, get(r)) : () => true;
    let features = got.features.filter(f => test(f.attributes || {}));
    if (entry.kind === "stat" || (ds.statistics && ds.statistics.length)) return { rows: D.clientStatistics(features, ds), layer };
    if (ds.orderBy && ds.orderBy.length) {
      const keys = ds.orderBy.map(o => { const [name, way] = String(o).trim().split(/\s+/); return { name, desc: /^desc$/i.test(way || "") }; });
      features = features.map((f, i) => ({ f, i })).sort((a, b) => {
        for (const k of keys) { const x = get(a.f.attributes)(k.name), y = get(b.f.attributes)(k.name); const c = x === y ? 0 : x === null ? -1 : y === null ? 1 : x < y ? -1 : 1; if (c) return k.desc ? -c : c; }
        return a.i - b.i;
      }).map(x => x.f);
    }
    if (ds.maxFeatures) features = features.slice(0, ds.maxFeatures);
    return { features, rows: features.map(f => f.attributes || {}), layer, idField: got.idField };
  }

  const items = new Map();
  const webmaps = new Map();
  const layerInfos = new Map();

  const cached = (map, key, make) => {
    if (!map.has(key)) map.set(key, make().catch(e => { map.delete(key); throw e; }));
    return map.get(key);
  };

  /** The titles of the items, of those named, that fewer people can open than something shared at `access`. */
  async function lessShared(ids, access) {
    const rank = a => ({ public: 3, org: 2, account: 2, shared: 1 }[a] || 0), wide = rank(access);
    if (!wide) return [];
    const all = await Promise.all([...new Set(ids)].filter(id => /^[A-Za-z0-9_-]{1,64}$/.test(id || "")).slice(0, 60).map(id => api(`/sharing/rest/content/items/${encodeURIComponent(id)}`, { f: "json" }).catch(() => null)));
    return all.filter(i => i && rank(i.access) < wide).map(i => i.title || i.id);
  }
  const itemOf = id => cached(items, id, () => api(`/sharing/rest/content/items/${encodeURIComponent(id)}`, { f: "json" }));
  const webmapOf = id => cached(webmaps, id, () => api(`/sharing/rest/content/items/${encodeURIComponent(id)}/data`, { f: "json" }));
  /** The other sites whose pages may be shown here (ADR-384 §5.4), read once; `mayShow` answers for one address. */
  let sites = [], sitesRead = null;
  const readSites = () => (sitesRead = sitesRead || api("/studio/content-origins.json").then(r => { sites = (r && r.origins) || []; return sites; }).catch(() => []));
  const mayShow = url => D.siteAllowed(sites, url, location.href);
  /** A page of this server, or of a site that may be shown, in a frame; another site's runs apart from this page. */
  function framed(url, title) {
    const f = document.createElement("iframe"), own = new URL(url, location.href).origin === location.origin;
    f.src = url; f.title = title; f.allow = "fullscreen";
    f.referrerPolicy = own ? "same-origin" : "strict-origin-when-cross-origin";
    if (!own) f.setAttribute("sandbox", "allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox allow-forms allow-presentation");
    return f;
  }
  const layerInfoOf = url => cached(layerInfos, url, () => api(url, { f: "json" }));

  /** Every operational layer of a web map, group layers opened, with their ids. */
  function operationalLayers(webmap) {
    const out = [];
    // A hidden group hides what is in it: its layers were drawn as if it were on until ADR-384.
    const walk = (layers, hidden) => {
      for (const l of layers || []) {
        if (!l || typeof l !== "object") continue;
        if (Array.isArray(l.layers) && l.layerType === "GroupLayer") walk(l.layers, hidden || l.visibility === false);
        else out.push(hidden && l.visibility !== false ? { ...l, visibility: false } : l);
      }
    };
    walk(webmap && webmap.operationalLayers, false);
    return out;
  }

  /** An operational layer's query address: its own URL, with layer 0 when it names a whole service. */
  function layerUrl(url, layerId) {
    const u = String(url || "").replace(/\/+$/, "");
    if (/\/(FeatureServer|MapServer)$/i.test(u)) return `${u}/${layerId ?? 0}`;
    return u;
  }

  /**
   * The layer a data source names (ADR-320 §5.4): `{ url, info, definitionExpression, refreshInterval }`. An item
   * layer through the item's `url`; a map layer through the web map's operational layer.
   */
  async function layerFor(source) {
    if (source && source.type === "xbPage") return pageLayer(source.itemId).layer;
    // A sublayer of a web map's layer (17 items of the 2026-12-14 corpus): a map image layer's sublayer, or a layer of
    // a group, `sublayerId` naming it. Before, it fell through to "the item has no service address".
    if (source.type === "sublayerDataSource") {
      const webmap = await webmapOf(source.itemId);
      const all = [];
      const walk = layers => { for (const l of layers || []) { if (!l || typeof l !== "object") continue; all.push(l); if (Array.isArray(l.layers)) walk(l.layers); } };
      walk(webmap && webmap.operationalLayers);
      const op = all.find(l => l.id === source.layerId);
      if (!op) throw new Error(`The map has no layer "${source.layerId}" that can be read here.`);
      const inner = Array.isArray(op.layers) ? op.layers.find(l => String(l.id) === String(source.sublayerId)) : null;
      const base = (inner && inner.url) || op.url;
      if (!base) throw new Error(`The map's layer "${op.title || source.layerId}" has no service address.`);
      const u = String(base).replace(/\/+$/, "");
      const url = inner && inner.url ? u : /\/(FeatureServer|MapServer)$/i.test(u) ? `${u}/${source.sublayerId ?? 0}` : u;
      const def = ((inner && inner.layerDefinition) || {}).definitionExpression || "";
      return { url, info: await layerInfoOf(url), definitionExpression: def, refreshInterval: Number(op.refreshInterval) || 0, title: (inner && inner.title) || op.title || "",
        popupInfo: (inner && inner.popupInfo) || null, formInfo: (inner && inner.formInfo) || null };
    }
    if (!source) throw new Error("This dataset names no data source.");
    // The Dashboards app writes `layerDataSource` for both a web map's layer (`itemId` the map's, `layerId` the operational
    // layer's id, a string) and a layer chosen with *Browse all layers* (`itemId` the feature layer item's, `layerId` its
    // number) — observed 2026-12-09, version 4.33.0 (ADR-320 condition 3). Which one it is, the item's type says.
    if (source.type === "layerDataSource" && source.itemId && !source.ownerId) {
      const item = await itemOf(source.itemId);
      if (item && item.type !== "Web Map" && item.url) {
        const url = layerUrl(item.url, source.layerId);
        return { url, info: await layerInfoOf(url), definitionExpression: "", refreshInterval: 0, title: item.title || "" };
      }
    }
    if (source.type === "layerDataSource") {
      const mapId = source.itemId || (state.model.widgets.get(source.ownerId) || { raw: {} }).raw.itemId;
      if (!mapId) throw new Error("This widget reads a map layer, but no map names it.");
      const webmap = await webmapOf(mapId);
      // A web map's table (`tables`) is read as its layers are: a form with no location question publishes one (UX review 48).
      const op = operationalLayers(webmap).find(l => l.id === source.layerId)
        || ((webmap && Array.isArray(webmap.tables)) ? webmap.tables : []).find(l => l && l.id === source.layerId);
      if (!op || !op.url) throw new Error(`The map has no layer "${source.layerId}" that can be read here.`);
      const url = layerUrl(op.url, op.layerId);
      return { url, info: await layerInfoOf(url), definitionExpression: (op.layerDefinition || {}).definitionExpression || "",
        refreshInterval: Number(op.refreshInterval) || 0, title: op.title || "", popupInfo: op.popupInfo || null,
        formInfo: op.formInfo || null };
    }
    const item = await itemOf(source.itemId);
    if (!item || !item.url) throw new Error(`The item ${source.itemId} has no service address.`);
    const url = layerUrl(item.url, source.layerId);
    return { url, info: await layerInfoOf(url), definitionExpression: "", refreshInterval: 0, title: item.title || "" };
  }

  const fieldOf = (info, name) => ((info && info.fields) || []).find(f => String(f.name).toLowerCase() === String(name || "").toLowerCase()) || null;

  /** A row's value by field name, whatever case the server answered it in. */
  function valueOf(row, name) {
    if (!row) return null;
    if (Object.prototype.hasOwnProperty.call(row, name)) return row[name];
    const key = Object.keys(row).find(k => k.toLowerCase() === String(name).toLowerCase());
    return key === undefined ? null : row[key];
  }

  /**
   * Answers one plan entry of a widget: `{ rows, features, layer, waiting }`. A statistic entry answers rows; a feature
   * entry answers features (with their geometries when `geometry`); a static one a row with its number as `value`.
   */
  async function answer(widget, entry, options = {}) {
    const ds = entry.dataset;
    if (entry.kind === "static") return { rows: [{ value: Number(ds.data) }], static: true };
    if (entry.kind === "arcade") return answerArcade(widget, entry);
    if (ds.source && ds.source.type === "xbPage") return answerPage(widget, entry);
    const layer = await layerFor(ds.source);
    const condition = D.datasetCondition(state.model, widget.id, ds.name, state.selections, { wiring: state.wiring, extents: state.extents });
    if (condition.waiting) return { waiting: condition.waiting, layer };
    const where = D.and(layer.definitionExpression, condition.where);
    if (entry.kind === "stat" && !ds.clientSide) {
      const params = D.statisticQuery(ds, where);
      Object.assign(params, D.spatialFilter(condition.envelope, condition.shape));
      const body = await api(`${layer.url}/query`, params);
      return { rows: (body.features || []).map(f => f.attributes || {}), layer };
    }
    const params = D.featureQuery(ds, where, { geometry: !!options.geometry, envelope: condition.envelope, shape: condition.shape, ceiling: state.model.maxPaginationRecords });
    if (entry.kind === "stat") params.outFields = "*";
    const body = await api(`${layer.url}/query`, params);
    const features = body.features || [];
    if (entry.kind === "stat") return { rows: D.clientStatistics(features, ds), layer };
    return { features, rows: features.map(f => f.attributes || {}), layer, idField: body.objectIdFieldName || (layer.info && layer.info.objectIdField) || "OBJECTID" };
  }

  // --------------------------------------------------------------------------------------------- data expressions

  const FS = window.GraticulaArcadeFeatureSets || null;
  const expressionRuns = new Map(); // arcade item id -> { at, promise }

  /**
   * A layer a data expression reads with FeatureSetByPortalItem (ADR-320 condition 4): found by its item id on this
   * portal — whatever portal the script names, since a dashboard brought here has its ids pointed here (INFERRED) — and
   * read through the layer's own query with the viewer's own token, page by page, at most FS.RECORD_CAP records.
   */
  async function fetchFeatureSet(request) {
    const item = await itemOf(request.itemId);
    if (!item || !item.url) throw new Error(`The data expression reads the item ${request.itemId}, which has no layer here.`);
    const url = layerUrl(item.url, request.layerId);
    const info = await layerInfoOf(url);
    const where = request.where || "1=1";
    // D-536: what the script asked the layer itself — a count, or one statistics query over every feature.
    if (request.countOnly) {
      const answer = await api(`${url}/query`, { f: "json", where, returnCountOnly: "true" });
      return { fields: info.fields || [], features: [], count: Number(answer.count) || 0, truncated: false };
    }
    if (request.statistics) {
      const outStatistics = request.statistics.outStatistics.map(s => ({ ...s, onStatisticField: s.onStatisticField || info.objectIdField || "objectid" }));
      const answer = await api(`${url}/query`, { f: "json", where, returnGeometry: "false",
        groupByFieldsForStatistics: request.statistics.groupBy.join(","), outStatistics: JSON.stringify(outStatistics) });
      return { fields: [...(info.fields || []), ...((answer && answer.fields) || [])], features: (answer && answer.features) || [],
        geometryType: null, truncated: false };
    }
    const features = [];
    let truncated = false;
    const outFields = request.fields.includes("*") ? "*" : [...new Set([...request.fields, info.objectIdField].filter(Boolean))].join(",");
    for (let offset = 0; offset < FS.RECORD_CAP;) {
      const page = await api(`${url}/query`, { f: "json", where, outFields, returnGeometry: request.geometry ? "true" : "false",
        outSR: "4326", resultOffset: String(offset), resultRecordCount: String(Math.min(2000, FS.RECORD_CAP - offset)),
        orderByFields: info.objectIdField || "" });
      const got = page.features || [];
      features.push(...got);
      offset += got.length;
      if (!page.exceededTransferLimit || !got.length) break;
      if (offset >= FS.RECORD_CAP) truncated = true;
    }
    return { fields: info.fields || [], features, geometryType: info.geometryType || null, truncated };
  }

  /** A data expression's FeatureSet, run once for every widget that reads it within ten seconds. */
  function expressionRows(itemId) {
    const held = expressionRuns.get(itemId);
    if (held && Date.now() - held.at < 10000) return held.promise;
    const entry = state.model.arcadeItems.get(itemId);
    if (!entry || typeof entry.script !== "string") return Promise.reject(new Error("Its data expression is not in this dashboard."));
    const promise = FS.runDataExpression(Arcade, entry.script, fetchFeatureSet, { pushDown: true });
    expressionRuns.set(itemId, { at: Date.now(), promise });
    promise.catch(() => expressionRuns.delete(itemId));
    return promise;
  }

  /**
   * A widget's dataset over a data expression: the expression's rows, then the dataset's own filter and every selection
   * aimed at it as SQL on those rows, its statistics computed here, its order and its count — what a layer's query
   * would have answered, so the widget draws as it does over a layer.
   */
  async function answerArcade(widget, entry) {
    const ds = entry.dataset;
    let got;
    try {
      got = await expressionRows(ds.source.itemId);
    } catch (e) {
      throw new Error(`Its data expression could not run: ${e.message || e}`);
    }
    const condition = D.datasetCondition(state.model, widget.id, ds.name, state.selections, { wiring: state.wiring, extents: state.extents });
    if (condition.waiting) return { waiting: condition.waiting };
    const info = { fields: got.fields, objectIdField: (got.fields.find(f => f.type === "esriFieldTypeOID") || {}).name || "ROW__ID" };
    const layer = { url: null, info, definitionExpression: "", refreshInterval: 0, title: "" };
    const get = row => name => { const k = Object.keys(row).find(x => x.toLowerCase() === String(name).toLowerCase()); return k === undefined ? null : row[k]; };
    let rows = got.rows.filter(r => FS.sqlTest(condition.where, get(r)));
    const held = state.drawn.get(widget.id);
    if (held) held.truncated = got.truncated;
    if (ds.statistics.length) return { rows: D.clientStatistics(rows, ds), layer };
    if (ds.orderBy.length) {
      const keys = ds.orderBy.map(o => { const [name, way] = String(o).trim().split(/\s+/); return { name, desc: /^desc$/i.test(way || "") }; });
      rows = rows.map((r, i) => ({ r, i })).sort((a, b) => {
        for (const k of keys) { const x = get(a.r)(k.name), y = get(b.r)(k.name); const c = x === y ? 0 : x === null ? -1 : y === null ? 1 : x < y ? -1 : 1; if (c) return k.desc ? -c : c; }
        return a.i - b.i;
      }).map(x => x.r);
    }
    if (ds.maxFeatures) rows = rows.slice(0, ds.maxFeatures);
    return { features: rows.map(r => ({ attributes: r })), rows, layer, idField: info.objectIdField };
  }

  /** The first statistic of an answer: the dataset's first out-statistic field of its first row. */
  function firstStatistic(result, dataset) {
    const row = result && result.rows && result.rows[0];
    if (!row) return null;
    if (result.static) return row.value;
    const name = (dataset.statistics[0] || {}).outStatisticFieldName || "value";
    const v = valueOf(row, name);
    return v === null || v === undefined ? null : Number(v);
  }

  // --------------------------------------------------------------------------------------------- values as text

  // No locale named: i18n.js writes such dates in the page's language and such numbers in the reader's number style;
  // naming the browser's language wrote 12/24/2025 on a Turkish page beside 3,25 (ADR-361 ux review 29).
  const LOCALE = undefined;

  /** The `{item/…}` and `{app/…}` placeholders of this dashboard's item (observed in 4.33.0 headers and rich text). */
  const itemContext = () => D.itemContext(state.item, LOCALE, (state.raw && state.raw.timeZone) || Intl.DateTimeFormat().resolvedOptions().timeZone);

  /** A field's value as the reader reads it: dates as dates, numbers grouped, coded values by their names. */
  function displayValue(info, name, value, format = null, label = null) {
    if (value === null || value === undefined) return "";
    const f = fieldOf(info, name);
    const coded = f && f.domain && f.domain.type === "codedValue" ? (f.domain.codedValues || []).find(c => c.code === value) : null;
    if (coded) return coded.name;
    if (f && /Date|Timestamp/.test(f.type || "") && Number.isFinite(Number(value))) {
      const d = new Date(Number(value));
      return f.type === "esriFieldTypeDateOnly" ? d.toLocaleDateString(LOCALE) : d.toLocaleString(LOCALE);
    }
    if (typeof value === "number") {
      // A whole number in a year field is written 1970, not 1,970 (D.isYearField says which fields).
      if (Number.isInteger(value) && D.isYearField({ ...(f || {}), name, label })) return D.formatNumber(value, { ...(format || {}), useGrouping: false }, state.model.prefixes, LOCALE);
      return D.formatNumber(value, format || { maximumFractionDigits: 3 }, state.model.prefixes, LOCALE);
    }
    return String(value);
  }

  /**
   * A chart mark's accessible name: the category field's alias and the category, then the value with what it counts —
   * "Floors 2, 1 feature", "Use Office, Area 1,200" — not "2: 1", which says neither (UX review of 2026-12-10). A count
   * says features, since the layer's own noun for one of its features is not known; another statistic is named by the
   * field it is taken of.
   */
  function markNamer(widget, info, spec, fmt) {
    const main = widget.datasets.find(d => d.name === "main") || widget.datasets[0];
    const statistics = (main && main.statistics) || [];
    const stat = statistics.find(st => st.outStatisticFieldName === spec.valueField) || statistics[0] || null;
    const alias = name => { const f = fieldOf(info, name); return (f && f.alias) || name || ""; };
    const category = spec.categoryField ? alias(spec.categoryField) : "";
    const counted = !!stat && /^count$/i.test(stat.statisticType || "");
    const measured = !counted && stat && stat.onStatisticField ? alias(stat.onStatisticField) : !stat && spec.valueField ? alias(spec.valueField) : "";
    return (label, value, extra = "") => {
      const what = counted ? `${fmt(value)} ${value === 1 ? "feature" : "features"}` : measured ? `${measured} ${fmt(value)}` : fmt(value);
      return `${category ? `${category} ` : ""}${label}${extra}, ${what}`;
    };
  }

  // --------------------------------------------------------------------------------------------- saying things

  /** `own`: a sentence a page embedding this runtime should say too — the answer to its reader's own key (ADR-361 §5.20). */
  function say(text, bad = false, own = false) {
    const p = $("dbSays");
    if (!p) { if (EMBEDDED && typeof state.onSay === "function") state.onSay(text, bad, own); return; }
    p.textContent = text;
    p.classList.toggle("bad", !!bad);
  }

  /**
   * A page that cannot be opened — a dashboard, a story, an experience or an app — says why in its middle, with what to
   * do next: a heading, a sentence, and Sign in, which comes back here, or Try again. A line at the foot of an empty
   * page was read by nobody (ux review, ADR-384 condition 1).
   */
  function closed({ title, words = "", act = "" }, host = document.body) {
    if (!document.getElementById("gwall-css")) {
      const css = document.createElement("style");
      css.id = "gwall-css";
      css.textContent = `.gwall{box-sizing:border-box;min-height:min(100%,100dvh);display:flex;flex-direction:column;align-items:center;justify-content:center;gap:12px;padding:32px 20px;text-align:center;font:16px/1.5 "IBM Plex Sans",system-ui,sans-serif;background:#fff;color:#101826}
body>.gwall,#xbApp>.gwall{min-height:100dvh}
.gwall h1{font-weight:600;font-size:24px;line-height:1.3;margin:0;max-width:32ch;overflow-wrap:anywhere}.gwall p{margin:0;max-width:52ch;color:#4a5567;overflow-wrap:anywhere}
.gwall :is(a,button){font:inherit;font-weight:600;display:inline-flex;align-items:center;min-height:44px;padding:4px 22px;border:0;border-radius:5px;background:#1257c2;color:#fff !important;text-decoration:none;cursor:pointer;margin-block-start:8px}
.gwall :is(a,button):focus-visible{outline:2px solid #101826;outline-offset:2px}
:root[data-theme=dark] .gwall{background:#0a1120;color:#e6ebf4}:root[data-theme=dark] .gwall p{color:#9aa7bd}:root[data-theme=dark] .gwall :is(a,button):focus-visible{outline-color:#e6ebf4}`;
      document.head.append(css);
    }
    const main = document.createElement(host.closest("main") ? "div" : "main"), head = document.createElement("h1"), says = document.createElement("p");
    main.className = "gwall";
    head.tabIndex = -1;
    head.style.outline = "none";
    head.textContent = title;
    // Until now the page had the name of what it opens; a page that opens nothing is named by why.
    if (host === document.body || host.id === "xbApp") document.title = `${window.GraticulaI18n ? window.GraticulaI18n.t(title) : title} · Graticula`;
    says.textContent = words;
    main.append(head);
    if (words) main.append(says);
    if (act === "signin") {
      const a = document.createElement("a");
      a.href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
      a.textContent = "Sign in";
      main.append(a);
    } else if (act === "again") {
      const b = document.createElement("button");
      b.type = "button";
      b.textContent = "Try again";
      b.addEventListener("click", () => location.reload());
      main.append(b);
    }
    host.replaceChildren(main);
    // Read by a screen reader once the page is there; inside another page the focus stays where its reader is.
    if (window.top === window.self) head.focus({ preventScroll: true });
    return main;
  }
  /** What `closed` says of an item that could not be read: not shared, not here, or something that may pass. */
  function closedFor(e, me) {
    const known = !!(me && me.authenticated);
    if ([401, 403, 498, 499].includes(e.status)) return known
      ? { title: "This page is not shared with you", words: "Ask its owner to share it with you, or with a group you are in." }
      : { title: "Sign in to open this page", words: "It was deleted, or it is not shared publicly.", act: "signin" };
    if ([400, 404].includes(e.status)) return known
      ? { title: "There is nothing at this address", words: "It was deleted, it is not shared with you, or its address is not complete." }
      : { title: "There is nothing at this address", words: "It was deleted, it is not shared publicly, or its address is not complete.", act: "signin" };
    return { title: "This page could not be opened", words: e.status ? `The server answered: ${e.message}` : "The server did not answer. Check your connection.", act: "again" };
  }

  /** Why a request failed, as a sentence for the widget it failed in. */
  function why(error) {
    // In a story the reader has no widgets and no dashboard: a map they may not open is said to be that.
    if (error && document.body.classList.contains("story")) {
      if (error.elsewhere) return `A layer of this map is on another server (${error.elsewhere}), which this page does not read.`;
      if (error.status === 401 || error.status === 498 || error.status === 499) return "Sign in to see this map: it is not shared with everyone.";
      if (error.status === 403 || /does not exist or is inaccessible/i.test(error.message || "")) return "This map is not shared with you.";
    }
    // The page connects only to this server (its connect-src), so a layer on another one, an ArcGIS Online layer for
    // one, is never asked. Saying "sign in" or "not shared" there sent people looking for a permission that is not it.
    if (error && error.elsewhere) return `Its layer is on another server (${error.elsewhere}), and this dashboard reads layers only from this server.`;
    if (error && (error.status === 401 || error.status === 498 || error.status === 499)) return "Sign in to see this: its layer is not shared with everyone.";
    if (error && error.status === 403) return "You do not have access to this widget's layer, so it is not shown to you.";
    if (error && error.status === 404) return "Its layer was not found on this server.";
    // The portal answers an item it will not show a reader as one that does not exist, inside a 400, as ArcGIS does.
    if (error && /does not exist or is inaccessible/i.test(error.message || "")) return "Its layer does not exist, or is not shared with you.";
    return `It could not be read: ${String((error && error.message) || "the server did not answer").replace(/\.+$/, "")}.`;
  }

  // --------------------------------------------------------------------------------------------- starting

  /**
   * Studio's bar as the map viewer draws it (UX review D7): Sign in for a reader who is not, the account for one who
   * is, and Organization for the readers the console shows it to.
   */
  function drawStudioBar() {
    const me = state.me || {};
    const privileges = new Set(me.privileges || []);
    const organization = ["admin:manageMembers", "admin:manageRoles", "admin:manageSecurity", "admin:manageServer"];
    for (const a of document.querySelectorAll(".navOrganization")) a.hidden = !organization.some(p => privileges.has(p));
    const signIn = $("dbSignIn");
    signIn.hidden = !!me.authenticated;
    for (const a of document.querySelectorAll(".dbMenuSignIn")) a.hidden = !!me.authenticated;
    const account = $("dbAccount");
    account.hidden = !me.authenticated;
    if (me.authenticated && me.name) {
      account.textContent = me.name;
      account.href = `/studio/user/${encodeURIComponent(me.name)}`;
      account.setAttribute("aria-label", `Your profile, ${me.name}`);
    }
  }

  async function start() {
    // Inside another page the dashboard is shown alone: Studio's bar belongs to the page around it.
    if (window.top !== window.self) document.documentElement.dataset.framed = "true";
    if (!ITEM_ID || !/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) {
      say("This page opens a dashboard: its address needs ?id= and the dashboard item's id.", true);
      return;
    }
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    if (state.me && state.me.authenticated && !token) await exchangeSession();
    drawStudioBar();

    try {
      state.item = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}`, { f: "json" });
    } catch (e) {
      say("");
      $("dbHead").style.display = "none";
      closed(closedFor(e, state.me), $("dbMain"));
      return;
    }
    if (state.item.type !== "Dashboard") {
      say(`This item is a ${state.item.type || "different kind of item"}, not a dashboard.`, true);
      return;
    }
    const itemLink = $("dbItem");
    itemLink.href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    itemLink.hidden = !(state.me && state.me.authenticated);

    try {
      state.raw = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/data`, { f: "json" });
    } catch (e) {
      say(`The dashboard's content could not be read: ${e.message}`, true);
      return;
    }
    if (!state.raw || typeof state.raw !== "object") state.raw = D.blankDashboard(state.item.title);
    // As it was read, so that a saving can tell whether somebody else wrote it since.
    state.read = JSON.parse(JSON.stringify(state.raw));

    try {
      const doc = await api(`/content/documents/${encodeURIComponent(ITEM_ID)}`);
      state.manages = !!(doc && doc.manages);
    } catch { state.manages = false; }

    const edit = $("dbEdit");
    edit.hidden = !state.manages;

    render();
    window.addEventListener("hashchange", syncMode);
    syncMode();
  }

  /** The designer is open when the address says `mode=edit`, as ArcGIS's designer is addressed, and the reader may change it. */
  function syncMode() {
    const wants = /(^|[#&])mode=edit\b/.test(location.hash) || QUERY.get("mode") === "edit";
    const open = wants && state.manages && typeof window.GraticulaDashboardDesigner === "object";
    if (wants && !state.manages && state.item) say("Only whoever may change this dashboard can edit it; it is open to read.");
    if (!open && state.designing && window.GraticulaDashboardDesigner && window.GraticulaDashboardDesigner.isDirty()) {
      // Back (or anything else that drops `mode=edit`) with unsaved changes asks first (UX review D1); kept, the address
      // gets its `mode=edit` back, and left, the page is read again so that nothing unsaved is shown as if it were saved.
      if (!window.confirm("Leave the designer without saving? Your changes are lost.")) {
        history.pushState(null, "", `${location.pathname}${location.search}#mode=edit`);
        return;
      }
      window.GraticulaDashboardDesigner.discard();
      location.reload();
      return;
    }
    if (open !== state.designing) {
      state.designing = open;
      document.body.classList.toggle("designing", open);
      $("dbEdit").hidden = open || !state.manages;
      if (open) window.GraticulaDashboardDesigner.open(page);
      else if (window.GraticulaDashboardDesigner) window.GraticulaDashboardDesigner.close(page);
      render();
    }
  }

  // --------------------------------------------------------------------------------------------- drawing

  /**
   * Draws the whole dashboard from `state.raw`. Called on load, after every designer edit, and when the designer opens
   * or closes. Selections whose source still exists are kept.
   */
  function render() {
    for (const t of state.timers) clearInterval(t);
    state.timers = [];
    state.drawn.clear();
    state.maps.clear();
    // A phone draws the dashboard's mobile view if it has one; the designer always edits the desktop's.
    state.model = D.read(state.raw, { mobile: PHONE.matches && !state.designing });
    state.wiring = D.wiring(state.model);
    for (const id of Object.keys(state.selections)) if (!D.sourceOf(state.model, id)) delete state.selections[id];
    // The page address's parameters (13 items of the corpus) select before anything draws, so nothing queries twice.
    if (!state.designing) Object.assign(state.selections, addressNow().ready);

    const m = state.model;
    // <b>The dashboard's own theme wins</b> (UX review R6; INFERRED, ADR-320 §7 (l)): its author chose its colours for it,
    // as ArcGIS Dashboards draws an item in the theme the item names whatever the viewer's portal theme is. Authored text
    // colours are still guarded against the surface (`readable`).
    if (m.theme) document.documentElement.dataset.theme = m.theme;
    const context = itemContext();
    const title = (m.header && m.header.title ? m.header.title : state.item.title || "Dashboard").replace(/\{((?:item|app)\/[A-Za-z]+)\}/g, (all, k) => (k in context ? String(context[k]) : all));
    // The author's title and subtitle, not the page's words (ADR-349 §3); marked before the text is put in.
    $("dbTitle").setAttribute("translate", "no");
    $("dbSubtitle").setAttribute("translate", "no");
    $("dbTitle").textContent = D.stripTags(title) || state.item.title || "Dashboard";
    document.title = `${$("dbTitle").textContent} · Graticula`;
    const sub = m.header && m.header.subtitle ? D.stripTags(m.header.subtitle) : "";
    $("dbSubtitle").textContent = sub;
    $("dbSubtitle").hidden = !sub;
    drawHeaderExtras(m);
    applyTheme(m);
    if (!state.designing && m.splash && !state.splashShown) { state.splashShown = true; showSplash(m.splash); }

    // What the reader of the JSON should know is the author's business, not the viewer's (UX review R12).
    const notices = state.designing ? [...m.notices] : [];
    const notes = $("dbNotices");
    notes.textContent = notices.join(" ");
    notes.hidden = !notices.length;

    // The header's selectors in the header. The side panel's at the side of a wide screen, as the app draws them; on a
    // phone with the header's, behind its Filters button (D-509). Before 2026-12-14 they were always in the header, where
    // three selectors took 300 px above the first widget (fixture check of 2026-12-14).
    const header = $("dbHeaderSelectors");
    header.innerHTML = "";
    const sideHere = !!(m.side && m.side.selectors.length && !PHONE.matches);
    const headerIds = [...(m.header ? m.header.selectors : []), ...(m.side && !sideHere ? m.side.selectors : [])];
    for (const id of headerIds) header.appendChild(frameFor(m.widgets.get(id), true));
    const side = $("dbSide");
    side.innerHTML = "";
    side.hidden = !sideHere;
    $("dbMain").classList.toggle("withSide", sideHere);
    if (sideHere) {
      side.setAttribute("aria-label", D.stripTags(m.side.title) || "Filters");
      if (m.side.caption) side.insertAdjacentHTML("beforeend", `<div class="dbSideCaption">${D.sanitizeHtml(m.side.caption)}</div>`);
      for (const id of m.side.selectors) side.appendChild(frameFor(m.widgets.get(id), true));
    }
    // The phone's Filters button counts every selector it holds; a selector at the side counts too, for Clear.
    state.headerIds = [...headerIds, ...(sideHere ? m.side.selectors : [])];
    $("dbFiltersToggle").hidden = !headerIds.length;

    const host = $("dbLayout");
    host.innerHTML = "";
    if (m.layout) host.appendChild(drawLayout(m.layout));
    if (m.unplaced.length) {
      const rest = document.createElement("div");
      rest.className = "dbStack col dbUnplaced";
      rest.setAttribute("aria-label", "Widgets the layout does not place");
      for (const id of m.unplaced) rest.appendChild(cell(frameFor(m.widgets.get(id)), 1, null));
      host.appendChild(rest);
    }
    // One widget alone fills the phone's screen below the header (UX review of 2026-12-10); --db-top is where it starts.
    const fixedCells = host.querySelectorAll(".dbCell.fixed");
    if (fixedCells.length === 1) {
      const only = fixedCells[0];
      only.classList.add("dbOnly");
      const place = () => only.style.setProperty("--db-top", `${Math.max(0, only.getBoundingClientRect().top + window.scrollY)}px`);
      requestAnimationFrame(place);
      if (!state.onlyResize) { state.onlyResize = true; window.addEventListener("resize", () => { const o = $("dbLayout").querySelector(".dbOnly"); if (o) o.style.setProperty("--db-top", `${Math.max(0, o.getBoundingClientRect().top + window.scrollY)}px`); }); }
    }
    // A new dashboard's layout is an empty stack, so emptiness is no widget at all (second design review D12).
    // While designing, a body emptied of widgets also gets the Add, even with selectors left in the header or side panel.
    if (!m.widgets.size || (state.designing && !host.querySelector(".dbWidget, .dbTabs"))) {
      host.innerHTML = state.designing
        ? `<div class="dbEmpty"><p>${m.widgets.size ? "Nothing in the body of this dashboard yet." : "This dashboard is empty."}</p><button type="button" class="primary" id="dbEmptyAdd">Add a widget</button></div>`
        : `<p class="dbState">This dashboard has no widgets yet.</p>`;
      $("dbEmptyAdd")?.addEventListener("click", e => { if (typeof state.onAddFirst === "function") state.onAddFirst(e.currentTarget); });
    }
    if (state.designing && typeof state.onRendered === "function") state.onRendered();

    $("dbRefresh").hidden = !m.widgets.size;
    updateClear();

    const all = [...m.widgets.values()];
    // While designing, the canvas says it is empty and offers Add; the status says nothing more (third design review).
    if (!all.length) { say(""); scheduleRefresh(); return; }
    // Every edit in the designer redraws the dashboard. Announcing each redraw's load put "Loading the dashboard…" and
    // "Dashboard loaded." around every move, copy, delete and undo, and NVDA read them over what the designer had just
    // said (NVDA pass, ADR-354). After the first load a designer's redraw speaks only when a widget failed.
    const quiet = state.designing && state.loadedOnce;
    if (!quiet) say("Loading the dashboard…");
    loadAll(all).then(results => {
      state.loadedOnce = true;
      if (!quiet || results.includes(false)) say(loadedSentence(results), results.includes(false));
      if (!state.designing) followAddress(true);
    });
    scheduleRefresh();
  }

  /**
   * The header as its author made it (research/dashboards-corpus.md): its colours (79 items), its logo with the link
   * around it (68), and its menu of links (34), opened from a Links button rather than from a glyph nobody can name.
   */
  function drawHeaderExtras(m) {
    const head = $("dbHead");
    const colours = (m.header && m.header.colours) || {};
    head.style.background = colours.background ? safeColour(colours.background) : "";
    // An author's text colour is kept where it reads on the header as drawn here. A white title written over a
    // background image (which this page does not draw) would be white on white: below 4.5:1 for text and 3:1 for the
    // title it falls back to the theme's ink, the rule widgets follow (UX review R6).
    let ground = "";
    for (let el = head; el && !ground; el = el.parentElement) {
      const c = getComputedStyle(el).backgroundColor;
      if (c && !/^rgba\([^)]*,\s*0\)$/.test(c) && c !== "transparent") ground = c;
    }
    const readable = (colour, minimum) => (colour ? D.readableColour(safeColour(colour), ground || "rgb(255, 255, 255)", "", minimum) : "");
    head.style.color = readable(colours.text, 4.5);
    $("dbTitle").style.color = readable(colours.title, 3);
    head.classList.toggle("authored", !!colours.background);
    $("dbLogo")?.remove();
    const logo = m.header && m.header.logo;
    if (logo) {
      const img = document.createElement("img");
      img.src = logo.src;
      img.alt = "";
      img.className = "dbLogoImg";
      img.referrerPolicy = "no-referrer";
      img.onerror = () => img.closest("#dbLogo")?.remove();
      const holder = document.createElement(logo.href ? "a" : "span");
      holder.id = "dbLogo";
      if (logo.href) { holder.href = logo.href; holder.target = "_blank"; holder.rel = "noopener noreferrer"; holder.setAttribute("aria-label", "The dashboard's logo, opens its link in a new tab"); }
      holder.appendChild(img);
      $("dbTitleBox").before(holder);
    }
    $("dbLinks")?.remove();
    const links = (m.header && m.header.menuLinks) || [];
    if (links.length) {
      const box = document.createElement("details");
      box.id = "dbLinks";
      box.innerHTML = `<summary class="btn">Links</summary><ul>${links.map(l => `<li><a href="${h(l.url)}" target="_blank" rel="noopener noreferrer">${h(l.label)}</a></li>`).join("")}</ul>`;
      box.addEventListener("keydown", e => { if (e.key === "Escape" && box.open) { box.open = false; box.querySelector("summary").focus(); } });
      $("dbActions").prepend(box);
    }
  }

  const OVERRIDE_VARS = { dashboardBackgroundColor: "--db-page", elementBackgroundColor: "--db-element", elementOutlineColor: "--db-outline",
    textColor: "--db-text", tabBorderColor: "--db-tab-border", activeTabBorderColor: "--db-tab-active", inactiveTabBorderColor: "--db-tab-inactive",
    inactiveTabTextColor: "--db-tab-text" };
  const THEME_VARS = [...new Set([...Object.values(OVERRIDE_VARS), "--db-muted", "--db-link", "--db-danger", "--db-tab-active-text"])];
  const themeResources = new Map();

  /**
   * The dashboard's look: the theme kept as its resource (`themes/{id}.json`, 114 of 521 corpus items) with its colours,
   * corners and spacing, then the author's overrides (67 items) over it. Where an item names no corners they are soft,
   * by owner decision of 2026-12-16 (ArcGIS's own default is square), and the spacing is the default (ADR-355 §5.8).
   * Square, soft or round named by the author is drawn as named.
   */
  function applyTheme(m) {
    const paint = t => {
      const root = document.documentElement;
      for (const name of THEME_VARS) root.style.removeProperty(name);
      if (t && t.mode && !m.theme) root.dataset.theme = t.mode;
      for (const [name, value] of Object.entries((t && t.vars) || {})) root.style.setProperty(name, safeColour(value));
      root.dataset.dbCorners = (t && t.corners) || "soft";
      root.dataset.dbSpacing = (t && t.spacing) || "default";
      const o = m.themeOverrides || {};
      for (const [key, name] of Object.entries(OVERRIDE_VARS)) if (o[key]) root.style.setProperty(name, safeColour(o[key]));
    };
    const id = m.themeResource;
    if (!id) { paint(null); return; }
    if (!themeResources.has(id)) {
      themeResources.set(id, api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/resources/themes/${encodeURIComponent(id)}.json`)
        .then(json => D.themeFromResource(json)).catch(() => null));
    }
    const pending = themeResources.get(id);
    paint(pending.settled || null);
    pending.then(t => { pending.settled = t; if (state.model === m) paint(t); });
  }

  /**
   * A dashboard's splash screen (9 items): a dialog as the page opens, with the author's title, text and button. Its
   * *don't show again* option is kept in this browser, per dashboard.
   */
  function showSplash(splash) {
    const key = `graticula-dashboard-splash:${ITEM_ID}`;
    try { if (splash.dontShowAgain && localStorage.getItem(key) === "1") return; } catch { /* storage refused: show it */ }
    const dialog = document.createElement("dialog");
    dialog.className = "dbSplash";
    dialog.setAttribute("aria-labelledby", "dbSplashTitle");
    dialog.innerHTML = `<h2 id="dbSplashTitle">${h(D.stripTags(splash.title) || "About this dashboard")}</h2>
      <div class="dbSplashBody">${D.sanitizeHtml(splash.content)}</div>
      ${splash.dontShowAgain ? `<label class="dbSplashAgain"><input type="checkbox" id="dbSplashNever"> Do not show this again</label>` : ""}
      <form method="dialog"><button type="submit" class="primary">${h(D.stripTags(splash.button) || "OK")}</button></form>`;
    dialog.addEventListener("close", () => {
      try { if (dialog.querySelector("#dbSplashNever")?.checked) localStorage.setItem(key, "1"); } catch { /* not kept */ }
      dialog.remove();
      $("dbTitle").setAttribute("tabindex", "-1");
      $("dbTitle").focus({ preventScroll: true });
    });
    document.body.appendChild(dialog);
    dialog.showModal();
  }

  // A phone and a desktop are different views of a dashboard that has a mobile one: crossing the line redraws it. The
  // selections belong to the view's own widgets, so they start again.
  PHONE.addEventListener("change", () => {
    if (!state.raw || state.designing || EMBEDDED) return;
    // A side panel moves between the side and the Filters button; its selections stay.
    if (!state.raw.mobileView) { if (state.model && state.model.side) render(); return; }
    state.selections = {};
    state.extents = {};
    render();
  });

  /** What the page says once everything has answered: little when all is well, the problems when not (UX review R13). */
  function loadedSentence(results) {
    const failed = results.filter(r => r === false).length;
    const shown = results.filter(r => r === "placeholder").length;
    const arcade = results.filter(r => r === "arcade").length;
    const parts = [];
    if (failed) parts.push(`${failed} widget${failed === 1 ? "" : "s"} could not read ${failed === 1 ? "its" : "their"} data`);
    if (shown) parts.push(`${shown} ${shown === 1 ? "is a kind" : "are kinds"} Graticula cannot show yet`);
    if (arcade) parts.push(`${arcade} ${arcade === 1 ? "reads" : "read"} an Arcade data expression this page could not load its runner for`);
    return parts.length ? `Dashboard loaded; ${parts.join("; ")}.` : "Dashboard loaded.";
  }

  async function loadAll(widgets) {
    // Maps first, so that a legend and a map-layer source find their map.
    const maps = widgets.filter(w => w.type === "mapWidget");
    const rest = widgets.filter(w => w.type !== "mapWidget");
    const results = await Promise.all(maps.map(w => drawWidget(w)));
    return results.concat(await Promise.all(rest.map(w => drawWidget(w))));
  }

  /** A stack, a set of tabs, or a widget, as the layout tree says (format note §2). */
  function drawLayout(node) {
    if (node.kind === "item") {
      const w = state.model.widgets.get(node.id);
      return w ? frameFor(w) : placeholderFrame(`A layout cell names a widget (${node.id}) the dashboard does not have.`);
    }
    if (node.kind === "tabs") return drawTabs(node);
    const stack = document.createElement("div");
    stack.className = `dbStack ${node.dir}`;
    // The designer resizes by the elements themselves (ADR-354 §5, 2026-12-16); the page draws, it does not edit.
    stack.dbElement = node.raw;
    for (const child of node.children) {
      const share = node.dir === "row" ? child.height : child.width;
      stack.appendChild(cell(drawLayout(child), share, child));
    }
    return stack;
  }

  const PHONE_HEIGHT = { mapWidget: 340, serialChartWidget: 280, pieChartWidget: 300, listWidget: 300, tableWidget: 300,
    indicatorWidget: 150, gaugeWidget: 200, detailsWidget: 180, richTextWidget: 140, embeddedContentWidget: 200,
    legendWidget: 160, categorySelectorWidget: 0, numberSelectorWidget: 0, numericSelectorWidget: 0, dateSelectorWidget: 0 };

  function cell(content, share, node) {
    const c = document.createElement("div");
    c.className = "dbCell";
    c.dbElement = node && node.raw;
    c.style.flex = `${Math.max(0.01, Number(share) || 1)} 1 0px`;
    const type = node && node.kind === "item" ? (state.model.widgets.get(node.id) || {}).type : null;
    const tall = type in PHONE_HEIGHT ? PHONE_HEIGHT[type] : 240;
    c.style.setProperty("--phone-h", tall ? `${tall}px` : "0px");
    if (tall) c.classList.add("fixed");
    c.appendChild(content);
    return c;
  }

  function drawTabs(node) {
    const box = document.createElement("div");
    box.className = "dbTabs";
    const strip = document.createElement("div");
    strip.setAttribute("role", "tablist");
    strip.setAttribute("aria-label", "Tabs");
    box.appendChild(strip);
    const tabId = `dbtabs-${Math.random().toString(36).slice(2, 8)}`;
    node.children.forEach((child, i) => {
      const w = child.kind === "item" ? state.model.widgets.get(child.id) : null;
      const tab = document.createElement("button");
      tab.type = "button";
      tab.setAttribute("role", "tab");
      tab.id = `${tabId}-t${i}`;
      tab.setAttribute("aria-controls", `${tabId}-p${i}`);
      tab.setAttribute("aria-selected", String(i === 0));
      tab.tabIndex = i === 0 ? 0 : -1;
      tab.textContent = child.tabName || (w && (D.stripTags(w.caption) || w.name)) || `Tab ${i + 1}`;
      strip.appendChild(tab);
      const panel = document.createElement("div");
      panel.className = "dbTabPanel";
      panel.id = `${tabId}-p${i}`;
      panel.setAttribute("role", "tabpanel");
      panel.setAttribute("aria-labelledby", tab.id);
      panel.hidden = i !== 0;
      panel.appendChild(drawLayout(child));
      box.appendChild(panel);
    });
    const choose = (tab, focus) => {
      for (const t of strip.querySelectorAll("[role=tab]")) {
        const on = t === tab;
        t.setAttribute("aria-selected", String(on));
        t.tabIndex = on ? 0 : -1;
        $(t.getAttribute("aria-controls")).hidden = !on;
      }
      if (focus) tab.focus();
      // A map drawn while its panel was hidden has no size until it is shown.
      for (const ctx of state.maps.values()) Promise.resolve(ctx).then(c => c && c.map && c.map.updateSize()).catch(() => {});
    };
    strip.addEventListener("click", e => { const t = e.target.closest("[role=tab]"); if (t) choose(t, false); });
    strip.addEventListener("keydown", e => {
      const tabs = [...strip.querySelectorAll("[role=tab]")];
      const at = tabs.indexOf(document.activeElement);
      if (at < 0) return;
      const to = e.key === "ArrowRight" ? (at + 1) % tabs.length : e.key === "ArrowLeft" ? (at - 1 + tabs.length) % tabs.length
        : e.key === "Home" ? 0 : e.key === "End" ? tabs.length - 1 : -1;
      if (to >= 0) { e.preventDefault(); choose(tabs[to], true); }
    });
    return box;
  }

  function placeholderFrame(text) {
    const f = document.createElement("section");
    f.className = "dbWidget";
    f.innerHTML = `<div class="dbBody"><p class="dbPlaceholder">${h(text)}</p></div>`;
    return f;
  }

  /**
   * One rule for a frame too small to draw in, whatever the widget (UX review, 2026-12-09): below 80 × 48 px its body
   * is hidden — no clipped fragment, no scroller left to tab into — and one line names it. The Dashboards app's default
   * docking can leave a widget a sliver; enlarging the window or the element draws it again.
   */
  const TOO_SMALL = { width: 80, height: 48 };
  const tooSmall = new ResizeObserver(entries => {
    for (const entry of entries) {
      const f = entry.target;
      const r = f.getBoundingClientRect();
      // A rich text is often one line, a title strip ArcGIS draws in 30 px (ADR-355): it is too small below 24 px.
      const low = f.dataset.type === "richTextWidget" ? 24 : TOO_SMALL.height;
      const small = r.width < TOO_SMALL.width || r.height < low;
      if (small === f.classList.contains("dbTooSmall")) continue;
      f.classList.toggle("dbTooSmall", small);
      let note = f.querySelector(":scope > .dbTooSmallNote");
      if (small && !note) {
        note = document.createElement("p");
        note.className = "dbTooSmallNote";
        note.textContent = `${f.getAttribute("aria-label") || ((f.querySelector("[id^=dbname-]") || {}).textContent) || "Widget"} — Too small to draw`;
        note.title = note.textContent;
        f.appendChild(note);
      }
    }
  });

  /** A widget's frame: caption, body, description — the body is filled by drawWidget. */
  function frameFor(widget, inHeader = false) {
    const f = document.createElement("section");
    f.className = "dbWidget";
    f.dataset.widget = widget.id;
    f.dataset.type = widget.type;
    const captionId = `dbcap-${widget.id}`;
    const caption = widget.caption ? D.sanitizeHtml(widget.caption) : "";
    const label = D.stripTags(widget.caption) || widget.name || D.typeName(widget.type);
    // The author's name for a widget is theirs and not the page's to translate: as an `aria-label` the page's dictionary
    // read "Chart rows" word by word and an Arabic table with two rows was named "No rows" (ux round 91, B4). It is
    // named by a hidden span the dictionary leaves alone; a name the page gave (its type) is still the page's.
    const own = !!(D.stripTags(widget.caption) || widget.name);
    const nameId = `dbname-${String(widget.id).replace(/[^A-Za-z0-9_-]/g, "")}`;
    if (own) f.setAttribute("aria-labelledby", nameId); else f.setAttribute("aria-label", label);
    f.setAttribute("aria-busy", "true");
    f.innerHTML = `${own ? `<span class="vh" id="${h(nameId)}" translate="no">${h(label)}</span>` : ""}${caption && !widget.selector ? `<div class="dbCaption" id="${h(captionId)}" translate="no">${caption}</div>` : ""}
      <p class="dbFilterNote" hidden></p>
      <div class="dbBody"><p class="dbState">Loading…</p></div>
      ${widget.description && !inHeader ? `<div class="dbDescription" translate="no">${D.sanitizeHtml(widget.description)}</div>` : ""}`;
    const body = f.querySelector(".dbBody");
    paintFrame(f, widget);
    // The downloads its dataset allows (ArcGIS writes them per dataset): the data, the summary, or both.
    const allowed = inHeader ? { source: false, summary: false } : D.downloads(widget);
    if (allowed.source || allowed.summary) {
      const bar = document.createElement("div");
      bar.className = "dbDownloads";
      const add = (kind, text) => {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = text;
        b.setAttribute("aria-label", GraticulaI18n.t("{0}, {1}, as CSV", GraticulaI18n.t(text), label));
        b.addEventListener("click", () => downloadCsv(widget, kind, b));
        bar.appendChild(b);
      };
      if (allowed.source) add("source", "Download data");
      if (allowed.summary) add("summary", "Download summary");
      f.appendChild(bar);
    }
    state.drawn.set(widget.id, { widget, frame: f, body });
    if (!inHeader) tooSmall.observe(f);
    if (state.designing) {
      f.tabIndex = -1;
      f.addEventListener("click", e => {
        if (typeof state.onSelectWidget === "function" && !e.target.closest("a, input, select, textarea, .ddStrip, .ddTarget")) state.onSelectWidget(widget.id);
      }, true);
    }
    return f;
  }

  /**
   * A widget's own colours on its frame (ADR-355): its background and ink, and the band its caption sits in. Authored
   * text is kept only where it reads on its ground, as everywhere else on the page.
   */
  function paintFrame(f, widget) {
    const c = D.widgetColours(widget.raw);
    if (c.background) f.style.setProperty("--db-element", safeColour(c.background));
    if (c.background || c.text) {
      const ground = c.background ? safeColour(c.background) : surfaceColour();
      const ink = (c.text && D.nearestReadable(safeColour(c.text), ground, 4.5)) || D.cardInk(ground);
      if (ink) f.style.setProperty("--db-text", ink);
    }
    const cap = f.querySelector(".dbCaption");
    if (cap && (c.headerBackground || c.headerText)) {
      cap.classList.add("dbCaptionBand");
      if (c.headerBackground) cap.style.background = safeColour(c.headerBackground);
      const ground = c.headerBackground ? safeColour(c.headerBackground) : surfaceColour();
      const ink = (c.headerText && D.nearestReadable(safeColour(c.headerText), ground, 4.5)) || D.cardInk(ground);
      if (ink) cap.style.color = ink;
    }
  }

  /**
   * Replaces a widget's body, keeping keyboard focus on the control that had it (the first of the two faults every new
   * screen has: a redraw drops focus).
   */
  function fill(body, html) {
    const active = document.activeElement;
    const hadId = active && body.contains(active) ? active.id || active.dataset.key : null;
    body.innerHTML = html;
    if (hadId) {
      const again = body.querySelector(`[id="${CSS.escape(hadId)}"]`) || body.querySelector(`[data-key="${CSS.escape(hadId)}"]`);
      if (again) again.focus({ preventScroll: true });
    }
  }

  const stateLine = (text, bad = false) => `<p class="dbState${bad ? " bad" : ""}">${h(text)}</p>`;

  /** The selections filtering a widget, as the reader reads them: category labels, dates as dates. */
  function filtersOn(widget) {
    const labels = {};
    for (const [id, held] of state.drawn) if (held.labels) labels[id] = held.labels;
    // A year field's whole numbers are written 1970, not 1,970, as displayValue writes them (D.isYearField).
    const format = (v, end, name) => (typeof v === "number" && Math.abs(v) > 1e11 ? new Date(v).toLocaleDateString(LOCALE)
      : typeof v === "number" ? D.formatNumber(v, { maximumFractionDigits: 2, useGrouping: !(Number.isInteger(v) && name && D.isYearField({ name })) }, state.model.prefixes, LOCALE)
      : String(v));
    return D.activeFilters(state.model, widget.id, state.selections, { wiring: state.wiring, labels, format });
  }

  /** The line under a widget's title saying what filters it now (UX review R3), or nothing. */
  function sayFilters(widget) {
    const held = state.drawn.get(widget.id);
    const note = held && held.frame.querySelector(".dbFilterNote");
    if (!note) return;
    const filters = widget.selector ? [] : filtersOn(widget);
    const within = filters.filter(f => f.by === "geometry").map(f => `Within ${f.text} (selected in ${f.source})`);
    const by = filters.filter(f => f.by !== "geometry");
    const said = [by.length ? `Filtered by ${by.map(f => `${f.source}: ${f.text}`).join(" · ")}` : "", ...within].filter(Boolean).join(" · ");
    // D-509: the widget's own Clear, for the selections that filter it alone (Clear selections in the header clears all).
    const label = D.stripTags(widget.caption) || widget.name || D.typeName(widget.type);
    const hadFocus = note.contains(document.activeElement);
    note.innerHTML = filters.length
      ? `<span id="${h(widget.id)}-filtered-by">${h(said)}</span> <button type="button" class="dbFilterClear" data-clear-filters="${h(widget.id)}"
          aria-describedby="${h(widget.id)}-filtered-by">Clear</button>` : "";
    note.hidden = !filters.length;
    if (hadFocus) (note.querySelector("button") || held.frame).focus({ preventScroll: true });
  }

  /** A map layer's selection is outlined on its map; when the selection goes, so does the outline. */
  async function letGoOnMap(sourceId) {
    const layerSource = state.model.layerSources && state.model.layerSources.get(sourceId);
    if (!layerSource) return;
    const ctx = await state.maps.get(layerSource.mapId);
    if (ctx && ctx.clearSelection) ctx.clearSelection();
  }

  /**
   * Clears the selections that filter one widget (D-509): each source back to its default, its own widget and every
   * widget it filters drawn again. Focus stays on the widget: its Clear if it is still filtered, else its frame.
   */
  async function clearFiltersOf(widgetId) {
    const widget = state.model.widgets.get(widgetId);
    if (!widget) return;
    const sources = [...new Set(filtersOn(widget).map(f => f.sourceId))];
    const defaults = state.defaults || {};
    for (const id of sources) {
      if (defaults[id]) state.selections[id] = JSON.parse(JSON.stringify(defaults[id]));
      else delete state.selections[id];
      heardSelection(id);
    }
    updateClear();
    const frame = state.drawn.get(widgetId) && state.drawn.get(widgetId).frame;
    if (frame) { frame.tabIndex = -1; frame.focus({ preventScroll: true }); }
    for (const id of sources) {
      const held = state.drawn.get(id);
      if (held) await drawWidget(held.widget);
      await letGoOnMap(id);
      await redrawTargets(id);
    }
    const names = sources.map(id => { const w = D.sourceOf(state.model, id); return w ? (D.stripTags(w.caption) || w.name || D.typeName(w.type)) : id; });
    const held = sources.some(id => defaults[id]), listed = names.join(", ");
    say(names.length === 1
      ? held ? `The selection in ${listed} is back to its default.` : `The selection in ${listed} was cleared.`
      : held ? `The selections in ${listed} are back to their defaults.` : `The selections in ${listed} were cleared.`);
    const again = frame && frame.querySelector(".dbFilterNote:not([hidden]) button");
    if (again) again.focus({ preventScroll: true });
  }

  /**
   * Draws one widget, answering true, false when its data could not be read, or "placeholder" for a kind this page
   * cannot show. The frame is busy until it has answered (UX review R4).
   */
  async function drawWidget(widget) {
    const held = state.drawn.get(widget.id);
    if (!held) return true;
    const { body, frame } = held;
    const finish = result => { frame.setAttribute("aria-busy", "false"); sayFilters(widget); return result; };
    if (!widget.drawn) {
      // The kind is named, as ADR-320 §5.3 requires, after a sentence a reader can use (UX review R12).
      fill(body, `<p class="dbPlaceholder">Graticula cannot show this kind of widget yet${widget.name ? ` (“${h(widget.name)}”` : " ("}${widget.name ? ", " : ""}a ${h(D.typeName(widget.type))}).</p>`);
      return finish("placeholder");
    }
    const plan = D.plan(widget);
    if (plan.some(p => p.kind === "arcade") && !FS) {
      fill(body, `<p class="dbPlaceholder">This widget’s data comes from an Arcade data expression, and the script that runs one did not load. Reload the page.</p>`);
      return finish("arcade");
    }
    held.gen = (held.gen || 0) + 1;
    try {
      const draw = DRAW[widget.type];
      held.truncated = false;
      await draw(widget, body, plan);
      // A data expression read from a capped layer says so where its numbers are (ADR-320 condition 4).
      // In the frame, under the body, so that a chart drawing itself again at its size does not wipe it (UX review,
      // 2026-12-09: the notice had never been seen).
      frame.querySelector(":scope > .dbNote")?.remove();
      if (held.truncated) frame.querySelector(".dbBody").insertAdjacentHTML("afterend", `<p class="dbNote">Computed from the first ${FS.RECORD_CAP.toLocaleString(LOCALE)} records of its layer; the layer has more.</p>`);
      return finish(true);
    } catch (e) {
      if (e && e.superseded) return true;
      // A selector keeps its name, so that "you do not have access" says to what (UX review R11).
      const label = widget.selector ? (D.stripTags(widget.caption) || widget.name || D.typeName(widget.type)) : "";
      const denied = e && (e.status === 401 || e.status === 403 || e.status === 498 || e.status === 499 || /does not exist or is inaccessible/i.test(e.message || ""));
      fill(body, stateLine(label ? (denied ? `${label}: you do not have access to its values.` : `${label}: ${why(e)}`) : why(e), true));
      return finish(false);
    }
  }

  /**
   * Redraws the widgets an action points at, and refilters the maps whose layers it points at. `event` chooses which of
   * the source's events: a selection's by default, `extentChanged` when a map moved.
   */
  async function redrawTargets(sourceId, event = "selectionChanged") {
    const source = D.sourceOf(state.model, sourceId);
    if (!source) return 0;
    const widgets = new Set();
    const maps = new Set();
    for (const e of source.events) for (const a of e.actions) {
      if (a.type !== "filter" || (e.type === "extentChanged") !== (event === "extentChanged")) continue;
      for (const t of a.targets) {
        const w = state.model.widgets.get(t.widgetId);
        if (!w) continue;
        if (w.type === "mapWidget") maps.add(w.id); else widgets.add(w);
      }
    }
    await Promise.all([...widgets].map(w => drawWidget(w)));
    for (const id of maps) {
      const ctx = await state.maps.get(id);
      if (ctx) await ctx.refilter();
      sayFilters(state.model.widgets.get(id));
    }
    return widgets.size + maps.size;
  }

  /**
   * Says on the window that a source's selection changed, for what follows it without being one of this runtime's
   * widgets: an experience's Survey123 widget opens the record selected in its layer (ADR-361 §5.34).
   */
  function heardSelection(sourceId) {
    window.dispatchEvent(new CustomEvent("graticula-selection", { detail: { sourceId } }));
  }

  /**
   * A source's selection changed (ADR-320 §5.5): kept, its filter targets redrawn, and its zoom, pan and flash actions
   * done on their maps. `geometries` are the selected features' shapes in WGS84, for the map actions.
   */
  async function select(sourceId, selection, geometries = [], options = {}) {
    const source = D.sourceOf(state.model, sourceId);
    if (!source) return;
    const empty = D.emptySelection(selection);
    if (empty) delete state.selections[sourceId]; else state.selections[sourceId] = selection;
    heardSelection(sourceId);
    updateClear();
    const count = await redrawTargets(sourceId);
    // A chart, a list or a table shows what is selected in it, so it is drawn again too; a selector's own control
    // already shows it.
    if (["serialChartWidget", "pieChartWidget", "listWidget", "tableWidget", "detailsWidget"].includes(source.type)) await drawWidget(source);
    // A selection made elsewhere and only shared here (an experience's Select widget) does not move the map: the
    // reader's own zoom, pan and flash are for a row picked in it (ADR-361 §5.12, UX review 2).
    for (const e of options.act === false ? [] : source.events) for (const a of e.actions) {
      if (e.type === "extentChanged") continue;
      // `identify` and `showPopup` open the map's pop-up on the selection (39 items); `panTo` is an older `pan`.
      // `setExtent` from a URL parameter's extent (1 item) is the map going there: a zoom.
      const how = { zoom: "zoom", setExtent: "zoom", pan: "pan", panTo: "pan", flashGeometry: "flash", identify: "identify", showPopup: "identify" }[a.type];
      if (!how || empty || !geometries.length) continue;
      for (const t of a.targets) {
        const ctx = await state.maps.get(t.widgetId);
        if (ctx && ctx[how]) ctx[how](geometries);
      }
    }
    const name = D.stripTags(source.caption) || source.name || D.typeName(source.type);
    if (options.quiet) return count;
    const what = selection && selection.label ? `${selection.label} selected; ` : "";
    if (count) say(empty ? `${name}: selection cleared; ${count} widget${count === 1 ? "" : "s"} updated.` : `${name}: ${what}${count} widget${count === 1 ? "" : "s"} filtered.`);
    updateClear();
    return count;
  }

  /**
   * Whether a widget's items are selectable: it is the source of an action, or it says `selectable` — Graticula's key,
   * written by an experience for a table or a list on the layer its Survey123 widget follows, whose pick is what opens
   * a record there (ADR-361 §5.34, UX review 48).
   */
  const isSource = widget => (!!widget.raw && widget.raw.selectable === true) || widget.events.some(e => e.actions.some(a => a.targets.length));

  /** The extent of WGS84 Esri geometries, for a geometry filter. */
  function extentOf(geometries) {
    let box = null;
    const add = (x, y) => {
      if (!Number.isFinite(x) || !Number.isFinite(y)) return;
      box = box ? { xmin: Math.min(box.xmin, x), ymin: Math.min(box.ymin, y), xmax: Math.max(box.xmax, x), ymax: Math.max(box.ymax, y) } : { xmin: x, ymin: y, xmax: x, ymax: y };
    };
    for (const g of geometries) {
      if (!g) continue;
      if ("x" in g) add(g.x, g.y);
      for (const path of g.paths || g.rings || []) for (const p of path) add(p[0], p[1]);
      for (const p of g.points || []) add(p[0], p[1]);
    }
    return box;
  }

  // --------------------------------------------------------------------------------------------- URL parameters

  /**
   * The address's selections now: `ready`, which need nothing more, and `features`, a feature parameter's id values,
   * which need the layer (to know whether the id field holds numbers, and where the features are).
   */
  function addressNow() {
    const all = D.urlSelections(state.model, location.href);
    const ready = {}, features = {};
    for (const [id, sel] of Object.entries(all)) (sel.feature ? features : ready)[id] = sel;
    return { ready, features, all };
  }

  /** A feature parameter's values as a selection of its layer's own type, and the features' shapes for the map. */
  async function featureSelection(source, sel) {
    const ds = source.datasets.find(d => d.name === "main") || source.datasets[0];
    if (!ds || !ds.source) return { selection: { values: sel.values, field: sel.idField, fieldType: "esriFieldTypeString", label: sel.label }, geometries: [] };
    const layer = await layerFor(ds.source);
    const f = fieldOf(layer.info, sel.idField);
    if (!f) throw new Error(`its layer has no field ${sel.idField}`);
    const numeric = /Integer|Double|Single|OID/.test(f.type);
    const values = numeric ? sel.values.map(Number).filter(Number.isFinite) : sel.values;
    const selection = { values, field: f.name, fieldType: f.type, label: sel.label };
    if (!values.length) return { selection: null, geometries: [] };
    const where = D.and(layer.definitionExpression, D.selectionPredicate(selection, { fieldMap: [] }, f.name));
    const body = await api(`${layer.url}/query`, { f: "json", where, outFields: f.name, returnGeometry: "true", outSR: "4326", resultRecordCount: "200" });
    return { selection, geometries: (body.features || []).map(x => x.geometry).filter(Boolean) };
  }

  /**
   * Applies the address to the URL parameters: on opening (`first`), the feature parameters and the map actions of
   * those already selected; on a later change of the fragment, every parameter, a removed one clearing its selection.
   */
  async function followAddress(first = false) {
    if (!state.model || !state.model.urlSources || !state.model.urlSources.size) return;
    const { ready, features } = addressNow();
    for (const [id, source] of state.model.urlSources) {
      try {
        if (features[id]) {
          const got = await featureSelection(source, features[id]);
          await select(id, got.selection, got.geometries, { quiet: true });
        } else if (ready[id]) {
          if (first || JSON.stringify(state.selections[id]) !== JSON.stringify(ready[id])) await select(id, ready[id], ready[id].geometries || [], { quiet: true });
        } else if (!first && state.selections[id]) await select(id, null, [], { quiet: true });
      } catch (e) {
        say(`The page address's ${source.label}: ${why(e)}`, true);
      }
    }
  }
  window.addEventListener("hashchange", () => { if (!state.designing && !EMBEDDED) followAddress(false); });

  /** Takes the URL parameters this dashboard reads out of the address, without a reload or a history entry. */
  function dropAddressFilters() {
    const names = new Set([...((state.model && state.model.urlSources) || new Map()).values()].map(s => s.label.toLowerCase()));
    if (!names.size) return;
    const keep = text => text.replace(/^[?#]/, "").split("&").filter(p => p && !names.has(decodeURIComponent(p.split("=")[0] || "").toLowerCase())).join("&");
    const url = new URL(location.href);
    const hash = keep(url.hash);
    const search = keep(url.search);
    url.hash = hash ? `#${hash}` : "";
    url.search = search ? `?${search}` : "";
    if (url.href !== location.href) history.replaceState(history.state, "", url.href);
  }

  // --------------------------------------------------------------------------------------------- downloads

  const DOWNLOAD_CAP = 50000;

  /** A value as a downloaded cell: a date field's as its ISO moment, anything else as the layer holds it. */
  function cellValue(info, name, value) {
    const f = fieldOf(info, name);
    if (value !== null && value !== undefined && f && /Date|Timestamp/.test(f.type) && Number.isFinite(Number(value))) return new Date(Number(value)).toISOString();
    return value;
  }

  /**
   * The rows behind a widget: what it draws (`summary`), or the features under every filter on it now (`data`),
   * at most `cap` of them. The CSV download and the designer's data table under the preview both read this.
   */
  // Each drawing's clip path gets its own id: the configure dialog's preview draws a widget the canvas also draws,
  // and url(#id) finds the first element with that id in the document (ux review of ADR-356, finding 1).
  let clipSeq = 0;

  async function widgetRows(widget, kind, cap) {
    const plan = D.plan(widget);
    const entry = plan.find(p => p.dataset && p.dataset.name === "main") || plan[0];
    if (!entry) throw new Error("this widget reads no data");
    let columns, rows, capped = false;
    if (kind === "summary" || entry.kind === "arcade" || entry.kind === "static" || (entry.dataset && entry.dataset.source && entry.dataset.source.type === "xbPage")) {
      const got = await answer(widget, entry);
      if (got.waiting) throw new Error(`choose something in ${got.waiting} first`);
      const info = got.layer && got.layer.info;
      rows = (got.rows || []).map(r => Object.fromEntries(Object.entries(r).map(([k, v]) => [k, cellValue(info, k, v)])));
      columns = Object.keys(rows[0] || {}).map(k => ({ name: k, label: (fieldOf(info, k) || {}).alias || k }));
    } else {
      const ds = entry.dataset;
      const layer = await layerFor(ds.source);
      const condition = D.datasetCondition(state.model, widget.id, ds.name, state.selections, { wiring: state.wiring, extents: state.extents });
      if (condition.waiting) throw new Error(`choose something in ${condition.waiting} first`);
      const where = D.and(layer.definitionExpression, condition.where);
      const fields = ((layer.info && layer.info.fields) || []).filter(f => !/Geometry|Blob|Raster|Xml/.test(f.type));
      const features = [];
      for (let offset = 0; offset < cap;) {
        const params = { f: "json", where, outFields: fields.map(f => f.name).join(",") || "*", returnGeometry: "false",
          resultOffset: String(offset), resultRecordCount: String(Math.min(2000, cap - offset)),
          orderByFields: (layer.info && layer.info.objectIdField) || "" };
        Object.assign(params, D.spatialFilter(condition.envelope, condition.shape));
        const page = await api(`${layer.url}/query`, params);
        const got = page.features || [];
        features.push(...got);
        offset += got.length;
        if (!page.exceededTransferLimit || !got.length) break;
        if (offset >= cap) capped = true;
      }
      columns = fields.map(f => ({ name: f.name, label: f.alias || f.name }));
      rows = features.map(x => Object.fromEntries(fields.map(f => [f.name, cellValue(layer.info, f.name, valueOf(x.attributes || {}, f.name))])));
    }
    return { columns, rows, capped };
  }

  /** The designer's data table (ADR-356): the rows a widget draws, as a table under its preview. */
  async function dataTable(id, host, cap = 100) {
    const widget = state.model && state.model.widgets.get(id);
    host.innerHTML = "";
    if (!widget || !D.plan(widget).length) { host.innerHTML = `<p class="dbTableNote">This widget reads no data.</p>`; return; }
    try {
      const { columns, rows } = await widgetRows(widget, "summary", cap);
      if (!rows.length) { host.innerHTML = `<p class="dbTableNote">No rows.</p>`; return; }
      const shown = rows.slice(0, cap);
      const stats = ((widget.datasets || []).find(d => d.name === "main") || {}).statistics || [];
      const STAT = { count: f => `Count of ${f}`, sum: f => `Sum of ${f}`, avg: f => `Average of ${f}`, min: f => `Minimum of ${f}`, max: f => `Maximum of ${f}`, stddev: f => `Standard deviation of ${f}`, var: f => `Variance of ${f}` };
      for (const c of columns) {
        const st = stats.find(x => x.outStatisticFieldName === c.name);
        if (st) { c.stat = true; c.label = STAT[st.statisticType] ? STAT[st.statisticType](st.onStatisticField) : `${st.statisticType} (${st.onStatisticField})`; }
        c.num = shown.every(r => r[c.name] === null || r[c.name] === undefined || r[c.name] === "" || typeof r[c.name] === "number" || /^[-+−]?[\d.,\s\u00a0\u202f]+%?$/.test(String(r[c.name])));
      }
      // A statistic, and any number with decimals, as the chart's own labels write it; a whole number may be a code or a year.
      const cell = (c, v) => (typeof v === "number" && (c.stat || !Number.isInteger(v)) ? v.toLocaleString(LOCALE, { maximumFractionDigits: 3 }) : v);
      const esc = v => String(v === null || v === undefined ? "" : v).replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);
      host.innerHTML = `<table class="dbDataTable"><thead><tr>${columns.map(c => `<th scope="col"${c.num ? ' class="num"' : ""}>${esc(c.label)}</th>`).join("")}</tr></thead>
        <tbody translate="no">${shown.map(r => `<tr>${columns.map(c => `<td${c.num ? ' class="num"' : ""}>${esc(cell(c, r[c.name]))}</td>`).join("")}</tr>`).join("")}</tbody></table>
        <p class="dbTableNote">${rows.length > cap ? `The first ${cap.toLocaleString(LOCALE)} of ${rows.length.toLocaleString(LOCALE)} rows.` : `${rows.length.toLocaleString(LOCALE)} row${rows.length === 1 ? "" : "s"}.`}</p>`;
    } catch (e) {
      host.innerHTML = `<p class="dbTableNote">${String((e && e.message) || e).replace(/[&<>]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" })[c])}</p>`;
    }
  }

  /**
   * Downloads a widget's data as CSV (the dataset's `allowSourceDownload`, 57 datasets of the corpus) or its summary
   * (`allowSummaryDownload`, 65): the features under every filter on it now, or the rows the widget draws.
   */
  async function downloadCsv(widget, kind, button) {
    const name = D.stripTags(widget.caption) || widget.name || D.typeName(widget.type);
    const was = button.textContent;
    button.disabled = true;
    button.textContent = "Preparing…";
    try {
      const { columns, rows, capped } = await widgetRows(widget, kind, DOWNLOAD_CAP);
      // A byte-order mark, so a spreadsheet opens the file as UTF-8.
      const blob = new Blob(["\ufeff", D.csv(columns, rows)], { type: "text/csv;charset=utf-8" });
      const a = document.createElement("a");
      a.href = URL.createObjectURL(blob);
      a.download = D.fileName(name, "csv");
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      say(`${name}: ${rows.length.toLocaleString(LOCALE)} row${rows.length === 1 ? "" : "s"} downloaded${capped ? `, the first ${DOWNLOAD_CAP.toLocaleString(LOCALE)} of more` : ""}.`);
    } catch (e) {
      say(`${name}: the download failed; ${String((e && e.message) || e).replace(/\.+$/, "")}.`, true);
    } finally {
      button.disabled = false;
      button.textContent = was;
    }
  }

  // --------------------------------------------------------------------------------------------- choices

  /**
   * A search box over a control's options or a list's rows (`showFilter`: 181 category selectors and 29 lists of the
   * corpus). It hides what does not contain the text, keeps what it holds across a redraw, and says how many are shown.
   */
  function searchBox(widget, label) {
    if (widget.raw.showFilter !== true) return "";
    const held = state.drawn.get(widget.id);
    const id = `dbsearch-${widget.id}`;
    return `<div class="dbSearch"><label for="${h(id)}" class="vh">Search ${h(label)}</label><input type="search" id="${h(id)}" placeholder="Search" autocomplete="off" value="${h(held.search || "")}"><span class="vh" aria-live="polite" id="${h(id)}-said"></span></div>`;
  }

  function wireSearch(widget, body, itemSelector, onFiltered = null) {
    const box = body.querySelector(".dbSearch input");
    if (!box) return;
    const held = state.drawn.get(widget.id);
    const said = body.querySelector(".dbSearch [aria-live]");
    const apply = announce => {
      held.search = box.value;
      const q = box.value.trim().toLocaleLowerCase();
      const items = [...body.querySelectorAll(itemSelector)];
      let shown = 0;
      for (const el of items) { el.hidden = !!q && !el.textContent.toLocaleLowerCase().includes(q); if (!el.hidden) shown++; }
      if (onFiltered) onFiltered(items);
      if (announce && said) said.textContent = q ? `${shown} of ${items.length} shown.` : "";
    };
    box.addEventListener("input", () => apply(true));
    apply(false);
  }

  /**
   * A row of buttons for a selector (`displayType: "button_bar"`, 44 category selectors and 2 date selectors): each a
   * toggle, `aria-pressed`, in a group named by the selector.
   */
  /** A selector's name is its author's words when it has any, and only our word for its kind when it has none. */
  const ownName = widget => (D.stripTags(widget.caption) || widget.name ? ' translate="no"' : "");

  function buttonBar(id, label, items, isOn, own) {
    return `<div class="dbSelector"><span class="dbDropLabel" id="${h(id)}-label"${own}>${h(label)}</span>
      <div class="dbButtonBar" role="group" aria-labelledby="${h(id)}-label">${items.map((o, i) =>
        `<button type="button" data-v="${h(o.value)}" data-key="bb-${i}" aria-pressed="${isOn(o) ? "true" : "false"}" translate="no">${h(o.label)}</button>`).join("")}</div></div>`;
  }

  /**
   * A date selector's named options (`definedOptions`, 17 items): "Last 3 hours", "This year"… each a filter on the
   * selector's field, chosen in a drop-down, a list or a button bar as the item says, the first applied on opening when
   * the item says so. The filter is evaluated when the targets query, so "the last 3 hours" moves with the clock.
   */
  function drawDateOptions(widget, body, named, label) {
    const id = `dbdate-${widget.id}`;
    const held = state.drawn.get(widget.id);
    const field = widget.raw.field || "filterField";
    const selectionOf = o => ({ filter: o.filter, label: o.label, fieldType: "esriFieldTypeDate", field });
    if (!held.defaulted && named.first && !state.selections[widget.id]) {
      held.defaulted = true;
      state.selections[widget.id] = selectionOf(named.options[0]);
      (state.defaults = state.defaults || {})[widget.id] = JSON.parse(JSON.stringify(state.selections[widget.id]));
      updateClear();
      queueMicrotask(() => redrawTargets(widget.id));
    }
    const on = state.selections[widget.id] ? state.selections[widget.id].label : null;
    const items = named.options.map((o, i) => ({ value: String(i), label: o.label }));
    if (named.none) items[named.nonePlacement === "last" ? "push" : "unshift"]({ value: "", label: named.noneLabel });
    const isOn = o => (o.value === "" ? on === null : named.options[Number(o.value)].label === on);
    const pick = v => select(widget.id, v === "" ? null : selectionOf(named.options[Number(v)]));
    body.onchange = null;
    body.onclick = null;
    if (named.display === "button_bar") {
      fill(body, buttonBar(id, label, items, isOn, ownName(widget)));
      body.onclick = e => {
        const b = e.target.closest("button[data-v]");
        if (!b) return;
        // Pressing the pressed option lets it go when no option is required.
        const v = b.getAttribute("aria-pressed") === "true" && named.none ? "" : b.dataset.v;
        for (const x of body.querySelectorAll("button[data-v]")) x.setAttribute("aria-pressed", String(x.dataset.v === v));
        pick(v);
      };
      return;
    }
    if (named.display === "list") {
      fill(body, `<div class="dbSelector"><fieldset><legend${ownName(widget)}>${h(label)}</legend><div class="opts">${items.map((o, i) =>
        `<label><input type="radio" name="${h(id)}" id="${h(id)}-${i}" value="${h(o.value)}"${isOn(o) ? " checked" : ""}> <span translate="no">${h(o.label)}</span></label>`).join("")}</div></fieldset></div>`);
      body.onchange = e => { if (e.target.name === id) pick(e.target.value); };
      return;
    }
    fill(body, `<div class="dbSelector"><label for="${h(id)}"${ownName(widget)}>${h(label)}</label><select id="${h(id)}">${items.map(o =>
      `<option value="${h(o.value)}"${isOn(o) ? " selected" : ""} translate="no">${h(o.label)}</option>`).join("")}</select></div>`);
    body.onchange = e => { if (e.target.id === id) pick(e.target.value); };
  }

  // --------------------------------------------------------------------------------------------- widgets

  const DRAW = {};

  /** Each plan entry answered, by dataset name. */
  async function answers(widget, plan, options) {
    const out = {};
    const held = state.drawn.get(widget.id);
    const gen = held ? held.gen : undefined;
    await Promise.all(plan.map(async entry => { out[entry.dataset.name] = { entry, result: await answer(widget, entry, options) }; }));
    // A later draw of the same widget began while this one waited — a selector's default, applied as the page loads,
    // redraws its targets while their first, unfiltered draw is still out: the older answer is dropped, not drawn.
    if (held && held.gen !== gen) throw Object.assign(new Error("superseded"), { superseded: true });
    return out;
  }

  /** A waiting target's message: its own *no filter* text, or the source's name (format note §6). */
  function waitingLine(widget, waiting) {
    const text = (widget.raw.noFilterState && widget.raw.noFilterState.text) || `Make a selection in ${waiting} to see this.`;
    return stateLine(text);
  }

  /**
   * Nothing to show: the widget's own *no data* text, or — when selections are filtering it — that nothing matches
   * them, with the way to clear them (UX review R3).
   */
  function noData(widget) {
    if (filtersOn(widget).length) {
      return `<div class="dbState"><p>Nothing matches the current selections.</p><button type="button" data-clear-all>Clear selections</button></div>`;
    }
    return stateLine((widget.raw.noDataState && widget.raw.noDataState.text) || "No data.");
  }

  document.addEventListener("click", e => {
    if (e.target.closest?.("[data-clear-all]")) $("dbClear").click();
    const own = e.target.closest?.("[data-clear-filters]");
    if (own) clearFiltersOf(own.dataset.clearFilters);
    for (const drop of document.querySelectorAll("details.dbDrop[open], #dbNavMenu[open]")) if (!drop.contains(e.target)) drop.open = false;
  });

  document.addEventListener("keydown", e => {
    if (e.key !== "Escape") return;
    const drop = e.target.closest?.("details.dbDrop[open], #dbNavMenu[open]") || document.querySelector("details.dbDrop[open], #dbNavMenu[open]");
    if (drop) { drop.open = false; drop.querySelector("summary").focus(); e.preventDefault(); return; }
    const card = e.target.closest?.(".dbPopup");
    if (card) { const map = card.parentElement; card.remove(); map.querySelector(".ol-viewport")?.focus(); }
  });

  /** The page's surface colour now, which authored text colours are measured against (UX review R6). */
  const surfaceColour = (el = document.documentElement) => { const cs = getComputedStyle(el); return cs.getPropertyValue("--db-element").trim() || cs.getPropertyValue("--surface").trim() || "#ffffff"; };

  /** An authored text colour, or the theme's ink when it would read below 3:1 on this surface. */
  const readable = (c, minimum = 3) => (c ? D.readableColour(safeColour(c), surfaceColour(), "var(--ink)", minimum) : c);

  // ---- indicator

  DRAW.indicatorWidget = async (widget, body, plan) => {
    const got = await answers(widget, plan);
    const waiting = Object.values(got).find(g => g.result.waiting);
    if (waiting) { fill(body, waitingLine(widget, waiting.result.waiting)); return; }
    const values = {};
    const rows = {};
    for (const [name, g] of Object.entries(got)) { values[name] = firstStatistic(g.result, g.entry.dataset); rows[name] = (g.result.rows || [])[0] || {}; }
    if (values.main === null || values.main === undefined) { fill(body, noData(widget)); return; }
    const spec = D.indicatorSpec(widget, values, state.model.prefixes, LOCALE);
    let colour = spec.middle.colour;
    let background = null;
    const script = D.formattingScript(widget);
    if (script) {
      try {
        const out = D.runFormatting(Arcade, script, { $datapoint: { ...rows.main, value: values.main }, $reference: { ...rows.reference, value: values.reference ?? null } }) || {};
        if (out.textColor) { colour = out.textColor; spec.top.colour = spec.top.colour || out.textColor; spec.bottom.colour = spec.bottom.colour || out.textColor; }
        if (out.backgroundColor) background = out.backgroundColor;
        // The template the app writes names a colour per line (observed, 4.33.0): `middleTextColor` and its siblings.
        if (out.middleTextColor) colour = out.middleTextColor;
        if (out.topTextColor) spec.top.colour = out.topTextColor;
        if (out.bottomTextColor) spec.bottom.colour = out.bottomTextColor;
        for (const [k, section] of [["topText", spec.top], ["middleText", spec.middle], ["bottomText", spec.bottom]]) {
          if (out[k] !== undefined && out[k] !== null) section.html = h(String(out[k]));
        }
      } catch (e) {
        spec.bottom.html = h(`Its formatting expression failed: ${e.message}`);
      }
    }
    // The settings' background fills the whole widget, as ArcGIS draws it; an expression's background wins (ADR-355).
    background = background || spec.background;
    const frame = body.closest(".dbWidget");
    if (frame) {
      if (background) frame.style.setProperty("--db-element", safeColour(background)); else paintFrameReset(frame, widget);
      frame.classList.toggle("dbFilled", !!background);
    }
    const ground = background ? safeColour(background) : surfaceColour(frame || undefined);
    // A filled card has one ink, near-black or white, and its title, buttons and focus ring take it too (UX review of
    // ADR-355, finding 1): the fill is the author's, and nothing on it may vanish.
    const plain = background ? D.cardInk(ground) : "";
    if (frame && background && plain) frame.style.setProperty("--db-text", plain);
    // An author's line colour keeps its hue, moved only as far as it must to read: the value is large text (3:1), the
    // lines above and below it body text (4.5:1).
    // A neutral colour (white, black, a grey) carries no status, and mixed toward the other end it only turns muddy:
    // it gives way to the card's ink (second review: white on orange became grey).
    const neutral = c => { const v = D.rgbOf(c); return !!v && Math.max(...v) - Math.min(...v) < 16; };
    const ink = (c, minimum) => {
      const own = safeColour(c);
      if (plain && neutral(own) && (D.contrast(own, ground) || 0) < minimum) return plain;
      return D.nearestReadable(own, ground, minimum) || plain || "";
    };
    // Each line's size is its share of the three, as ArcGIS sizes them against each other, and no line is wider than the
    // card: `--len` is its length in characters (ADR-355).
    const shown = [spec.top.html && spec.top, spec.middle, spec.bottom.html && spec.bottom].filter(Boolean);
    const total = shown.reduce((a, x) => a + x.size, 0) || 1;
    const icon = spec.icon;
    const length = html => Math.max(1, D.stripTags(html).length);
    const style = (sec, c, minimum = 4.5, extra = 0) => `--s:${sec.size};--len:${length(sec.html) + extra};${c && ink(c, minimum) ? `color:${ink(c, minimum)};` : plain ? `color:${plain};` : ""}`;
    const iconColour = icon ? (icon.colour ? ink(icon.colour, 3) : "currentColor") : "";
    const iconHtml = icon ? `<span class="dbIcon" aria-hidden="true" style="--icon:url('data:image/svg+xml,${encodeURIComponent(icon.svg).replace(/'/g, "%27")}');${iconColour !== "currentColor" ? `background:${iconColour};` : ""}"></span>` : "";
    fill(body, `<div class="dbIndicator" style="--t:${total}" translate="no">
      ${spec.top.html ? `<div class="top" style="${style(spec.top, spec.top.colour)}">${spec.top.html}</div>` : ""}
      <div class="middle${icon ? ` withIcon ${icon.align}` : ""}" style="${style(spec.middle, colour, 3, icon ? 2 : 0)}">${icon && icon.align === "left" ? iconHtml : ""}<span>${spec.middle.html}</span>${icon && icon.align === "right" ? iconHtml : ""}</div>
      ${spec.bottom.html ? `<div class="bottom" style="${style(spec.bottom, spec.bottom.colour)}">${spec.bottom.html}</div>` : ""}
    </div>`);
  };

  /** Back to the frame's own colours, when an indicator's condition no longer gives it a background. */
  function paintFrameReset(frame, widget) {
    frame.style.removeProperty("--db-element");
    frame.style.removeProperty("--db-text");
    paintFrame(frame, widget);
  }

  /** A colour from the JSON, admitted only in shapes that cannot close a style attribute. */
  function safeColour(c) {
    const text = String(c || "").trim();
    return /^(#[0-9a-f]{3,8}|rgba?\([\d\s.,%]+\)|[a-z]{3,20}|var\(--[a-z0-9-]+\))$/i.test(text) ? text : "inherit";
  }

  // ---- gauge

  DRAW.gaugeWidget = async (widget, body, plan) => {
    const got = await answers(widget, plan);
    const waiting = Object.values(got).find(g => g.result.waiting);
    if (waiting) { fill(body, waitingLine(widget, waiting.result.waiting)); return; }
    const values = {};
    for (const [name, g] of Object.entries(got)) values[name] = firstStatistic(g.result, g.entry.dataset);
    if (values.main === null || values.main === undefined) { fill(body, noData(widget)); return; }
    const spec = D.gaugeSpec(widget, values);
    const fmt = widget.raw.valueFormat || {};
    const shown = D.formatNumber(spec.shown, spec.percent ? { ...fmt, style: "percent" } : fmt, state.model.prefixes, LOCALE);
    const r = 80, cx = 100, cy = 100;
    const rad = a => (a - 90) * Math.PI / 180;
    const arc = (a0, a1) => {
      const p0 = [cx + r * Math.cos(rad(a0)), cy + r * Math.sin(rad(a0))];
      const p1 = [cx + r * Math.cos(rad(a1)), cy + r * Math.sin(rad(a1))];
      return `M${p0[0].toFixed(2)},${p0[1].toFixed(2)} A${r},${r} 0 ${a1 - a0 > 180 ? 1 : 0} 1 ${p1[0].toFixed(2)},${p1[1].toFixed(2)}`;
    };
    const a1 = spec.startAngle + (spec.endAngle - spec.startAngle) * spec.fraction;
    const colour = safeColour(spec.colour || "var(--c1)");
    // The arc is drawn; the numbers are text of the page, at sizes that stay readable however small the box (UX review R5).
    const low = D.formatNumber(spec.percent ? 0 : spec.min, spec.percent ? { style: "percent" } : fmt, state.model.prefixes, LOCALE);
    const high = spec.percent ? D.formatNumber(1, { style: "percent" }, state.model.prefixes, LOCALE) : D.formatNumber(spec.max, fmt, state.model.prefixes, LOCALE);
    fill(body, `<div class="dbGauge" role="img" aria-label="${h(`${shown}, on a scale from ${low} to ${high}`)}">
      <div class="dial">
        <svg viewBox="12 6 176 146" aria-hidden="true" focusable="false">
          <path d="${arc(spec.startAngle, spec.endAngle)}" fill="none" stroke="${safeColour(spec.track || "var(--surface-3)")}" stroke-width="16" stroke-linecap="butt"/>
          ${spec.fraction > 0 ? `<path d="${arc(spec.startAngle, Math.max(spec.startAngle + 0.5, a1))}" fill="none" stroke="${colour}" stroke-width="16"/>` : ""}
        </svg>
        <span class="value" aria-hidden="true">${h(shown)}</span>
      </div>
      <div class="bounds" aria-hidden="true">${h(low)} – ${h(high)}</div></div>`);
  };

  // ---- charts

  const PALETTE = ["--c1", "--c2", "--c3", "--c4", "--c5", "--c6", "--c7", "--c8"].map(v => `var(${v})`);

  /** The values currently selected in a category source, as strings, for drawing them pressed. */
  const selectedValues = widget => new Set(((state.selections[widget.id] || {}).values || []).map(v => (v === null ? "\u0000null" : String(v))));
  const valueKey = v => (v === null || v === undefined ? "\u0000null" : String(v));

  /** A category clicked in a chart or a selector: toggled into the selection, or made the only one. */
  async function toggleCategory(widget, value, info, fieldName) {
    const current = (state.selections[widget.id] || {}).values || [];
    const has = current.some(v => valueKey(v) === valueKey(value));
    const values = widget.multiple ? (has ? current.filter(v => valueKey(v) !== valueKey(value)) : [...current, value]) : (has ? [] : [value]);
    const f = fieldOf(info, fieldName);
    await select(widget.id, { values, fieldType: f ? f.type : undefined, field: fieldName });
  }

  async function chartData(widget, plan) {
    const got = await answers(widget, plan);
    const main = got.main || Object.values(got)[0];
    // An experience's chart offers the statistics it drew as data (ADR-361 §5.35): the rows, under their own names.
    const out = widget.raw && widget.raw.xbOutput;
    if (out && main && main.result && !main.result.waiting && Array.isArray(main.result.rows)) {
      const info = main.result.layer && main.result.layer.info;
      const names = new Set(main.result.rows.flatMap(r => Object.keys(r)));
      const fields = [...names].map(n => { const f = fieldOf(info, n); return { name: n, alias: (f && f.alias) || n, type: (f && f.type) || (main.result.rows.some(r => typeof r[n] === "number") ? "esriFieldTypeDouble" : "esriFieldTypeString") }; });
      const idField = widget.raw.xbOutputId || "OBJECTID";
      putPageData(out, { features: main.result.rows.map((r, i) => ({ attributes: { ...r, [idField]: i + 1 } })), fields, idField });
    }
    return main;
  }

  /** Watches a chart's box and redraws it at its own size. */
  function sized(body, draw) {
    // A box too small to draw in is the frame's too-small rule's to name (tooSmall, above).
    // A page that keeps room at the chart's top (an experience's Actions button, `--dbReserveTop`) takes it off the
    // height drawn in: the plot was drawn the body's full height under 36 pixels of padding, and its axis fell off the
    // frame (ux round 91, B3).
    const run = () => {
      const r = body.getBoundingClientRect();
      const reserve = parseFloat(getComputedStyle(body).getPropertyValue("--dbReserveTop")) || 0;
      if (r.width > 20 && r.height - reserve > 20) draw(r.width, r.height - reserve);
    };
    run();
    if (body._dbObserver) body._dbObserver.disconnect();
    const o = new ResizeObserver(() => run());
    o.observe(body);
    body._dbObserver = o;
  }

  /** A smooth path through points: a Catmull-Rom spline as cubic Béziers, which passes through every point. */
  function smoothPath(pts) {
    if (pts.length < 3) return pts.map((q, i) => `${i ? "L" : "M"}${q[0].toFixed(1)},${q[1].toFixed(1)}`).join("");
    let d = `M${pts[0][0].toFixed(1)},${pts[0][1].toFixed(1)}`;
    for (let i = 0; i < pts.length - 1; i++) {
      const p0 = pts[i - 1] || pts[i], p1 = pts[i], p2 = pts[i + 1], p3 = pts[i + 2] || p2;
      const c1 = [p1[0] + (p2[0] - p0[0]) / 6, p1[1] + (p2[1] - p0[1]) / 6];
      const c2 = [p2[0] - (p3[0] - p1[0]) / 6, p2[1] - (p3[1] - p1[1]) / 6];
      d += `C${c1[0].toFixed(1)},${c1[1].toFixed(1)} ${c2[0].toFixed(1)},${c2[1].toFixed(1)} ${p2[0].toFixed(1)},${p2[1].toFixed(1)}`;
    }
    return d;
  }

  /**
   * A serial chart (research/dashboards-corpus.md): every series, each drawn as its kind says — bars side by side or
   * stacked (to 100 % too), lines, smooth lines and areas over them — with the value axis's guides, a legend when the
   * chart asks for one or has more than one series, and a date axis cut into its period. Before 2026-12-14 only the
   * first series was drawn and always as bars, a field chart drew nothing, and a date axis printed raw timestamps.
   */
  DRAW.serialChartWidget = async (widget, body, plan) => {
    const main = await chartData(widget, plan);
    if (!main) { fill(body, noData(widget)); return; }
    if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
    const spec = D.chartSpec(widget);
    if (!spec.categoryField) { fill(body, stateLine("This chart has no category field yet.")); return; }
    const mainDs = widget.datasets.find(d => d.name === "main") || widget.datasets[0];
    const statType = String((mainDs && mainDs.statistics[0] && mainDs.statistics[0].statisticType) || "sum").toLowerCase();
    const timeZone = (state.raw && state.raw.timeZone) || undefined;
    const table = D.chartTable(main.result.rows, spec, { statistic: statType === "count" ? "sum" : statType, timeZone, locale: LOCALE });
    const categories = table.categories;
    if (!categories.length || !table.series.length) { fill(body, noData(widget)); return; }
    const series = table.series.map((x, i) => ({ ...x, colour: safeColour(x.colour || PALETTE[i % PALETTE.length]),
      name: x.name || (table.series.length > 1 ? `Series ${i + 1}` : "") }));
    const info = main.result.layer && main.result.layer.info;
    const pickable = isSource(widget);
    const fmt = v => D.formatNumber(v, spec.valueFormat, state.model.prefixes, LOCALE);
    const named = markNamer(widget, info, spec, fmt);
    const bars = series.filter(x => x.kind === "bar");
    const lines = series.filter(x => x.kind !== "bar");
    const stacked = spec.stacking !== "side" && bars.length > 0;
    const hundred = spec.stacking === "stacked100";
    const spans = stacked ? categories.map(c => D.stackedSpans(c, bars.map(b => b.key), spec.stacking)) : null;
    // A date chart's selection is the period's moments; any other is its category values.
    const sel = state.selections[widget.id] || {};
    const picked = spec.dateAxis
      ? new Set(sel.min !== undefined && sel.min !== null && sel.min !== "" ? [D.periodKey(Number(sel.min), spec.dateAxis.period, timeZone)] : [])
      : selectedValues(widget);
    const showLegend = spec.legend || series.length > 1;
    // The author's axes (ADR-356): titles, bounds, whole numbers, labels and grid lines, as ArcGIS draws them.
    const axes = D.chartAxes(widget.raw);
    const clipId = `dbClip-${String(widget.id).replace(/[^A-Za-z0-9_-]/g, "")}-${++clipSeq}`;
    const legend = showLegend ? `<ul class="dbLegend" aria-label="Series">${series.map(x => `<li><span><span class="dbSwatch${x.kind === "bar" ? "" : " line"}" style="background:${x.colour}"></span> ${h(x.name)}</span></li>`).join("")}</ul>` : "";

    sized(body, (W, Hall) => {
      // The legend takes its rows off the plot, so the plot is not stretched under it.
      const legendRows = showLegend ? Math.max(1, Math.ceil(series.reduce((t, x) => t + x.name.length * 6.5 + 34, 0) / Math.max(120, W))) : 0;
      const H = Math.max(60, Hall - legendRows * 24 - (showLegend ? 6 : 0));
      const flat = spec.rotate && !lines.length;
      const longest = Math.min(18, Math.max(...categories.map(c => c.label.length)));
      const all = [];
      for (const [ci, c] of categories.entries()) {
        if (stacked) for (const b of bars) { const sp = spans[ci][b.key]; all.push(sp.base, sp.top); }
        else for (const b of bars) if (b.key in c.values) all.push(c.values[b.key]);
        for (const l of lines) if (l.key in c.values) all.push(c.values[l.key]);
      }
      for (const g of spec.guides) all.push(g.from, g.to);
      const whole = !hundred && (all.every(v => Number.isInteger(v)) || statType === "count" || axes.value.integers);
      const bounded = D.boundedTicks(Math.min(0, ...all), Math.max(hundred ? 100 : 0, ...all), flat ? 3 : 4, whole, hundred ? null : axes.value);
      const scaleTicks = bounded.ticks;
      const tickText = scaleTicks.map(v => (hundred ? `${Math.round(v)} %` : fmt(v)));
      // An axis title takes a line of its own beside or under the plot; hidden labels give their room back.
      const valueTitle = axes.value.title.trim(), categoryTitle = axes.category.title.trim();
      const titleRoom = size => Math.max(14, Number(size) || 12) + 6;
      const tickRoom = axes.value.labels ? Math.max(28, Math.max(...tickText.map(t => t.length)) * 6.5 + 8) : 10;
      const catRoom = axes.category.labels ? Math.min(140, Math.max(48, longest * 6.5 + 10), W * 0.4) : 10;
      const padL = (flat ? catRoom : tickRoom) + ((flat ? categoryTitle : valueTitle) ? titleRoom(flat ? axes.category.titleSize : axes.value.titleSize) : 0);
      const padB = (flat ? (axes.value.labels ? 22 : 8) : (axes.category.labels ? 34 : 10)) + ((flat ? valueTitle : categoryTitle) ? titleRoom(flat ? axes.value.titleSize : axes.category.titleSize) : 0);
      const padT = flat ? 10 : 20, padR = flat ? 40 : 14;
      const iw = Math.max(10, W - padL - padR), ih = Math.max(10, H - padT - padB);
      const lo = scaleTicks[0], hi = scaleTicks[scaleTicks.length - 1];
      const span = hi - lo || 1;
      const band = (flat ? ih : iw) / categories.length;
      const slots = stacked ? 1 : Math.max(1, bars.length);
      const inner = Math.min(56, band * 0.78) / slots;
      const offset = (band - inner * slots) / 2;
      const scale = v => ((v - lo) / span) * (flat ? iw : ih);
      const yOf = v => padT + ih - scale(v);
      let grid = "";
      const gridStroke = axes.value.gridColour ? safeColour(axes.value.gridColour) : "var(--rule)";
      const tickY = flat ? H - padB + 16 : 0;
      scaleTicks.forEach((t, i) => {
        const at = scale(t);
        // The zero line is drawn even with the grid off: it is where the bars stand.
        const line = axes.value.grid || t === 0;
        const stroke = t === 0 ? "var(--rule-strong)" : gridStroke;
        const label = axes.value.labels ? tickText[i] : "";
        grid += flat
          ? `${line ? `<line x1="${(padL + at).toFixed(1)}" x2="${(padL + at).toFixed(1)}" y1="${padT}" y2="${padT + ih}" stroke="${stroke}"/>` : ""}${label ? `<text x="${(padL + at).toFixed(1)}" y="${tickY}" text-anchor="middle">${h(label)}</text>` : ""}`
          : `${line ? `<line x1="${padL}" x2="${padL + iw}" y1="${yOf(t).toFixed(1)}" y2="${yOf(t).toFixed(1)}" stroke="${stroke}"/>` : ""}${label ? `<text x="${(tickRoom ? padL - 6 : padL).toFixed(1)}" y="${(yOf(t) + 4).toFixed(1)}" text-anchor="end">${h(label)}</text>` : ""}`;
      });
      // The category axis's grid: a line between categories, when the author asked for one.
      if (axes.category.grid && !flat && axes.category.gridColour) {
        for (let ci = 1; ci < categories.length; ci++) grid += `<line x1="${(padL + ci * band).toFixed(1)}" x2="${(padL + ci * band).toFixed(1)}" y1="${padT}" y2="${padT + ih}" stroke="${safeColour(axes.category.gridColour)}"/>`;
      }
      const sizeOf = v => (Number(v) > 0 ? ` font-size="${Math.min(40, Number(v))}"` : "");
      const vTitle = valueTitle ? (flat
        ? `<text class="axisTitle" x="${(padL + iw / 2).toFixed(1)}" y="${(H - 4).toFixed(1)}" text-anchor="middle"${sizeOf(axes.value.titleSize)}>${h(valueTitle)}</text>`
        : `<text class="axisTitle" transform="translate(${(titleRoom(axes.value.titleSize) - 6).toFixed(1)} ${(padT + ih / 2).toFixed(1)}) rotate(${axes.value.titleAngle === 90 ? 90 : -90})" text-anchor="middle"${sizeOf(axes.value.titleSize)}>${h(valueTitle)}</text>`) : "";
      const cTitle = categoryTitle ? (flat
        ? `<text class="axisTitle" transform="translate(${(titleRoom(axes.category.titleSize) - 6).toFixed(1)} ${(padT + ih / 2).toFixed(1)}) rotate(-90)" text-anchor="middle"${sizeOf(axes.category.titleSize)}>${h(categoryTitle)}</text>`
        : `<text class="axisTitle" x="${(padL + iw / 2).toFixed(1)}" y="${(H - 4).toFixed(1)}" text-anchor="middle"${sizeOf(axes.category.titleSize)}>${h(categoryTitle)}</text>`) : "";
      // Guides: a line at a value or a band between two, behind the marks or in front of them as the author chose.
      // Their labels stand over everything, outside the clip: beside the line where there is room, else past it, and
      // stepped clear of the labels already there (ADR-356, second review).
      let behind = "", before = "", guideText = "";
      const said = [];
      const clear = (x, y, w) => !said.some(b => x < b.x + b.w && x + w > b.x && y < b.y + 13 && y + 13 > b.y);
      const guideLabel = (g, end, x, tops, title, ink) => {
        const w = g.label.length * 6.2, left = end ? x - w : x, fits = y => y >= 0 && y + 13 <= padT + ih;
        const steps = [...tops];
        for (let i = 1; i < 12; i++) steps.push(tops[tops.length - 1] + i * 13, tops[0] - i * 13);
        const y = steps.find(t => fits(t) && clear(left, t, w)) ?? tops[0];
        said.push({ x: left, y, w });
        guideText += `<text class="guide" x="${x.toFixed(1)}" y="${(y + 10).toFixed(1)}"${end ? ' text-anchor="end"' : ""}${ink} translate="no">${title}${h(g.label)}</text>`;
      };
      // A front guide leaves the marks under it their clicks and their own words; its text is read on its edge, on its
      // label and wherever no mark lies.
      const reach = (g, title, shape, edges) => {
        if (!g.front || !title) return;
        behind += shape.replace(/ fill="[^"]*"/, "").replace("/>", ` fill="transparent">${title}</rect>`);
        before += edges.map(([x1, y1, x2, y2]) => `<line class="guideEdge" x1="${x1.toFixed(1)}" y1="${y1.toFixed(1)}" x2="${x2.toFixed(1)}" y2="${y2.toFixed(1)}" stroke="transparent" stroke-width="8" pointer-events="stroke">${title}</line>`).join("");
      };
      for (const g of spec.guides) {
        let guides = "";
        const title = g.hover ? `<title translate="no">${h(g.hover)}</title>` : "";
        // The author's label colour, moved only as far as it must to read on this dashboard's surface.
        const inkOf = g.labelColour ? D.nearestReadable(safeColour(g.labelColour), surfaceColour(body.closest(".dbWidget") || undefined), 4.5) : "";
        const ink = inkOf ? ` style="fill:${inkOf}"` : "";
        if (flat) {
          const a = padL + scale(Math.min(g.from, g.to)), b = padL + scale(Math.max(g.from, g.to));
          guides += g.band ? `<rect x="${a.toFixed(1)}" y="${padT}" width="${Math.max(1, b - a).toFixed(1)}" height="${ih}" fill="${safeColour(g.colour)}">${title}</rect>`
            : `<line x1="${a.toFixed(1)}" x2="${a.toFixed(1)}" y1="${padT}" y2="${padT + ih}" stroke="${safeColour(g.colour)}" stroke-width="${g.width || 1.5}">${title}</line>`;
          reach(g, title, `<rect x="${a.toFixed(1)}" y="${padT}" width="${Math.max(1, b - a).toFixed(1)}" height="${ih}"/>`, g.band ? [[a, padT, a, padT + ih], [b, padT, b, padT + ih]] : [[a, padT, a, padT + ih]]);
          const seen = b >= padL && a <= padL + iw, end = Math.max(a, padL) + 4 + g.label.length * 6.2 > padL + iw + padR;
          if (g.label && seen) guideLabel(g, end, end ? Math.min(a, padL + iw) - 4 : Math.max(a, padL) + 4, [padT + 2], title, ink);
        } else {
          const a = yOf(Math.max(g.from, g.to)), b = yOf(Math.min(g.from, g.to));
          guides += g.band ? `<rect x="${padL}" y="${a.toFixed(1)}" width="${iw}" height="${Math.max(1, b - a).toFixed(1)}" fill="${safeColour(g.colour)}">${title}</rect>`
            : `<line x1="${padL}" x2="${padL + iw}" y1="${a.toFixed(1)}" y2="${a.toFixed(1)}" stroke="${safeColour(g.colour)}" stroke-width="${g.width || 1.5}">${title}</line>`;
          reach(g, title, `<rect x="${padL}" y="${a.toFixed(1)}" width="${iw}" height="${Math.max(1, b - a).toFixed(1)}"/>`, g.band ? [[padL, a, padL + iw, a], [padL, b, padL + iw, b]] : [[padL, a, padL + iw, a]]);
          const seen = b >= padT && a <= padT + ih, top = Math.max(a, padT);
          if (g.label && seen) guideLabel(g, g.right, g.right ? padL + iw - 4 : padL + 4, [top - 14, top + 3], title, ink);
        }
        if (g.front) before += guides; else behind += guides;
      }
      let marks = "";
      const valueLabels = bars.length === 1 && !stacked && !lines.length;
      categories.forEach((c, ci) => {
        const key = spec.dateAxis ? String(c.category) : valueKey(c.category);
        const pressed = picked.has(key);
        const dim = picked.size && !pressed;
        bars.forEach((b, bi) => {
          if (!(b.key in c.values)) return;
          const v = c.values[b.key];
          const from = stacked ? spans[ci][b.key].base : 0, to = stacked ? spans[ci][b.key].top : v;
          const len = Math.abs(scale(to) - scale(from));
          const at = ci * band + offset + (stacked ? 0 : bi * inner);
          const x = flat ? padL + Math.min(scale(to), scale(from)) : padL + at;
          const y = flat ? padT + at : padT + ih - Math.max(scale(to), scale(from));
          const w = flat ? len : inner;
          const hh = flat ? inner : len;
          const label = named(c.label, v, b.name ? ` (${b.name})` : "");
          const value = fmt(v);
          const fits = valueLabels && (flat ? inner >= 14 && W - (x + w) > value.length * 6.5 + 4 : inner >= value.length * 6.5 + 2 && y > 14);
          const valueMark = !fits ? "" : flat
            ? `<text class="val" x="${(x + w + 4).toFixed(1)}" y="${(y + hh / 2 + 4).toFixed(1)}">${h(value)}</text>`
            : `<text class="val" x="${(x + w / 2).toFixed(1)}" y="${(y - 4).toFixed(1)}" text-anchor="middle">${h(value)}</text>`;
          marks += `<g class="bar${dim ? " dim" : ""}" ${pickable ? `role="button" tabindex="0" aria-pressed="${pressed}" data-key="bar-${ci}-${bi}"` : `role="img"`} data-cat="${ci}" aria-label="${h(label)}">
            <title>${h(label)}</title><rect x="${x.toFixed(1)}" y="${y.toFixed(1)}" width="${Math.max(1, w).toFixed(1)}" height="${Math.max(1, hh).toFixed(1)}" fill="${b.colour}" rx="1.5"/>${valueMark}</g>`;
        });
      });
      // Lines, smooth lines and areas over the bars, each point at its category's middle.
      const dots = categories.length <= 60;
      lines.forEach((l, li) => {
        const pts = [];
        categories.forEach((c, ci) => { if (l.key in c.values) pts.push([padL + ci * band + band / 2, yOf(c.values[l.key]), ci]); });
        if (!pts.length) return;
        const path = l.kind === "smooth" ? smoothPath(pts) : pts.map((q, i) => `${i ? "L" : "M"}${q[0].toFixed(1)},${q[1].toFixed(1)}`).join("");
        if (l.kind === "area") {
          const base = yOf(Math.max(lo, Math.min(hi, 0))).toFixed(1);
          marks += `<path d="${path}L${pts[pts.length - 1][0].toFixed(1)},${base}L${pts[0][0].toFixed(1)},${base}Z" fill="${l.colour}" fill-opacity=".25" stroke="none"/>`;
        }
        marks += `<path d="${path}" fill="none" stroke="${l.colour}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>`;
        if (dots || pickable) for (const [x, y, ci] of pts) {
          const c = categories[ci];
          const key = spec.dateAxis ? String(c.category) : valueKey(c.category);
          const pressed = picked.has(key);
          const label = named(c.label, c.values[l.key], l.name ? ` (${l.name})` : "");
          marks += `<g class="bar${picked.size && !pressed ? " dim" : ""}" ${pickable ? `role="button" tabindex="0" aria-pressed="${pressed}" data-key="pt-${ci}-${li}"` : `role="img"`} data-cat="${ci}" aria-label="${h(label)}"><title>${h(label)}</title><circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${dots ? 3 : 2}" fill="${l.colour}"/></g>`;
        }
      });
      const step = flat ? D.labelStep(categories.length, ih, 1, 14) : D.labelStep(categories.length, iw, longest);
      const labels = !axes.category.labels ? "" : categories.map((c, ci) => {
        if (ci % step) return "";
        const mid = ci * band + band / 2;
        const room = flat ? Math.floor((padL - 10) / 6.5) : Math.max(4, Math.floor((band * step - 8) / 6.5));
        const text = c.label.length > room ? `${c.label.slice(0, Math.max(1, room - 1))}…` : c.label;
        return flat
          ? `<text x="${padL - 6}" y="${(padT + mid + 4).toFixed(1)}" text-anchor="end"><title>${h(c.label)}</title>${h(text)}</text>`
          : `<text x="${(padL + mid).toFixed(1)}" y="${H - padB + 16}" text-anchor="middle"><title>${h(c.label)}</title>${h(text)}</text>`;
      }).join("");
      // Marks outside an author's bounds are cut at the plot's edge, as ArcGIS cuts them.
      const clip = `<clipPath id="${clipId}"><rect x="${padL}" y="${padT}" width="${iw}" height="${ih}"/></clipPath>`;
      const name = (typeof widget.raw.accessibleName === "string" && widget.raw.accessibleName.trim()) || D.stripTags(widget.caption) || widget.name || "Serial chart";
      fill(body, `<div class="dbChart"><svg class="plot" viewBox="0 0 ${W.toFixed(0)} ${H.toFixed(0)}" preserveAspectRatio="none" style="height:${H.toFixed(0)}px;flex:none" role="group" aria-label="${h(name)}"><defs>${clip}</defs><g${sizeOf(axes.value.labelSize)}>${grid}</g><g clip-path="url(#${clipId})">${behind}${marks}${before ? `<g pointer-events="none">${before}</g>` : ""}</g>${guideText ? `<g>${guideText}</g>` : ""}<g${sizeOf(axes.category.labelSize)}>${labels}</g>${vTitle}${cTitle}</svg>${legend}</div>`);
    });

    if (pickable) {
      const pick = async target => {
        const g = target.closest(".bar[data-cat]");
        if (!g) return;
        const c = categories[Number(g.dataset.cat)];
        if (!spec.dateAxis) { await toggleCategory(widget, c.category, info, spec.categoryField); return; }
        // A period of a date chart selects its moments, from its first to its last (INFERRED: the Dashboards app's
        // selection on a date axis was not observed; a range is what a period means).
        const was = state.selections[widget.id];
        const [from, to] = D.periodRange(String(c.category), spec.dateAxis.period, timeZone);
        const same = was && Number(was.min) === from;
        const f = fieldOf(info, spec.categoryField);
        await select(widget.id, same ? null : { min: from, max: to, fieldType: f ? f.type : "esriFieldTypeDate", field: spec.categoryField, label: c.label });
      };
      // A guide's edge or label over a mark does not take the mark's click.
      const under = e => (e.target.closest(".guide, .guideEdge") && document.elementsFromPoint(e.clientX, e.clientY).find(x => x.closest(".bar[data-cat]"))) || e.target;
      body.onclick = e => pick(under(e));
      body.onkeydown = e => { if ((e.key === "Enter" || e.key === " ") && e.target.closest(".bar")) { e.preventDefault(); pick(e.target); } };
    }
  };

  DRAW.pieChartWidget = async (widget, body, plan) => {
    const main = await chartData(widget, plan);
    if (!main) { fill(body, noData(widget)); return; }
    if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
    const spec = D.chartSpec(widget);
    if (!spec.categoryField) { fill(body, stateLine("This chart has no category field yet.")); return; }
    const points = D.chartPoints(main.result.rows, spec).filter(p => p.value > 0);
    if (!points.length) { fill(body, noData(widget)); return; }
    const info = main.result.layer && main.result.layer.info;
    const total = points.reduce((t, p) => t + p.value, 0);
    const pickable = isSource(widget);
    const selected = selectedValues(widget);
    const colour = (p, i) => spec.colours.get(p.category === null ? null : String(p.category)) || PALETTE[i % PALETTE.length];
    const fmt = v => D.formatNumber(v, spec.valueFormat, state.model.prefixes, LOCALE);
    const pct = v => D.formatNumber(v, spec.percentageFormat, state.model.prefixes, LOCALE);
    const named = markNamer(widget, info, spec, fmt);
    let angle = -Math.PI / 2;
    const R = 90, r0 = R * Math.max(0, Math.min(0.9, spec.innerRadius / 100));
    const slices = points.map((p, i) => {
      const a = (p.value / total) * Math.PI * 2;
      const a0 = angle, a1 = angle + Math.min(a, Math.PI * 2 - 1e-6);
      angle += a;
      const big = a1 - a0 > Math.PI ? 1 : 0;
      const P = (rr, t) => `${(100 + rr * Math.cos(t)).toFixed(2)},${(100 + rr * Math.sin(t)).toFixed(2)}`;
      const d = r0 > 0
        ? `M${P(R, a0)} A${R},${R} 0 ${big} 1 ${P(R, a1)} L${P(r0, a1)} A${r0},${r0} 0 ${big} 0 ${P(r0, a0)} Z`
        : `M100,100 L${P(R, a0)} A${R},${R} 0 ${big} 1 ${P(R, a1)} Z`;
      const pressed = selected.has(valueKey(p.category));
      const label = `${named(p.label, p.value)} (${pct(p.value / total)})`;
      return { p, i, d, pressed, label, dim: selected.size && !pressed };
    });
    fill(body, `<div class="dbChart">
      <svg class="plot" viewBox="0 0 200 200" role="img" aria-label="${h(slices.map(s => s.label).join("; "))}">
        ${slices.map(s => `<g class="bar${s.dim ? " dim" : ""}" data-i="${s.i}"><title>${h(s.label)}</title><path d="${s.d}" fill="${colour(s.p, s.i)}" stroke="var(--surface)" stroke-width="1"/></g>`).join("")}
      </svg>
      <ul class="dbLegend">${slices.map(s => `<li>${pickable
        ? `<button type="button" data-i="${s.i}" data-key="pie-${s.i}" aria-pressed="${s.pressed}"><span class="dbSwatch" style="background:${colour(s.p, s.i)}"></span>${h(s.label)}</button>`
        : `<span><span class="dbSwatch" style="background:${colour(s.p, s.i)}"></span> ${h(s.label)}</span>`}</li>`).join("")}</ul>
    </div>`);
    if (pickable) {
      body.onclick = e => {
        const el = e.target.closest("[data-i]");
        if (el) toggleCategory(widget, points[Number(el.dataset.i)].category, info, spec.categoryField);
      };
    }
  };

  // ---- features: list, table, details

  const roving = D.roving;

  /** Whether a widget needs its features' shapes: a map action, or a geometry filter, starts from it. */
  const needsGeometry = widget => widget.events.some(e => e.actions.some(a => a.type !== "filter" || a.targets.some(t => t.by === "geometry")));

  /** A feature picked in a list or a table: its id selected, its shape handed to the map actions. */
  async function pickFeatures(widget, result, indexes) {
    const ids = indexes.map(i => valueOf(result.rows[i], result.idField)).filter(v => v !== null && v !== undefined);
    const geometries = indexes.map(i => (result.features[i] || {}).geometry).filter(Boolean);
    // One feature is named by its display field, else its first non-id field, for the captions and the status.
    const info = result.layer && result.layer.info;
    const row = indexes.length === 1 ? result.rows[indexes[0]] : null;
    const key = row && ((info && info.displayField && info.displayField in row) ? info.displayField : Object.keys(row).find(k => k !== result.idField));
    const label = row && key ? String(displayValue(info, key, row[key]) ?? "") : "";
    await select(widget.id, ids.length ? { objectIds: ids, idField: result.idField, extent: extentOf(geometries), geometries, label } : null, geometries);
  }

  const selectedIds = widget => new Set(((state.selections[widget.id] || {}).objectIds || []).map(String));

  // ------------------------------------------------------------------- an experience List's card (ADR-361 §5.35 step 104)

  /** Words of the runtime said in the page's language where i18n.js is loaded; English where it is not. */
  const sayIn = (text, ...args) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(text, ...args)
    : String(text).replace(/\{(\d+)\}/g, (all, i) => String(args[Number(i)] ?? "")));

  /** The object URLs of List rows' attachments, kept while the page is open: a row drawn again reuses its picture. */
  const rowFiles = new Map();

  /**
   * The first picture attached to each row's record, as `objectId → { url, name }`: one `queryAttachments` request for the
   * rows drawn. A layer that answers none, or refuses, gives an empty map, and those rows show no picture.
   */
  async function rowAttachments(result) {
    const out = new Map();
    const info = result.layer && result.layer.info;
    if (!result.layer || !result.layer.url || !info || info.hasAttachments === false) return out;
    const oidField = info.objectIdField || result.idField;
    const ids = result.rows.map(r => valueOf(r, oidField)).filter(v => Number.isFinite(Number(v)));
    if (!ids.length) return out;
    try {
      const body = await api(`${result.layer.url}/queryAttachments`, { objectIds: ids.join(","), f: "json" });
      for (const g of (body && body.attachmentGroups) || []) {
        const pic = (g.attachmentInfos || []).find(a => /^image\//i.test(String(a.contentType || "")));
        if (pic) out.set(String(g.parentObjectId), { url: `${result.layer.url}/${encodeURIComponent(g.parentObjectId)}/attachments/${encodeURIComponent(pic.id)}`, name: String(pic.name || "") });
      }
    } catch { /* no pictures */ }
    return out;
  }

  /**
   * The symbol a record is drawn with in its layer — simple, unique value on its first field, class breaks — with the
   * class's label, which names it where the symbol's colour alone would (ux round 92, finding 10); null for none.
   */
  function rowSymbol(info, row) {
    const r = SYM.whole(info && info.drawingInfo && info.drawingInfo.renderer);
    if (!r) return null;
    const other = r.defaultSymbol ? { symbol: r.defaultSymbol, label: String(r.defaultLabel || "") } : null;
    // A simple renderer has no classes: its label is the layer's name, which names no category (ux round 93).
    if (r.type === "simple") return r.symbol ? { symbol: r.symbol, label: "" } : null;
    if (r.type === "uniqueValue" && r.field1) {
      const v = valueOf(row, r.field1);
      const key = v === null || v === undefined ? null : String(v);
      const hit = (r.uniqueValueInfos || []).find(u => (key === null ? u.value === "<Null>" || u.value === "" : String(u.value) === key));
      return hit && hit.symbol ? { symbol: hit.symbol, label: String(hit.label || hit.value || "") } : other;
    }
    if (r.type === "classBreaks" && r.field) {
      const n = Number(valueOf(row, r.field));
      if (!Number.isFinite(n) || n < Number(r.minValue ?? -Infinity)) return other;
      const hit = (r.classBreakInfos || []).slice().sort((a, b) => Number(a.classMaxValue) - Number(b.classMaxValue)).find(b => n <= Number(b.classMaxValue));
      return hit && hit.symbol ? { symbol: hit.symbol, label: String(hit.label || "") } : other;
    }
    return null;
  }

  /** Whether an address is this server's, which the page's policy lets it show. */
  const ownAddress = url => { try { return new URL(url, location.href).origin === location.origin; } catch { return false; } };

  /**
   * One List row drawn as its card places its widgets: bands top to bottom, the widgets of a band side by side with
   * their shares of the card's width. A text is its template filled and cleaned as any list row is; a picture is this
   * server's address, a link where it is another site's (the page shows no other site's pictures), the record's first
   * attached picture, or its symbol; a button is a link, a page's address or a window it opens. Answers the row's HTML
   * and its name — its texts' words — which the row's choosing button carries where the List can be chosen in.
   */
  function cardRowHtml(lay, values, row, info, atts, oid, quiet = false) {
    const fill = tpl => String(tpl ?? "").replace(/\{([^{}\s][^{}]*)\}/g, (all, k) => { const v = values[k.trim()]; return v === null || v === undefined ? "" : String(v); });
    const texts = new Map();
    for (const band of lay.bands) for (const x of band) if (x.kind === "text") texts.set(x, D.fillTemplate(x.html, values, undefined, itemContext()));
    const said = [...texts.values()].map(t => D.stripTags(t)).filter(Boolean);
    const name = said.join(" ").trim();
    // A new tab is said, as the page's other links say it (ux round 92, finding 8).
    const newTab = `<span class="dbSr"> ${h(sayIn("(opens in a new tab)"))}</span>`;
    const linkOpen = (link, cls, attrs) => {
      if (!link) return null;
      if (link.dialog) return { open: `<button type="button" class="${cls}" data-xb-dialog="${h(link.dialog)}" aria-haspopup="dialog"${attrs}>`, close: "</button>" };
      const href = D.safeUrl(fill(link.href));
      if (!href) return null;
      return { open: `<a class="${cls}" href="${h(href)}"${link.target ? ' target="_blank" rel="noopener noreferrer"' : ""}${attrs}>`, close: (link.target ? newTab : "") + "</a>" };
    };
    const picture = x => {
      // A picture named by a word the row already says is not said again; an attachment's file name is no name
      // (finding 7). A picture that is a link keeps a name, since the link needs one.
      const authoredAlt = fill(x.alt).trim();
      const alt = x.link ? authoredAlt : (said.includes(authoredAlt) ? "" : authoredAlt);
      const tip = fill(x.tip) ? ` title="${h(fill(x.tip))}"` : "";
      const look = `object-fit:${x.fit === "cover" ? "cover" : "contain"};${x.round ? "border-radius:50%;aspect-ratio:1;" : ""}`;
      const src = x.src || {};
      let inner = "";
      if (src.type === "symbol") {
        const sym = rowSymbol(info, row);
        const named = sym && sym.label ? ` role="img" aria-label="${h(sym.label)}"` : ' aria-hidden="true"';
        inner = `<span class="xbRowSym" style="--xb-sym:${Math.round(Math.min(x.height, 28 * (src.scale || 1)))}px"${named}${tip}>${SYM.swatchHtml(sym && sym.symbol, "#888")}</span>`;
      } else if (src.type === "attachment") {
        const a = atts.get(String(oid));
        inner = a ? `<img class="xbRowImg" data-xb-file="${h(a.url)}" alt="${h(alt)}"${tip} style="${look}">` : "";
      } else {
        const url = D.safeUrl(src.type === "static" ? src.url : fill(src.template), true);
        if (url && ownAddress(url)) inner = `<img class="xbRowImg" src="${h(url)}" alt="${h(alt)}"${tip} style="${look}">`;
        else if (url && /^https?:/i.test(url)) {
          let host = "";
          try { host = new URL(url).host; } catch { /* not an address */ }
          // The host on a line of its own, broken only at its dots: it is the part that says where the link goes (finding 3).
          // Left to right in an Arabic page too, so its brackets stay round it; named whole, as the breaks would be read as pauses (ux round 93).
          const hostHtml = host ? ` <span class="xbRowHost" dir="ltr" translate="no">(${host.split(".").map(part => h(part)).join(".<wbr>")})</span>` : "";
          const label = `${sayIn("Picture on another site")}${host ? ` (${host})` : ""} ${sayIn("(opens in a new tab)")}`;
          inner = `<a class="xbRowOff" href="${h(url)}" target="_blank" rel="noopener noreferrer" aria-label="${h(label)}">${h(sayIn("Picture on another site"))}${hostHtml}</a>`;
        }
      }
      if (!inner) return "";
      const l = /^<a /.test(inner) ? null : linkOpen(x.link, "xbRowLink", alt ? "" : ` aria-label="${h(sayIn("Open"))}"`);
      return l ? l.open + inner + l.close : inner;
    };
    const button = x => {
      const lk = x.look || {};
      const l0 = x.link;
      const tip = fill(x.tip) ? ` title="${h(fill(x.tip))}"` : "";
      const ground = lk.background ? safeColour(lk.background) : surfaceColour();
      // The author's text colour, held to 4.5:1 on what it is drawn on, as the List's own text is (finding 12).
      const ink = lk.color ? D.readableColour(safeColour(lk.color), ground, "var(--ink)", 4.5) : "";
      const style = [lk.background ? `background:${lk.background}` : "", ink ? `color:${ink}` : "", lk.bold ? "font-weight:600" : "",
        lk.size ? `font-size:${lk.size}px` : "", lk.border ? `border:${lk.border.width}px ${lk.border.type} ${lk.border.color}` : (lk.background ? "border-color:transparent" : ""),
        lk.radius !== null && lk.radius !== undefined ? `border-radius:${lk.radius}px` : "", `min-height:${Math.min(x.height, 48)}px`].filter(Boolean).join(";");
      const text = `<span translate="no">${h(fill(x.text))}</span>`;
      const attrs = tip + (style ? ` style="${h(style)}"` : "");
      const l = linkOpen(l0, "xbRowBtn", attrs);
      if (l) return l.open + text + l.close;
      // A link the record leaves empty draws nothing, keeping its room, as a picture does (finding 4); a button its
      // author gave no link is drawn dimmed, and a press on it passes to the row.
      return l0 ? "" : `<span class="xbRowBtn off" aria-disabled="true"${attrs}>${text}</span>`;
    };
    const band = items => items.map(x => {
      const box = `flex:0 1 ${x.width}%;margin-inline-start:${x.gap}%;`;
      // Its words are the row's choosing button's name, so a text holding nothing to press is not read a second time (ux round 93).
      if (x.kind === "text") return `<div class="xbRowText" style="${box}"${quiet && !/<(a|button|input)\b/i.test(texts.get(x)) ? ' aria-hidden="true"' : ""}>${texts.get(x)}</div>`;
      // A row with no picture keeps the picture's room, so its other widgets stand where the card puts them.
      if (x.kind === "image") {
        const p = picture(x);
        const off = /class="xbRowOff"/.test(p);
        return `<div class="xbRowPic${off ? " xbRowPicOff" : ""}" style="${box}${off ? "min-height" : "height"}:${x.height}px"${p ? "" : ' aria-hidden="true"'}>${p}</div>`;
      }
      const btn = button(x);
      return `<div class="xbRowAct" style="${box}"${btn ? "" : ' aria-hidden="true"'}>${btn}</div>`;
    }).join("");
    return { html: `<div class="xbRowCard">${lay.bands.map(b => `<div class="xbRowBand">${band(b)}</div>`).join("")}</div>`, name };
  }

  /** After a List with cards is drawn: its attached pictures read with the page's token, its windows opened, its links kept from choosing the row. */
  function wireCardRows(body) {
    for (const img of body.querySelectorAll("img[data-xb-file]")) {
      fileUrl(img.dataset.xbFile, rowFiles).then(u => { if (u && img.isConnected) img.src = u; else if (!u) img.hidden = true; });
    }
    for (const img of body.querySelectorAll("img.xbRowImg:not([data-xb-file])")) img.addEventListener("error", () => { img.hidden = true; }, { once: true });
    for (const el of body.querySelectorAll(".xbRowCard a, .xbRowCard button:not(.xbRowPick)")) {
      el.addEventListener("click", e => {
        e.stopPropagation();
        if (el.dataset.xbDialog) window.dispatchEvent(new CustomEvent("graticula-open-dialog", { detail: { id: el.dataset.xbDialog, opener: el } }));
      });
      el.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") e.stopPropagation(); });
    }
  }

  DRAW.listWidget = async (widget, body, plan) => {
    const got = await answers(widget, plan, { geometry: needsGeometry(widget) });
    const main = got.main || Object.values(got)[0];
    if (!main) { fill(body, noData(widget)); return; }
    if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
    const result = main.result;
    keepResult(widget, result);
    if (!result.rows.length) { fill(body, noData(widget)); return; }
    const info = result.layer.info;
    const template = typeof widget.raw.text === "string" && widget.raw.text.trim() ? widget.raw.text
      : `{${(info && info.displayField) || result.idField}}`;
    const script = D.formattingScript(widget);
    const pickable = isSource(widget);
    const chosen = selectedIds(widget);
    // An experience List whose card holds pictures or buttons is drawn as its card places them (step 104).
    const lay = widget.raw.rowLayout && Array.isArray(widget.raw.rowLayout.bands) ? widget.raw.rowLayout : null;
    const atts = lay && lay.bands.some(b => b.some(x => x.kind === "image" && x.src && x.src.type === "attachment")) ? await rowAttachments(result) : new Map();
    const oidField = (info && info.objectIdField) || result.idField;
    // The one tab stop is written into the markup (second design review N3): fill() gives focus back as it draws, before
    // roving() runs, and an option with no tabindex cannot take it.
    const stop = Math.max(0, result.rows.findIndex(r => chosen.has(String(valueOf(r, result.idField)))));
    const rows = result.rows.map((row, i) => {
      const values = {};
      for (const k of Object.keys(row)) values[k] = displayValue(info, k, row[k]);
      let style = "";
      if (script) {
        try {
          const out = D.runFormatting(Arcade, script, { $datapoint: row }) || {};
          for (const [k, v] of Object.entries(out.attributes || {})) values[`expression/${k}`] = v;
          // Body text: 4.5:1 against what it is drawn on, the row's own background or the surface (second review, R6).
          const ground = out.backgroundColor ? safeColour(out.backgroundColor) : surfaceColour();
          if (out.textColor) style += `color:${D.readableColour(safeColour(out.textColor), ground, "var(--ink)", 4.5)};`;
          if (out.backgroundColor) style += `background:${safeColour(out.backgroundColor)};`;
        } catch { /* a failing expression leaves the row as its template draws it */ }
      }
      // An experience List's Arcade parts (ADR-361 §5.35 step 79): each script run for the row as `$feature`.
      if (Arcade && widget.raw.rowScripts && typeof widget.raw.rowScripts === "object") {
        for (const [k, scr] of Object.entries(widget.raw.rowScripts)) {
          try { const v = D.runFormatting(Arcade, scr, { $feature: row }); values[`expression/${k}`] = ["number", "string", "boolean"].includes(typeof v) ? v : ""; }
          catch { values[`expression/${k}`] = ""; }
        }
      }
      const card = lay ? cardRowHtml(lay, values, row, info, atts, valueOf(row, oidField), pickable) : null;
      const html = card ? card.html : D.fillTemplate(template, values, undefined, itemContext());
      const id = String(valueOf(row, result.idField));
      // A card holding links and buttons is not an option of a listbox, which may hold nothing a reader presses: the row
      // is chosen by a button of its own, named by its words, under the whole card, as a table's row is (ux round 92, 1).
      if (card && pickable) {
        // The key is the button's, which takes the focus back after the row is chosen and the list drawn again (ux round 93, M1).
        const named = card.name || String(values[(info && info.displayField) || result.idField] ?? "").trim() || sayIn("(no name)");
        const pick = `<button type="button" class="pickrow xbRowPick" tabindex="${i === stop ? 0 : -1}" data-i="${i}" data-key="row-${h(id)}" aria-pressed="${chosen.has(id)}"><span class="dbSr">${h(named)}</span></button>`;
        return `<li class="row xbCardRow" data-i="${i}"${style ? ` style="${style}"` : ""}>${html.replace('<div class="xbRowCard">', `<div class="xbRowCard">${pick}`)}</li>`;
      }
      return pickable
        ? `<li class="row" role="option" tabindex="${i === stop ? 0 : -1}" data-i="${i}" data-key="row-${h(id)}" aria-selected="${chosen.has(id)}"${style ? ` style="${style}"` : ""}>${html}</li>`
        : `<li><div class="row"${style ? ` style="${style}"` : ""}>${html}</div></li>`;
    });
    const name = h(D.stripTags(widget.caption) || widget.name || "List");
    const search = searchBox(widget, D.stripTags(widget.caption) || widget.name || "list");
    const cards = !!lay && pickable;
    fill(body, search + (cards ? `<ul class="dbList dbCards" aria-label="${name}" translate="no">${rows.join("")}</ul>` : pickable
      ? `<ul class="dbList" role="listbox" aria-label="${name}"${widget.multiple ? ' aria-multiselectable="true"' : ""} translate="no">${rows.join("")}</ul>`
      : `<ul class="dbList" aria-label="${name}" translate="no">${rows.join("")}</ul>`));
    if (lay) wireCardRows(body);
    // A row the search hides gives its tab stop to the first one shown.
    wireSearch(widget, body, ".dbList > li", items => {
      if (!pickable) return;
      const stops = list => (cards ? list.map(x => x.querySelector(".xbRowPick")).filter(Boolean) : list);
      const shown = stops(items.filter(x => !x.hidden));
      if (shown.length && !shown.some(x => x.tabIndex === 0)) { for (const x of stops(items)) x.tabIndex = -1; shown[0].tabIndex = 0; }
    });
    if (cards) {
      roving(body, "li.row:not([hidden]) button.xbRowPick", el => pickFeatures(widget, result, el.getAttribute("aria-pressed") === "true" && selectedIds(widget).size <= 1 ? [] : [Number(el.dataset.i)]),
        el => el.getAttribute("aria-pressed") === "true");
    } else if (pickable) {
      // One tab stop: the selected row, else the first; arrows, Home and End move, Enter and Space choose (UX review R9).
      // A chosen row pressed again clears the choice; where more than one is chosen (an experience's address chooses
      // several), it keeps that row alone, as ArcGIS does (ADR-361 ux review 32).
      roving(body, "li.row:not([hidden])", el => pickFeatures(widget, result, el.getAttribute("aria-selected") === "true" && selectedIds(widget).size <= 1 ? [] : [Number(el.dataset.i)]),
        el => el.getAttribute("aria-selected") === "true");
    }
  };

  /** Shows a table's "scroll sideways" line while the table is wider than the widget's body (D-509). */
  function markWide(body) {
    const hint = body.querySelector(".dbWideHint");
    const table = body.querySelector("table.dbTable");
    if (hint) hint.hidden = !(table && table.scrollWidth > body.clientWidth + 1);
  }
  const wideWatch = new ResizeObserver(entries => { for (const entry of entries) markWide(entry.target); });

  /**
   * What a table, a list or a details widget last drew — its layer, records and id field — kept for an experience's data
   * actions, which act on the records a widget has loaded (ADR-361 §5.35 step 49).
   */
  function keepResult(widget, result) {
    const held = state.drawn.get(widget.id);
    if (held) held.result = result;
  }

  /** A widget's last drawn records, the ids selected in it, and the one a details widget shows. */
  function recordsOf(id) {
    const held = state.drawn.get(id);
    if (!held || !held.result || !held.result.layer) return null;
    const r = held.result;
    const at = held.widget && held.widget.type === "detailsWidget" ? Math.min(held.at || 0, Math.max(0, r.rows.length - 1)) : null;
    return { layer: r.layer, idField: r.idField, rows: r.rows, features: r.features || [], selected: selectedIds(held.widget), at };
  }

  DRAW.tableWidget = async (widget, body, plan) => {
    const got = await answers(widget, plan, { geometry: needsGeometry(widget) });
    const main = got.main || Object.values(got)[0];
    if (!main) { fill(body, noData(widget)); return; }
    if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
    const result = main.result;
    keepResult(widget, result);
    if (!result.rows.length) { fill(body, noData(widget)); return; }
    const info = result.layer.info;
    const columns = D.tableColumns(widget, (info && info.fields) || []);
    const pickable = isSource(widget) && !!result.features;
    const chosen = selectedIds(widget);
    const held = state.drawn.get(widget.id);
    const sort = held.sort || null;
    const order = result.rows.map((_, i) => i);
    if (sort) {
      order.sort((a, b) => {
        const x = valueOf(result.rows[a], sort.name), y = valueOf(result.rows[b], sort.name);
        const c = x === y ? 0 : x === null ? 1 : y === null ? -1 : x < y ? -1 : 1;
        return sort.desc ? -c : c;
      });
    }
    const numeric = name => { const f = fieldOf(info, name); return f ? /Integer|Double|Single|OID/.test(f.type) : typeof valueOf(result.rows[0], name) === "number"; };
    const head = columns.map((c, ci) => {
      const now = sort && sort.name === c.name ? (sort.desc ? "descending" : "ascending") : "none";
      const arrow = now === "ascending" ? "▲" : now === "descending" ? "▼" : "";
      return `<th scope="col" aria-sort="${now}"${numeric(c.name) ? ' class="num"' : ""}><button type="button" data-sort="${h(c.name)}" data-key="sort-${h(c.name)}"><span translate="no">${h(c.label)}</span>${arrow ? `<span class="dbSortArrow" aria-hidden="true">${arrow}</span>` : ""}</button></th>`;
    }).join("");
    const first = order.find(i => chosen.has(String(valueOf(result.rows[i], result.idField))));
    const stopAt = first === undefined ? order[0] : first;
    const bodyRows = order.map(i => {
      const row = result.rows[i];
      const id = String(valueOf(row, result.idField));
      // A selection made elsewhere — an experience's Select widget (ADR-361 §5.12) — shows even where rows cannot be picked.
      const on = chosen.has(id);
      return `<tr data-i="${i}"${on ? ' class="on"' : ""}>${columns.map((c, ci) => {
        const text = h(displayValue(info, c.name, valueOf(row, c.name), c.format, c.label));
        // dir="auto" on the cell below: a date or a number keeps its own order in a right-to-left page.
        const cell = pickable && ci === 0 ? `<button type="button" class="pickrow" tabindex="${i === stopAt ? 0 : -1}" data-i="${i}" data-key="tr-${h(id)}" aria-pressed="${on}">${text || "(blank)"}</button>` : text;
        return `<td${numeric(c.name) ? ' class="num"' : ""} translate="no" dir="auto">${cell}</td>`;
      }).join("")}</tr>`;
    }).join("");
    const count = result.rows.length;
    // The count above the table, where it is seen without scrolling (second design review).
    fill(body, `<p class="dbCount">${count === 1 ? "1 row" : `${count.toLocaleString(LOCALE)} rows`}<span class="dbWideHint" hidden> · scroll sideways for all ${columns.length} columns</span></p>
      <table class="dbTable"><caption class="vh"><span${D.stripTags(widget.caption) || widget.name ? ' translate="no"' : ""}>${h(D.stripTags(widget.caption) || widget.name || "Table")}</span>${pickable ? `<span>. </span><span>${h("The button in a row's first cell selects the row.")}</span>` : ""}</caption>
      <thead><tr>${head}</tr></thead><tbody>${bodyRows}</tbody></table>`);
    // D-509: a table wider than its widget says so, beside the count, while it is (a phone's 390 px among them).
    if (!held.wideWatched) { wideWatch.observe(body); held.wideWatched = true; }
    markWide(body);
    const sortBy = e => {
      const button = e.target.closest("[data-sort]");
      if (!button) return false;
      const name = button.dataset.sort;
      held.sort = sort && sort.name === name ? { name, desc: !sort.desc } : { name, desc: false };
      DRAW.tableWidget(widget, body, plan);
      return true;
    };
    // One handler for the body, assigned, whatever is drawn in it (second design review N1).
    if (pickable) roving(body, "button.pickrow", el => pickFeatures(widget, result, el.getAttribute("aria-pressed") === "true" && selectedIds(widget).size <= 1 ? [] : [Number(el.dataset.i)]),
      el => el.getAttribute("aria-pressed") === "true", sortBy);
    else { body.onclick = sortBy; body.onkeydown = null; }
  };

  DRAW.detailsWidget = async (widget, body, plan) => {
    const got = await answers(widget, plan);
    const main = got.main || Object.values(got)[0];
    if (!main) { fill(body, noData(widget)); return; }
    if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
    // A selection shared to it — an experience's Select widget (ADR-361 §5.20) — narrows it to the rows selected.
    const chosen = selectedIds(widget);
    const only = chosen.size ? main.result.rows.filter(r => chosen.has(String(valueOf(r, main.result.idField)))) : [];
    const narrowed = only.length ? { ...main.result, rows: only, features: (main.result.features || []).filter(f => chosen.has(String(valueOf(f.attributes || {}, main.result.idField)))) } : main.result;
    // An experience's Feature Info that limits its records keeps that many (`limitGraphics`, `maxGraphics`; ADR-361 §5.12).
    const most = Number(widget.raw.maxRecords) > 0 ? Number(widget.raw.maxRecords) : 0;
    const result = most && narrowed.rows.length > most ? { ...narrowed, rows: narrowed.rows.slice(0, most), features: (narrowed.features || []).slice(0, most) } : narrowed;
    keepResult(widget, result);
    if (!result.rows.length) { fill(body, noData(widget)); return; }
    const info = result.layer.info;
    const held = state.drawn.get(widget.id);
    const at = Math.min(held.at || 0, result.rows.length - 1);
    const row = result.rows[at];
    const values = {};
    for (const k of Object.keys(row)) values[k] = displayValue(info, k, row[k]);
    // An experience's Feature Info whose `styleType` is `usePopupDefined` shows the web map's pop-up for its layer, as a
    // map's card does (popup-card.js; ADR-361 §5.35 step 6). Without a pop-up in the map, every field, as before.
    const popupInfo = widget.raw.usePopup && PC ? result.layer.popupInfo : null;
    // An experience's Feature Info (ADR-361 §5.12): the parts it turns off, who edited the record last, and its text style.
    const parts = widget.raw.parts || {};
    const hides = `${parts.fields === false ? " xbNoFields" : ""}${parts.media === false ? " xbNoMedia" : ""}${parts.attachments === false ? " xbNoAttachments" : ""}`;
    const edited = widget.raw.lastEdit ? lastEditLine(info, row) : "";
    const ts = widget.raw.textStyle || {};
    const paint = [ts.color && safeColour(ts.color) !== "inherit" ? `color:${safeColour(ts.color)}` : "", ts.background && safeColour(ts.background) !== "inherit" ? `background:${safeColour(ts.background)}` : "",
      ts.fontSize && /^\d+(\.\d+)?(px|rem|em)$/.test(ts.fontSize) ? `font-size:${ts.fontSize}` : ""].filter(Boolean).join(";");
    const styled = (paint ? ` style="${h(paint)}"` : "") + (paint.includes("font-size") ? " data-sized" : "");
    if (popupInfo) {
      const kept = held.popupKept && held.popupKept.row === row ? held.popupKept.map : new Map();
      held.popupKept = { row, map: kept };
      const asks = [];
      const card = popupMarkup(popupInfo, { ...row }, info, null, 0, kept, asks);
      const cardTitle = widget.raw.showTitle === false ? card.replace(/^<h4 class="ptitle"[^>]*>[\s\S]*?<\/h4>/, "") : card;
      fill(body, `<div class="dbDetails dbPopBody${hides}"${styled}>${cardTitle}${edited}
        ${result.rows.length > 1 ? `<div class="dbPager"><button type="button" data-step="-1" data-key="prev" ${at === 0 ? "disabled" : ""}>Previous</button>
          <span><bdi dir="ltr">${at + 1} / ${result.rows.length}</bdi></span>
          <button type="button" data-step="1" data-key="next" ${at >= result.rows.length - 1 ? "disabled" : ""}>Next</button></div>` : ""}</div>`);
      if (asks.length) {
        const gen = held.gen;
        readAsks(asks, { url: result.layer.url, info }, { getProperties: () => row }, 0, kept, popupTurn)
          .then(again => { if (again && held.gen === gen && body.isConnected) DRAW.detailsWidget(widget, body, plan); });
      }
    }
    const content = typeof widget.raw.text === "string" && widget.raw.text.trim()
      ? `<div class="dbRich">${D.fillTemplate(widget.raw.text, values, undefined, itemContext())}</div>`
      : `<dl>${Object.keys(row).filter(k => k !== result.idField && !((fieldOf(info, k) || {}).type === "esriFieldTypeGlobalID")).map(k => {
        const f = fieldOf(info, k);
        return `<dt translate="no" dir="auto">${h((f && f.alias) || k)}</dt><dd translate="no" dir="auto">${h(values[k])}</dd>`;
      }).join("")}</dl>`;
    // The current family's details widget has no template: the app titled it "layer: display field value" and left the
    // object id and global id out (observed, 4.33.0, ADR-320 condition 3).
    const display = info && info.displayField && row[info.displayField] !== undefined ? values[info.displayField] : null;
    const title = popupInfo ? "" : widget.raw.showTitle === true && !(typeof widget.raw.text === "string" && widget.raw.text.trim())
      ? `<p class="dbDetailsTitle" translate="no">${h(info && info.name ? `${info.name}${display !== null && display !== "" ? `: ${display}` : ""}` : display ?? "")}</p>` : "";
    if (!popupInfo) fill(body, `<div class="dbDetails${hides}"${styled}>${title}${parts.fields === false ? "" : content}${edited}
      ${result.rows.length > 1 ? `<div class="dbPager"><button type="button" data-step="-1" data-key="prev" ${at === 0 ? "disabled" : ""}>Previous</button>
        <span><bdi dir="ltr">${at + 1} / ${result.rows.length}</bdi></span>
        <button type="button" data-step="1" data-key="next" ${at >= result.rows.length - 1 ? "disabled" : ""}>Next</button></div>` : ""}</div>`);
    body.onclick = async e => {
      const b = e.target.closest("[data-step]");
      if (!b) return;
      const step = Number(b.dataset.step);
      held.at = Math.max(0, Math.min(result.rows.length - 1, at + step));
      await DRAW.detailsWidget(widget, body, plan);
      // The button pressed is disabled at either end: the focus goes to the other, not to the page (fourth ux review).
      const same = body.querySelector(`[data-step="${step}"]`), other = body.querySelector(`[data-step="${-step}"]`);
      if (same && same.disabled && other) other.focus();
      say(`Record ${held.at + 1} of ${result.rows.length}.`, false, true);
    };
  };

  /**
   * Who edited a record last and when, where its layer tracks edits (`editFieldsInfo`): an experience's Feature Info
   * shows it under the pop-up, as Portal's does where the layer has update tracking (ADR-361 §5.12).
   */
  function lastEditLine(info, row) {
    const e = info && info.editFieldsInfo ? info.editFieldsInfo : null;
    if (!e) return "";
    const who = e.editorField ? valueOf(row, e.editorField) : null;
    const when = e.editDateField ? valueOf(row, e.editDateField) : null;
    const date = when !== null && when !== undefined && when !== "" && !Number.isNaN(new Date(when).getTime())
      ? new Date(when).toLocaleString(document.documentElement.lang || undefined, { dateStyle: "medium", timeStyle: "short" }) : "";
    const name = who !== null && who !== undefined && String(who).trim() ? String(who).trim() : "";
    const text = name && date ? `Last edited by ${name} on ${date}.` : date ? `Last edited on ${date}.` : name ? `Last edited by ${name}.` : "";
    return text ? `<p class="dbLastEdit">${h(text)}</p>` : "";
  }

  // ---- text and content

  /** The first answer's first row as template values, for rich text and embedded content that read a dataset. */
  async function firstRowValues(widget, plan) {
    if (!plan.length) return {};
    const got = await answers(widget, plan);
    const main = got.main || Object.values(got)[0];
    if (!main || main.result.waiting || !main.result.rows.length) return {};
    const row = main.result.rows[0];
    const info = main.result.layer && main.result.layer.info;
    const values = {};
    for (const k of Object.keys(row)) values[k] = displayValue(info, k, row[k]);
    return values;
  }

  DRAW.richTextWidget = async (widget, body, plan) => {
    const values = await firstRowValues(widget, plan);
    const text = typeof widget.raw.text === "string" ? widget.raw.text : "";
    fill(body, text.trim() ? `<div class="dbRich" translate="no">${D.fillTemplate(text, values, undefined, itemContext())}</div>` : stateLine("This rich text is empty."));
  };

  DRAW.embeddedContentWidget = async (widget, body, plan) => {
    const values = await firstRowValues(widget, plan);
    const raw = String(widget.raw.url || "").replace(/\{([^{}]+)\}/g, (m, k) => (k in values ? encodeURIComponent(values[k]) : m));
    const url = D.safeUrl(raw);
    if (!url) { fill(body, stateLine("This embedded content has no address it can open.")); return; }
    let parsed = null;
    try { parsed = new URL(url, location.href); } catch { /* not an address */ }
    const own = parsed && parsed.origin === location.origin;
    if (widget.raw.contentType === "image" && own) {
      fill(body, `<div class="dbEmbed"><img src="${h(parsed.href)}" alt="${h(widget.name || "Embedded image")}"></div>`);
      return;
    }
    // This server's own page, or one of a site the administrator allows (ADR-384 §5.4), is shown in its place.
    await readSites();
    if (parsed && /^https?:$/.test(parsed.protocol) && mayShow(parsed.href) && (widget.raw.contentType !== "video" || own)) {
      if (widget.raw.contentType === "image") { fill(body, `<div class="dbEmbed"><img src="${h(parsed.href)}" alt="${h(widget.name || "Embedded image")}" referrerpolicy="no-referrer"></div>`); return; }
      const box = document.createElement("div");
      box.className = "dbEmbed";
      box.append(framed(parsed.href, widget.name || "Embedded content"));
      body.replaceChildren(box);
      return;
    }
    // Any other site is a link that opens in its own tab (ADR-320 §5.3).
    fill(body, `<p class="dbState"><span>${h(widget.raw.contentType === "image" ? "A picture is embedded here." : widget.raw.contentType === "video" ? "A video is embedded here." : "A page is embedded here.")}</span>
      <a href="${h(parsed ? parsed.href : url)}" target="_blank" rel="noopener noreferrer">Open it in a new tab</a>${parsed && !own ? ` <span translate="no" dir="ltr">(${h(parsed.host)})</span>` : ""}</p>`);
  };

  // ---- selectors

  DRAW.categorySelectorWidget = async (widget, body, plan) => {
    const raw = widget.raw;
    const label = D.stripTags(widget.caption) || widget.name || "Category";
    const cat = raw.category || {};
    let options = [];
    let info = null;
    let fieldName = D.selectionField(widget);
    if (cat.type === "static" || cat.type === "staticValues") {
      options = (cat.staticValues || cat.values || []).map(v => (v && typeof v === "object" ? { value: v.value, label: v.label || String(v.value) } : { value: v, label: String(v) }));
      fieldName = cat.fieldName || fieldName;
    } else {
      const got = await answers(widget, plan);
      const main = got.main || Object.values(got)[0];
      if (!main) { fill(body, stateLine("This selector reads no data.")); return; }
      if (main.result.waiting) { fill(body, waitingLine(widget, main.result.waiting)); return; }
      info = main.result.layer && main.result.layer.info;
      // `category: {type: "features"}` with no field (pair c of the 2026-12-15 comparison) drew every option as "Null".
      // The value is the field its actions send to their targets, else the layer's display field; the label is the
      // author's line text where there is one, else the display field (ADR-355).
      let labelOf = null;
      if (cat.type === "features" && !fieldName) {
        const mapped = widget.events.flatMap(e => e.actions).flatMap(a => a.targets).flatMap(t => t.fieldMap).map(m => m.source).find(Boolean);
        fieldName = mapped || (info && info.displayField) || (info && info.objectIdField) || null;
        const display = (info && info.displayField) || fieldName;
        labelOf = r => (typeof cat.itemText === "string" && cat.itemText.trim() ? D.stripTags(D.fillTemplate(cat.itemText, r)) : String(valueOf(r, display) ?? ""));
      }
      options = main.result.rows.map(r => {
        if (labelOf) { const v = valueOf(r, fieldName); return { value: v, label: labelOf(r) || String(v ?? "") }; }
        const v = valueOf(r, fieldName);
        const f = fieldOf(info, fieldName);
        const coded = f && f.domain && f.domain.type === "codedValue" ? (f.domain.codedValues || []).find(c => c.code === v) : null;
        return { value: v, label: coded ? coded.name : D.categoryLabel(v, cat) };
      });
    }
    const chosen = selectedValues(widget);
    const id = `dbsel-${widget.id}`;
    // The labels a value is shown by, for the other widgets' "Filtered by" lines (UX review R3).
    state.drawn.get(widget.id).labels = Object.fromEntries(options.map(o => [valueKey(o.value), o.label]));
    const allowNone = !(raw.selection && raw.selection.allowNone === false);
    const multiple = widget.multiple;
    // `presentationMode: "dropdown"` (observed, 4.33.0, a header selector with `displayType: "list"`) is drawn closed,
    // as the app draws it: one line in the header, the list inside.
    const display = raw.presentationMode === "dropdown" ? "dropdown" : raw.displayType || raw.preferredDisplayType || "dropdown";

    // The single selector's default, applied once (format note §8, `defaultSelection: "first"`).
    const held = state.drawn.get(widget.id);
    if (!held.defaulted && !multiple && raw.selection && raw.selection.defaultSelection === "first" && options.length && !state.selections[widget.id]) {
      held.defaulted = true;
      const f = fieldOf(info, fieldName);
      state.selections[widget.id] = { values: [options[0].value], fieldType: f ? f.type : undefined, field: fieldName };
      (state.defaults = state.defaults || {})[widget.id] = JSON.parse(JSON.stringify(state.selections[widget.id]));
      updateClear();
      chosen.add(valueKey(options[0].value));
      queueMicrotask(() => redrawTargets(widget.id));
    }

    if (display === "dropdown" && !multiple) {
      fill(body, `<div class="dbSelector"><label for="${h(id)}"${ownName(widget)}>${h(label)}</label>
        <select id="${h(id)}">${allowNone ? `<option value="">All</option>` : ""}${options.map((o, i) =>
          `<option value="${i}"${chosen.has(valueKey(o.value)) ? " selected" : ""} translate="no">${h(o.label)}</option>`).join("")}</select></div>`);
      body.onchange = e => {
        if (e.target.id !== id) return;
        const i = e.target.value;
        const f = fieldOf(info, fieldName);
        select(widget.id, i === "" ? null : { values: [options[Number(i)].value], fieldType: f ? f.type : undefined, field: fieldName });
      };
      return;
    }
    const kind = multiple ? "checkbox" : "radio";
    if (display === "button_bar") {
      const items = options.map((o, i) => ({ value: String(i), label: o.label }));
      fill(body, buttonBar(id, label, items, o => chosen.has(valueKey(options[Number(o.value)].value)), ownName(widget)));
      body.onchange = null;
      body.onclick = e => {
        const b = e.target.closest("button[data-v]");
        if (!b) return;
        const i = Number(b.dataset.v);
        const pressed = b.getAttribute("aria-pressed") === "true";
        const f = fieldOf(info, fieldName);
        let picked;
        const now = new Set([...body.querySelectorAll("button[aria-pressed=true]")].map(x => Number(x.dataset.v)));
        if (multiple) picked = options.filter((o, j) => (j === i ? !pressed : now.has(j))).map(o => o.value);
        else picked = pressed ? (allowNone ? [] : [options[i].value]) : [options[i].value];
        // A selector is not drawn again when it selects (its control already shows it), so the buttons say it here.
        const on = new Set(picked.map(valueKey));
        for (const x of body.querySelectorAll("button[data-v]")) x.setAttribute("aria-pressed", String(on.has(valueKey(options[Number(x.dataset.v)].value))));
        select(widget.id, picked.length ? { values: picked, fieldType: f ? f.type : undefined, field: fieldName } : null);
      };
      return;
    }
    if (display === "dropdown") {
      // Several values from a drop-down: a disclosure holding the boxes, so a header selector stays one line high.
      // The closed control says what it filters by: the names, or "3 of 7" (UX review R2); it is named by its label and
      // that summary together.
      const names = options.filter(o => chosen.has(valueKey(o.value))).map(o => o.label);
      const held2 = state.drawn.get(widget.id);
      fill(body, `<div class="dbSelector"><span class="dbDropLabel" id="${h(id)}-label"${ownName(widget)}>${h(label)}</span>
        <details class="dbDrop"${held2.dropOpen ? " open" : ""}><summary id="${h(id)}-sum" aria-labelledby="${h(id)}-label ${h(id)}-sum">${h(D.selectionSummary(names, options.length))}</summary>
        <div class="opts" role="group" aria-labelledby="${h(id)}-label">${searchBox(widget, label)}${options.map((o, i) => `<label><input type="checkbox" name="${h(id)}" id="${h(id)}-${i}" value="${i}"${chosen.has(valueKey(o.value)) ? " checked" : ""}> <span translate="no">${h(o.label)}</span></label>`).join("")}</div>
        </details></div>`);
      wireSearch(widget, body, ".opts > label");
      const drop = body.querySelector("details.dbDrop");
      drop.addEventListener("toggle", () => { held2.dropOpen = drop.open; });
      body.onchange = e => {
        if (e.target.name !== id) return;
        const boxes = [...body.querySelectorAll(`input[name="${CSS.escape(id)}"]:checked`)];
        const picked = boxes.map(x => options[Number(x.value)].value);
        $(`${id}-sum`).textContent = D.selectionSummary(boxes.map(x => options[Number(x.value)].label), options.length);
        const f = fieldOf(info, fieldName);
        select(widget.id, picked.length ? { values: picked, fieldType: f ? f.type : undefined, field: fieldName } : null);
      };
      return;
    }
    fill(body, `<div class="dbSelector"><fieldset><legend${ownName(widget)}>${h(label)}</legend>${searchBox(widget, label)}<div class="opts">
      ${!multiple && allowNone ? `<label data-keep><input type="radio" name="${h(id)}" id="${h(id)}-none" value=""${chosen.size ? "" : " checked"}> All</label>` : ""}
      ${options.map((o, i) => `<label><input type="${kind}" name="${h(id)}" id="${h(id)}-${i}" value="${i}"${chosen.has(valueKey(o.value)) ? " checked" : ""}> <span translate="no">${h(o.label)}</span></label>`).join("")}
      </div></fieldset></div>`);
    wireSearch(widget, body, ".opts > label:not([data-keep])");
    body.onchange = e => {
      if (e.target.name !== id) return;
      const picked = [...body.querySelectorAll(`input[name="${CSS.escape(id)}"]:checked`)].map(x => x.value).filter(v => v !== "").map(i => options[Number(i)].value);
      const f = fieldOf(info, fieldName);
      select(widget.id, picked.length ? { values: picked, fieldType: f ? f.type : undefined, field: fieldName } : null);
    };
  };

  /**
   * A number selector (ADR-320 §5.5), in the observed `numericSelectorWidget` shape or the inferred one (D-500): one
   * value or a range, as number boxes (`spinner`), a slider, or both (`combination`), within its limits. Its defaults
   * are applied once when it is first drawn, as the app does (it filtered `capacity BETWEEN 0 AND 100` on opening).
   */
  DRAW.numberSelectorWidget = async (widget, body) => {
    const spec = D.numberSelectorSpec(widget.raw);
    const label = D.stripTags(widget.caption) || widget.name || "Number";
    const id = `dbnum-${widget.id}`;
    const held = state.drawn.get(widget.id);
    if (!held.defaulted && !state.selections[widget.id]) {
      held.defaulted = true;
      const first = D.numberDefault(spec);
      if (first) { state.selections[widget.id] = { ...first, fieldType: "esriFieldTypeDouble" }; queueMicrotask(() => redrawTargets(widget.id)); }
    }
    const now = state.selections[widget.id] || {};
    if (held.defaulted && state.selections[widget.id] && !(state.defaults || {})[widget.id] && D.numberDefault(spec)) {
      (state.defaults = state.defaults || {})[widget.id] = JSON.parse(JSON.stringify(state.selections[widget.id]));
      updateClear();
    }
    const step = spec.step > 0 ? spec.step : "any";
    const bounded = spec.min !== null && spec.max !== null;
    const attrs = `${spec.min !== null ? ` min="${spec.min}"` : ""}${spec.max !== null ? ` max="${spec.max}"` : ""} step="${step}"`;
    const boxes = spec.display !== "slider" || !bounded;
    const slider = spec.display !== "spinner" && bounded;
    const said = (suffix, v) => `${suffix === "min" ? "from " : suffix === "max" ? "to " : ""}${v}`;
    const input = (suffix, text, value, kind) => {
      const v = value ?? (kind === "r" ? (suffix === "max" ? spec.max : spec.min) : "");
      return `<label for="${h(id)}-${suffix}${kind}" class="vh">${h(label)}${text}</label><input type="${kind === "r" ? "range" : "number"}" id="${h(id)}-${suffix}${kind}" data-part="${suffix}"${kind === "n" && spec.placeholder ? ` placeholder="${h(spec.placeholder)}"` : ""}${kind === "r" ? ` aria-valuetext="${h(said(suffix, v))}"` : ""}${attrs} value="${h(v)}">`;
    };
    const parts = spec.range ? [["min", ", from", now.min], ["max", ", to", now.max]] : [["v", "", now.min !== "" && now.min !== undefined ? now.min : now.max]];
    const row = kind => parts.map(([suffix, text, value]) => input(suffix, text, value, kind)).join(spec.range ? `<span aria-hidden="true">–</span>` : "");
    fill(body, `<div class="dbSelector"><fieldset><legend${ownName(widget)}>${h(label)}</legend>
      ${boxes ? `<div class="pair">${row("n")}</div>` : ""}${slider ? `<div class="pair dbSlider">${row("r")}</div>` : ""}
      ${slider && !boxes ? `<p class="dbHint" id="${h(id)}-said">${h(spec.range ? `${now.min ?? spec.min} – ${now.max ?? spec.max}` : String(now.min ?? spec.min))}</p>` : ""}
      </fieldset></div>`);
    body.oninput = e => {
      if (e.target.type === "range") e.target.setAttribute("aria-valuetext", said(e.target.dataset.part, e.target.value));
    };
    body.onchange = e => {
      const part = e.target.dataset && e.target.dataset.part;
      if (!part) return;
      const read = suffix => { const el = body.querySelector(`input[data-part="${suffix}"]`); return el && el.value !== "" && Number.isFinite(Number(el.value)) ? Number(el.value) : ""; };
      let value = e.target.value !== "" && Number.isFinite(Number(e.target.value)) ? Number(e.target.value) : "";
      // A committed end is held inside the range and the other end (UX review, 2026-12-09: 500 in a 0–200 box stayed
      // 500), and written back to its box and its slider alike.
      const other = part === "min" ? read("max") : part === "max" ? read("min") : "";
      value = D.clampEnd(value, part, spec, other);
      for (const el of body.querySelectorAll(`[data-part="${part}"]`)) {
        el.value = value === "" ? "" : value;
        if (el.type === "range") el.setAttribute("aria-valuetext", said(part, el.value));
      }
      const selection = spec.range ? D.numberSelection(spec, read("min"), read("max")) : D.numberSelection(spec, read("v"));
      const text = spec.range ? `${selection.min} – ${selection.max}` : String(selection.min !== "" ? selection.min : selection.max);
      const readout = $(`${id}-said`);
      if (readout) readout.textContent = text;
      // One sentence once the targets have drawn, half a second after the last change, saying what it did.
      clearTimeout(held.sayTimer);
      const done = select(widget.id, { ...selection, fieldType: "esriFieldTypeDouble" }, [], { quiet: true });
      held.sayTimer = setTimeout(async () => { await done; say(`${label} ${text}. ${targetSummary(widget.id)}`.trim()); }, 500);
    };
  };
  DRAW.numericSelectorWidget = DRAW.numberSelectorWidget;

  /** What a source's filter targets show now, in a few words: "Table (1): 1 row; Indicator (1): 6". */
  function targetSummary(sourceId) {
    const source = D.sourceOf(state.model, sourceId);
    const parts = [];
    for (const e of (source && source.events) || []) for (const a of e.actions) {
      if (a.type !== "filter") continue;
      for (const t of a.targets) {
        const held = state.drawn.get(t.widgetId);
        if (!held || held.widget.type === "mapWidget") continue;
        const name = D.stripTags(held.widget.caption) || held.widget.name || D.typeName(held.widget.type);
        const count = held.body.querySelector(".dbCount");
        const middle = held.body.querySelector(".dbIndicator .middle");
        const state_ = held.body.querySelector(".dbState");
        const what = count ? count.textContent : middle ? middle.textContent.trim() : state_ ? state_.textContent.trim() : "";
        if (what && !parts.some(p => p.startsWith(`${name}:`))) parts.push(`${name}: ${what}`);
      }
    }
    return parts.length ? `${parts.join("; ")}.` : "";
  }

  DRAW.dateSelectorWidget = async (widget, body) => {
    const raw = widget.raw;
    const option = raw.datePickerOption || {};
    const label = D.stripTags(widget.caption) || widget.name || "Date";
    const named = D.dateOptions(raw);
    if (named) { drawDateOptions(widget, body, named, label); return; }
    const id = `dbdate-${widget.id}`;
    const now = state.selections[widget.id] || {};
    const range = option.selectionType !== "single";
    const day = ms => { if (ms === "" || ms === null || ms === undefined) return ""; const d = new Date(Number(ms)); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
    fill(body, `<div class="dbSelector"><fieldset><legend${ownName(widget)}>${h(label)}</legend><div class="pair">
      <label for="${h(id)}-min" class="vh">${h(label)}${range ? ", from" : ""}</label><input type="date" id="${h(id)}-min" value="${h(day(now.min))}">
      ${range ? `<span aria-hidden="true">–</span><label for="${h(id)}-max" class="vh">${h(label)}, to</label><input type="date" id="${h(id)}-max" value="${h(day(now.maxDay))}">` : ""}
      </div></fieldset></div>`);
    body.onchange = () => {
      const local = (x, end) => {
        const el = $(x);
        if (!el || !el.value) return "";
        const [y, m, d] = el.value.split("-").map(Number);
        return end ? new Date(y, m - 1, d + 1).getTime() - 1000 : new Date(y, m - 1, d).getTime();
      };
      const min = local(`${id}-min`, false);
      const max = range ? local(`${id}-max`, true) : (min === "" ? "" : local(`${id}-min`, true));
      select(widget.id, { min, max, maxDay: range ? local(`${id}-max`, false) : "", fieldType: "esriFieldTypeDate" });
    };
  };

  // ---- map and legend

  const ESRI = new ol.format.EsriJSON();

  /** An Esri colour array as CSS. */
  const css = (rgba, fallback) => D.colourOf(rgba) || fallback;

  const SYM = window.GraticulaEsriSymbols;

  /** The layer's one colour, for a layer with no renderer or a symbol nothing draws — points, lines and polygons. */
  const plainStyle = fallback => SYM.plainStyle(ol, fallback);

  /**
   * A layer's renderer as a style function and legend rows: simple, unique value, class breaks — drawn by the map
   * viewer's own code (esri-symbols.js), which this page had a smaller copy of until 2026-12-10 (D-502).
   */
  function rendererStyle(drawingInfo, fallback) {
    // graticula.js's, which this was until 2026-12-25 (ADR-366 item 7); the name stays, experience.js calls it.
    return window.Graticula.rendererLook(ol, drawingInfo, fallback);
  }

  DRAW.mapWidget = async (widget, body) => {
    const made = (async () => {
      if (!widget.raw.itemId) throw new Error("This map widget names no web map.");
      const webmap = await webmapOf(widget.raw.itemId);
      // Drawn hidden under the loading line until it is framed, so the reader never sees the world before the place (R4).
      fill(body, `<p class="dbState dbMapLoading">Loading the map…</p><div class="dbMap" role="region" aria-label="${h(D.stripTags(widget.caption) || widget.name || "Map")}" style="visibility:hidden"></div>`);
      const target = body.querySelector(".dbMap");
      // The web map's own basemap, read as the map viewer reads it (webmap.js wmShowBaseMap): none when it has no
      // layers, OpenStreetMap when it names it, and — since D-605 — its vector tile layers drawn by their own style
      // through vector-tiles.js, the viewer's code. A basemap of another kind only is drawn as OpenStreetMap, as before.
      // The rule is graticula.js basemapLayers's since 2026-12-25 (ADR-366 item 7); it was written out here and twice more.
      const baseNow = window.Graticula.basemapLayers(ol, webmap.baseMap, { fetchJson: url => api(url), fetchTile: tileBytes });
      const map = new ol.Map({ target, layers: baseNow, view: new ol.View({ center: [0, 0], zoom: 2 }), controls: ol.control.defaults.defaults({ zoom: widget.raw.showNavigation !== false, rotate: false }) });
      // Named for what they do, not for the glyph they show (UX review, 2026-12-09).
      for (const [sel, name] of [[".ol-zoom-in", "Zoom in"], [".ol-zoom-out", "Zoom out"], [".ol-attribution button", "Map credits"]]) {
        for (const b of target.querySelectorAll(sel)) { b.setAttribute("aria-label", name); b.title = name; }
      }
      if (window.GraticulaCim) window.GraticulaCim.playControl(ol, map);
      const layers = new Map();
      const colours = ["#b8422e", "#1f5fa8", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157"];
      // A story turns a map's layers on and off as it is read (ADR-384), so its map keeps the hidden ones, unread until
      // they are shown.
      const every = widget.raw.allLayers === true;
      const ops = operationalLayers(webmap).filter(l => (l.url || l.styleUrl) && (every || l.visibility !== false));
      const keep = (op, held) => {
        layers.set(op.id, held);
        if (!held.layer) return;
        held.layer.setVisible(op.visibility !== false);
        held.layer.on("change:visible", () => { if (held.unread && held.layer.getVisible()) ctx.refilter(held); });
      };
      for (const [i, op] of ops.entries()) {
        // Tiles and pictures of a whole map service: drawn since ADR-384, where before they were passed over. Neither has
        // features here, so neither has a `source`.
        if (op.layerType === "VectorTileLayer" || /\/VectorTileServer\/?$/i.test(op.url || "")) {
          const [made] = window.GraticulaVectorTiles ? window.GraticulaVectorTiles.basemapLayers(ol, [{ ...op, layerType: "VectorTileLayer", visibility: true }], {
            fetchJson: url => api(url), plainStyle: SYM.plainStyle(ol, "#b8c2cc"), origin: location.origin,
            fetchTile: tileBytes }) : [];
          if (!made) { layers.set(op.id, { op, url: op.url || op.styleUrl, skipped: true }); continue; }
          if (Number.isFinite(op.opacity)) made.layer.setOpacity(op.opacity);
          map.addLayer(made.layer);
          keep(op, { op, url: op.url || op.styleUrl, layer: made.layer });
          continue;
        }
        if (/^ArcGIS(Tiled)?MapServiceLayer$/.test(op.layerType || "") && /\/MapServer\/?$/i.test(op.url)) {
          const url = op.url.replace(/\/+$/, "");
          const shown = Array.isArray(op.visibleLayers) ? op.visibleLayers : null;
          const image = new ol.source.ImageArcGISRest({ url, ratio: 1, params: { FORMAT: "png32", TRANSPARENT: true, ...(shown ? { LAYERS: `show:${shown.join(",")}` } : {}) } });
          image.setImageLoadFunction(imageThroughApi);
          const layer = new ol.layer.Image({ source: image, opacity: Number.isFinite(op.opacity) ? op.opacity : 1 });
          map.addLayer(layer);
          keep(op, { op, url, layer });
          continue;
        }
        if (!op.url) { layers.set(op.id, { op, url: "", skipped: true }); continue; }
        // An image service: a picture from its own exportImage, as the Map Viewer draws one (webmap.js), with the web
        // map's rendering and mosaic rules. It was passed over until ADR-361 §5.35 step 85, which works on it: an
        // experience's imagery widgets change `image`'s parameters. It has no features, so no `source`.
        if (op.layerType === "ArcGISImageServiceLayer" || /\/ImageServer\/?$/i.test(op.url)) {
          const url = op.url.replace(/\/+$/, "");
          const image = new ol.source.ImageArcGISRest({ url, ratio: 1, params: { FORMAT: "png",
            ...(op.renderingRule ? { RENDERINGRULE: JSON.stringify(op.renderingRule) } : {}), ...(op.mosaicRule ? { MOSAICRULE: JSON.stringify(op.mosaicRule) } : {}) } });
          // Fetched as the layers' queries are, with this tab's token: an image element sends the cookie only, and a
          // tab signed in by token alone was refused every picture (measured, 401).
          image.setImageLoadFunction(imageThroughApi);
          const layer = new ol.layer.Image({ source: image, opacity: Number.isFinite(op.opacity) ? op.opacity : 1 });
          map.addLayer(layer);
          keep(op, { op, url, layer, image });
          continue;
        }
        const url = layerUrl(op.url, op.layerId);
        let info = null;
        try { info = await layerInfoOf(url); } catch (e) { layers.set(op.id, { op, url, error: e }); continue; }
        if (!info || !/Feature Layer|Oriented Imagery Layer|Table/i.test(info.type || "Feature Layer") || !info.geometryType) { layers.set(op.id, { op, url, info, skipped: true }); continue; }
        const drawingInfo = (op.layerDefinition && op.layerDefinition.drawingInfo) || info.drawingInfo;
        const look = rendererStyle(drawingInfo, colours[i % colours.length]);
        const source = new ol.source.Vector();
        const layer = new ol.layer.Vector({ source, style: look.style });
        map.addLayer(layer);
        keep(op, { op, url, info, layer, source, legend: look.legend });
      }
      const flashLayer = new ol.layer.Vector({ source: new ol.source.Vector(), style: new ol.style.Style({
        image: new ol.style.Circle({ radius: 11, stroke: new ol.style.Stroke({ color: "#ff00ff", width: 3 }) }),
        stroke: new ol.style.Stroke({ color: "#ff00ff", width: 3 }), fill: new ol.style.Fill({ color: "rgba(255,0,255,.15)" }) }) });
      map.addLayer(flashLayer);

      const ctx = { widget, map, layers, webmap, baseNow,
        /** Every layer read again, or the one just turned on. A layer that is off is read when it is shown. */
        async refilter(only = null) {
          const filters = D.mapLayerConditions(state.model, widget.id, state.selections, { wiring: state.wiring });
          let refused = 0;
          await Promise.all((only ? [only] : [...layers.values()]).filter(l => l.source).map(async l => {
            l.unread = !l.layer.getVisible();
            if (l.unread) return;
            // A time an experience's Timeline shows, for the layers it filters (ADR-361 §5.35 step 3); none elsewhere.
            const timed = typeof state.layerTime === "function" ? state.layerTime(widget.id, l) || "" : "";
            const where = D.and(D.and((l.op.layerDefinition || {}).definitionExpression || "", filters[l.op.id] || ""), timed);
            try {
              const body = await api(`${l.url}/query`, { f: "json", where, outFields: "*", returnGeometry: "true", outSR: "4326", resultRecordCount: String(Math.min(state.model.maxPaginationRecords, 5000)) });
              const features = ESRI.readFeatures(body, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" });
              l.source.clear();
              l.source.addFeatures(features);
            } catch { refused++; l.source.clear(); }
          }));
          return refused;
        },
        geometriesToExtent(geometries) {
          const features = geometries.map(g => new ol.Feature(ESRI.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" })));
          const extent = ol.extent.createEmpty();
          for (const f of features) ol.extent.extend(extent, f.getGeometry().getExtent());
          return { extent, features };
        },
        zoom(geometries) {
          const { extent } = ctx.geometriesToExtent(geometries);
          if (!ol.extent.isEmpty(extent)) map.getView().fit(extent, { padding: [40, 40, 40, 40], maxZoom: 17, duration: 300 });
        },
        pan(geometries) {
          const { extent } = ctx.geometriesToExtent(geometries);
          if (!ol.extent.isEmpty(extent)) map.getView().animate({ center: ol.extent.getCenter(extent), duration: 300 });
        },
        flash(geometries) {
          const { features } = ctx.geometriesToExtent(geometries);
          const src = flashLayer.getSource();
          let n = 0;
          const repeats = Math.max(1, Math.min(10, Number(widget.raw.flashRepeats) || 3));
          clearInterval(ctx.flashing);
          ctx.flashing = setInterval(() => {
            if (n % 2 === 0) src.addFeatures(features); else src.clear();
            if (++n >= repeats * 2) { clearInterval(ctx.flashing); src.clear(); }
          }, 260);
        },
      };
      // A Timeline that filters this map hands its time over before the map's first query, so the map does not ask
      // for every time first and then again (ADR-361 step 3, left); it is waited for a few seconds at most.
      const holds = state.timeWaits instanceof Map ? state.timeWaits.get(widget.id) : null;
      if (holds && holds.size) {
        for (const hold of holds) hold.ctx(ctx);
        await Promise.race([Promise.all([...holds].map(hold => hold.done)), new Promise(r => setTimeout(r, 8000))]);
        state.timeWaits.delete(widget.id);
      }
      const refused = await ctx.refilter();

      // Where to look: the web map's own viewpoint, else every feature drawn.
      const vp = webmap.initialState && webmap.initialState.viewpoint && webmap.initialState.viewpoint.targetGeometry;
      let framed = false;
      if (vp && Number.isFinite(vp.xmin)) {
        const wkid = (vp.spatialReference && (vp.spatialReference.latestWkid || vp.spatialReference.wkid)) || 102100;
        const proj = wkid === 4326 ? "EPSG:4326" : "EPSG:3857";
        const extent = ol.proj.transformExtent([vp.xmin, vp.ymin, vp.xmax, vp.ymax], proj, "EPSG:3857");
        if (extent.every(Number.isFinite)) { map.getView().fit(extent, { size: map.getSize() || [400, 300] }); framed = true; }
      }
      if (!framed) {
        const all = ol.extent.createEmpty();
        for (const l of layers.values()) if (l.source && l.source.getFeatures().length) ol.extent.extend(all, l.source.getExtent());
        if (!ol.extent.isEmpty(all)) map.getView().fit(all, { padding: [30, 30, 30, 30], maxZoom: 16, size: map.getSize() || [400, 300] });
      }
      new ResizeObserver(() => map.updateSize()).observe(target);
      body.querySelector(".dbMapLoading")?.remove();
      target.style.visibility = "";
      map.updateSize();
      const viewport = target.querySelector(".ol-viewport");
      if (viewport) { viewport.tabIndex = 0; viewport.setAttribute("aria-label", "Map; use the zoom buttons to zoom"); }
      mapTools(ctx, target);
      followExtent(ctx);
      selectableLayers(ctx, target);

      /**
       * The pop-up of the features drawn here under a click: each as the web map's pop-up for its layer says
       * (popup-card.js — its title, fields, formats, text, elements and Arcade, as the map viewer draws it), or every
       * field where the layer has none; a layer whose pop-up is off (`disablePopup`) opens none, as in ArcGIS. Several
       * features are one card with Previous and Next (ADR-361 §5.35 step 6).
       */
      ctx.popup = (found, opts = {}) => {
        target.querySelector(".dbPopup")?.remove();
        const seen = new Set();
        const hits = (Array.isArray(found) ? found : found ? [found] : [])
          .filter(x => x && x.f && x.layer !== flashLayer && x.layer !== ctx.selectedLayer && !seen.has(x.f) && seen.add(x.f))
          .map(x => ({ f: x.f, held: [...layers.values()].find(l => l.layer === x.layer) || null }))
          .filter(x => !(x.held && x.held.op && x.held.op.disablePopup === true));
        if (!hits.length) return false;
        const turn = ++popupTurn;
        let at = 0;
        const kept = new Map(); // `${at}|att`, `${at}|rel|${id}`: what the elements asked for, read once per card
        for (const u of popupFiles.values()) Promise.resolve(u).then(v => { if (v) URL.revokeObjectURL(v); });
        popupFiles.clear();
        const files = popupFiles;
        const card = document.createElement("div");
        card.className = "dbPopup";
        card.setAttribute("role", "dialog");
        const draw = focusOn => {
          const { f, held } = hits[at];
          const attributes = { ...f.getProperties() };
          delete attributes.geometry;
          for (const k of Object.keys(attributes)) if (k.startsWith("__")) delete attributes[k];
          const info = held && held.info;
          const popupInfo = held && held.op && held.op.popupInfo;
          const layerName = held ? held.op.title || (info && info.name) || "" : "";
          const asks = [];
          const body = popupMarkup(popupInfo, attributes, info, f, at, kept, asks);
          const title = PC ? PC.titleText(popupInfo, { attributes, info }) : "";
          card.setAttribute("aria-label", title || layerName || "Feature");
          const many = hits.length > 1;
          // The shell — the head with the layer, the pager and Close, and the body — is built once, so the live counter
          // and the focused pager button survive a page turn and the change is announced (ux review 2 of step 6).
          // The head stays in view while the body scrolls.
          if (!card.querySelector(".dbPopHead")) {
            card.innerHTML = `<div class="dbPopHead"><button type="button" class="close" aria-label="Close">×</button>
              <p class="dbPopLayer" translate="no"></p>
              ${many ? `<div class="dbPopNav"><button type="button" data-pop-step="-1" aria-label="Previous feature">‹</button>
                <span aria-live="polite" aria-atomic="true"><span class="dbSr">Feature</span> <bdi dir="ltr"></bdi></span>
                <button type="button" data-pop-step="1" aria-label="Next feature">›</button></div>` : ""}
              </div><div class="dbPopBody" translate="no"></div>`;
            card.querySelector(".close").onclick = () => { card.remove(); target.querySelector(".ol-viewport")?.focus(); };
            // A pager button at its end stays focusable and says so (aria-disabled): focus never jumps to Close.
            for (const b of card.querySelectorAll("[data-pop-step]")) b.onclick = () => {
              if (b.getAttribute("aria-disabled") === "true") return;
              at = Math.max(0, Math.min(hits.length - 1, at + Number(b.dataset.popStep)));
              draw(null);
              // The feature shown is the one selected, so a widget following the map's selection shows it too.
              if (ctx.chooseFeature && !opts.fromSelection) ctx.chooseFeature(hits[at].f, hits[at].held);
            };
          }
          const layerP = card.querySelector(".dbPopLayer");
          layerP.textContent = layerName;
          layerP.hidden = !layerName;
          // An experience's map puts an Actions button in the card for the feature it shows (ADR-361 §5.35 step 50).
          card.querySelector(".dbPopActs")?.remove();
          if (typeof state.popupActions === "function") {
            const extra = state.popupActions(ctx, f, held);
            if (extra) { extra.classList.add("dbPopActs"); card.querySelector(".dbPopHead").appendChild(extra); }
          }
          if (many) {
            card.querySelector(".dbPopNav bdi").textContent = `${at + 1} / ${hits.length}`;
            const set = (b, off) => { if (off) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled"); };
            set(card.querySelector('[data-pop-step="-1"]'), at === 0);
            set(card.querySelector('[data-pop-step="1"]'), at >= hits.length - 1);
          }
          const bodyEl = card.querySelector(".dbPopBody");
          bodyEl.innerHTML = body;
          bodyEl.scrollTop = 0;
          // An attachment's picture and Open read the file with this page's token, as the map viewer's card does.
          const att = kept.get(`${at}|att`);
          const fileOf = id => att && att.infos ? att.infos.find(x => String(x.id) === String(id)) : null;
          for (const img of card.querySelectorAll("img.pe-thumb")) {
            const a = fileOf(img.dataset.peThumb);
            if (a) fileUrl(a.url, files).then(u => { if (u) img.src = u; });
          }
          for (const btn of card.querySelectorAll("[data-pe-open]")) btn.onclick = async () => {
            const a = fileOf(btn.dataset.peOpen);
            const u = a ? await fileUrl(a.url, files) : null;
            if (u) window.open(u, "_blank", "noopener");
          };
          if (focusOn === null && card.contains(document.activeElement)) { /* a page turn: focus stays where it is */ }
          else if (opts.focus !== false) card.querySelector(".close").focus({ preventScroll: true });
          if (asks.length) readAsks(asks, held, f, at, kept, turn).then(again => { if (again && turn === popupTurn && card.isConnected) draw(null); });
        };
        target.appendChild(card);
        draw(null);
        return true;
      };
      /** An action's pop-up: the feature drawn here under the selection's middle, found as a click would find it. */
      ctx.identify = geometries => {
        const { extent } = ctx.geometriesToExtent(geometries);
        if (ol.extent.isEmpty(extent)) return;
        const centre = ol.extent.getCenter(extent);
        const show = () => {
          const pixel = map.getPixelFromCoordinate(centre);
          if (!pixel) return;
          ctx.popup(map.forEachFeatureAtPixel(pixel, (f, layer) => (layer === flashLayer || layer === ctx.selectedLayer ? undefined : { f, layer }), { hitTolerance: 6 }));
        };
        if (!map.getView().calculateExtent(map.getSize()) || !ol.extent.containsCoordinate(map.getView().calculateExtent(map.getSize()), centre)) {
          map.getView().animate({ center: centre, duration: 250 }, () => show());
        } else show();
      };
      if (widget.raw.showPopup !== false) {
        // A tool holding the map's clicks (measuring, drawing, choosing a point) is not also a request for a popup.
        map.on("singleclick", e => {
          if (ctx.claimed) return;
          const hits = [];
          map.forEachFeatureAtPixel(e.pixel, (f, layer) => { hits.push({ f, layer }); }, { hitTolerance: 4 });
          ctx.lastClick = map.getCoordinateFromPixel(e.pixel);
          if (ctx.popup(hits)) keepClear(e.pixel);
        });
        // A card covering the point clicked moves the map so the point is above it (ux review of step 6); not under
        // reduced motion, where the map stays.
        const keepClear = pixel => {
          const card = target.querySelector(".dbPopup");
          if (!card) return;
          const box = card.getBoundingClientRect(), at = target.getBoundingClientRect();
          const x = at.left + pixel[0], y = at.top + pixel[1];
          if (x < box.left || x > box.right || y < box.top - 12) return;
          const by = y - (box.top - 24);
          const view = map.getView();
          const center = map.getCoordinateFromPixel([map.getSize()[0] / 2, map.getSize()[1] / 2 + by]);
          // Under reduced motion the map still moves, without animating (ux review 2).
          if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) view.setCenter(center); else view.animate({ center, duration: 250 });
        };
      }
      const problems = [...layers.values()].filter(l => l.error).length + refused;
      if (problems) {
        const note = document.createElement("p");
        note.className = "dbState bad";
        note.style.cssText = "position:absolute;top:6px;left:50%;transform:translateX(-50%);background:var(--veil);margin:0;padding:4px 8px;border-radius:4px";
        note.textContent = `${problems} of its layers could not be read for you.`;
        target.appendChild(note);
      }
      return ctx;
    })();
    state.maps.set(widget.id, made.catch(() => null));
    await made;
  };

  // --------------------------------------------------------------------------------------- a feature's pop-up

  const PC = window.GraticulaPopupCard;
  const PE = window.GraticulaPopupElements;
  const PA = window.GraticulaPopupArcade;
  let popupTurn = 0;
  /** The object URLs of the open card's attachments, let go when another card opens. */
  const popupFiles = new Map();

  /** An attachment of this server as an object URL, read with the page's token; null when it cannot be read. */
  function fileUrl(url, files) {
    if (!files.has(url)) {
      files.set(url, (async () => {
        let where = null;
        try { where = new URL(url, location.href); } catch { return null; }
        const own = where.origin === location.origin;
        try {
          const r = await fetch(url, { headers: token && own ? { Authorization: "Bearer " + token } : {}, credentials: own ? "same-origin" : "omit" });
          return r.ok ? URL.createObjectURL(await r.blob()) : null;
        } catch { return null; }
      })());
    }
    return files.get(url);
  }
  const compiledPopups = new WeakMap();

  /**
   * The pop-up's Arcade answers for one feature (popup-arcade.js), in the shape popup-card.js asks for. `$layer`, `$map`
   * and `$datastore` are not lent here: an expression reading one is named under the card with why, as the map
   * viewer names one that fails (INFERRED (nnn), ADR-361).
   */
  function popupExpressions(popup, attributes, info, feature) {
    if (!PA || !popup) return null;
    const hasInfos = Array.isArray(popup.expressionInfos) && popup.expressionInfos.length > 0;
    const hasElements = PA.usesElements(popup) && popup.popupElements.some(e => e && e.type === "expression" && e.expressionInfo);
    if (!hasInfos && !hasElements) return null;
    let compiled = compiledPopups.get(popup);
    if (!compiled) { compiled = PA.compile(popup); compiledPopups.set(popup, compiled); }
    if (!compiled.referenced.size) return null;
    let geometry = null;
    try { geometry = feature ? ESRI.writeGeometryObject(feature.getGeometry(), { dataProjection: "EPSG:3857", featureProjection: "EPSG:3857" }) : null; } catch { geometry = null; }
    const result = PA.evaluate(compiled, {
      attributes, fields: (info && info.fields) || [],
      geometry: geometry ? { spatialReference: { wkid: 102100, latestWkid: 3857 }, ...geometry } : null,
      layer: { objectIdField: info && info.objectIdField, globalIdField: info && info.globalIdField, geometryType: info && info.geometryType },
      locale: (document.documentElement.lang && document.documentElement.lang !== "en" ? document.documentElement.lang : navigator.language) || "en-US",
    });
    return {
      get(fieldName) {
        const name = PA.expressionName(fieldName);
        if (name === null) return undefined;
        if (result.errors.has(name)) return { error: result.errors.get(name).message };
        return { value: PA.display(result.values.get(name)) };
      },
      element(index) {
        const name = PA.elementKey(index);
        if (!compiled.byName.has(name)) return null;
        if (result.errors.has(name)) return { error: result.errors.get(name).message };
        if (!result.values.has(name)) return null;
        try { return { value: PA.elementValue(result.values.get(name)) }; } catch (e) { return { error: e.message || String(e) }; }
      },
      title(fieldName) {
        const name = PA.expressionName(fieldName);
        const entry = name === null ? null : compiled.byName.get(name);
        return entry ? entry.title : null;
      },
      notes() {
        if (!result.errors.size) return "";
        const lines = [...result.errors].map(([name, { message, failedLayer }]) => {
          const row = (popup.fieldInfos || []).find(f => f && PA.expressionName(f.fieldName) === name);
          const entry = compiled.byName.get(name);
          const label = (row && row.label) || (entry && entry.title) || name;
          return `<li><b>${h(label)}</b>: ${h(PA.readerNote(message, failedLayer))}</li>`;
        });
        return `<div class="pnote"><p>${result.errors.size === 1 ? "An expression in this pop-up was" : `${result.errors.size} expressions in this pop-up were`} not calculated, and ${result.errors.size === 1 ? "its value is" : "their values are"} shown as a dash:</p><ul>${lines.join("")}</ul></div>`;
      },
    };
  }

  /**
   * One feature's card body. With the shared drawing loaded, the web map's pop-up decides; without it — a page that
   * did not load popup-card.js — the layer's fields, as before 2026-12-22. `asks` collects what the elements wait for.
   */
  function popupMarkup(popup, attributes, info, feature, at, kept, asks) {
    if (!PC) {
      return `<div class="dbDetails"><dl translate="no">${Object.entries(attributes).slice(0, 14).map(([k, v]) => `<dt>${h((fieldOf(info, k) || {}).alias || k)}</dt><dd>${h(displayValue(info, k, v))}</dd>`).join("")}</dl></div>`;
    }
    const byElements = !!(PE && PE.usesElements(popup));
    if (!PC.hasOwn(popup, byElements)) return PC.markup(null, { attributes, info });
    const expressions = popupExpressions(popup, attributes, info, feature);
    const oid = info ? valueOf(attributes, info.objectIdField || "objectid") : null;
    return PC.markup(popup, { attributes, info, expressions, elements: byElements ? ({ value, formats, types }) => {
      const labels = new Map((popup.fieldInfos || []).filter(f => f && f.fieldName && f.label).map(f => [f.fieldName.toLowerCase(), f.label]));
      const raw = name => {
        const said = expressions ? expressions.get(name) : undefined;
        if (said) return said.value ?? null;
        return valueOf(attributes, name);
      };
      return PE.render(popup, {
        key: String(at), attributes, value, raw,
        number: name => { const v = raw(name); return v === null || v === "" || typeof v === "boolean" ? NaN : Number(v); },
        label: name => labels.get(String(name).toLowerCase()) || (fieldOf(info, name) || {}).alias || (expressions && expressions.title(name)) || name,
        formatNumber: (n, name) => PC.formatValue(n, formats.get(name), types.get(name) === "esriFieldTypeInteger" ? types.get(name) : "esriFieldTypeDouble"),
        isSystem: name => PC.systemField(name, info),
        element: index => (expressions ? expressions.element(index) : null),
        attachments: () => {
          if (!info || !info.hasAttachments) return { infos: [] };
          if (oid === null || oid === undefined) return { error: "the feature has no object id to read them by" };
          const k = kept.get(`${at}|att`);
          if (k) return k;
          asks.push("att");
          return { pending: true };
        },
        related: element => {
          const id = element.relationshipId;
          const relation = ((info && info.relationships) || []).find(r => String(r.id) === String(id));
          if (!relation) return { error: `this layer has no relationship ${id}` };
          if (oid === null || oid === undefined) return { error: "the feature has no object id to read them by" };
          const k = kept.get(`${at}|rel|${id}`);
          if (k) return k;
          asks.push(`rel|${id}`);
          return { pending: true };
        },
      });
    } : null });
  }

  /** Reads what a card's elements wait for — the feature's attachments, its related records — and answers whether any came. */
  async function readAsks(asks, held, feature, at, kept, turn) {
    const info = held && held.info;
    const oid = info ? valueOf(feature.getProperties(), info.objectIdField || "objectid") : null;
    let any = false;
    for (const need of [...new Set(asks)]) {
      let answer;
      try {
        if (need === "att") {
          const body = await api(`${held.url}/${encodeURIComponent(oid)}/attachments`, { f: "json" });
          answer = { infos: ((body && body.attachmentInfos) || []).map(a => ({ ...a, url: `${held.url}/${encodeURIComponent(oid)}/attachments/${a.id}` })) };
        } else {
          const id = need.slice(4);
          const relation = (info.relationships || []).find(r => String(r.id) === String(id)) || {};
          const tableUrl = `${String(held.url).replace(/\/\d+\/?$/, "")}/${relation.relatedTableId}`;
          let table = {};
          try { table = await layerInfoOf(tableUrl); } catch { table = {}; }
          const body = await api(`${held.url}/queryRelatedRecords`, { objectIds: String(oid), relationshipId: String(id), outFields: "*", returnGeometry: "false", f: "json" });
          const group = ((body && body.relatedRecordGroups) || [])[0];
          answer = { records: (group && group.relatedRecords) || [], displayField: table.displayField || null, table: table.name || relation.name || null };
        }
      } catch (e) {
        answer = { error: e.message || String(e) };
      }
      if (turn !== popupTurn) return false;
      kept.set(`${at}|${need}`, answer);
      any = true;
    }
    return any;
  }

  /** A map's visible area in WGS84, clamped to the world, as an Esri envelope. */
  function visibleArea(map) {
    const size = map.getSize();
    if (!size) return null;
    const [x0, y0, x1, y1] = ol.proj.transformExtent(map.getView().calculateExtent(size), "EPSG:3857", "EPSG:4326");
    if (![x0, y0, x1, y1].every(Number.isFinite)) return null;
    // A view wider than the world is the whole world; a wrapped one is clamped rather than sent past ±180.
    const whole = x1 - x0 >= 360;
    return { xmin: whole ? -180 : Math.max(-180, x0), ymin: Math.max(-90, y0), xmax: whole ? 180 : Math.min(180, x1), ymax: Math.min(90, y1) };
  }

  /**
   * A map whose `extentChanged` event has actions (53 items of the 2026-12-14 corpus): its visible area filters the
   * widgets it points at — *filter by map extent*, the most common way a dashboard ties its numbers to its map — and a
   * `setExtent` action keeps another map showing the same place. Once framed, and again a moment after each move.
   */
  function followExtent(ctx) {
    const extentEvents = ctx.widget.events.filter(e => e.type === "extentChanged");
    if (!extentEvents.length) return;
    const filters = extentEvents.some(e => e.actions.some(a => a.type === "filter" && a.targets.length));
    const followers = extentEvents.flatMap(e => e.actions.filter(a => a.type === "setExtent").flatMap(a => a.targets.map(t => t.widgetId)));
    let timer = 0;
    const moved = async () => {
      if (ctx.following) return; // moved by another map's setExtent: it does not answer back
      const area = visibleArea(ctx.map);
      if (!area) return;
      state.extents[ctx.widget.id] = area;
      for (const id of followers) {
        const other = await state.maps.get(id);
        if (!other || other === ctx) continue;
        other.following = true;
        other.map.getView().setCenter(ctx.map.getView().getCenter());
        other.map.getView().setResolution(ctx.map.getView().getResolution());
        other.map.once("moveend", () => { other.following = false; });
      }
      if (filters) await redrawTargets(ctx.widget.id, "extentChanged");
    };
    ctx.map.on("moveend", () => { clearTimeout(timer); timer = setTimeout(moved, 350); });
    moved();
  }

  /**
   * A map's layers that are selection sources (`mapWidget.layers[].events`, 31 items of the corpus): a click on one of
   * their features selects it, its actions run as a widget's would, and the feature is outlined until the selection is
   * cleared — by clicking it again, by clicking where there is nothing, or by the dashboard's Clear selections.
   */
  function selectableLayers(ctx, target) {
    // An experience's map (ADR-361 §5.35 step 6): every feature layer drawn here is a source, its click a selection on
    // that layer, as in Portal's Experience Builder; `selectLayers` carries the map's own actions (`events`, for every
    // layer) and, by layer, the widgets reading it that follow its selection (`follow`). Registered here, once the web
    // map's layers are known, the way dashboard-core.js registers a dashboard's named ones.
    const plan = ctx.widget.raw.selectLayers;
    let added = 0;
    if (plan && state.model.layerSources) {
      for (const [layerId, held] of ctx.layers) {
        if (!held.layer || held.skipped || held.error) continue;
        const key = `${ctx.widget.id}|${layerId}`;
        if (state.model.layerSources.has(key)) continue;
        const follow = (plan.follow && plan.follow[layerId]) || [];
        const raw = { layerId, events: [...(plan.events || []), ...(follow.length ? [{ type: "selectionChanged", actions: [{ type: "filter", targets: follow.map(id => ({ targetId: `${id}#main`, by: "whereClause" })) }] }] : [])] };
        state.model.layerSources.set(key, {
          id: key, type: "mapLayer", mapId: ctx.widget.id, layerId, name: ctx.widget.name, caption: ctx.widget.caption, description: "",
          drawn: false, selector: false, place: "map", multiple: true, raw, events: raw.events.map(D.normaliseEvent),
          datasets: [{ name: "main", type: "service", source: { type: "layerDataSource", itemId: ctx.widget.raw.itemId, layerId },
            groupBy: [], statistics: [], orderBy: [], filter: null, maxFeatures: 0, clientSide: false, refreshInterval: 0 }],
        });
        added++;
      }
    }
    // What each widget listens to is read from the sources once (D.wiring); sources added now are read into it again.
    if (added) state.wiring = D.wiring(state.model);
    const keys = new Map();
    for (const [key, source] of state.model.layerSources || []) if (source.mapId === ctx.widget.id) keys.set(source.layerId, key);
    if (!keys.size) return;
    // An experience's map may name its highlight (`selectionHighlightColor`); a transparent one is ignored (INFERRED (ooo)).
    // One selection colour in an experience (minor finding, review 29): its maps, its queries and its address's
    // records are outlined alike, in a teal that holds 3:1 against a light basemap (#00a3ff measured 2.4:1).
    const tint = (plan && plan.colour) || (plan ? "#00797a" : "#00a3ff");
    ctx.selectedLayer = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 50, style: new ol.style.Style({
      image: new ol.style.Circle({ radius: 9, stroke: new ol.style.Stroke({ color: tint, width: 3 }) }),
      stroke: new ol.style.Stroke({ color: tint, width: 3 }), fill: new ol.style.Fill({ color: plan && plan.colour ? plan.fill : plan ? "rgba(0,121,122,.15)" : "rgba(0,163,255,.12)" }) }) });
    ctx.map.addLayer(ctx.selectedLayer);
    ctx.map.on("singleclick", async e => {
      if (ctx.claimed) return;
      let hit = null;
      ctx.map.forEachFeatureAtPixel(e.pixel, (f, layer) => {
        const held = [...ctx.layers.values()].find(l => l.layer === layer);
        if (held && keys.has(held.op.id) && !hit) hit = { f, held };
      }, { hitTolerance: 4 });
      await choose(hit, true);
    });
    /**
     * Selects one feature on this map — or none — as a click does: `again` true lets a second click on the chosen one
     * let it go. The pop-up's Previous and Next call it with false (ADR-361 §5.35 step 6).
     */
    const choose = async (hit, again) => {
      const chosen = ctx.selectedLayer.getSource().getFeatures()[0];
      if (hit && !again && chosen && chosen.get("__of") === hit.f) return;
      ctx.selectedLayer.getSource().clear();
      // Every other layer of this map lets go of what it had selected: one selection on a map at a time, as ArcGIS does.
      for (const [layerId, key] of keys) {
        if (!hit || hit.held.op.id !== layerId || (chosen && chosen.get("__of") === hit.f)) {
          if (state.selections[key]) await select(key, null, [], { quiet: !!hit });
        }
      }
      if (!hit || (chosen && chosen.get("__of") === hit.f)) return;
      const idField = (hit.held.info && hit.held.info.objectIdField) || "OBJECTID";
      const oid = valueOf(hit.f.getProperties(), idField);
      const geometry = ESRI.writeGeometryObject(hit.f.getGeometry(), { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" });
      const outline = new ol.Feature(hit.f.getGeometry().clone());
      outline.set("__of", hit.f);
      ctx.selectedLayer.getSource().addFeature(outline);
      await select(keys.get(hit.held.op.id), { objectIds: oid === null ? [] : [oid], idField, geometries: [geometry],
        extent: extentOf([geometry]), label: hit.held.op.title || "A feature" }, [geometry]);
    };
    ctx.chooseFeature = (f, held) => (held && keys.has(held.op.id) ? choose({ f, held }, false) : null);
    ctx.clearSelection = () => ctx.selectedLayer.getSource().clear();
  }

  /**
   * A map's legend as list items: a layer of one symbol on one line with its swatch, a layer of classes as its title and
   * a line a class. The swatch is the symbol's own (esri-symbols.js), so a picture class shows its picture.
   */
  function legendRows(ctx) {
    const sw = r => SYM.swatchHtml(r.symbol, r.colour);
    return [...ctx.layers.values()].filter(l => l.legend && l.layer.getVisible()).map(l => l.legend.length === 1 && !l.legend[0].label
      ? `<li class="dbLegRow">${sw(l.legend[0])} <b translate="no">${h(l.op.title || l.info.name || "")}</b></li>`
      : `<li><b translate="no">${h(l.op.title || l.info.name || "")}</b>
      <ul class="dbLegend" style="flex-direction:column">${l.legend.map(r => `<li class="dbLegRow">${sw(r)} <span translate="no">${h(r.label || l.op.title || "")}</span></li>`).join("")}</ul></li>`);
  }

  /**
   * A map widget's tools, as its JSON names them (research/dashboards-corpus.md, 296 items with a map): `mapTools`
   * entries — legend (191), bookmarks (142), search (113), basemap gallery (103), map contents (101) — and the
   * `showMeasureTool` (46) and `showLocate` (44) switches. Each is a named button in one bar on the map that opens its
   * panel over the map; one panel is open at a time, and Escape closes it back to its button. Before 2026-12-14 the
   * legend was the only one drawn and the rest were dropped without a word.
   */
  function mapTools(ctx, target) {
    const raw = ctx.widget.raw;
    const named = new Set((raw.mapTools || []).filter(t => t && t.type).map(t => t.type));
    const wanted = [];
    if (named.has("legendTool")) wanted.push(["Legend", legendPanel]);
    if (named.has("mapContentsTool") || named.has("layerVisibilityTool")) wanted.push(["Layers", layersPanel]);
    if (named.has("bookmarksTool") && (ctx.webmap.bookmarks || []).length) wanted.push(["Bookmarks", bookmarksPanel]);
    if (named.has("basemapGalleryTool") || named.has("basemapSwitcherTool")) wanted.push(["Basemap", basemapPanel]);
    if (named.has("searchTool")) wanted.push(["Search", searchPanel]);
    if (raw.showMeasureTool === true) wanted.push(["Measure", measurePanel]);
    if (raw.showLocate === true && navigator.geolocation) wanted.push(["My location", null]);
    // A tool the page holding the map draws (an experience's Select, ADR-361 §5.35 step 91).
    for (const tool of (raw.mapTools || []).filter(x => x && x.type === "pageTool")) {
      const draw = state.pageTools && state.pageTools[tool.tool];
      if (typeof draw === "function") wanted.push([tool.name || tool.tool, (c, panel) => draw(c, panel)]);
    }
    if (!wanted.length) return;
    const bar = document.createElement("div");
    bar.className = "dbMapTools";
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", "Map tools");
    target.appendChild(bar);
    const open = { button: null, panel: null };
    const close = (focus = false) => {
      if (!open.panel) return;
      open.panel.hidden = true;
      open.button.setAttribute("aria-expanded", "false");
      if (open.panel._onClose) open.panel._onClose();
      if (focus) open.button.focus();
      open.button = open.panel = null;
    };
    for (const [name, build] of wanted) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "dbMapTool";
      button.textContent = name;
      bar.appendChild(button);
      if (!build) { button.addEventListener("click", () => locate(ctx, button)); continue; }
      const panel = document.createElement("div");
      panel.className = "dbLegPanel";
      panel.id = `dbTool-${Math.random().toString(36).slice(2, 8)}`;
      panel.hidden = true;
      panel.setAttribute("role", "region");
      panel.setAttribute("aria-label", name);
      button.setAttribute("aria-expanded", "false");
      button.setAttribute("aria-controls", panel.id);
      target.appendChild(panel);
      let built = false;
      button.addEventListener("click", async () => {
        const was = open.panel === panel;
        close();
        if (was) return;
        if (!built) { built = true; await build(ctx, panel); }
        panel.hidden = false;
        button.setAttribute("aria-expanded", "true");
        open.button = button; open.panel = panel;
        (panel.querySelector("input, button, a, [tabindex]") || panel).focus();
      });
      panel.addEventListener("keydown", e => { if (e.key === "Escape") { e.stopPropagation(); close(true); } });
      button.addEventListener("keydown", e => { if (e.key === "Escape" && open.button === button) close(); });
    }
  }

  function legendPanel(ctx, panel) {
    const rows = legendRows(ctx);
    panel.tabIndex = 0;
    panel.innerHTML = rows.length ? `<ul class="dbList">${rows.join("")}</ul>` : `<p class="dbToolNote">This map has no layers with a legend.</p>`;
  }

  /** Map contents: each operational layer drawn here, with a box that shows or hides it. */
  function layersPanel(ctx, panel, options = {}) {
    // The map's layers, then those a widget of an experience lists beside them (`ctx.listed`: a Draw's drawings,
    // ADR-361 §5.35 step 54). Drawn again when a layer is added or removed while the page is open (`xb:layers-changed`),
    // the focus kept on the same layer's box where it was on one.
    let held = [], listed = [];
    const render = () => {
      held = [...ctx.layers.values()].filter(l => l.layer);
      listed = Array.isArray(ctx.listed) ? ctx.listed : [];
      const el = panel.contains(document.activeElement) ? document.activeElement : null;
      const focused = el && el.dataset && el.dataset.layer != null ? `[data-layer="${el.dataset.layer}"]` : el && el.dataset && el.dataset.listed != null ? `[data-listed="${el.dataset.listed}"]` : null;
      if (!held.length && !listed.length) { panel.innerHTML = `<p class="dbToolNote">This map has no layers this page draws.</p>`; return; }
      panel.innerHTML = `<ul class="dbList dbChecks">${held.map((l, i) => `<li><label><input type="checkbox" data-layer="${i}"${l.layer.getVisible() ? " checked" : ""}> ${l.op.title || (l.info && l.info.name) ? `<bdi translate="no">${h(l.op.title || l.info.name)}</bdi>` : "Layer"}</label></li>`).join("")}${
        listed.map((l, i) => `<li data-listed-row><label><input type="checkbox" data-listed="${i}"${l.getVisible() ? " checked" : ""}> ${l.title ? `<bdi translate="no">${h(l.title)}</bdi>` : "Layer"}</label></li>`).join("")}</ul>`;
      // An experience's Map Layers puts an Actions button on each layer's row (ADR-361 §5.35 step 50).
      if (typeof options.layerActions === "function") [...panel.querySelectorAll(".dbChecks > li:not([data-listed-row])")].forEach((li, i) => options.layerActions(held[i], li, ctx));
      if (focused) panel.querySelector(focused)?.focus();
    };
    render();
    panel.addEventListener("change", e => {
      const box = e.target.closest("input[data-layer]");
      if (box) held[Number(box.dataset.layer)].layer.setVisible(box.checked);
      const mine = e.target.closest("input[data-listed]");
      if (mine && listed[Number(mine.dataset.listed)]) listed[Number(mine.dataset.listed)].setVisible(mine.checked);
    });
    const again = e => {
      if (!panel.isConnected) { document.removeEventListener("xb:layers-changed", again); return; }
      if (e.detail && e.detail.map === ctx.map) render();
    };
    document.addEventListener("xb:layers-changed", again);
  }

  /** An extent in its own spatial reference as one in the map's (Web Mercator). */
  function extentInMap(extent) {
    if (!extent || !Number.isFinite(extent.xmin)) return null;
    const wkid = (extent.spatialReference && (extent.spatialReference.latestWkid || extent.spatialReference.wkid)) || 102100;
    const from = wkid === 4326 ? "EPSG:4326" : "EPSG:3857";
    const out = ol.proj.transformExtent([extent.xmin, extent.ymin, extent.xmax, extent.ymax], from, "EPSG:3857");
    return out.every(Number.isFinite) ? out : null;
  }

  /** The web map's bookmarks, each a button that goes there. */
  function bookmarksPanel(ctx, panel) {
    const marks = (ctx.webmap.bookmarks || []).filter(b => b && (b.extent || (b.viewpoint && b.viewpoint.targetGeometry)));
    panel.innerHTML = `<ul class="dbList">${marks.map((b, i) => `<li><button type="button" class="dbToolRow" data-mark="${i}">${h(b.name || `Bookmark ${i + 1}`)}</button></li>`).join("")}</ul>`;
    panel.addEventListener("click", e => {
      const b = e.target.closest("[data-mark]");
      if (!b) return;
      const mark = marks[Number(b.dataset.mark)];
      const extent = extentInMap(mark.extent || mark.viewpoint.targetGeometry);
      if (extent) ctx.map.getView().fit(extent, { duration: 300 });
    });
  }

  /** The basemaps a viewer may choose: the portal's gallery (ADR-184, read as Map Viewer reads it), OpenStreetMap, none. */
  async function basemapPanel(ctx, panel, options = {}) {
    panel.innerHTML = `<p class="dbToolNote">Loading the basemaps…</p>`;
    // An experience's gallery may list its own basemaps (ADR-361 §5.35 step 39, `basemapsType: CUSTOM`): those that
    // are web maps of this portal are listed, in its order; one that is not — Esri's, which most lists name — is
    // passed over and counted. With none of them here, the organisation's gallery stands in, and says why.
    let gallery, note = "", note2 = "", custom = false;
    if (Array.isArray(options.custom) && options.custom.length) {
      const all = await Promise.all(options.custom.map(customBasemap));
      const read = all.filter(x => x && !x.missing);
      // Not on this portal, or a web map of it with no basemap: each said as what it is (ux review 22, B3).
      const away = all.filter(x => !x || x.missing === "away").length, empty = all.filter(x => x && x.missing === "empty").length;
      if (read.length) {
        gallery = read;
        custom = true;
        if (away === 1) note = "One of this gallery's basemaps is not on this portal, so it is not listed.";
        else if (away > 1) note = `${away} of this gallery's basemaps are not on this portal, so they are not listed.`;
        // A second sentence is its own node, so the page's translator matches each whole.
        if (empty === 1) note2 = "One of this gallery's web maps has no basemap, so it is not listed.";
        else if (empty > 1) note2 = `${empty} of this gallery's web maps have no basemap, so they are not listed.`;
      } else {
        gallery = await loadGallery();
        note = "None of this gallery's basemaps is on this portal, so the organization's basemaps are listed.";
      }
    } else gallery = await loadGallery();
    // The map's own basemap first and pressed, so the list says what is drawn now (fourth ux review).
    if (!ctx.baseFirst) ctx.baseFirst = [...ctx.baseNow];
    const own = (ctx.webmap && ctx.webmap.baseMap && ctx.webmap.baseMap.title) || "The map's own basemap";
    // One row a name: the map's own basemap stands for a gallery entry or OpenStreetMap of the same name (fifth ux review).
    // An author's own list is the choice: OpenStreetMap and no basemap are offered only beside the organisation's
    // gallery (INFERRED (eeeee)).
    const choices = [{ id: "map", title: own }, ...gallery, ...(custom ? [] : [{ id: "osm", title: "OpenStreetMap" }, { id: "none", title: "No basemap" }])]
      .filter((c, i, all) => all.findIndex(x => x.title === c.title) === i);
    const on = ctx.baseChoice || "map";
    // Each row with its item's thumbnail where it has one, read with the reader's token, as the console reads them.
    panel.innerHTML = `${note ? `<p class="dbToolNote">${h(note)}</p>` : ""}${note2 ? `<p class="dbToolNote">${h(note2)}</p>` : ""}<ul class="dbList dbBaseList" aria-label="Basemap">${choices.map((c, i) =>
      `<li><button type="button" class="dbToolRow dbBaseRow" data-base="${i}" aria-pressed="${c.id === on}"><span class="dbBaseThumb" aria-hidden="true"></span><span>${h(c.title)}</span></button></li>`).join("")}</ul>`;
    choices.forEach((c, i) => {
      if (!c.thumb) return;
      thumbnailOf(c.thumb).then(src => {
        const spot = src && panel.querySelector(`[data-base="${i}"] .dbBaseThumb`);
        if (!spot) return;
        const img = document.createElement("img");
        img.className = "dbBaseThumb";
        img.alt = "";
        img.src = src;
        spot.replaceWith(img);
      });
    });
    panel.addEventListener("click", e => {
      const b = e.target.closest("[data-base]");
      if (!b) return;
      const choice = choices[Number(b.dataset.base)];
      for (const l of ctx.baseNow) ctx.map.removeLayer(l);
      let fresh = [];
      if (choice.id === "map") fresh = [...ctx.baseFirst];
      else if (choice.id === "osm") fresh = [window.Graticula.osmLayer(ol)];
      // A gallery basemap is its vector tile layers, and OpenStreetMap when it has none — an OpenStreetMap entry in it
      // is not drawn beside them, as before (ADR-366 item 7 moved the rule, it did not change it).
      else if (choice.baseMap) {
        const own = (choice.baseMap.baseMapLayers || []).filter(l => l && l.layerType !== "OpenStreetMap");
        fresh = window.Graticula.basemapLayers(ol, { baseMapLayers: own }, { fetchJson: url => api(url), fetchTile: tileBytes });
        if (!fresh.length) fresh = [window.Graticula.osmLayer(ol)];
      }
      fresh.forEach((l, i) => ctx.map.getLayers().insertAt(i, l));
      ctx.baseNow = fresh;
      ctx.baseChoice = choice.id;
      ctx.baseMap = choice.id === "map" ? null : choice.baseMap
        || { title: "OpenStreetMap", baseMapLayers: [{ id: "osm", layerType: "OpenStreetMap", visibility: true, opacity: 1 }] };
      for (const other of panel.querySelectorAll("[data-base]")) other.setAttribute("aria-pressed", String(other === b));
      say(`Basemap: ${choice.title}.`, false, true);
    });
  }

  /**
   * A basemap an experience's gallery names by its item: a web map of this portal with a basemap; `{missing: "away"}`
   * where it is not a web map here, `{missing: "empty"}` where it is one with no basemap.
   */
  async function customBasemap(entry) {
    try {
      const item = await api(`/sharing/rest/content/items/${encodeURIComponent(entry.id)}`, { f: "json" });
      if (!item || item.type !== "Web Map") return { missing: "away" };
      const data = await api(`/sharing/rest/content/items/${encodeURIComponent(entry.id)}/data`, { f: "json" });
      if (!data || !data.baseMap || !(data.baseMap.baseMapLayers || []).length) return { missing: "empty" };
      return { id: entry.id, title: entry.title || item.title || data.baseMap.title || "Basemap", baseMap: data.baseMap, thumb: thumbOf(item) };
    } catch { return { missing: "away" }; }
  }

  /** The address of an item's thumbnail on this portal, or null where it has none. */
  function thumbOf(item) {
    return item && typeof item.thumbnail === "string" && item.thumbnail
      ? `/sharing/rest/content/items/${encodeURIComponent(item.id)}/info/${item.thumbnail.split("/").map(encodeURIComponent).join("/")}` : null;
  }

  const thumbs = new Map();
  /** A thumbnail read once, with this server's token, and kept as a blob: address; null where it cannot be read. */
  function thumbnailOf(address) {
    if (!thumbs.has(address)) thumbs.set(address, (async () => {
      try {
        const r = await fetch(address, { headers: token ? { Authorization: "Bearer " + token } : {}, credentials: "same-origin" });
        return r.ok && /^image\//.test(r.headers.get("Content-Type") || "") ? URL.createObjectURL(await r.blob()) : null;
      } catch { return null; }
    })());
    return thumbs.get(address);
  }

  let galleryRead = null;
  /** The portal's basemap gallery, once per page: its group's web maps with a basemap. */
  function loadGallery() {
    if (galleryRead) return galleryRead;
    galleryRead = (async () => {
      try {
        const self = await api("/sharing/rest/portals/self", { f: "json" });
        const query = self && typeof self.basemapGalleryGroupQuery === "string" ? self.basemapGalleryGroupQuery : "";
        if (!query) return [];
        const groups = await api("/sharing/rest/community/groups", { q: query, num: "1", f: "json" });
        const group = groups && groups.results && groups.results[0];
        if (!group) return [];
        const found = await api("/sharing/rest/search", { q: `group:${group.id} AND type:"Web Map"`, num: "100", f: "json" });
        const read = await Promise.all(((found && found.results) || []).map(item => api(`/sharing/rest/content/items/${encodeURIComponent(item.id)}/data`, { f: "json" })
          .then(data => data && data.baseMap && (data.baseMap.baseMapLayers || []).length ? { id: item.id, title: item.title || data.baseMap.title || "Basemap", baseMap: data.baseMap, thumb: thumbOf(item) } : null)
          .catch(() => null)));
        return read.filter(Boolean).sort((a, b) => a.title.localeCompare(b.title));
      } catch { return []; }
    })();
    return galleryRead;
  }

  /**
   * Search the map's layers: the words looked for in each layer's display field (INFERRED: the Dashboards app searches
   * what the web map's search settings name, else a geocoder; no geocoder is assumed here), up to five features a
   * layer; a result goes to the feature and flashes it.
   */
  function searchPanel(ctx, panel) {
    const id = `dbSearch-${Math.random().toString(36).slice(2, 8)}`;
    panel.innerHTML = `<form class="dbSearch" role="search"><label for="${id}">Find in this map</label>
      <div class="dbSearchRow"><input id="${id}" type="search" autocomplete="off"${document.querySelector(".giApp") ? ' placeholder="Find in this map"' : ""}><button type="submit">Search</button></div></form>
      <p class="dbToolNote" role="status" aria-live="polite"></p><ul class="dbList dbResults"></ul>`;
    const note = panel.querySelector(".dbToolNote");
    const out = panel.querySelector(".dbResults");
    let found = [];
    panel.querySelector("form").addEventListener("submit", async e => {
      e.preventDefault();
      const text = panel.querySelector("input").value.trim();
      out.innerHTML = "";
      found = [];
      if (!text) { note.textContent = "Type what to look for."; return; }
      note.textContent = "Searching…";
      const layers = [...ctx.layers.values()].filter(l => l.layer && l.info);
      await Promise.all(layers.map(async l => {
        const field = l.info.displayField && fieldOf(l.info, l.info.displayField)
          || (l.info.fields || []).find(f => f.type === "esriFieldTypeString");
        if (!field) return;
        try {
          const body = await api(`${l.url}/query`, { f: "json", where: `UPPER(${D.field(field.name)}) LIKE UPPER(${D.literal(`%${text}%`, "esriFieldTypeString")})`,
            outFields: field.name, returnGeometry: "true", outSR: "4326", resultRecordCount: "5" });
          for (const f of body.features || []) found.push({ label: String((f.attributes || {})[field.name] ?? ""), layer: l.op.title || l.info.name || "", geometry: f.geometry });
        } catch { /* a layer that refuses this reader is left out */ }
      }));
      note.textContent = found.length ? `${found.length} found.` : "Nothing found.";
      out.innerHTML = found.map((r, i) => `<li><button type="button" class="dbToolRow" data-hit="${i}">${h(r.label)} <span class="dbToolNote">${h(r.layer)}</span></button></li>`).join("");
    });
    out.addEventListener("click", e => {
      const b = e.target.closest("[data-hit]");
      if (!b) return;
      const hit = found[Number(b.dataset.hit)];
      if (hit && hit.geometry) { ctx.zoom([hit.geometry]); ctx.flash([hit.geometry]); }
    });
  }

  /** Measure a distance or an area on the map, drawn and read on the sphere. */
  /**
   * Distance and area drawn on the map. `options` is an experience's Measurement (ADR-361 §5.22): which of the two
   * it offers, and the unit each starts in; the reader can change the unit, and the last result is said again in it.
   */
  function measurePanel(ctx, panel, options = {}) {
    const offers = [["LineString", "Distance", options.distance !== false], ["Polygon", "Area", options.area !== false]].filter(o => o[2]);
    const units = { LineString: options.distanceUnit || "metric", Polygon: options.areaUnit || "metric" };
    const choices = {
      LineString: [["metric", "Metric"], ["imperial", "Imperial"], ["meters", "Meters"], ["kilometers", "Kilometers"], ["feet", "Feet"],
        ["us-feet", "US survey feet"], ["yards", "Yards"], ["miles", "Miles"], ["nautical-miles", "Nautical miles"]],
      Polygon: [["metric", "Metric"], ["imperial", "Imperial"], ["square-meters", "Square meters"], ["square-kilometers", "Square kilometers"],
        ["hectares", "Hectares"], ["acres", "Acres"], ["square-feet", "Square feet"], ["square-us-feet", "Square US survey feet"],
        ["square-yards", "Square yards"], ["square-miles", "Square miles"]],
    };
    // A unit the widget names that is not in the list is shown as metric rather than lost from the choice.
    for (const k of Object.keys(units)) if (!choices[k].some(c => c[0] === units[k])) units[k] = "metric";
    let mode = offers[0] ? offers[0][0] : "LineString";
    const uid = `dbUnit${Math.random().toString(36).slice(2, 8)}`;
    // The `TOOLBAR` arrangement (ADR-361 §5.35 step 80): the tools as icons in one row, each named for a screen
    // reader and when pointed at; `CLASSIC`, the default, names them in words.
    const bar = options.arrangement === "TOOLBAR";
    const MEASURE_ICON = { LineString: '<path d="M3 17 17 3M3 17l2-2M7 13l2 2M11 9l2 2M15 5l2 2"/>', Polygon: '<path d="M4 6l8-3 8 5-2 11H6z"/>', clear: '<path d="M5 5l14 14M19 5 5 19"/>' };
    const face = (key, words) => bar ? `<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">${MEASURE_ICON[key]}</svg><span class="dbSr">${words}</span>` : words;
    panel.innerHTML = `<div class="dbMeasure${bar ? " toolbar" : ""}" role="group" aria-label="Measure">
      ${offers.map(o => `<button type="button" data-measure="${o[0]}" aria-pressed="false"${bar ? ` title="${o[1]}"` : ""}>${face(o[0], o[1])}</button>`).join("")}
      <button type="button" data-measure="clear"${bar ? ' title="Clear"' : ""}>${face("clear", "Clear")}</button></div>
      <p class="dbMeasureUnit"><label for="${uid}">Units</label> <select id="${uid}"></select></p>
      <p class="dbMeasureKeys" hidden><button type="button" data-measure-key="add">Add a point at the map's centre</button>
      <button type="button" data-measure-key="finish">Finish</button></p>
      <p class="dbToolNote" role="status" aria-live="polite">${offers.length > 1 ? "Choose Distance or Area, then click on the map; double-click to finish." : offers.length && offers[0][0] === "Polygon" ? "Choose Area, then click on the map; double-click to finish." : offers.length ? "Choose Distance, then click on the map; double-click to finish." : ""}</p>`;
    const note = panel.querySelector(".dbToolNote");
    const unitSel = panel.querySelector("select");
    const fillUnits = () => { unitSel.innerHTML = choices[mode].map(([v, n]) => `<option value="${v}"${v === units[mode] ? " selected" : ""}>${n}</option>`).join(""); };
    fillUnits();
    let last = null;
    const said = (geom, done) => {
      const area = geom.getType() === "Polygon";
      const text = D.measureText(area ? "area" : "length", area ? ol.sphere.getArea(geom) : ol.sphere.getLength(geom), units[area ? "Polygon" : "LineString"], LOCALE);
      // Each sentence whole, so the translator finds its words (the template built from a variable was never in the catalog).
      // An area is said with its perimeter, as Measurement's Area tool reports both (step 80).
      if (area) {
        const ring = new ol.geom.LineString(geom.getCoordinates()[0] || []);
        // In the area's own system: a metric area beside a perimeter in feet read as wrong (ux round 86, B-4).
        const ringUnit = /^(metric|square-meters|square-kilometers|hectares)$/.test(units.Polygon) ? "metric" : "imperial";
        const round = D.measureText("length", ol.sphere.getLength(ring), ringUnit, LOCALE);
        return done ? `Area: ${text}. Perimeter: ${round}.` : `Area ${text}`;
      }
      return done ? `Distance: ${text}.` : `Distance ${text}`;
    };
    unitSel.addEventListener("change", () => {
      units[mode] = unitSel.value;
      if (last && (last.getType() === "Polygon") === (mode === "Polygon")) note.textContent = said(last, true);
    });
    const source = new ol.source.Vector();
    const layer = new ol.layer.Vector({ source, zIndex: 60, style: new ol.style.Style({
      stroke: new ol.style.Stroke({ color: "#d4002b", width: 2, lineDash: [6, 4] }), fill: new ol.style.Fill({ color: "rgba(212,0,43,.12)" }),
      image: new ol.style.Circle({ radius: 4, fill: new ol.style.Fill({ color: "#d4002b" }) }) }) });
    ctx.map.addLayer(layer);
    let draw = null;
    const keys = panel.querySelector(".dbMeasureKeys");
    // While measuring, the map's centre is marked, and Enter on the map adds it — Shift+Enter finishes — so a point
    // costs a key press rather than a walk to the buttons and back (ninth ux review, 2.1.1).
    const target = ctx.map.getTargetElement();
    let cross = target.querySelector(":scope > .dbCrosshair");
    if (!cross) { cross = document.createElement("div"); cross.className = "dbCrosshair"; cross.hidden = true; cross.setAttribute("aria-hidden", "true"); target.appendChild(cross); }
    target.addEventListener("keydown", e => {
      if (!draw || e.key !== "Enter" || e.target.closest("button, a, input, select")) return;
      e.preventDefault();
      if (e.shiftKey) draw.finishDrawing(); else draw.appendCoordinates([ctx.map.getView().getCenter()]);
    });
    // Snapping (step 80): the pointer snaps to the map's shown features and to the measurement's own points, as
    // Measurement's does in a 2D map; holding Ctrl turns it off while it is held. The setting that turns it off is not
    // read: no widget of the survey carried it, and its name was not seen (INFERRED (ppppppp)).
    let snaps = [];
    const unsnap = () => { for (const it of snaps) ctx.map.removeInteraction(it); snaps = []; };
    const snapTo = () => {
      unsnap();
      if (options.snap === false) return;
      const theirs = [...(ctx.layers ? ctx.layers.values() : [])].filter(l => l.layer && l.layer.getVisible())
        .map(l => (l.source && l.source !== true ? l.source : null) || l.features).filter(x => x && typeof x.getFeatures === "function");
      for (const src of [source, ...theirs]) { const it = new ol.interaction.Snap({ source: src, pixelTolerance: 10 }); ctx.map.addInteraction(it); snaps.push(it); }
    };
    const held = e => { if (/^Control$/.test(e.key)) for (const it of snaps) it.setActive(e.type === "keyup"); };
    window.addEventListener("keydown", held);
    window.addEventListener("keyup", held);
    window.addEventListener("blur", () => { for (const it of snaps) it.setActive(true); });
    const stop = () => {
      unsnap();
      if (draw) { ctx.map.removeInteraction(draw); draw = null; setTimeout(() => { if (!draw) ctx.claimed = false; }, 400); }
      cross.hidden = true;
      for (const b of panel.querySelectorAll("[data-measure]")) b.setAttribute("aria-pressed", "false");
      if (keys.contains(document.activeElement)) panel.querySelector(`[data-measure="${mode}"]`)?.focus();
      keys.hidden = true;
    };
    // Without a pointer: the map is panned with the arrow keys, and each press adds its centre (WCAG 2.1.1).
    keys.addEventListener("click", e => {
      const k = e.target.closest("[data-measure-key]");
      if (!k || !draw) return;
      if (k.dataset.measureKey === "add") draw.appendCoordinates([ctx.map.getView().getCenter()]);
      else draw.finishDrawing();
    });
    panel._onClose = stop;
    panel.addEventListener("click", e => {
      const b = e.target.closest("[data-measure]");
      if (!b) return;
      stop();
      if (b.dataset.measure === "clear") { source.clear(); last = null; note.textContent = "Cleared."; return; }
      source.clear();
      last = null;
      if (mode !== b.dataset.measure) { mode = b.dataset.measure; fillUnits(); }
      b.setAttribute("aria-pressed", "true");
      draw = new ol.interaction.Draw({ source, type: b.dataset.measure });
      ctx.claimed = true;
      keys.hidden = false;
      cross.hidden = false;
      // On a touch screen the keys are not offered: the buttons below do their work (ux round 87).
      note.textContent = window.matchMedia && window.matchMedia("(pointer:coarse)").matches
        ? "Tap the map to add points and double-tap to finish; or pan the map, tap Add a point at the map's centre, and tap Finish."
        : "Click on the map to add points and double-click to finish; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.";
      draw.on("drawstart", ev => {
        ev.feature.getGeometry().on("change", g => {
          note.textContent = said(g.target, false);
        });
      });
      draw.on("drawend", ev => {
        last = ev.feature.getGeometry();
        note.textContent = said(last, true);
        stop();
      });
      ctx.map.addInteraction(draw);
      // After the drawing, which a snap has to follow to move its pointer.
      snapTo();
    });
  }

  /** Goes to where the browser says the reader is, once, and marks it. */
  function locate(ctx, button) {
    button.disabled = true;
    say("Finding your location…");
    navigator.geolocation.getCurrentPosition(pos => {
      button.disabled = false;
      const at = ol.proj.fromLonLat([pos.coords.longitude, pos.coords.latitude]);
      if (!ctx.here) {
        ctx.here = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 70, style: new ol.style.Style({ image: new ol.style.Circle({ radius: 7,
          fill: new ol.style.Fill({ color: "#1565d8" }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2 }) }) }) });
        ctx.map.addLayer(ctx.here);
      }
      ctx.here.getSource().clear();
      ctx.here.getSource().addFeature(new ol.Feature(new ol.geom.Point(at)));
      ctx.map.getView().animate({ center: at, zoom: Math.max(ctx.map.getView().getZoom() || 0, 14), duration: 300 });
      say("The map is at your location.");
    }, err => {
      button.disabled = false;
      say(err && err.code === 1 ? "Your browser did not allow this page to read your location." : "Your location could not be found.", true);
    }, { enableHighAccuracy: false, timeout: 10000, maximumAge: 60000 });
  }

  DRAW.legendWidget = async (widget, body) => {
    const ctx = await state.maps.get(widget.raw.mapWidgetId);
    if (!ctx) { fill(body, stateLine("This legend's map is not on the dashboard or could not be drawn.")); return; }
    const rows = legendRows(ctx);
    fill(body, rows.length ? `<ul class="dbList">${rows.join("")}</ul>` : stateLine("Its map has no layers with a legend."));
    // A legend longer than its box scrolls, and a keyboard has to be able to scroll it (UX review R14).
    if (body.scrollHeight > body.clientHeight + 2) {
      body.tabIndex = 0;
      body.setAttribute("role", "region");
      body.setAttribute("aria-label", D.stripTags(widget.caption) || widget.name || "Legend");
    }
  };

  // --------------------------------------------------------------------------------------------- refresh

  /** Re-asks a widget's queries on its refresh interval while the page is visible (ADR-320 §5.9). */
  async function scheduleRefresh() {
    for (const widget of state.model.widgets.values()) {
      if (!widget.drawn) continue;
      const minutes = [];
      for (const d of widget.datasets) {
        if (d.refreshInterval) minutes.push(d.refreshInterval);
        if (d.source && d.source.type === "arcadeDataSource") {
          const item = state.model.arcadeItems.get(d.source.itemId);
          if (item && Number(item.refreshInterval)) minutes.push(Number(item.refreshInterval));
        }
        if (d.source && d.source.type === "layerDataSource") {
          try { const l = await layerFor(d.source); if (l.refreshInterval) minutes.push(l.refreshInterval); } catch { /* said in the widget */ }
        }
      }
      if (widget.type === "mapWidget" && widget.raw.itemId) {
        try { for (const op of operationalLayers(await webmapOf(widget.raw.itemId))) if (Number(op.refreshInterval)) minutes.push(Number(op.refreshInterval)); } catch { /* said in the widget */ }
      }
      if (!minutes.length) continue;
      const every = Math.max(0.1, Math.min(...minutes)) * 60000;
      state.timers.push(setInterval(async () => {
        if (document.hidden) return;
        if (widget.type === "mapWidget") { const ctx = await state.maps.get(widget.id); if (ctx) ctx.refilter(); }
        else drawWidget(widget);
      }, every));
    }
  }

  $("dbRefresh")?.addEventListener("click", async () => {
    say("Refreshing…");
    layerInfos.clear();
    const results = await loadAll([...state.model.widgets.values()].filter(w => w.type !== "mapWidget"));
    for (const ctx of state.maps.values()) { const c = await ctx; if (c) await c.refilter(); }
    const failed = results.filter(r => r === false).length;
    say(`Refreshed${failed ? `; ${failed} widget${failed === 1 ? "" : "s"} could not read their data` : ""}.`, failed > 0);
  });

  /**
   * Whether anything is selected beyond the selectors' own defaults. Clear selections keeps its place in the header
   * either way (visibility, not display), so the header does not shift when it comes and goes (UX review, 2026-12-09).
   */
  function updateClear() {
    // D-509: the phone's Filters button says how many of the header's selectors have a value.
    const toggle = $("dbFiltersToggle");
    if (toggle) {
      const set = (state.headerIds || []).filter(id => D.selectionText(state.selections[id])).length;
      toggle.textContent = set ? `Filters (${set} set)` : "Filters";
    }
    const button = $("dbClear");
    if (!button) return;
    button.hidden = false;
    const defaults = state.defaults || {};
    const extra = Object.keys(state.selections).some(id => JSON.stringify(state.selections[id]) !== JSON.stringify(defaults[id]))
      || Object.keys(defaults).some(id => !state.selections[id]);
    button.style.visibility = extra ? "" : "hidden";
    button.setAttribute("aria-hidden", extra ? "false" : "true");
    button.tabIndex = extra ? 0 : -1;
  }

  $("dbFiltersToggle")?.addEventListener("click", () => {
    const toggle = $("dbFiltersToggle");
    toggle.setAttribute("aria-expanded", String(toggle.getAttribute("aria-expanded") !== "true"));
  });

  $("dbClear")?.addEventListener("click", async () => {
    const sources = new Set([...Object.keys(state.selections), ...Object.keys(state.defaults || {})]);
    const defaults = state.defaults || {};
    // Back to where the dashboard opened: the selectors' defaults are chosen again, everything else cleared.
    state.selections = Object.fromEntries(Object.entries(defaults).map(([k, v]) => [k, JSON.parse(JSON.stringify(v))]));
    updateClear();
    for (const id of sources) {
      const held = state.drawn.get(id);
      if (held) await drawWidget(held.widget);
      await letGoOnMap(id);
      await redrawTargets(id);
    }
    dropAddressFilters();
    say(Object.keys(defaults).length ? "Selections reset to their defaults." : "Every selection was cleared.");
    $("dbRefresh").focus();
  });

  // --------------------------------------------------------------------------------------------- for the designer

  /**
   * One widget drawn on its own into `host`, for the designer's configuration preview (ADR-354). It replaces the
   * canvas's frame of that widget in what the page keeps drawn, until the next render puts the canvas's back.
   */
  function preview(id, host) {
    const widget = state.model && state.model.widgets.get(id);
    host.innerHTML = "";
    if (!widget) return null;
    const frame = frameFor(widget, (state.headerIds || []).includes(id));
    host.appendChild(frame);
    drawWidget(widget);
    return frame;
  }

  /**
   * The embedded page's start (ADR-361): the host's item and a dashboard JSON made from its widgets, read as `render`
   * would read them, and nothing drawn until `drawInto` asks.
   */
  function embed({ item, raw, me = null, manages = false, onSay = null }) {
    for (const t of state.timers) clearInterval(t);
    state.timers = [];
    state.drawn.clear();
    state.maps.clear();
    state.item = item;
    state.raw = raw;
    state.me = me;
    state.manages = manages;
    state.onSay = onSay;
    state.selections = {};
    state.model = D.read(state.raw, { mobile: false });
    state.wiring = D.wiring(state.model);
  }

  /** One widget of the embedded dashboard drawn into `host`, filling it; the frame is answered. */
  function drawInto(id, host) {
    const frame = preview(id, host);
    if (frame) frame.classList.add("dbEmbedded");
    return frame;
  }

  /**
   * One more map for an embedded page that finds its maps as it is read (a story, ADR-384): `raw` is a map widget's JSON
   * with an id of its own. What is drawn already stays as it is.
   */
  function addMap(raw) {
    const view = state.raw.desktopView || (state.raw.desktopView = { widgets: [] });
    view.widgets = [...(view.widgets || []).filter(w => w.id !== raw.id), { events: [], ...raw, type: "mapWidget" }];
    state.model = D.read(state.raw, { mobile: false });
    state.wiring = D.wiring(state.model);
  }

  /** A map that has left the page, let go with what it held. */
  async function dropMap(id) {
    const held = state.maps.get(id);
    state.maps.delete(id);
    state.drawn.delete(id);
    const ctx = await held;
    if (ctx) ctx.map.setTarget(null);
  }

  /** A map tool's panel drawn into `host` for a map drawn here: legend, layers, bookmarks or search (ADR-361 §5.4). */
  async function drawPanel(kind, mapId, host, options = {}) {
    const ctx = await state.maps.get(mapId);
    if (!ctx) return false;
    const draw = { legend: legendPanel, layers: layersPanel, bookmarks: bookmarksPanel, search: searchPanel, basemap: basemapPanel, measure: measurePanel }[kind];
    if (!draw) return false;
    if (kind === "measure") { measurePanel(ctx, host, options.measure || {}); return true; }
    if (kind === "basemap") { basemapPanel(ctx, host, options.basemaps || {}); return true; }
    // An experience's bookmark widget keeps its own bookmarks rather than the web map's (web-experience-format.md §5.1).
    if (kind === "layers") { layersPanel(ctx, host, options); return true; }
    draw(kind === "bookmarks" && Array.isArray(options.bookmarks) ? { ...ctx, webmap: { ...ctx.webmap, bookmarks: options.bookmarks } } : ctx, host);
    return true;
  }

  /** A map drawn here framed on an extent in its own spatial reference: an experience's initial map state. */
  async function fitMap(mapId, extent) {
    const ctx = await state.maps.get(mapId);
    const box = ctx && extentInMap(extent);
    if (box) ctx.map.getView().fit(box);
    return !!box;
  }

  /**
   * Draws again every widget that reads the layer at `url`, and asks every map again: after an edit, so a table or a
   * chart on the layer does not go on showing what was there before (ADR-361 §5.32, twenty-first review).
   */
  /**
   * Another web map drawn into a map already on the page (ADR-361 §5.35 step 36, a Swipe between two web maps): its
   * basemap and its feature layers, styled and read as the map widget reads its own, added under the map's own
   * layers. Answers the layers added, basemap first, with each operational layer's title for the swipe's lists.
   */
  async function otherWebMap(map, itemId) {
    const webmap = await webmapOf(itemId);
    const added = [];
    const title = webmap.title || (await itemOf(itemId).catch(() => ({}))).title || "";
    for (const layer of window.Graticula.basemapLayers(ol, webmap.baseMap, { fetchJson: url => api(url), fetchTile: tileBytes }))
      added.push({ layer, title: "", base: true });
    const colours = ["#b8422e", "#1f5fa8", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157"];
    for (const [i, op] of operationalLayers(webmap).filter(l => l.url && l.visibility !== false).entries()) {
      const url = layerUrl(op.url, op.layerId);
      let info = null;
      try { info = await layerInfoOf(url); } catch { continue; }
      if (!info || !/Feature Layer|Oriented Imagery Layer/i.test(info.type || "Feature Layer") || !info.geometryType) continue;
      const look = rendererStyle((op.layerDefinition && op.layerDefinition.drawingInfo) || info.drawingInfo, colours[i % colours.length]);
      const source = new ol.source.Vector();
      const layer = new ol.layer.Vector({ source, style: look.style });
      try {
        const body = await api(`${url}/query`, { f: "json", where: (op.layerDefinition || {}).definitionExpression || "1=1", outFields: "*", returnGeometry: "true", outSR: "4326",
          resultRecordCount: String(Math.min(state.model ? state.model.maxPaginationRecords || 5000 : 5000, 5000)) });
        source.addFeatures(ESRI.readFeatures(body, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }));
      } catch { /* drawn empty: the layer is still named, and says nothing it does not have */ }
      added.push({ layer, title: op.title || info.name || "", base: false });
    }
    // Under the map's own layers, so what other widgets draw on the map stays on top of both.
    added.slice().reverse().forEach(a => map.getLayers().insertAt(0, a.layer));
    return { title, layers: added };
  }

  async function refreshLayer(url) {
    const bare = u => String(u || "").replace(/\/+$/, "").toLowerCase();
    const want = bare(url);
    const again = [];
    for (const widget of state.model.widgets.values()) {
      if (!widget.drawn || widget.type === "mapWidget" || !state.drawn.has(widget.id)) continue;
      for (const d of widget.datasets || []) {
        if (!d.source) continue;
        try { if (bare((await layerFor(d.source)).url) === want) { again.push(widget); break; } } catch { /* said in the widget */ }
      }
    }
    await Promise.all(again.map(w => drawWidget(w)));
    for (const ctx of state.maps.values()) { const c = await ctx; if (c) await c.refilter(); }
    return again.length;
  }

  const page = {
    state, api, same: D.same, render, say, layerFor, refreshLayer, otherWebMap, itemOf, lessShared, locate, webmapOf, layerInfoOf, operationalLayers, layerUrl, preview, dataTable, displayValue,
    embed, drawInto, drawPanel, fitMap, addMap, dropMap, tileBytes, exchangeSession, fileUrl, readSites, mayShow, framed, select, rendererStyle, recordsOf, loadGallery, putPageData, pageData,
    get itemId() { return ITEM_ID; },
  };
  Object.assign(page, { closed, closedFor });
  window.GraticulaDashboardPage = page;

  if (!EMBEDDED) start();
})();
