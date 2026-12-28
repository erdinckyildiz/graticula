/*
  Map Viewer's Oriented imagery tool — ADR-374. Offered when a layer of the map holds cameras: the reader presses a place and
  the best picture of it opens beside the map, or presses a camera and its own picture opens; the map shows where the
  camera stands and the ground it sees, moving as the reader looks around.

  oriented-core.js finds the picture, oriented-source.js reads it and oriented-viewer.js shows it; this file draws in the map and gives
  the viewer what it asks for. Nothing of it is saved in the map. Every name here starts with `wmoi`: Studio's classic
  scripts share one namespace.
*/
"use strict";

const WMOI = window.GraticulaOriented;
const wmoiT = (key, ...values) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(key, ...values)
  : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));

const wmoi = { layer: null, by: "place", cameras: [], whole: false, period: "", periods: [], viewer: null, place: null, turn: 0, over: new Set(), heights: new Map(),
  show: { now: true, others: false, cameras: false, inPicture: false } };

/** The properties of a layer of oriented imagery: the layer's own, with what the map's document says over them. */
function wmoiInfo(layer) {
  const info = (wmRuntime.get(layer) || {}).info || {}, own = (info.orientedImageryInfo || {}).orientedImageryProperties;
  return own || layer.orientedImageryProperties ? { ...(own || {}), ...(layer.orientedImageryProperties || {}) } : null;
}

const wmoiIs = layer => wmKind(layer) === "feature" && (wmRuntime.get(layer) || {}).status === "ok" && !!wmoiInfo(layer);
const wmoiLayers = () => wmLayers().filter(l => wmoiIs(l) && l.visibility !== false);
const wmoiActive = () => wmSide.tool === "imagery" || !!wmoi.viewer;
/** Said in the tool's panel, or over the picture where that panel is closed, as a phone's is while a picture is open. */
function wmoiSay(text, bad = false) {
  wmSayIn("imageryStatus", text, bad);
  if (wmoi.viewer) wmoi.viewer.tell(text && !wm$("imageryStatus").getClientRects().length ? wmoiT(text) : "", bad);
}

// ----------------------------------------------------------------------------- in the map

const wmoiStyle = {
  others: new ol.style.Style({ stroke: new ol.style.Stroke({ color: "rgba(21, 101, 216, .8)", width: 1.5 }), fill: new ol.style.Fill({ color: "rgba(21, 101, 216, .06)" }) }),
  now: [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#ffffff", width: 4 }) }), new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#d0021b", width: 2 }), fill: new ol.style.Fill({ color: "rgba(208, 2, 27, .14)" }) })],
  camera: new ol.style.Style({ image: new ol.style.Circle({ radius: 5, fill: new ol.style.Fill({ color: "#1565d8" }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2 }) }) }),
  here: new ol.style.Style({ image: new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: "#d0021b" }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2.5 }) }) }),
  cross: [["#ffffff", 6], ["#d0021b", 3]].map(([color, width]) => new ol.style.Style({ image: new ol.style.RegularShape({ points: 4, radius: 11, radius2: 0, stroke: new ol.style.Stroke({ color, width }) }) })),
  measured: [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#14191f", width: 5 }), image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: "#ffb300" }), stroke: new ol.style.Stroke({ color: "#14191f", width: 2 }) }) }),
    new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#ffb300", width: 2.5 }), fill: new ol.style.Fill({ color: "rgba(255, 179, 0, .25)" }) })],
};
const wmoiMarks = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 955, style: f => wmoiStyle[f.get("is")] });
wmMap.addLayer(wmoiMarks);

