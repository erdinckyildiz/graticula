/*
  Map Viewer's assistant, the parts that need no page — ADR-348 §3. webmap-assistant.js is the page's side (the toolbar
  button, the marking on the map, the layers an analysis adds); this file is what it is told and what it tells, as
  functions of plain values, so they run under node in tests/studio-js.

  Its own file, and every name in it starts with `wma`: Map Viewer's classic scripts share one namespace (webmap.js
  already owns the `wm` prefix).
*/
(function (root) {
  "use strict";

  /** The most the server takes of a screen's account: 16 KB of JSON, counted as the server counts it (AssistantEndpoints). */
  const WMA_LIMIT = 16 * 1024;
  /** How many of a layer's selected objects the account names. */
  const WMA_MOST_IDS = 50;
  /** The most vertices a marked shape is sent with: a drawn shape has a few, but nothing else bounds it. */
  const WMA_MOST_VERTICES = 400;

  const wmaClip = (value, most) => {
    const text = String(value === null || value === undefined ? "" : value);
    return text.length > most ? `${text.slice(0, most - 1)}…` : text;
  };
  const wmaRound = (n, places = 6) => (Number.isFinite(n) ? Number(n.toFixed(places)) : null);

  /**
   * The length the server will see: System.Text.Json's default encoder writes every character outside printable ASCII,
   * and <, >, &, ' and +, as a six-character \uXXXX, so a title in Turkish or a where clause with `<` counts for more
   * than JSON.stringify says. Counting it the server's way keeps a trimmed account from being refused as too long.
   */
  function wmaJsonSize(value) {
    const text = JSON.stringify(value) || "";
    let size = 0;
    for (let i = 0; i < text.length; i++) {
      const code = text.charCodeAt(i);
      size += code < 0x20 || code > 0x7e || "<>&'+".includes(text[i]) ? 6 : 1;
    }
    return size;
  }

  /** ArcGIS's name for a geometry type, as a word: esriGeometryPolygon → polygon. */
  function wmaGeometryWord(type) {
    const m = /^esriGeometry(Point|Multipoint|Polyline|Polygon|Envelope)$/.exec(String(type || ""));
    return m ? m[1].toLowerCase() : null;
  }

  /** The shoelace sum of a ring, (x2 - x1)(y2 + y1): positive for clockwise, as ArcGIS's outer rings run. */
  function wmaRingArea(ring) {
    let sum = 0;
    for (let i = 0; i < ring.length - 1; i++) sum += (ring[i + 1][0] - ring[i][0]) * (ring[i + 1][1] + ring[i][1]);
    return sum;
  }

  /** Every nth vertex kept, the last one always, so a shape with a thousand vertices goes as a few hundred. */
  function wmaThin(points, most) {
    if (points.length <= most) return points;
    const step = Math.ceil(points.length / most);
    const kept = points.filter((_, i) => i % step === 0);
    if (kept[kept.length - 1] !== points[points.length - 1]) kept.push(points[points.length - 1]);
    return kept;
  }

  /**
   * What the user marked, as ArcGIS JSON in WGS 84: a point {x, y}, a polyline {paths}, a polygon {rings} closed and
   * clockwise. `lonLat` is one [lon, lat] for a point, the vertices for the rest. Answers null for a shape that cannot
   * be one (a polygon of fewer than three corners).
   */
  function wmaMarked(type, lonLat) {
    const spatialReference = { wkid: 4326 };
    if (type === "point") {
      const at = Array.isArray(lonLat) && Array.isArray(lonLat[0]) ? lonLat[0] : lonLat;
      if (!Array.isArray(at) || !Number.isFinite(at[0]) || !Number.isFinite(at[1])) return null;
      return { type: "point", geometry: { x: wmaRound(at[0]), y: wmaRound(at[1]), spatialReference } };
    }
    const points = (Array.isArray(lonLat) ? lonLat : []).filter(p => Array.isArray(p) && Number.isFinite(p[0]) && Number.isFinite(p[1]))
      .map(p => [wmaRound(p[0]), wmaRound(p[1])]);
    if (type === "polyline") {
      if (points.length < 2) return null;
      return { type: "polyline", geometry: { paths: [wmaThin(points, WMA_MOST_VERTICES)], spatialReference } };
    }
    if (type === "polygon") {
      // A ring drawn closed has its first corner twice; it is closed again below.
      const open = points.length > 1 && points[0][0] === points[points.length - 1][0] && points[0][1] === points[points.length - 1][1]
        ? points.slice(0, -1) : points;
      if (open.length < 3) return null;
      let ring = [...wmaThin(open, WMA_MOST_VERTICES), open[0]];
      // Corners on one spot or one line enclose nothing: not a shape (ux review 2026-12-12).
      if (Math.abs(wmaRingArea(ring)) < 1e-12) return null;
      if (wmaRingArea(ring) < 0) ring = ring.reverse();
      return { type: "polygon", geometry: { rings: [ring], spatialReference } };
    }
    return null;
  }

  /**
   * The screen as the model is told it. `input`: map {id, title}, view {extent: [xmin, ymin, xmax, ymax] and center
   * [lon, lat] in WGS 84, scale}, layers [{title, url, visible, filter, geometryType}], selection [{url, objectIds}],
   * marked (from wmaMarked). Answers an object under the server's 16 KB, trimmed from the end: the selection first,
   * then the layers (with how many were left out), never the map, the view or the mark.
   */
  function wmaBuildContext(input) {
    const i = input || {};
    const view = i.view || {};
    const context = { screen: "Map Viewer" };
    if (i.map && (i.map.id || i.map.title)) context.map = { id: i.map.id || null, title: wmaClip(i.map.title, 200) };
    if (Array.isArray(view.extent) && view.extent.every(Number.isFinite)) {
      const [xmin, ymin, xmax, ymax] = view.extent.map(n => wmaRound(n, 5));
      context.extent = { xmin, ymin, xmax, ymax, spatialReference: { wkid: 4326 } };
    }
    if (Array.isArray(view.center) && view.center.every(Number.isFinite)) {
      context.center = { x: wmaRound(view.center[0], 5), y: wmaRound(view.center[1], 5), spatialReference: { wkid: 4326 } };
    }
    if (Number.isFinite(view.scale)) context.scale = Math.round(view.scale);

    context.layers = (Array.isArray(i.layers) ? i.layers : []).map(l => {
      const one = { title: wmaClip(l.title, 120), url: wmaClip(l.url, 400), visible: l.visible !== false };
      if (l.filter) one.filter = wmaClip(l.filter, 400);
      if (l.geometryType) one.geometryType = String(l.geometryType);
      return one;
    });

    const selection = (Array.isArray(i.selection) ? i.selection : [])
      .map(s => ({ layer: wmaClip(s.url, 400), objectIds: [...new Set((s.objectIds || []).filter(Number.isFinite))].slice(0, WMA_MOST_IDS) }))
      .filter(s => s.objectIds.length > 0);
    if (selection.length) context.selection = selection;
    if (i.marked) context.marked = i.marked;

    // Trim from the end until the server would take it.
    while (wmaJsonSize(context) > WMA_LIMIT && context.selection && context.selection.length) {
      const last = context.selection[context.selection.length - 1];
      if (last.objectIds.length > 5) last.objectIds.length = Math.ceil(last.objectIds.length / 2);
      else context.selection.pop();
    }
    if (context.selection && context.selection.length === 0) delete context.selection;
    let left = 0;
    while (wmaJsonSize(context) > WMA_LIMIT && context.layers.length > 0) {
      context.layers.pop();
      left++;
      context.layersLeftOut = left;
    }
    return context;
  }

  /**
   * A tool's answer as JSON. The conversation keeps it as the model was given it, after a sentence saying it is data
   * ("Graticula answered. …", ADR-341 §5.6), so what is read starts at the first brace or bracket.
   */
  function wmaBare(text) {
    if (typeof text !== "string") return text;
    const at = text.search(/[{[]/);
    return at < 0 ? text : text.slice(at);
  }

  /**
   * The layers a tool's answer names as new: every object in it with an `itemId` and a `url`, an analysis's output
   * being a JSON string inside the answer ({"url": …, "itemId": …}) the way AssistantUndo.Ids reads it.
   */
  function wmaOutputs(text) {
    let answer;
    try { answer = typeof text === "string" ? JSON.parse(wmaBare(text)) : text; } catch { return []; }
    const found = [];
    const left = [[answer, 0]];
    while (left.length) {
      const [node, depth] = left.pop();
      if (depth > 8 || node === null || node === undefined) continue;
      if (Array.isArray(node)) { for (const n of node) left.push([n, depth + 1]); continue; }
      if (typeof node === "string") {
        if (node.startsWith("{")) { try { left.push([JSON.parse(node), depth + 1]); } catch { /* not JSON after all */ } }
        continue;
      }
      if (typeof node !== "object") continue;
      if (typeof node.url === "string" && typeof node.itemId === "string" && node.itemId) {
        if (!found.some(f => f.url === node.url)) found.push({ url: node.url, itemId: node.itemId, name: typeof node.name === "string" ? node.name : null });
      }
      for (const key of Object.keys(node)) left.push([node[key], depth + 1]);
    }
    return found;
  }

  /**
   * A layer's address read as the map adds a service: its name as folder/name, the kind, and the layer's number when it
   * names one. Null for an address that is not a service of this server (`origin`), which the map cannot add as one.
   */
  function wmaServiceOf(url, origin) {
    let parsed;
    try { parsed = new URL(String(url), origin); } catch { return null; }
    if (origin && parsed.origin !== new URL(origin).origin) return null;
    const m = /\/rest\/services\/(.+?)\/(FeatureServer|MapServer|VectorTileServer|ImageServer)(?:\/(\d+))?\/?$/i.exec(parsed.pathname);
    if (!m) return null;
    let name;
    try { name = m[1].split("/").map(decodeURIComponent).join("/"); } catch { return null; }
    const type = ["FeatureServer", "MapServer", "VectorTileServer", "ImageServer"].find(t => t.toLowerCase() === m[2].toLowerCase());
    return { name, type, layer: m[3] === undefined ? null : Number(m[3]) };
  }

  /** The tools that make a layer, whose answers wmaOutputs reads. */
  const WMA_MAKERS = new Set(["run_gp_task", "gp_job_status"]);

  /**
   * What the page does after a turn: the layers to add, and whether a change to the open map itself is to be offered a
   * reload. `results` is assistant-studio's [{call: {id, name, input}, text}]; `mapId` the open map's item id.
   */
  function wmaPlan(results, mapId) {
    const add = [];
    let reload = false;
    for (const r of Array.isArray(results) ? results : []) {
      const call = (r && r.call) || {};
      if (WMA_MAKERS.has(call.name)) {
        for (const out of wmaOutputs(r.text)) if (!add.some(a => a.url === out.url)) add.push(out);
      } else if (call.name === "update_web_map" && mapId && call.input && call.input.id === mapId) {
        reload = true;
      }
    }
    return { add, reload };
  }

  /** What a field is called in the helper's account: esriFieldTypeString → string. */
  const wmaFieldType = type => String(type || "").replace(/^esriFieldType/, "").replace(/^./, c => c.toLowerCase());

  /** A field's domain as the model needs it: coded values by code, or a range. */
  function wmaDomain(domain) {
    if (!domain || typeof domain !== "object") return null;
    if (domain.type === "codedValue" && Array.isArray(domain.codedValues)) {
      return { type: "codedValue", values: domain.codedValues.slice(0, 40).map(c => ({ code: c.code, name: wmaClip(c.name, 60) })) };
    }
    if (domain.type === "range" && Array.isArray(domain.range)) return { type: "range", range: domain.range.slice(0, 2) };
    return null;
  }

  /** A layer's fields for a helper: name, alias (when it differs), type, domain (when it has one); no geometry field. */
  function wmaFields(info) {
    return ((info && info.fields) || []).filter(f => f && f.name && f.type !== "esriFieldTypeGeometry").slice(0, 120).map(f => {
      const one = { name: f.name, type: wmaFieldType(f.type) };
      if (f.alias && f.alias !== f.name) one.alias = wmaClip(f.alias, 80);
      const domain = wmaDomain(f.domain);
      if (domain) one.domain = domain;
      return one;
    });
  }

  /** The account an Arcade or filter helper is sent: `{profile?, layer: {title, url}, fields}`, under the server's limit. */
  function wmaHelperContext(place, layer, info, profile) {
    const context = {};
    if (place === "arcade") context.profile = profile || "popup";
    context.layer = { title: wmaClip(layer && layer.title, 120), url: wmaClip(layer && layer.url, 400) };
    context.fields = wmaFields(info);
    while (wmaJsonSize(context) > WMA_LIMIT && context.fields.length > 0) context.fields.pop();
    return context;
  }

  /**
   * What "Show on the map" needs of a query_features step: the layer's address and the object ids its answer holds (at
   * most 500). The address is built from the call's service and layer; `service` may already be an address. Null when the
   * answer names no features or the call no service.
   */
  function wmaQueryResult(item, origin) {
    const input = (item && item.input) || {};
    let answer;
    try { answer = JSON.parse(wmaBare(item.result)); } catch { return null; }
    const idField = answer && answer.objectIdFieldName;
    const ids = ((answer && answer.features) || [])
      .map(f => (f && f.attributes && idField ? f.attributes[idField] : undefined)).filter(Number.isFinite).slice(0, 500);
    if (!ids.length || !input.service) return null;
    const service = String(input.service).trim().replace(/^\/+|\/+$/g, "");
    const layer = Number.isInteger(input.layer) ? input.layer : 0;
    const url = /^https?:\/\//i.test(service) || service.startsWith("/rest/")
      ? service
      : `${origin}/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${layer}`;
    const own = wmaServiceOf(url, origin);
    return own ? { url: url.replace(/\/+$/, ""), service: own, objectIds: ids, idField } : null;
  }

  /**
   * The analyses of a turn that finished with their result returned, not saved: `gp_job_status` said esriJobSucceeded
   * and named no itemId, as a run without outputName does (ADR-222 condition 4). Each is the job's address at `origin`,
   * read again by the page, so a result longer than the model's copy was cut to (McpServer.TextCeiling) is drawn whole.
   * Seen 2026-12-26 with a real model on dev: a buffer it ran this way was counted and never drawn.
   */
  function wmaReturnedJobs(results, origin) {
    const jobs = [];
    for (const r of Array.isArray(results) ? results : []) {
      const call = (r && r.call) || {};
      if (call.name !== "gp_job_status") continue;
      const text = String(wmaBare(r.text) || "").replace(/\\"/g, "\"");
      if (!/"esriJobSucceeded"/.test(text) || /"itemId"/.test(text)) continue;
      const input = call.input || {};
      const service = String(input.service || "").trim().replace(/^\/+|\/+$/g, "");
      const task = String(input.task || "").trim();
      const job = String(input.jobId || "").trim();
      if (!service || /^https?:|^rest\//i.test(service) || !/^\w+$/.test(task) || !/^[\w-]+$/.test(job)) continue;
      const url = `${origin}/rest/services/${service.split("/").map(encodeURIComponent).join("/")}/GPServer/${task}/jobs/${job}`;
      if (!jobs.some(j => j.url === url)) jobs.push({ url, task });
    }
    return jobs;
  }

  const pure = {
    wmaQueryResult, wmaReturnedJobs,
    WMA_LIMIT, WMA_MOST_IDS, wmaJsonSize, wmaGeometryWord, wmaMarked, wmaBuildContext, wmaOutputs, wmaServiceOf, wmaPlan,
    wmaFields, wmaHelperContext,
  };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.wmaCore = pure;
})(typeof globalThis !== "undefined" ? globalThis : this);
