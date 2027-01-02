/*
  The map inside the Graticula Field app — ADR-399. It draws a web map with graticula.js, as Studio does, and answers the app: what is
  under a finger, what may be added, a layer's form as the app's filler reads one. What a form's Arcade says is calculated here too.

  The app calls `GraticulaFieldMap.call(id, name, arguments)` and is answered with `GraticulaFieldApp.answer(id, json)`; what happens on
  the map it is told with `GraticulaFieldApp.tell(name, json)`. The token is the app's: asked for before each request and never kept.
*/
(function () {
  "use strict";

  const app = window.GraticulaFieldApp, $ = id => document.getElementById(id);
  if (!app) { $("map").hidden = true; $("alone").hidden = false; return; }

  const G = window.Graticula, C = window.GraticulaFieldCore, F = window.GraticulaFormInfo, origin = location.origin;
  const tell = (name, body = {}) => app.tell(name, JSON.stringify(body));
  const ESRI = new ol.format.EsriJSON(), WGS = "EPSG:4326", WEB = "EPSG:3857";

  /** A request in the signed-in person's name to this server, and without it to any other. One that only reads is asked again, three times, of a server that is busy. */
  async function ask(url, init = {}) {
    const to = new URL(url, location.href), headers = { ...(init.headers || {}) };
    if (to.origin === origin) { const token = app.token(); if (token) headers.Authorization = `Bearer ${token}`; }
    for (let wait = 1000; ; wait *= 2) {
      const answer = await fetch(to, { ...init, headers, credentials: "omit" });
      if (wait > 4000 || ![429, 502, 503].includes(answer.status) || (init.method || "GET") !== "GET") return answer;
      await new Promise(done => setTimeout(done, wait * (0.75 + Math.random() / 2)));
    }
  }
  const overWire = G.jsonReader(ask);
  /** An area kept on the phone (ADR-402): its page, documents and tiles are answered by the app in the server's place, and a layer's queries here, from its rows. */
  let area = null;
  /** The documents that were read, which an area of this map needs again. */
  const read = new Set();
  function readJson(url) {
    const to = new URL(url, location.href), l = area && /\/query$/.test(to.pathname) ? [...state.layers.values()].find(x => x.url && new URL(x.url, location.href).pathname + "/query" === to.pathname && area.layers.includes(x.id)) : null;
    if (l) {
      l.rows = l.rows || overWire(`${origin}/studio/field-area/${encodeURIComponent(l.id)}.json`);
      l.rows.catch(() => { l.rows = null; });
      return l.rows.then(rows => C.keptAnswer(rows, to.searchParams));
    }
    return overWire(url).then(a => { if (to.origin === origin && !/\/query$/.test(to.pathname)) read.add(to.href); return a; });
  }
  const fetchTile = url => ask(url).then(r => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status)))));
  const json = (url, q = {}) => readJson(`${url}${url.includes("?") ? "&" : "?"}${G.params({ f: "json", ...q })}`);

  const map = new ol.Map({
    target: "map", layers: [], controls: ol.control.defaults.defaults({ zoom: false, rotate: false, attribution: true }),
    // The map stays north up: a cross in its middle and the points put with it are read more easily so.
    interactions: ol.interaction.defaults.defaults({ altShiftDragRotate: false, pinchRotate: false }),
    view: new ol.View({ projection: WEB, center: ol.proj.fromLonLat([35, 39]), zoom: 5, maxZoom: 22, constrainResolution: false }),
  });
  const over = (z, style) => { const layer = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: z, style }); map.addLayer(layer); return layer.getSource(); };
  const line = (color, width, lineDash) => new ol.style.Stroke({ color, width, lineDash }), fill = color => new ol.style.Fill({ color });
  const dot = (radius, color, edge, width) => new ol.style.Circle({ radius, fill: fill(color), stroke: line(edge, width) });
  const lit = over(1000, new ol.style.Style({ stroke: line("#00b7ff", 5), fill: fill("rgba(0,183,255,.15)"), image: new ol.style.Circle({ radius: 13, stroke: line("#00b7ff", 4) }) }));
  const asked = over(995, new ol.style.Style({ stroke: line("#b3261e", 5), fill: fill("rgba(179,38,30,.15)"), image: dot(10, "#b3261e", "#fff", 3) }));
  const edge = over(985, [new ol.style.Style({ stroke: line("#fff", 6) }), new ol.style.Style({ stroke: line("#1565d8", 2.5, [10, 8]) })]);
  const waiting = over(990, new ol.style.Style({ stroke: line("#b45309", 4, [8, 6]), fill: fill("rgba(180,83,9,.15)"), image: dot(8, "#f59e0b", "#7c2d12", 2) }));
  const here = over(1100, f => (f.get("ring") ? new ol.style.Style({ fill: fill("rgba(21,101,216,.13)"), stroke: line("rgba(21,101,216,.45)", 1) }) : new ol.style.Style({ image: dot(8, f.get("stale") ? "#7a8494" : "#1565d8", "#fff", 3) })));
  const sketch = over(1050, f => {
    const at = f.get("corner");
    if (at) return new ol.style.Style({ image: dot(at === "last" ? 8 : 6, at === "last" ? "#1565d8" : "#fff", at === "last" ? "#fff" : "#1565d8", 3) });
    return [new ol.style.Style({ stroke: line("#fff", 7), fill: fill("rgba(21,101,216,.2)") }), new ol.style.Style({ stroke: line("#1565d8", 4, f.get("open") ? [6, 8] : undefined) })];
  });

  performance.setResourceTimingBufferSize(4000);
  const ground = [];
  /** The basemap, or what the area has in its place. */
  function putGround(baseMap) {
    for (const layer of ground.splice(0)) map.removeLayer(layer);
    for (const layer of G.basemapLayers(ol, baseMap, { fetchJson: u => readJson(u), fetchTile, maxZoom: area ? area.zoom : 22 })) { layer.setZIndex(0); map.addLayer(layer); ground.push(layer); }
    state.ground = baseMap;
  }

  const state = { layers: new Map(), home: null, gone: new Set(), changed: new Map(), open: 0 };
  const COLOURS = ["#b8422e", "#1f5fa8", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157"];
  const base = url => String(url || "").replace(/\/+$/, "");

  /** What the app is told of a layer. */
  const about = l => ({ id: l.id, title: l.title, visible: l.visible, url: l.url || "", problem: l.problem || "", kind: l.kind, geometryType: (l.info && l.info.geometryType) || "", oidField: (l.info && l.info.objectIdField) || "objectid",
    create: !!l.info && l.kind === "features" && C.can(l.info, "Create") && !!C.PLACES[l.info.geometryType], update: !!l.info && C.can(l.info, "Update"), delete: !!l.info && C.can(l.info, "Delete"),
    templates: l.info && l.kind === "features" ? C.templates(l.info).map(({ key, name }) => ({ key, name })) : [] });

  /** One layer of the web map put on the map. Its refusal is kept beside it and keeps no other layer from being drawn. */
  async function put(l, i) {
    const op = l.op, url = base(op.url), z = 10 + i;
    const on = layer => { if (Number.isFinite(op.opacity)) layer.setOpacity(op.opacity); layer.setVisible(l.visible); layer.setZIndex(z); l.parts.push(layer); map.addLayer(layer); };
    if (op.featureCollection) {
      l.kind = "notes";
      for (const one of op.featureCollection.layers || []) {
        const def = one.layerDefinition || {}, set = { ...(one.featureSet || {}), geometryType: (one.featureSet && one.featureSet.geometryType) || def.geometryType };
        if (!set.features || !set.features.length || !set.geometryType) continue;
        const source = new ol.source.Vector({ features: ESRI.readFeatures({ spatialReference: { wkid: 102100 }, ...set }, { featureProjection: WEB }) });
        on(new ol.layer.Vector({ source, style: G.rendererStyle(ol, def, COLOURS[i % 6]).style }));
      }
      return;
    }
    if (op.layerType === "VectorTileLayer" || /\/VectorTileServer$/i.test(url)) {
      l.kind = "tiles";
      const [made] = window.GraticulaVectorTiles.basemapLayers(ol, [{ ...op, layerType: "VectorTileLayer", visibility: true }], { fetchJson: u => readJson(u), fetchTile, plainStyle: window.GraticulaEsriSymbols.plainStyle(ol, "#b8c2cc"), origin, maxZoom: area ? area.zoom : 22 });
      if (!made) throw new Error("its style names no tiles");
      on(made.layer);
      return;
    }
    if (/\/ImageServer$/i.test(url) || /\/MapServer$/i.test(url)) {
      l.kind = "picture";
      const imagery = /\/ImageServer$/i.test(url), { layer, source } = G.imageLayer(ol, { url, kind: imagery ? "imagery" : "image", renderingRule: op.renderingRule, fetchFn: ask });
      if (!imagery && Array.isArray(op.visibleLayers)) source.updateParams({ LAYERS: `show:${op.visibleLayers.join(",")}` });
      on(layer);
      return;
    }
    if (!url) throw new Error("it has no address");
    l.url = /\/(FeatureServer)$/i.test(url) ? `${url}/${op.layerId ?? 0}` : url;
    const read = await json(l.url), def = op.layerDefinition || {};
    if (!read.geometryType) { l.kind = "table"; return; }
    l.kind = "features"; l.info = read;
    l.where = def.definitionExpression || "";
    const drawing = { ...(read.drawingInfo || {}), ...(def.drawingInfo || {}) }, doc = { ...read, drawingInfo: drawing, minScale: def.minScale ?? read.minScale, maxScale: def.maxScale ?? read.maxScale };
    const look = G.rendererStyle(ol, doc, COLOURS[i % 6]), label = op.showLabels === false ? null : G.labelOf(drawing.labelingInfo), limit = Math.min(Number(read.maxRecordCount) || 2000, 2000);
    l.source = G.featureSource(ol, { url: l.url, readJson: u => readNow(l, u), where: l.where, idField: read.objectIdField || "objectid", limit, fields: ["*"],
      onAnswer: a => { l.cut = a.truncated; if (l.failed && l.away) back(); l.failed = ""; l.away = false; settle(l); cut(); }, onError: e => { l.failed = e.message || "?"; l.away = e instanceof TypeError; cut(); } });
    on(new ol.layer.Vector({ source: l.source, style: look.style }));
    if (label) on(new ol.layer.Vector({ source: l.source, style: G.labelStyle(ol, label), declutter: true, ...G.scaleRange(label) }));
    const range = G.scaleRange(doc, 1.001);
    for (const p of l.parts) { if (range.maxResolution) p.setMaxResolution(range.maxResolution); if (range.minResolution) p.setMinResolution(range.minResolution); }
    const every = Number(op.refreshInterval);
    if (every > 0) l.timer = setInterval(() => { if (!document.hidden && l.visible) again(l); }, Math.max(every, 0.1) * 60000);
  }

  /** Read again. What is drawn stays until the answer is there, and for good without a connection: the phone may have nothing else to show. */
  function again(l) {
    if (!l || !l.source) return;
    const held = l.source.getFeatures();
    l.turn = (l.turn || 0) + 1;
    l.rows = null;
    l.source.refresh();
    l.source.addFeatures(held);
    l.stale = held;
  }

  /** One view of a layer read. The first answer after `again` takes the place of what was drawn, and one asked for before it says nothing. */
  async function readNow(l, url) {
    const turn = l.turn, a = await readJson(url);
    if (turn !== l.turn) return { ...a, features: [] };
    if (l.stale) { for (const f of l.stale) if (l.source.hasFeature(f)) l.source.removeFeature(f); l.stale = null; l.hidden = new Map(); l.was = new Map(); }
    return a;
  }

  /** The layer as it will be: what waits to be deleted or moved is not drawn where it was, and what waits to be changed has its new answers. What waits no longer is as it was. */
  function settle(l) {
    if (!l.source) return;
    for (const [f, was] of l.was || []) f.setProperties(was);
    l.was = new Map();
    l.hidden = l.hidden || new Map();
    for (const [oid, f] of l.hidden) if (!state.gone.has(`${l.id}:${oid}`)) { l.hidden.delete(oid); if (!l.source.getFeatureById(oid)) l.source.addFeature(f); }
    for (const f of l.source.getFeatures()) if (state.gone.has(`${l.id}:${f.getId()}`)) { l.hidden.set(f.getId(), f); l.source.removeFeature(f); }
    for (const [key, attributes] of state.changed) {
      const f = key.startsWith(`${l.id}:`) && l.source.getFeatureById(Number(key.slice(l.id.length + 1)));
      if (!f) continue;
      l.was.set(f, Object.fromEntries(Object.keys(attributes).map(name => [name, f.get(name)])));
      f.setProperties(attributes);
    }
  }

  let returned;
  /** The connection is back: the tiles and pictures that could not be read meanwhile are asked for again, once for all layers. */
  function back() {
    clearTimeout(returned);
    returned = setTimeout(() => { for (const layer of map.getAllLayers()) { const s = layer.getSource && layer.getSource(); if (s && !(s instanceof ol.source.Vector)) s.refresh(); } }, 500);
  }

  let said = "";
  /** Which layers the map shows only a part of, or could not read just now: told when it changes. */
  function cut() {
    const shown = [...state.layers.values()].filter(l => l.visible), now = JSON.stringify({ cut: shown.filter(l => l.cut).map(l => l.title), failed: shown.filter(l => l.failed).map(l => l.title), offline: shown.some(l => l.failed && l.away) });
    if (now !== said) { said = now; app.tell("partly", now); }
  }

  // --------------------------------------------------------------------------------- taking an area (ADR-402)

  /** A layer whose rows can be taken: this server's own. Another's are its to give, and stay with it. */
  const keeps = l => l.kind === "features" && !!l.info && new URL(l.url, location.href).origin === origin;
  const mine = l => l.kind === "tiles" && l.parts.some(p => templateOf(p));
  const within = e => ({ geometry: e.join(","), geometryType: "esriGeometryEnvelope", inSR: 3857, spatialRel: "esriSpatialRelIntersects" });
  /** The address of a layer's tiles, where they are this server's vector tiles. */
  function templateOf(layer) {
    const s = layer.getSource && layer.getSource(), [u] = (s instanceof ol.source.VectorTile && s.getUrls()) || [];
    return u && new URL(u.replace(/[{}]/g, ""), location.href).origin === origin ? decodeURI(new URL(u, location.href).href) : null;
  }
  const taken = () => [...new Set([...ground, ...[...state.layers.values()].flatMap(l => l.parts)].map(templateOf).filter(Boolean))];
  const weights = new Map();
  /** What one tile takes of a phone there, in the whole blocks of 4,096 bytes its storage gives and one for the file's entry: the mean of five places of the area, on each of the two closest zooms. */
  async function weight(extent, zoom) {
    const list = new Set(), [x0, y0, x1, y1] = extent, places = [[0.5, 0.5], [0.2, 0.2], [0.8, 0.2], [0.2, 0.8], [0.8, 0.8]].map(([u, v]) => [x0 + (x1 - x0) * u, y0 + (y1 - y0) * v]);
    for (const address of taken()) for (const at of places) for (const z of [zoom, Math.max(0, zoom - 1)]) C.tilesIn([...at, at[0] + 1, at[1] + 1], z, (here, x, y) => { if (here === z) list.add(address.replace("{z}", z).replace("{x}", x).replace("{y}", y)); });
    const sizes = await Promise.all([...list].map(u => weights.get(u) ?? fetchTile(u).then(b => { const room = (Math.ceil(b.byteLength / 4096) + 1) * 4096; weights.set(u, room); return room; }, e => { if (e.message !== "404") throw e; return 4096; })));
    return sizes.length ? sizes.reduce((a, b) => a + b, 0) / sizes.length : 0;
  }
  /** The frame's distance from the map's edges: top, right, bottom, left. The app's buttons are beside it, on the side where a line ends. */
  const inset = () => { const [, h] = map.getSize(), rtl = document.documentElement.classList.contains("right"); return [h * 0.05, rtl ? 16 : 76, h * 0.05, rtl ? 76 : 16]; };
  function placeFrame() { const [top, right, bottom, left] = inset(); Object.assign($("frame").style, { top: `${top}px`, right: `${right}px`, bottom: `${bottom}px`, left: `${left}px` }); }
  function framed() {
    const [w, h] = map.getSize(), [top, right, bottom, left] = inset(), a = map.getCoordinateFromPixel([left, h - bottom]), b = map.getCoordinateFromPixel([w - right, top]);
    if (a && b) tell("framed", { extent: [...a, ...b], zoom: map.getView().getZoom() });
  }
  let away = false;
  /** Whether the middle of the map has left the area: there is nothing of it on the phone there, and the app says so. */
  map.on("moveend", () => { const now = !!area && !ol.extent.containsCoordinate(area.extent, map.getView().getCenter()); if (now !== away) { away = now; tell("outside", { on: now }); } });
  map.on("change:size", () => { if (!$("frame").hidden) { placeFrame(); framed(); } });

  const point = (lon, lat) => ol.proj.fromLonLat([lon, lat]);
  function shape(g, attributes = {}) {
    const geometry = ESRI.readGeometry({ spatialReference: { wkid: 4326 }, ...g }, { dataProjection: WGS, featureProjection: WEB });
    return new ol.Feature({ geometry, ...attributes });
  }
  const layerOf = id => { const l = state.layers.get(id); if (!l) throw new Error("The map has no such layer."); return l; };

  async function rowOf(l, oid) {
    const a = await json(`${l.url}/query`, { objectIds: oid, outFields: "*", returnGeometry: true, outSR: 4326 }), f = (a.features || [])[0];
    if (!f) throw new Error("This feature is no longer there.");
    return f;
  }

  const calls = {
    /** The web map, drawn. Answers its layers; one that could not be read says why. */
    async open({ id, rtl, area: kept }) {
      area = kept || null;
      // The credit is where the app's own button is not.
      document.documentElement.classList.toggle("right", !!rtl);
      const turn = ++state.open;
      const [item, data] = await Promise.all([json(`/sharing/rest/content/items/${encodeURIComponent(id)}`), json(`/sharing/rest/content/items/${encodeURIComponent(id)}/data`)]);
      putGround((area && area.ground) || data.baseMap);
      const listed = C.layersOf(data).map(({ op, visible }, i) => ({ id: String(op.id ?? i), title: op.title || "", op, visible, parts: [], kind: "", url: "" }));
      for (const l of listed) state.layers.set(l.id, l);
      const box = data.initialState && data.initialState.viewpoint && data.initialState.viewpoint.targetGeometry, mercator = box && G.mercatorExtent(ol, box);
      state.home = area ? area.extent : mercator && mercator.every(Number.isFinite) ? mercator : null;
      if (area) { edge.clear(); edge.addFeature(new ol.Feature(ol.geom.Polygon.fromExtent ? ol.geom.Polygon.fromExtent(area.extent) : new ol.geom.Polygon([[[area.extent[0], area.extent[1]], [area.extent[2], area.extent[1]], [area.extent[2], area.extent[3]], [area.extent[0], area.extent[3]], [area.extent[0], area.extent[1]]]]))); }
      if (state.home) map.getView().fit(state.home);
      await Promise.all(listed.map((l, i) => put(l, i).catch(e => { l.problem = e.message || String(e); })));
      if (turn !== state.open) return {};
      if (!state.home) {
        const all = ol.extent.createEmpty();
        for (const l of listed) { const e = l.info && G.mercatorExtent(ol, l.info.extent); if (e && e.every(Number.isFinite)) ol.extent.extend(all, e); }
        if (!ol.extent.isEmpty(all)) { state.home = all; map.getView().fit(all, { padding: [40, 40, 40, 40], maxZoom: 16 }); }
      }
      return { title: item.title || "", layers: listed.map(about) };
    },
    /** The frame of what is to be taken: where it stands on the map is told each time the map rests. */
    frame({ on, extent }) {
      $("frame").hidden = !on;
      if (!on) { map.un("moveend", framed); return {}; }
      placeFrame();
      map.un("moveend", framed); map.on("moveend", framed);
      if (extent) map.getView().fit(extent, { padding: inset().concat() });
      framed();
      return {};
    },
    /** Another basemap under this map, tried out before it is taken; none puts back the map's own. */
    ground({ layers }) { state.own = state.own || state.ground; putGround(layers ? { baseMapLayers: layers } : state.own); return { ground: ground.some(l => templateOf(l)) || !ground.length, own: taken().length > 0 }; },
    /** How much an area would be: for each closeness its tiles and a guess at their size, and the rows of each layer, in the map's order. */
    async count({ extent, zooms }) {
      const shown = [...state.layers.values()], own = taken().length;
      const [levels, rows] = await Promise.all([
        Promise.all(zooms.map(async zoom => { const tiles = C.tilesIn(extent, zoom) * own; return { zoom, tiles, bytes: Math.round(tiles * await weight(extent, zoom)) }; })),
        Promise.all(shown.filter(keeps).map(async l => {
          const a = await readJson(`${l.url}/query?${G.params({ where: l.where || "1=1", ...within(extent), returnCountOnly: true, f: "json" })}`);
          return { id: l.id, title: l.title, count: a.count || 0, photos: !!l.info.hasAttachments };
        })),
      ]);
      return { levels, rows: rows.reverse(), own: own > 0, left: shown.filter(l => !keeps(l) && l.kind !== "notes" && l.kind !== "table" && !mine(l)).map(l => l.title) };
    },
    /** How much the photos of the area would be: of the first five hundred features of each layer, and as much again for as many more as there are. */
    async photos({ extent }) {
      let count = 0, bytes = 0, all = true;
      await Promise.all([...state.layers.values()].filter(l => keeps(l) && l.info.hasAttachments).map(async l => {
        const ids = (await readJson(`${l.url}/query?${G.params({ where: l.where || "1=1", ...within(extent), returnIdsOnly: true, f: "json" })}`)).objectIds || [], some = ids.slice(0, 500), parts = [];
        for (let i = 0; i < some.length; i += 100) parts.push(some.slice(i, i + 100));
        const infos = (await Promise.all(parts.map(part => overWire(`${l.url}/queryAttachments?${G.params({ objectIds: part.join(","), f: "json" })}`)))).flatMap(a => a.attachmentGroups || []).flatMap(g => g.attachmentInfos || []).filter(i => /^image\//.test(i.contentType || ""));
        const more = some.length ? ids.length / some.length : 1;
        if (more > 1) all = false;
        count += Math.round(infos.length * more); bytes += infos.reduce((n, i) => n + (Number(i.size) || 0), 0) * more;
      }));
      return { count, bytes: Math.round(bytes), all };
    },
    /** All that is needed to draw and edit an area without a connection: addresses for the app to read, and the layers whose rows it takes. */
    plan({ extent, zoom }) {
      const files = new Set([location.href.split("#")[0], ...read]);
      for (const e of performance.getEntriesByType("resource")) if (e.name.startsWith(`${origin}/studio/`) && !/\/field-area\//.test(e.name)) files.add(e.name);
      const tiles = [];
      for (const address of taken()) C.tilesIn(extent, zoom, (z, x, y) => tiles.push(new URL(address.replace("{z}", z).replace("{x}", x).replace("{y}", y)).href));
      return { files: [...files], tiles, ground: state.own && state.ground !== state.own ? state.ground : null,
        layers: [...state.layers.values()].filter(keeps).map(l => ({ id: l.id, title: l.title, url: l.url, where: l.where || "", oidField: l.info.objectIdField || "objectid", photos: !!l.info.hasAttachments })) };
    },
    show({ layer, on }) { const l = layerOf(layer); l.visible = !!on; for (const p of l.parts) p.setVisible(l.visible); cut(); return {}; },
    /** Asked again and again while there is no connection: what could not be read is read once there is one. */
    retry() { for (const l of state.layers.values()) if (l.failed && l.away && l.visible) again(l); return {}; },
    refresh({ layer }) { again(layerOf(layer)); return {}; },
    zoom({ by }) { map.getView().animate({ zoom: map.getView().getZoom() + by, duration: 200 }); return {}; },
    home() { if (state.home) map.getView().fit(state.home, { duration: 300 }); return {}; },
    go({ lon, lat, zoom }) { const v = map.getView(); v.animate({ center: point(lon, lat), ...(zoom && v.getZoom() < zoom ? { zoom } : {}), duration: 300 }); return {}; },
    /** The place under the cross. */
    centre() { const [lon, lat] = ol.proj.toLonLat(map.getView().getCenter()); return { lon, lat, zoom: map.getView().getZoom() }; },
    /** A task's place, drawn and gone to. */
    place({ shape: g }) {
      asked.clear(); asked.addFeature(shape(g));
      map.getView().fit(asked.getExtent(), { padding: [60, 60, 60, 60], maxZoom: 17 });
      return {};
    },
    me({ lon, lat, accuracy, stale }) {
      here.clear();
      if (lon === undefined) return {};
      if (accuracy > 0 && !stale) here.addFeature(new ol.Feature({ geometry: ol.geom.Polygon.fromCircle ? ol.geom.Polygon.fromCircle(new ol.geom.Circle(point(lon, lat), accuracy / Math.cos(lat * Math.PI / 180))) : new ol.geom.Circle(point(lon, lat), accuracy / Math.cos(lat * Math.PI / 180)), ring: true }));
      here.addFeature(new ol.Feature({ geometry: new ol.geom.Point(point(lon, lat)), stale: !!stale }));
      return {};
    },
    /** What is being drawn: its corners so far, and for an area the side that would close it. */
    sketch({ type, points }) {
      sketch.clear();
      const at = (points || []).map(p => point(p[0], p[1]));
      if (type === "geoshape" && at.length > 2) sketch.addFeature(new ol.Feature(new ol.geom.Polygon([[...at, at[0]]])));
      else if (type !== "geopoint" && at.length > 1) sketch.addFeature(new ol.Feature(new ol.geom.LineString(at)));
      at.forEach((p, i) => sketch.addFeature(new ol.Feature({ geometry: new ol.geom.Point(p), corner: i === at.length - 1 ? "last" : "yes" })));
      return {};
    },
    /** What was collected and has not been sent yet. */
    waiting({ shapes, gone, changed }) {
      state.gone = new Set((gone || []).map(g => `${g.layer}:${g.oid}`));
      state.changed = new Map();
      for (const c of changed || []) state.changed.set(`${c.layer}:${c.oid}`, { ...state.changed.get(`${c.layer}:${c.oid}`), ...c.attributes });
      for (const l of state.layers.values()) settle(l);
      waiting.clear(); for (const g of shapes || []) { try { waiting.addFeature(shape(g, { record: g.record })); } catch { /* without a place */ } }
      return {};
    },
    light({ layer, oid }) {
      lit.clear();
      const f = layer && state.layers.get(layer) && state.layers.get(layer).source && state.layers.get(layer).source.getFeatureById(oid);
      if (!f) return {};
      lit.addFeature(new ol.Feature(f.getGeometry().clone()));
      // The sheet covers the lower half: what it is about is put where it can be seen.
      const view = map.getView(), [w, h] = map.getSize(), seen = ol.extent.getIntersection(f.getGeometry().getExtent(), view.calculateExtent([w, h]));
      const middle = ol.extent.getCenter(ol.extent.isEmpty(seen) ? f.getGeometry().getExtent() : seen), at = map.getPixelFromCoordinate(middle);
      if (at && (at[1] > h * 0.4 || at[1] < h * 0.06)) view.animate({ center: [view.getCenter()[0], middle[1] - h * 0.25 * view.getResolution()], duration: 250 });
      return {};
    },
    /** What may be changed of one feature: its row as it is now, and whether its place is one the app can change. */
    async feature({ layer, oid }) {
      const l = layerOf(layer), drawn = l.source && l.source.getFeatureById(oid);
      // Without a connection the row is the one the map holds. Its shape may have been thinned for drawing, so only its answers may change.
      const f = await rowOf(l, oid).catch(e => { if (!(e instanceof TypeError) || !drawn) throw e; const attributes = { ...drawn.getProperties() }; delete attributes[drawn.getGeometryName()]; return { attributes, geometry: null, held: true }; });
      if (f.held) return { attributes: f.attributes, geometry: {}, place: false, oidField: l.info.objectIdField };
      return { attributes: f.attributes, geometry: f.geometry || null, place: C.editablePlace(f.geometry), oidField: l.info.objectIdField };
    },
    /** A layer's own form, for a new feature of one of its templates or for changing one. */
    form({ layer, template, editing, place, words }) {
      const l = layerOf(layer), t = C.templates(l.info).find(x => x.key === template);
      const made = C.formDoc({ id: `layer-${l.id}-${editing ? "edit" : template || "0"}`, title: (!editing && t && t.name) || l.title, url: l.url, info: l.info, formInfo: l.op.formInfo, attributes: editing ? {} : (t && t.attributes) || {}, editing, place, words });
      return made;
    },
    rules({ layer, values, original, geometry, editing, before }) {
      const l = layerOf(layer);
      l.compiled = l.compiled || F.compile(l.op.formInfo);
      return C.rules({ form: l.compiled, info: l.info, values, original, geometry, editing, before });
    },
  };

  window.GraticulaFieldMap = { call(id, name, body) {
    Promise.resolve().then(() => calls[name](body || {})).then(out => app.answer(id, JSON.stringify(out || {})),
      e => app.answer(id, JSON.stringify({ error: { message: (e && e.message) || String(e), status: (e && e.status) || 0, offline: e instanceof TypeError } })));
  } };

  map.on("singleclick", event => {
    const found = [], seen = new Set();
    let record;
    map.forEachFeatureAtPixel(event.pixel, (f, drawn) => {
      if (f.get("record") && waiting.hasFeature(f)) { record = record || f.get("record"); return; }
      const l = [...state.layers.values()].find(x => x.source && x.parts.includes(drawn));
      if (!l || f.getId() === undefined || seen.has(`${l.id}:${f.getId()}`) || found.length >= 30) return;
      seen.add(`${l.id}:${f.getId()}`);
      const attributes = { ...f.getProperties() }, off = l.op.disablePopup === true;
      delete attributes[f.getGeometryName()];
      let card = { title: l.title, parts: [], left: 0 };
      const geometry = ESRI.writeGeometryObject(f.getGeometry(), { featureProjection: WEB, dataProjection: WGS });
      try { if (!off) card = C.card({ popup: l.op.popupInfo, attributes, info: l.info, title: l.title, geometry, scale: G.scaleOf(map.getView().getResolution()) }); } catch (e) { card.parts = [{ text: e.message }]; }
      const box = f.getGeometry().getExtent(), middle = ol.proj.toLonLat(ol.extent.getCenter(box));
      if (off && !C.can(l.info, "Update") && !C.can(l.info, "Delete")) return;
      found.push({ layer: l.id, layerTitle: l.title, oid: f.getId(), ...card, attachments: !!l.info.hasAttachments, lon: middle[0], lat: middle[1] });
    }, { hitTolerance: 12 });
    const [lon, lat] = ol.proj.toLonLat(event.coordinate);
    tell("tapped", { found, lon, lat, record });
  });
  map.on("pointerdrag", () => tell("dragged"));
  window.addEventListener("error", e => tell("broke", { message: e.message }));
  tell("ready", { can: ["areas"] });
})();