function wmoiDraw() {
  const source = wmoiMarks.getSource(), v = wmoi.viewer, all = [];
  const put = (is, geometry) => { const f = new ol.Feature(geometry); f.set("is", is); all.push(f); };
  if (v && v.cam) {
    const others = v.place ? v.found.map(f => f.cam) : [];
    if (wmoi.show.others) for (const cam of others.slice(0, 200)) if (cam.id !== v.cam.id) put("others", new ol.geom.Polygon([WMOI.footprint(cam)]));
    if (wmoi.show.now) { const ring = v.outline(); if (ring) put("now", new ol.geom.Polygon([ring])); }
    if (wmoi.show.cameras) for (const cam of others.slice(0, 500)) put("camera", new ol.geom.Point([cam.x, cam.y]));
    put("here", new ol.geom.Point([v.cam.x, v.cam.y]));
  }
  if (wmoi.place) put("cross", new ol.geom.Point(wmoi.place));
  if (wmoi.measured && wmoi.measured.places.length) {
    const p = wmoi.measured.places;
    put("measured", p.length === 1 ? new ol.geom.Point(p[0]) : wmoi.measured.shape === "area" && p.length > 2 ? new ol.geom.Polygon([[...p, p[0]]]) : new ol.geom.LineString(p));
  }
  source.clear(true);
  source.addFeatures(all);
}

// ----------------------------------------------------------------------------- reading the layer

/** After a layer is read or removed: shows the tool when a layer of the map holds pictures. */
function wmoiSeen() {
  const layers = wmoiLayers();
  wm$("tool-imagery").hidden = layers.length === 0;
  if (wmoi.layer && !wmLayers().includes(wmoi.layer)) wmoiForget();
  if (wmSide.tool === "imagery") { if (layers.length) wmoiPanel(); else wmCloseTool(); }
}

function wmoiForget() {
  if (wmoi.viewer) wmoiClose();
  Object.assign(wmoi, { layer: null, cameras: [], whole: false, period: "", periods: [], place: null, measured: null });
  wmoi.over.clear();
  wmoi.heights.clear();
  wmoiDraw();
  if (!wmoiLayers().length) wm$("tool-imagery").hidden = true;
}

/** The layer's cameras: every one of a layer that is not large, else those round a place. */
async function wmoiRead(layer, place = null) {
  const properties = wmoiInfo(layer), where = wmWhere(layer), time = wmTimeParam(layer), known = `${where}|${time.time || ""}`;
  if (wmoi.layer === layer && wmoi.whole && wmoi.known === known) return;
  const { cameras: found, whole, count } = await wmoiSource.cameras(wmoiOf(layer), { where, extra: time, place });
  Object.assign(wmoi, { layer, cameras: found, whole, known, count });
  wmoi.periods = WMOI.periods(found, properties.timeIntervalUnit || "Days");
  if (!wmoi.periods.some(p => String(p.from) === wmoi.period)) wmoi.period = "";
}

/** The cameras of the chosen time. */
const wmoiTimed = () => { const p = wmoi.periods.find(q => String(q.from) === wmoi.period); return p ? wmoi.cameras.filter(c => WMOI.inPeriod(c, p)) : wmoi.cameras; };

/** The map's time window moved: only the pictures taken in it are offered; the one that is open stays open. */
async function wmoiRefresh() {
  if (!wmoi.layer || !wmoiActive()) return;
  const layer = wmoi.layer, turn = wmoi.turn;
  try { await wmoiRead(layer, wmoi.place); } catch (e) { wmoiSay(wmoiT("The pictures could not be read: {0}", wmoiT(e.message || String(e))), true); return; }
  if (layer !== wmoi.layer || turn !== wmoi.turn) return;
  wmoiKeep();
  wmoiPanel();
  wmoiDraw();
}

const wmoiKeep = () => { if (wmoi.viewer) wmoi.viewer.set(wmoiTimed(), wmoiInfo(wmoi.layer)); };

// ----------------------------------------------------------------------------- a press in the map

/** A press while pictures are explored; true when it was taken. */
function wmoiPick(coordinate) {
  if (!wmoiActive()) return false;
  const layers = wmoiLayers();
  if (!layers.length) return false;
  wmoiAsk(layers.includes(wmoi.layer) ? wmoi.layer : layers[layers.length - 1], coordinate);
  return true;
}

async function wmoiAsk(layer, coordinate) {
  const turn = ++wmoi.turn;
  wmoiSay("Looking for pictures…");
  if (wm$("identify") && !wm$("identify").hidden) { wm$("identify").hidden = true; wmHighlight.getSource().clear(); }
  try {
    await wmoiRead(layer, coordinate);
  } catch (e) { if (turn === wmoi.turn) wmoiSay(wmoiT("The pictures could not be read: {0}", wmoiT(e.message || String(e))), true); return; }
  if (turn !== wmoi.turn) return;
  const cameras = wmoiTimed(), reach = wmMap.getView().getResolution() * 9;
  const hit = cameras.map(c => [Math.hypot(c.x - coordinate[0], c.y - coordinate[1]), c]).filter(([d]) => d <= reach).sort((a, b) => a[0] - b[0])[0];
  if (hit || wmoi.by === "camera") {
    if (!hit) { wmoiSay("There is no camera at that place. Press a camera, or choose a place instead.", true); return; }
    wmoi.place = null;
    wmoiSay("");
    wmoiShow(hit[1]);
    return;
  }
  wmoi.place = coordinate;
  const v = wmoiViewer();
  v.set(cameras, wmoiInfo(layer));
  v.ask(coordinate);
  wmoiPanel();
  if (!v.found.length) {
    if (!v.cam) wmoiClose(false);
    wmoiDraw();
    wmoiSay("No picture of this layer shows that place.", true);
    return;
  }
  const says = v.found.length === 1 ? wmoiT("1 picture shows this place.") : wmoiT("{0} pictures show this place.", v.found.length);
  wmoiSay(says);
  v.open(v.found[0].cam).then(ok => { if (ok && turn === wmoi.turn) wmoiSay(says); wmoiDraw(); });
}

/** Opens a camera's own picture. */
function wmoiShow(cam) {
  const v = wmoiViewer();
  v.set(wmoiTimed(), wmoiInfo(wmoi.layer));
  v.ask(wmoi.place);
  v.open(cam);
}

/** From a camera's pop-up. */
wm$("identify").addEventListener("click", async event => {
  const b = event.target.closest("[data-oi-show]"), held = b && wmIdentified.get(b.dataset.oiShow);
  if (!held) return;
  const id = held.feature.attributes[((wmRuntime.get(held.layer) || {}).info || {}).objectIdField || "objectid"], g = held.feature.geometry;
  b.setAttribute("aria-busy", "true");
  try { await wmoiRead(held.layer, g && [g.x, g.y]); } catch (e) { wmSay(wmoiT("The pictures could not be read: {0}", wmoiT(e.message || String(e))), true); return; } finally { b.removeAttribute("aria-busy"); }
  const cam = wmoi.cameras.find(c => c.id === id);
  if (!cam) return;
  wmoi.period = "";
  wmoi.place = null;
  wm$("identify").hidden = true;
  wmHighlight.getSource().clear();
  wmoiShow(cam);
  wm$("picturePanel").querySelector(".oiv-title").focus();
});

// ----------------------------------------------------------------------------- the picture's panel

function wmoiViewer() {
  if (wmoi.viewer) return wmoi.viewer;
  // The table and the chart stand below the map; a picture needs that height.
  if (typeof wmchClose === "function") wmchClose(false);
  if (wmTable.layer) wmCloseTable();
  if (WM_PHONE.matches) { wmOpenSheet(false); if (wmSide.tool) { const keep = wmoi.viewer; wmoi.opening = true; wmCloseTool(); wmoi.opening = false; wmoi.viewer = keep; } }
  // Beside both panels a picture is a strip: the list of layers gives way, and comes back when its button is pressed.
  else if (wm$("mapWrap").clientWidth < 1000 && wmLeftOpen) wmOpenSheet(false);
  wm$("picturePanel").hidden = false;
  wm$("mapWrap").classList.add("withpicture");
  wmoi.viewer = GraticulaOrientedViewer.create(wm$("picturePanel"), wmoiHost);
  wmoi.viewer.host.layers = wmoiTargets;
  wmResized();
  return wmoi.viewer;
}

function wmoiClose(focus = true) {
  const v = wmoi.viewer;
  if (!v) return;
  wmoi.viewer = null;
  wmoi.turn++;
  v.end();
  wmoi.measured = null;
  if (wmSide.tool !== "imagery") wmoi.place = null;
  wm$("picturePanel").hidden = true;
  wm$("mapWrap").classList.remove("withpicture", "widepicture");
  wmoiDraw();
  wmResized();
  if (wmSide.tool === "imagery") wmoiPanel();
  if (focus) (wm$("tool-imagery").getClientRects().length ? wm$("tool-imagery") : wm$("map")).focus();
}

/** The tool was closed: with a picture open the map goes on being explored, without one it is an ordinary map again. */
function wmoiLeft() { if (!wmoi.viewer && !wmoi.opening) { wmoi.place = null; wmoiDraw(); } }

const wmoiSource = GraticulaOrientedSource.reader({ t: wmoiT, json: wmFetch, token: () => wmToken });
/** The layer being explored, as oriented-source.js reads one. */
const wmoiOf = (layer = wmoi.layer) => ({ url: layer.url, info: (wmRuntime.get(layer) || {}).info || {}, properties: wmoiInfo(layer) || {} });

async function wmoiHeights(cam) {
  if (!wmoi.heights.has(cam.id)) wmoi.heights.set(cam.id, await wmoiSource.heights(wmoiOf(), cam));
  return wmoi.heights.get(cam.id);
}

/** The name a layer's pictures are known by in the features drawn in them. */
const wmoiReference = cam => { const f = wmoiInfo(wmoi.layer).referenceIDField, v = f && WMOI.field(cam.attributes, f.replace(/_/g, "")); return v ?? cam.id; };

const wmoiShapeOf = info => (/point/i.test(info.geometryType || "") ? "point" : /line/i.test(info.geometryType || "") ? "line" : "area");

/** The fields a drawn feature keeps its shape in the picture and its picture in, when its layer has them. */
function wmoiFields(info) {
  const p = wmoiInfo(wmoi.layer), has = name => (info.fields || []).find(f => f.name.toLowerCase() === String(name).toLowerCase());
  const shape = has(p.imageGeometryField || "ImageGeometry"), reference = has(p.imageReferenceField || "OIObjectID");
  return shape && reference ? { shape, reference } : null;
}

/** The shape in the picture a feature keeps, as pixels: text or base64 of {"type", "points"}. */
function wmoiPixels(value) {
  for (const read of [v => v, v => atob(v)]) {
    try { const said = JSON.parse(read(String(value))); if (Array.isArray(said.points)) return { kind: said.type === "polygon" ? "area" : said.type === "polyline" ? "line" : "point", points: said.points }; } catch { /* the other way of keeping it */ }
  }
  return null;
}

async function wmoiOverlay(cam) {
  const out = [], ring = WMOI.footprint(cam), box = ol.extent.boundingExtent(ring);
  await Promise.all([...wmoi.over].map(async id => {
    const layer = wmLayerById(id), run = layer && wmRuntime.get(layer);
    if (!run || run.status !== "ok" || layer.visibility === false) return;
    const said = await wmFetch(`${layer.url}/query?` + wmParams({ where: wmWhere(layer), geometry: box.join(","), geometryType: "esriGeometryEnvelope", inSR: 3857, spatialRel: "esriSpatialRelIntersects",
      outFields: "*", returnGeometry: true, outSR: 3857, resultRecordCount: 500, ...wmTimeParam(layer), f: "json" }));
    const fields = wmoiFields(run.info || {}), mine = String(wmoiReference(cam)), drawn = run.featureStyle, style = typeof drawn === "function" ? drawn : () => drawn;
    for (const feature of WM_ESRI.readFeatures(said, { featureProjection: WM_MERCATOR })) {
      const styles = [].concat(style(feature, wmMap.getView().getResolution()) || []), top = styles[styles.length - 1];
      const stroke = styles.map(s => s.getStroke && s.getStroke()).filter(Boolean).pop(), fill = styles.map(s => s.getFill && s.getFill()).filter(Boolean).pop(), image = top && top.getImage && top.getImage();
      const part = (what, from = image) => from && from[what] && from[what]();
      const text = c => (Array.isArray(c) ? `rgba(${c.join(",")})` : typeof c === "string" ? c : null);
      let picture = null;
      try { picture = image && image.getImage(2); } catch { /* a marker that is still loading */ }
      const look = { colour: text(part("getColor", part("getFill"))) || text(stroke && stroke.getColor()) || text(fill && fill.getColor()) || run.swatchPlain || "#1565d8", fill: text(fill && fill.getColor()), width: Math.max(2, (stroke && stroke.getWidth()) || 2), opacity: layer.opacity ?? 1 };
      const kept = fields && String(feature.get(fields.reference.name)) === mine && wmoiPixels(feature.get(fields.shape.name));
      if (kept) { out.push({ ...look, kind: kept.kind, image: kept.points }); continue; }
      const g = feature.getGeometry(), type = g && g.getType();
      if (!g) continue;
      if (/Point$/.test(type)) for (const at of type === "Point" ? [g.getCoordinates()] : g.getCoordinates()) out.push({ ...look, kind: "point", at: at.slice(0, 2), picture: picture && picture.width ? picture : null });
      else {
        const lines = type === "LineString" ? [g.getCoordinates()] : type === "Polygon" || type === "MultiLineString" ? g.getCoordinates() : g.getCoordinates().flat();
        out.push({ ...look, kind: /Polygon/.test(type) ? "area" : "line", fill: /Polygon/.test(type) ? look.fill : null, lines });
      }
    }
  }));
  if (wmoi.show.inPicture) for (const other of wmoiTimed()) if (other.id !== cam.id && WMOI.within(ring, other.x, other.y)) out.push({ kind: "camera", at: [other.x, other.y], cam: other });
  return out;
}

/** The layers a feature drawn in a picture may go to: what the reader may add to, but not the cameras themselves. */
const wmoiTargets = () => wmLayers().filter(l => l !== wmoi.layer && wmKind(l) === "feature" && !wmoiIs(l) && (wmRuntime.get(l) || {}).status === "ok" && wmEditable(l, "Create"))
  .map(l => ({ id: l.id, title: l.title, shape: wmoiShapeOf((wmRuntime.get(l) || {}).info || {}) }));

async function wmoiSave(id, { cam, shape, places, pixels }) {
  const layer = wmLayerById(id), run = wmRuntime.get(layer), info = run.info, own = wmoiShapeOf(info), sr = { wkid: 102100, latestWkid: 3857 }, fields = wmoiFields(info);
  const middle = places.reduce((s, p) => [s[0] + p[0] / places.length, s[1] + p[1] / places.length], [0, 0]);
  const geometry = own === "point" ? { x: middle[0], y: middle[1] } : own === "line" ? { paths: [places] } : { rings: [[...places, places[0]]] };
  const attributes = { ...((((info.templates || [])[0] || {}).prototype || {}).attributes || {}) };
  if (fields) {
    const text = JSON.stringify({ type: { point: "point", line: "polyline", area: "polygon" }[shape], points: pixels });
    attributes[fields.shape.name] = fields.shape.type === "esriFieldTypeBlob" ? btoa(text) : text;
    attributes[fields.reference.name] = /String/.test(fields.reference.type) ? String(wmoiReference(cam)) : wmoiReference(cam);
  }
  const said = await wmFetch(`${layer.url}/addFeatures`, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: String(wmParams({ f: "json", features: JSON.stringify([{ geometry: { ...geometry, spatialReference: sr }, attributes }]) })) });
  const one = (said.addResults || [])[0];
  if (!one || !one.success) throw new Error((one && one.error && one.error.description) || wmoiT("the layer did not take it"));
  wmoi.over.add(id);
  if (run.ol && run.ol.getSource && run.ol.getSource()) run.ol.getSource().refresh();
  wmoiPanel();
}

const wmoiHost = {
  t: wmoiT,
  picture: (cam, what, progress) => wmoiSource.picture(wmoiOf(), cam, what, what === "video" ? progress : null),
  small: cam => wmoiSource.picture(wmoiOf(), cam, "image", null, true),
  heights: wmoiHeights,
  depth: cam => wmoiSource.depth(wmoiOf(), cam),
  overlay: wmoiOverlay,
  save: wmoiSave,
  popup(cam, box) {
    const layer = wmoi.layer, info = (wmRuntime.get(layer) || {}).info;
    if (layer.popupEnabled === false) { box.innerHTML = '<p class="hint">Pop-ups are switched off for this layer.</p>'; return; }
    const key = wmRemember(layer, cam.feature);
    box.innerHTML = `<div class="pbody" data-pbody="${wmEscape(key)}">${wmPopupMarkup(layer, cam.attributes, info, cam.feature, key)}</div>`;
    if (typeof wmpaSettle === "function") wmpaSettle(box);
    if (typeof wmpeSettle === "function") wmpeSettle(box);
  },
  opened(cam) {
    wmoiDraw();
    wmoiSight(cam);
  },
  filmed: () => wmoiDraw(),
  moved: () => { if (!wmoi.frame) wmoi.frame = requestAnimationFrame(() => { wmoi.frame = 0; if (wmoi.viewer) { wmoiDraw(); wmoi.viewer.drawWays(); } }); },
  measured(places, shape) { wmoi.measured = { places, shape }; wmoiDraw(); },
  wide(on) { wm$("mapWrap").classList.toggle("widepicture", on); wmResized(); },
  close: () => wmoiClose(),
};

// ----------------------------------------------------------------------------- the tool's panel

async function wmoiOpened() {
  const layers = wmoiLayers(), layer = layers.includes(wmoi.layer) ? wmoi.layer : layers[layers.length - 1];
  if (!layer) return;
  if (wmoi.layer !== layer) wmoi.whole = false;
  wmoi.layer = layer;
  wmoiPanel();
  try { await wmoiRead(layer, wmoi.place); wmoiPanel(); } catch (e) { wmoiSay(wmoiT("The pictures could not be read: {0}", wmoiT(e.message || String(e))), true); }
}

function wmoiPanel() {
  if (wmSide.tool !== "imagery" || !wmoi.layer) return;
  const layers = wmoiLayers(), e = wmEscape, p = wmoiInfo(wmoi.layer), unit = p.timeIntervalUnit || "Days", others = wmLayers().filter(l => wmKind(l) === "feature" && !wmoiIs(l) && (wmRuntime.get(l) || {}).status === "ok");
  const lang = document.documentElement.lang || undefined, dated = q => new Date(q.from).toLocaleString(lang, { timeZone: "UTC", ...(unit === "Years" ? { year: "numeric" } : unit === "Months" ? { year: "numeric", month: "long" } : ["Minutes", "Hours"].includes(unit) ? { dateStyle: "medium", timeStyle: "short" } : { dateStyle: "medium" }) });
  const check = (name, label) => `<label class="check"><input type="checkbox" data-oi-draw="${name}" data-focus="oiDraw:${name}"${wmoi.show[name] ? " checked" : ""}> <span>${label}</span></label>`;
  const kinds = { Horizontal: "Horizontal", Oblique: "Oblique", Nadir: "Straight down", 360: "360 degrees", Inspection: "Inspection", AerialFrameVideo: "Video from the air", Aerial360Video: "360 degree video from the air", TerrestrialFrameVideo: "Video from the ground", Terrestrial360Video: "360 degree video from the ground" };
  wmRedraw(wm$("imageryBody"), `
    ${layers.length > 1 ? `<label class="stacked"><span>Layer</span><select data-oi="layer" data-focus="oiLayer">${layers.map(l => `<option translate="no" value="${e(l.id)}"${l === wmoi.layer ? " selected" : ""}>${e(l.title)}</option>`).join("")}</select></label>` : `<p class="wmoi-name" translate="no">${e(wmoi.layer.title)}</p>`}
    <p class="lkind">${kinds[p.orientedImageryType] ? `<span>${kinds[p.orientedImageryType]}</span> · ` : ""}<span>${e(wmoi.count === undefined ? "" : wmoi.count === 1 ? wmoiT("1 picture") : wmoiT("{0} pictures", Number(wmoi.count).toLocaleString(lang)))}</span></p>
    <fieldset class="wmoi-by"><legend>What a press in the map does</legend>
      <label class="check"><input type="radio" name="oiBy" value="place" data-focus="oiBy:place"${wmoi.by === "place" ? " checked" : ""}> <span>Open the best picture of that place</span></label>
      <label class="check"><input type="radio" name="oiBy" value="camera" data-focus="oiBy:camera"${wmoi.by === "camera" ? " checked" : ""}> <span>Open the picture of the camera I press</span></label></fieldset>
    <p class="hint">${wmoi.by === "place" ? "Press a place in the map, or move the map and press Enter for the place in its middle." : "Press a camera in the map."}</p>
    ${wmoi.periods.length > 1 ? `<label class="stacked"><span>Taken in</span><select data-oi="time" data-focus="oiTime"><option value="">All times</option>${wmoi.periods.slice(0, 400).map(q => `<option value="${q.from}"${String(q.from) === wmoi.period ? " selected" : ""}>${e(`${dated(q)} (${q.count})`)}</option>`).join("")}</select></label>` : ""}
    <h3>In the map</h3>${check("now", "The ground the picture shows")}${check("others", "The ground of the other pictures of the place")}${check("cameras", "The cameras of those pictures")}
    <h3>In the picture</h3>${check("inPicture", "Other cameras")}
    ${others.map(l => `<label class="check"><input type="checkbox" data-oi-over="${e(l.id)}" data-focus="oiOver:${e(l.id)}"${wmoi.over.has(l.id) ? " checked" : ""}> <span translate="no">${e(l.title)}</span></label>`).join("")}`);
}

/** Brings the open picture's camera, and the place it was asked for, into the map's sight. */
function wmoiSight(cam) {
  // A camera or a place out of sight is brought into it; when both are in sight the map stays as the reader has it.
  const size = wmMap.getSize(), here = [cam.x, cam.y], away = c => { const at = size && wmMap.getPixelFromCoordinate(c); return !!at && (at[0] < 20 || at[1] < 20 || at[0] > size[0] - 20 || at[1] > size[1] - 20); };
  const place = wmoi.place, near = place && Math.hypot(place[0] - here[0], place[1] - here[1]) < (wmMap.getView().getResolution() || 0) * (Math.min(...(size || [0, 0])) - 40);
  if (away(here) || (near && away(place))) { wmMovedByHand = false; wmMap.getView().animate({ center: near ? [(place[0] + here[0]) / 2, (place[1] + here[1]) / 2] : here, duration: matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 250 }); }
}

// The map is made smaller by the viewer, and on a phone again by its drawer: what was in sight may not be any more.
wmMap.on("change:size", () => { clearTimeout(wmoi.sized); if (wmoi.viewer) wmoi.sized = setTimeout(() => { if (wmoi.viewer && wmoi.viewer.cam) wmoiSight(wmoi.viewer.cam); }, 150); });

wm$("imageryBody").addEventListener("change", event => {
  const t = event.target, v = wmoi.viewer;
  if (t.dataset.oi === "layer") {
    if (v) wmoiClose(false);
    Object.assign(wmoi, { layer: wmLayerById(t.value), whole: false, place: null, period: "" });
    wmoi.heights.clear();
    wmoiDraw();
    wmoiOpened();
  } else if (t.name === "oiBy") { wmoi.by = t.value; wmoiPanel(); } else if (t.dataset.oi === "time") {
    wmoi.period = t.value;
    wmoiKeep();
    wmoiDraw();
    const n = v && v.place ? v.found.length : wmoiTimed().length;
    wmoiSay(n === 1 ? wmoiT("1 picture") : wmoiT("{0} pictures", n));
  } else if (t.dataset.oiDraw) { wmoi.show[t.dataset.oiDraw] = t.checked; if (v && t.dataset.oiDraw === "inPicture") v.lay(); wmoiDraw(); } else if (t.dataset.oiOver) {
    if (t.checked) wmoi.over.add(t.dataset.oiOver); else wmoi.over.delete(t.dataset.oiOver);
    if (v) v.lay();
  }
});

wmoiSeen();
