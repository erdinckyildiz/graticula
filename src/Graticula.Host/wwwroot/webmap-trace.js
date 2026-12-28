/*
  Map Viewer's Trace tool — ADR-370 §5.4. Offered when a layer of the map belongs to a service with a utility or trace
  network: the reader puts starting points and barriers on the map, chooses what to find, and the features the trace reached
  are drawn and counted. Whoever may edit the service also makes a device a subnetwork controller here and keeps a trace
  under a name.

  trace-core.js reads the network and writes the request; this file draws the panel and listens. Nothing of it is saved in
  the map, as ArcGIS Map Viewer keeps no trace either; a named trace is kept with the network.

  Every name here starts with `wmtr`: Studio's classic scripts share one namespace.
*/
"use strict";

const WMTR = window.GraticulaTrace;
const wmtrT = (key, ...values) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(key, ...values)
  : String(key).replace(/\{(\d+)\}/g, (_, i) => String(values[Number(i)] ?? "")));

const WMTR_TYPES = {
  connected: ["Connected", "Every feature joined to the starting points."],
  subnetwork: ["Subnetwork", "Every feature of the subnetwork the starting point is in."],
  subnetworkController: ["Subnetwork controllers", "The controllers that feed or drain the starting point."],
  upstream: ["Upstream", "What the flow passes before it reaches the starting point."],
  downstream: ["Downstream", "What the flow passes after the starting point."],
  loops: ["Loops", "The places where there is more than one way round."],
  shortestPath: ["Shortest path", "The way between two starting points that costs least."],
  isolation: ["Isolation", "The devices to close so that nothing reaches the starting point."],
};
const WMTR_OPERATORS = { equal: "is equal to", notEqual: "is not", greaterThan: "is greater than", greaterThanEqual: "is at least", lessThan: "is less than", lessThanEqual: "is at most" };
const WMTR_FUNCTIONS = { add: "Sum", average: "Average", count: "Count", min: "Minimum", max: "Maximum" };

/** What the tool holds: the networks the map's layers belong to, the one chosen, the places on the map and the last result. */
const wmtr = {
  seen: new Map(), nets: [], net: null, saved: [], edit: false, manage: false, places: [], picking: null, busy: false, turn: 0, result: null, controlling: null, saving: false, more: false,
  choice: { type: "connected", tier: "", containers: false, content: false, structures: false, barriers: true, consistent: true, pastStart: false, isolated: false, category: "", cost: "", conditions: [], functions: [] },
};

const wmtrStyle = (fill, shape) => new ol.style.Style({ image: shape === "x"
  ? new ol.style.RegularShape({ points: 4, radius: 10, radius2: 0, angle: Math.PI / 4, stroke: new ol.style.Stroke({ color: fill, width: 4 }) })
  : new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: fill }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2.5 }) }) });
/** The places are over the result: a start is where the reader looks for the beginning of what was found. */
const wmtrPlaces = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 960, style: f => wmtrStyle(f.get("kind") === "barrier" ? "#b3261e" : "#1b7f3b", f.get("kind") === "barrier" ? "x" : "o") });
/** What was found, in two sizes: from far away thousands of points at their near size would cover the lines between them. */
const wmtrMarks = (line, point) => [
  new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#ffffff", width: line + 4 }) }),
  new ol.style.Style({ fill: new ol.style.Fill({ color: "rgba(214, 51, 132, 0.2)" }), stroke: new ol.style.Stroke({ color: "#d63384", width: line }),
    image: new ol.style.Circle({ radius: point, fill: new ol.style.Fill({ color: "#d63384" }), stroke: point > 3 ? new ol.style.Stroke({ color: "#ffffff", width: 1.5 }) : undefined }) }),
];
const wmtrNear = wmtrMarks(5, 6), wmtrFar = wmtrMarks(3, 2.5);
/** Few places are the whole answer, so they are drawn large from anywhere. */
const WMTR_MANY = 200;
const wmtrFound = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 950, style: (f, resolution) => (resolution > 2.5 && wmtr.crowded ? wmtrFar : wmtrNear) });
wmMap.addLayer(wmtrFound);
wmMap.addLayer(wmtrPlaces);

const wmtrNumber = v => Number(v).toLocaleString(document.documentElement.lang || undefined, { maximumFractionDigits: 2 });
const wmtrPost = (url, form) => wmFetch(url, { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: String(wmParams({ ...form, f: "json" })) });
const wmtrRoot = layer => { const m = /^(.*\/FeatureServer)\/\d+\/?$/i.exec(String(layer.url || "").split("?")[0]); return m ? m[1] : null; };

// ------------------------------------------------------------------------------------------------- which networks there are

/** After a layer is read or removed: asks its service once whether it has a network, and shows the tool when one has. */
async function wmtrSeen() {
  const roots = [...new Set(wmLayers().filter(l => wmKind(l) === "feature" && (wmRuntime.get(l) || {}).status === "ok").map(wmtrRoot).filter(Boolean))];
  await Promise.all(roots.filter(r => !wmtr.seen.has(r)).map(async root => {
    wmtr.seen.set(root, null);
    try {
      const doc = await wmFetch(`${root}?f=json`), of = doc.controllerDatasetLayers || {};
      const id = of.utilityNetworkLayerId ?? of.traceNetworkLayerId;
      if (id === undefined || id === null) return;
      wmtr.seen.set(root, { root, id, trace: of.utilityNetworkLayerId === undefined, doc, server: root.replace(/FeatureServer$/i, of.utilityNetworkLayerId === undefined ? "TraceNetworkServer" : "UtilityNetworkServer") });
    } catch { wmtr.seen.delete(root); }
  }));
  wmtr.nets = [...new Set(wmLayers().map(wmtrRoot).filter(Boolean))].map(r => wmtr.seen.get(r)).filter(Boolean);
  const gone = wmtr.net && !wmtr.nets.includes(wmtr.net);
  wm$("tool-trace").hidden = wmtr.nets.length === 0;
  if (gone) { wmtr.net = null; wmtrForget(); }
  if (wmSide.tool === "trace") { if (wmtr.nets.length) wmtrDraw(); else wmCloseTool(); }
}

/** Reads a network's description, once, and its named traces, each time. */
async function wmtrUse(net) {
  if (wmtr.net !== net) { wmtrForget(); wmtr.choice.tier = wmtr.choice.category = wmtr.choice.cost = ""; wmtr.choice.conditions = []; wmtr.choice.functions = []; }
  wmtr.net = net;
  wmtr.failed = null;
  const turn = ++wmtr.turn;
  wmtrDraw();
  try {
    const [elements, saved, server] = await Promise.all([
      net.read ? null : wmtrPost(`${net.root}/queryDataElements`, { layers: `[${net.id}]` }),
      wmtrPost(`${net.server}/traceConfigurations/query`, {}).catch(() => ({ traceConfigurations: [] })),
      wmFetch(`${net.server}?f=json`).catch(() => ({})),
    ]);
    if (turn !== wmtr.turn) return;
    if (elements) net.read = WMTR.read(elements.layerDataElements[0].dataElement, net.trace);
    wmtr.saved = (saved.traceConfigurations || []).sort((a, b) => a.name.localeCompare(b.name));
    wmtr.edit = server.userMayEdit === true;
    wmtr.manage = server.userMayManage === true;
    if (!net.read.types.includes(wmtr.choice.type)) wmtr.choice.type = "connected";
  } catch (e) {
    if (turn === wmtr.turn) wmtr.failed = e.message || String(e);
  }
  if (turn === wmtr.turn) wmtrDraw();
}

/** The tool was opened, or left. */
function wmtrOpened() { if (!wmtr.net || !wmtr.net.read) wmtrUse(wmtr.net || wmtr.nets[0]); else wmtrDraw(); }
function wmtrLeft() { if (wmtr.picking) { wmtr.picking = null; wmtrDraw(); } }

/** Ends the choosing of places; false when none are being chosen, so that Escape is somebody else's. */
function wmtrStop() {
  const kind = wmtr.picking;
  if (!kind) return false;
  wmtr.picking = null;
  wmtrDraw();
  wmtrSay(wmtrT("Adding stopped."));
  wmtrFocus(`wmtr-pick-${kind}`);
  return true;
}
const wmtrFocus = key => wm$("traceBody").querySelector(`[data-focus="${key}"]`)?.focus();

/** The middle of what is seen of the map, in pixels of it: on a phone the panel covers the lower part. */
function wmtrMiddle() {
  const map = wm$("map").getBoundingClientRect(), side = wm$("side").getBoundingClientRect();
  return [map.width / 2, (WM_PHONE.matches && side.height ? Math.max(40, Math.min(side.top, map.bottom) - map.top) : map.height) / 2];
}
/** Where Enter on the map takes a feature from while places are chosen; null when none are. */
const wmtrCentre = () => (wmtr.picking && wmSide.tool === "trace" ? wmMap.getCoordinateFromPixel(wmtrMiddle()) : null);

/** Shows that place, or takes the mark away. */
function wmtrCross() {
  let mark = document.getElementById("wmtrCross");
  if (!wmtr.picking) { mark?.remove(); return; }
  if (!mark) {
    mark = document.createElement("div");
    mark.id = "wmtrCross";
    mark.className = "wmtr-cross";
    mark.setAttribute("aria-hidden", "true");
    wm$("map").append(mark);
  }
  const [x, y] = wmtrMiddle();
  mark.style.left = `${x}px`;
  mark.style.top = `${y}px`;
}
window.addEventListener("resize", () => requestAnimationFrame(wmtrCross));

/** The network's page in Studio, where it is validated and its subnetworks are updated; null for another server's network. */
function wmtrPage() {
  const here = `${location.origin}/rest/services/`;
  return wmtr.net && wmtr.net.root.startsWith(here) ? `/studio/service/${wmtr.net.root.slice(here.length).replace(/\/FeatureServer$/i, "")}?tab=settings&section=feature&network=open` : null;
}

function wmtrForget() {
  wmtr.places = [];
  wmtr.result = null;
  wmtr.picking = null;
  wmtr.controlling = null;
  wmtrPlaces.getSource().clear();
  wmtrFound.getSource().clear();
}

// ------------------------------------------------------------------------------------------------------- the panel

function wmtrLayerName(id) {
  const layer = wmLayers().find(l => wmtrRoot(l) === wmtr.net.root && Number(String(l.url).split("/").pop()) === id);
  const doc = [...(wmtr.net.doc.layers || []), ...(wmtr.net.doc.tables || [])].find(l => l.id === id);
  return (layer && layer.title) || (doc && doc.name) || String(id);
}

function wmtrDraw() {
  const body = wm$("traceBody");
  wmtrDue = false;
  requestAnimationFrame(wmtrCross);
  if (!wmtr.net) { body.innerHTML = ""; return; }
  const net = wmtr.net.read, c = wmtr.choice, e = wmEscape;
  const options = (all, value) => all.map(([v, words, own]) => `<option value="${e(v)}"${String(v) === String(value ?? "") ? " selected" : ""}${own ? ' translate="no"' : ""}>${e(words)}</option>`).join("");
  const select = (set, label, all, value, extra = "") => `<div class="stacked"><label for="wmtr-${set}">${label}</label><select id="wmtr-${set}" data-wmtr-set="${set}" data-focus="wmtr-${set}"${extra}>${options(all, value)}</select></div>`;
  const check = (set, label, on) => `<label class="check"><input type="checkbox" id="wmtr-${set}" data-wmtr-set="${set}" data-focus="wmtr-${set}"${on ? " checked" : ""}> <span>${label}</span></label>`;
  const which = wmtr.nets.length > 1 ? select("net", "Network", wmtr.nets.map((n, i) => [i, n.read ? n.read.name : n.root.split("/").slice(-2)[0], true]), wmtr.nets.indexOf(wmtr.net)) : "";

  if (wmtr.failed || !net) {
    wmRedraw(body, `${which}<p class="${wmtr.failed ? "said bad" : "hint"}">${wmtr.failed ? e(wmtr.failed) : "Reading the network…"}</p>${wmtr.failed ? '<button type="button" data-wmtr="again">Try again</button>' : ""}`);
    return;
  }

  const named = wmtr.saved.find(s => c.type === `saved:${s.globalId}`);
  const kinds = `<div class="stacked"><label for="wmtr-type">What to find</label><select id="wmtr-type" data-wmtr-set="type" data-focus="wmtr-type" aria-describedby="wmtrAbout">
      ${wmtr.saved.length ? `<optgroup label="Saved traces">${options(wmtr.saved.map(s => [`saved:${s.globalId}`, s.name, true]), c.type)}</optgroup><optgroup label="Traces">` : ""}
      ${options(net.types.map(t => [t, WMTR_TYPES[t][0]]), c.type)}${wmtr.saved.length ? "</optgroup>" : ""}</select>
    <p class="hint" id="wmtrAbout"${named && named.description ? ' translate="no"' : ""}>${e(named ? named.description || WMTR_TYPES[named.traceType]?.[1] || "" : WMTR_TYPES[c.type][1])}</p></div>`;
  const tier = !named && WMTR.tiered(net, c.type) ? select("tier", "Tier", net.tiers.map(t => [t.name, t.name, true]), c.tier || net.tiers[0].name) : "";
  const own = named ? "" : c.type === "shortestPath" ? select("cost", "Shortest by", net.attributes.map(a => [a, a, true]), c.cost || "Shape length")
    : c.type === "isolation" ? select("category", "Devices that may be closed", [...(net.categories.includes(c.category) ? [] : [["", "Choose a category"]]), ...net.categories.map(a => [a, a, true])], c.category)
      + check("isolated", "Also mark what is cut off", c.isolated) : "";

  const rows = kind => wmtr.places.map((p, i) => ({ p, i })).filter(x => x.p.kind === kind).map(({ p, i }) => {
    const several = !p.edge && p.terminals.length > 1;
    const feeds = p.controls && wmtr.edit;
    return `<li><div class="wmtr-place"><span class="wmtr-name"><b translate="no">${e(p.name)}</b> <span class="lkind">${p.named ? `<bdi translate="no">${e(wmtrLayerName(p.layer))}</bdi> ` : ""}<span>Object ID ${e(p.oid)}</span></span></span>
      <button type="button" class="tiny" data-wmtr="drop" data-at="${i}" data-focus="wmtr-drop-${i}" data-focus-fallback="wmtr-pick-${kind}">Remove<span class="sr"> ${e(p.name)}</span></button></div>
      ${several ? `<div class="stacked"><label for="wmtr-term-${i}">Terminal</label><select id="wmtr-term-${i}" data-wmtr-term="${i}" data-focus="wmtr-term-${i}">${options(p.terminals.map(t => [t.id, t.name, true]), p.terminal)}</select></div>` : ""}
      ${feeds ? wmtrController(p, i) : ""}</li>`;
  }).join("");
  const places = (kind, title, add, none) => `<section class="wmtr-group"><h3>${title}</h3>${rows(kind) ? `<ul class="wmtr-places">${rows(kind)}</ul>` : `<p class="hint">${none}</p>`}
    <button type="button" data-wmtr="pick" data-kind="${kind}" data-focus="wmtr-pick-${kind}" aria-pressed="${wmtr.picking === kind}">${wmtr.picking === kind ? "Stop adding" : add}</button></section>`;

  const line = (set, i, inner, what) => `<div class="wmtr-line" role="group" aria-label="${what} ${i + 1}">${inner}<button type="button" class="tiny" data-wmtr="${set}-drop" data-at="${i}" data-focus="wmtr-${set}-drop-${i}" data-focus-fallback="wmtr-${set}-add">Remove</button></div>`;
  const conditions = c.conditions.map((x, i) => line("condition", i, `<select aria-label="Attribute" data-wmtr-list="conditions" data-at="${i}" data-part="name" data-focus="wmtr-cn-${i}">${options([["", "Choose an attribute"], ...net.attributes.map(a => [a, a, true])], x.name)}</select>
      <select aria-label="Comparison" data-wmtr-list="conditions" data-at="${i}" data-part="operator" data-focus="wmtr-co-${i}">${options(WMTR.OPERATORS.map(o => [o, WMTR_OPERATORS[o]]), x.operator)}</select>
      ${wmtrValue(x, i, options)}`, "Condition")).join("");
  const functions = c.functions.map((x, i) => line("function", i, `<select aria-label="Function" data-wmtr-list="functions" data-at="${i}" data-part="type" data-focus="wmtr-ft-${i}">${options(WMTR.FUNCTIONS.map(o => [o, WMTR_FUNCTIONS[o]]), x.type)}</select>
      <select aria-label="Attribute" data-wmtr-list="functions" data-at="${i}" data-part="name" data-focus="wmtr-fn-${i}">${options([["", "Choose an attribute"], ...net.attributes.map(a => [a, a, true])], x.name)}</select>`, "Total")).join("");
  const more = named ? "" : `<details class="wmtr-more" id="wmtrMore"${wmtr.more ? " open" : ""}><summary>Options</summary>
    <h4>Also in the result</h4>${net.trace ? "" : `${check("containers", "What contains the features found", c.containers)}${check("content", "What the features found contain", c.content)}${check("structures", "What the features found are attached to", c.structures)}`}
    ${check("barriers", "The barriers the trace met", c.barriers)}
    <h4>Stop the trace where</h4>${conditions}<button type="button" class="tiny" data-wmtr="condition-add" data-focus="wmtr-condition-add">Add a condition</button>
    ${check("pastStart", "Go on past a barrier at a starting point", c.pastStart)}
    <h4>Work out over the result</h4>${functions}<button type="button" class="tiny" data-wmtr="function-add" data-focus="wmtr-function-add">Add a total</button>
    <h4>Edits that are not validated</h4>${check("consistent", "Stop at them (validate consistency)", c.consistent)}
    ${wmtr.edit ? wmtrSaveForm() : ""}</details>`;
  const mine = named && wmtr.edit && (wmtr.manage || named.creator === wmMe.name) ? `<button type="button" class="tiny danger" data-wmtr="forget" data-focus="wmtr-forget" data-focus-fallback="wmtr-type">Delete this saved trace</button>` : "";

  wmRedraw(body, `${which}${kinds}${mine}${tier}${own}
    ${places("startingPoint", "Starting points", "Add starting points", c.type === "shortestPath" ? "None yet. The path needs two." : "None yet.")}
    ${places("barrier", "Barriers", "Add barriers", "None. A trace stops at a barrier.")}
    ${more}`);
  wm$("traceRun").setAttribute("aria-disabled", String(wmtr.busy));
  wm$("traceStop").hidden = !wmtr.picking;
  wm$("traceClear").hidden = !wmtr.places.length && !wmtr.result;
  wmtrDrawResult();
}

/** What a condition compares with: chosen by name where the attribute's values have names, and typed otherwise. */
function wmtrValue(x, i, options) {
  const names = x.name ? WMTR.valueNames(wmtr.net.read, x.name, layer => ((wmRuntime.get(wmLayers().find(l => wmtrRoot(l) === wmtr.net.root && Number(String(l.url).split("/").pop()) === layer)) || {}).info || {}).fields) : new Map();
  const data = `aria-label="Value" data-wmtr-list="conditions" data-at="${i}" data-part="value" data-focus="wmtr-cv-${i}"`, said = String(x.value ?? "");
  return names.size ? `<select ${data}>${options([["", "Choose a value"], ...[...names].map(([v, n]) => [v, n, true]), ...(said && !names.has(Number(said)) ? [[said, said, true]] : [])], said)}</select>`
    : `<input ${data} type="number" step="any" value="${wmEscape(said)}">`;
}

/** Under a device that may feed a tier: whether it is a controller, and the form or button that changes that. */
function wmtrController(p, i) {
  const e = wmEscape;
  if (p.controller === undefined) return "";
  if (p.controller) return `<p class="hint wmtr-is">${wmtrT("Controller of subnetwork {0}.", `<bdi translate="no">${e(p.controller.subnetwork)}</bdi>`)}</p>
    <button type="button" class="tiny" data-wmtr="uncontrol" data-at="${i}" data-focus="wmtr-control-${i}">Stop using it as a controller</button>`;
  if (wmtr.controlling !== p) return `<button type="button" class="tiny" data-wmtr="control" data-at="${i}" data-focus="wmtr-control-${i}">Make it a subnetwork controller</button>`;
  const tiers = wmtr.net.read.tiers.filter(t => t.controllers.size === 0 || t.controllers.has(`${p.group}/${p.type}`));
  return `<div class="wmtr-form" role="group" aria-label="Subnetwork controller">
    <div class="stacked"><label for="wmtr-ctier">Tier</label><select id="wmtr-ctier" data-focus="wmtr-ctier">${tiers.map(t => `<option translate="no">${e(t.name)}</option>`).join("")}</select></div>
    <div class="stacked"><label for="wmtr-cname">Name of the subnetwork</label><input type="text" id="wmtr-cname" data-focus="wmtr-cname" maxlength="64" autocomplete="off"></div>
    <div class="row"><button type="button" class="tiny primary" data-wmtr="control-save" data-at="${i}" data-focus="wmtr-control-save">Make controller</button>
    <button type="button" class="tiny" data-wmtr="control-cancel" data-at="${i}">Cancel</button></div></div>`;
}

const wmtrSaveForm = () => `<h4>Keep this trace</h4>${wmtr.saving ? `<div class="wmtr-form"><div class="stacked"><label for="wmtr-sname">Name</label><input type="text" id="wmtr-sname" data-focus="wmtr-sname" maxlength="128" autocomplete="off"></div>
  <div class="stacked"><label for="wmtr-sabout">Description</label><input type="text" id="wmtr-sabout" data-focus="wmtr-sabout" maxlength="2000" autocomplete="off"></div>
  <div class="row"><button type="button" class="tiny primary" data-wmtr="save" data-focus="wmtr-save-do">Save trace</button><button type="button" class="tiny" data-wmtr="save-cancel">Cancel</button></div></div>`
  : '<button type="button" class="tiny" data-wmtr="save-open" data-focus="wmtr-save-open">Save as a named trace</button>'}`;

function wmtrDrawResult() {
  const box = wm$("traceResult"), r = wmtr.result, e = wmEscape;
  box.hidden = !r;
  if (!r) { box.innerHTML = ""; return; }
  const words = f => wmtrT("{0} of {1}", wmtrT(WMTR_FUNCTIONS[f.functionType] || f.functionType), f.networkAttributeName);
  wmRedraw(box, `<h3 id="traceResultTitle" tabindex="-1">Result</h3>
    ${r.controllers.length ? `<h4>Subnetwork controllers</h4><ul class="wmtr-kinds">${r.controllers.map(k => `<li><span><bdi translate="no">${e(k.row ? k.row.subnetworkcontrollername : k.assetTypeName || k.assetGroupName || "")}</bdi>${k.row ? ` <span class="lkind" translate="no">${e(k.row.tiername)}</span>` : ""}</span> <span class="lkind"><bdi translate="no">${e(k.row ? k.assetTypeName || "" : "")}</bdi> <span>Object ID ${e(k.objectId)}</span></span></li>`).join("")}</ul>` : ""}
    ${r.functions.length ? `<dl class="wmtr-facts">${r.functions.map(f => `<dt translate="no">${e(words(f))}</dt><dd>${f.result === null ? "—" : e(wmtrNumber(f.result))}</dd>`).join("")}</dl>` : ""}
    ${r.sources.map(s => s.kinds.length === 1 && !s.kinds[0][0] ? `<p class="wmtr-single"><span translate="no">${e(wmtrLayerName(s.layer))}</span> <b>${e(wmtrNumber(s.count))}</b></p>` : `<details class="wmtr-source"><summary><span translate="no">${e(wmtrLayerName(s.layer))}</span> <b>${e(wmtrNumber(s.count))}</b></summary>
      <ul class="wmtr-kinds">${s.kinds.map(([name, n]) => `<li><span${name ? ' translate="no"' : ""}>${e(name || "No type")}</span> <b>${e(wmtrNumber(n))}</b></li>`).join("")}</ul></details>`).join("")}
    <div class="row">${r.drawn ? '<button type="button" class="tiny" data-wmtr="zoom" data-focus="wmtr-zoom">Zoom to the result</button>' : ""}
      ${r.total ? '<button type="button" class="tiny" data-wmtr="csv" data-focus="wmtr-csv">Save as CSV</button>' : ""}</div>
    ${r.warnings.map(w => `<p class="hint">${e(w)}</p>`).join("")}`);
}

/** Says a line; `page` offers the network's page under it, for what is done there. An older line that waits is not said. */
let wmtrSaying = 0;
function wmtrSay(text, bad = false, page = false) {
  clearTimeout(wmtrSaying);
  wmSayIn("traceStatus", "", bad);
  if (text) wmtrSaying = setTimeout(() => wmSayIn("traceStatus", text, bad), 30);
  const link = wm$("traceNet"), at = page ? wmtrPage() : null;
  link.hidden = !at;
  if (at) link.href = at;
}

/** A redraw that waits for the press that is under way: it would take the pressed button away before its click. */
let wmtrPressed = false, wmtrDue = false;
function wmtrSoon() { wmtrDue = true; if (!wmtrPressed) setTimeout(wmtrFlush, 0); }
function wmtrFlush() {
  if (!wmtrDue || wmtrPressed) return;
  // The press may have opened or closed Options, which is heard of only after this.
  wmtr.more = document.getElementById("wmtrMore")?.open ?? wmtr.more;
  wmtrDraw();
}

// ------------------------------------------------------------------------------------------------- places on the map

/** A click, or Enter at the map's centre, while places are being added; true when the click was the tool's. */
function wmtrPick(coordinate) {
  if (!wmtr.picking || wmSide.tool !== "trace") return false;
  wmtrPlace(coordinate);
  return true;
}

async function wmtrPlace(coordinate) {
  const kind = wmtr.picking, net = wmtr.net, reach = wmMap.getView().getResolution() * 10, [x, y] = coordinate;
  const box = { xmin: x - reach, ymin: y - reach, xmax: x + reach, ymax: y + reach, spatialReference: { wkid: 102100 } };
  // Only what the reader sees is asked: a hidden layer's feature under the click would be a place nobody chose.
  const asked = wmLayers().filter(l => wmtrRoot(l) === net.root && l.visibility !== false && (wmRuntime.get(l) || {}).status === "ok")
    .map(l => ({ layer: l, info: wmRuntime.get(l).info, source: [...net.read.sources.values()].find(s => s.starts && s.layer === Number(String(l.url).split("/").pop())) })).filter(a => a.source);
  if (!asked.length) { wmtrSay(wmtrT("No layer of the network is switched on. Switch one on in Layers to choose a feature."), true); return; }
  wmtrSay(wmtrT("Looking for a feature…"));
  let failed = null;
  const found = (await Promise.all(asked.map(async ({ layer, info, source }) => {
    try {
      const got = await wmtrPost(`${layer.url}/query`, { where: wmWhere(layer), geometry: JSON.stringify(box), geometryType: "esriGeometryEnvelope", inSR: 102100, outSR: 102100, outFields: "*", returnGeometry: true, resultRecordCount: 50 });
      return (got.features || []).filter(f => f.geometry).map(f => {
        const at = source.edge ? WMTR.along(f.geometry.paths, x, y) : { x: f.geometry.x, y: f.geometry.y, away: Math.hypot(f.geometry.x - x, f.geometry.y - y) };
        return at && { at, source, info, attributes: f.attributes };
      }).filter(Boolean);
    } catch (e) { failed = e; return []; }
  }))).flat();
  if (kind !== wmtr.picking || net !== wmtr.net) return;
  // A device or junction in reach is meant before the line that ends at it; of two of a kind the nearer one.
  found.sort((a, b) => (a.source.edge === b.source.edge ? a.at.away - b.at.away : a.source.edge ? 1 : -1));
  const one = found[0];
  if (!one) { wmtrSay(failed ? failed.message || String(failed) : wmtrT("No feature of the network is there. Click closer to one."), true); return; }
  const value = name => { const k = Object.keys(one.attributes).find(a => a.toLowerCase() === String(name || "").toLowerCase()); return k ? one.attributes[k] : null; };
  const groupField = one.info.subtypeField || one.info.typeIdField || "assetgroup";
  const [group, type] = [value(groupField) ?? value("assetgroup") ?? 0, value(one.source.typeField) ?? 0];
  const said = WMTR.typeOf(net.read, one.source.id, group, type);
  const globalId = value(one.info.globalIdField || "globalid");
  const oid = value(one.info.objectIdField || "objectid");
  if (!globalId) { wmtrSay(wmtrT("The layer {0} has no GlobalIDs, so a trace cannot name its features.", one.info.name), true); return; }
  if (wmtr.places.some(p => p.kind === kind && p.globalId === globalId && !p.edge)) { wmtrSay(wmtrT("That feature is already in the list.")); return; }
  const own = WMTR.kindName(said), named = !!own && own !== "Unknown", name = named ? own : wmtrLayerName(one.source.layer);
  const place = { kind, globalId, source: one.source.id, layer: one.source.layer, group: Number(group) || 0, type: Number(type) || 0, oid, edge: one.source.edge, along: one.at.along, terminals: said.terminals,
    terminal: said.terminals.length > 1 ? said.terminals[0].id : 0, name, named, x: one.at.x, y: one.at.y,
    // A barrier or a line controls nothing, and neither does a kind of device no tier lets.
    controls: kind === "startingPoint" && !one.source.edge && /Device|JunctionObject/.test(one.source.usage) && net.read.tiers.some(t => t.controllers.size === 0 || t.controllers.has(`${group}/${type}`)) };
  wmtr.places.push(place);
  const mark = new ol.Feature(new ol.geom.Point([place.x, place.y]));
  mark.set("kind", kind);
  place.mark = mark;
  wmtrPlaces.getSource().addFeature(mark);
  wmtrStale();
  wmtrDraw();
  wmtrSay(kind === "barrier" ? wmtrT("Barrier added: {0}. Choose another, or stop adding.", name) : wmtrT("Starting point added: {0}. Choose another, or stop adding.", name));
  if (place.controls && wmtr.edit) { await wmtrReadController(place); wmtrDraw(); }
}

/** The rows of the network's subnetworks table for some devices, their fields in lower case. */
async function wmtrControllerRows(ids) {
  const net = wmtr.net;
  net.table ??= ((await wmFetch(`${net.root}/${net.id}?f=json`)).systemLayers || {}).subnetworksTableId;
  const got = await wmtrPost(`${net.root}/${net.table}/query`, { where: `featureglobalid IN (${ids.map(i => `'${i}'`).join(",")})`, outFields: "*", returnGeometry: false });
  return (got.features || []).map(f => Object.fromEntries(Object.entries(f.attributes).map(([k, v]) => [k.toLowerCase(), v]))).filter(r => !r.isdeleted);
}

/** Whether a device is a controller, from the network's subnetworks table. */
async function wmtrReadController(place) {
  try {
    const row = (await wmtrControllerRows([place.globalId]))[0];
    place.controller = row ? { subnetwork: row.subnetworkname, name: row.subnetworkcontrollername, terminal: row.featureterminalid } : null;
    if (row && row.featureterminalid && place.terminals.some(t => t.id === row.featureterminalid)) place.terminal = row.featureterminalid;
  } catch { place.controller = undefined; }
}

/** The places or the options changed, so the drawn result is no longer theirs. */
function wmtrStale() {
  if (!wmtr.result) return;
  wmtr.result = null;
  wmtrFound.getSource().clear();
  wmtrSay(wmtrT("The choices changed. Run the trace again."));
}

// ------------------------------------------------------------------------------------------------------------- the trace

function wmtrLacksCategory() {
  wmtrSay(wmtrT("Choose which devices may be closed."), true);
  const field = wm$("wmtr-category");
  field?.setAttribute("aria-invalid", "true");
  field?.setAttribute("aria-describedby", "traceStatus");
  field?.focus();
}

/** Says and shows what is not finished among the conditions and totals; true when something is. A trace without it would answer another question. */
function wmtrUnfinished() {
  const open = WMTR.unfinished(wmtr.choice);
  if (!open) return false;
  if (!wmtr.more) { wmtr.more = true; wmtrDraw(); }
  wmtrSay(wmtrT(open.say, open.n), true);
  const field = wm$("traceBody").querySelector(`[data-focus="${open.focus}"]`);
  field?.setAttribute("aria-invalid", "true");
  field?.setAttribute("aria-describedby", "traceStatus");
  field?.focus();
  return true;
}

/** Whether a name is typed; where it is not, says so at the field. */
function wmtrNamed(id, say) {
  const field = wm$(id);
  if (field.value.trim()) return true;
  wmtrSay(wmtrT(say), true);
  field.setAttribute("aria-invalid", "true");
  field.setAttribute("aria-describedby", "traceStatus");
  field.focus();
  return false;
}

async function wmtrRun() {
  if (wmtr.busy || !wmtr.net || !wmtr.net.read) return;
  const net = wmtr.net, c = wmtr.choice, named = wmtr.saved.find(s => c.type === `saved:${s.globalId}`);
  const lacks = named ? (named.minNumStartingPoints === "none" ? null : WMTR.missing({ type: named.traceType }, wmtr.places)) : WMTR.missing(c, wmtr.places);
  if (lacks) { wmtrSay(wmtrT(lacks), true); wmtrFocus("wmtr-pick-startingPoint"); return; }
  if (!named && c.type === "isolation" && !c.category) { wmtrLacksCategory(); return; }
  if (!named && wmtrUnfinished()) return;
  wmtr.busy = true;
  wmtr.picking = null;
  wmtrStale();
  wmtrDraw();
  wmtrSay(wmtrT("Tracing…"));
  const kind = named ? named.traceType : c.type;
  const form = { traceLocations: JSON.stringify(WMTR.locations(wmtr.places)), outSR: 102100,
    resultTypes: JSON.stringify([{ type: "elements" }, { type: "aggregatedGeometry" }, ...(!net.trace && kind !== "connected" && kind !== "loops" && kind !== "shortestPath" ? [{ type: "controllers" }] : [])]),
    ...(named ? { traceConfigurationGlobalId: named.globalId, traceType: named.traceType } : { traceType: c.type, traceConfiguration: JSON.stringify(WMTR.configuration(net.read, c)) }) };
  try {
    const got = (await wmtrPost(`${net.server}/trace`, form)).traceResults || {};
    if (net !== wmtr.net) return;
    const said = WMTR.counted(net.read, got.elements);
    const feeds = got.controllers || [], rows = feeds.length ? await wmtrControllerRows(feeds.slice(0, 200).map(k => k.globalId)).catch(() => []) : [];
    if (net !== wmtr.net) return;
    for (const k of feeds) k.row = rows.find(r => String(r.featureglobalid).toLowerCase() === String(k.globalId).toLowerCase());
    const shapes = got.aggregatedGeometry || {}, features = [];
    if (shapes.line && (shapes.line.paths || []).length) features.push(new ol.Feature(WM_ESRI.readGeometry({ paths: shapes.line.paths.map(p => p.map(v => [v[0], v[1]])) })));
    if (shapes.polygon && (shapes.polygon.rings || []).length) features.push(new ol.Feature(WM_ESRI.readGeometry({ rings: shapes.polygon.rings.map(p => p.map(v => [v[0], v[1]])) })));
    if (shapes.point && (shapes.point.points || []).length) features.push(new ol.Feature(new ol.geom.MultiPoint(shapes.point.points.map(v => [v[0], v[1]]))));
    wmtr.crowded = said.total > WMTR_MANY;
    wmtrFound.getSource().addFeatures(features);
    wmtr.result = { total: said.total, sources: said.sources.map(s => ({ ...s, layer: net.read.sources.get(s.source).layer })), elements: got.elements || [], drawn: features.length > 0,
      controllers: feeds, functions: got.globalFunctionResults || [], warnings: got.warnings || [] };
    wmtrSay(said.total === 0 ? wmtrT("The trace found nothing.") : said.total === 1 ? wmtrT("One feature found.") : wmtrT("{0} features found.", wmtrNumber(said.total)));
  } catch (e) {
    if (net !== wmtr.net) return;
    const met = ((((e.body || {}).traceResults || {}).failureNetworkFeatures) || []).length;
    wmtrSay(met ? wmtr.edit ? wmtrT("The trace met edits that are not validated, or errors, so the result might be wrong. Validate the network, or untick “Stop at them” in Options.") : wmtrT("The trace met edits that are not validated, or errors, so the result might be wrong. To trace all the same, untick “Stop at them” in Options.") : e.message || String(e), true, !!met);
  } finally {
    wmtr.busy = false;
    if (net === wmtr.net) wmtrDraw();
  }
  if (wmtr.result) wm$("traceResult").scrollIntoView({ block: "nearest" });
}

function wmtrCsv() {
  const net = wmtr.net.read, cell = v => { const s = typeof v === "string" && /^[=+\-@\t\r]/.test(v) ? `'${v}` : String(v ?? ""); return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
  const seen = new Set(), rows = [];
  for (const el of wmtr.result.elements) {
    const id = `${el.networkSourceId}/${el.globalId}`;
    if (seen.has(id) || !net.sources.has(el.networkSourceId)) continue;
    seen.add(id);
    const of = WMTR.typeOf(net, el.networkSourceId, el.assetGroupCode, el.assetTypeCode);
    rows.push([wmtrLayerName(net.sources.get(el.networkSourceId).layer), el.objectId, el.globalId, of.group, of.type]);
  }
  const head = ["Layer", "Object ID", "Global ID", "Asset group", "Asset type"].map(h => wmtrT(h));
  const url = URL.createObjectURL(new Blob([`\ufeff${[head, ...rows].map(r => r.map(cell).join(",")).join("\r\n")}\r\n`], { type: "text/csv" }));
  const a = document.createElement("a");
  a.href = url;
  a.download = `${(net.name || "network").replace(/[\\/:*?"<>|]+/g, " ").trim()} trace.csv`;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 10000);
  wmtrSay(wmtrT("Saved: {0}", a.download));
}

// ------------------------------------------------------------------------------------------- controllers and named traces

/** One change of the network: a second press does nothing, and a refusal is said. */
async function wmtrChange(saying, work) {
  if (wmtr.busy) return;
  wmtr.busy = true;
  wmtrSay(wmtrT(saying));
  try { await work(); } catch (e) { wmtrSay(e.message || String(e), true); } finally { wmtr.busy = false; wmtrDraw(); }
}

const wmtrControl = (place, at) => !wmtr.busy && wmtrNamed("wmtr-cname", "Name the subnetwork.") && wmtrChange("Making the controller…", async () => {
  const name = wm$("wmtr-cname").value.trim(), tier = wm$("wmtr-ctier").value;
  await wmtrPost(`${wmtr.net.server}/enableSubnetworkController`, { networkSourceId: place.source, featureGlobalId: place.globalId, terminalId: place.terminal || 1, subnetworkControllerName: name, subnetworkName: name, tierName: tier });
  wmtr.controlling = null;
  await wmtrReadController(place);
  wmtrStale();
  wmtrSay(await wmtrUnvalidated() ? wmtrT("{0} is now a controller of {1}. Validate the network, then update the subnetwork.", place.name, name) : wmtrT("{0} is now a controller of {1}. Update the subnetwork next.", place.name, name), false, true);
  setTimeout(() => wm$("traceBody").querySelector(`[data-focus="wmtr-control-${at}"]`)?.focus(), 0);
});

const wmtrUncontrol = place => wmtrChange("Taking the controller away…", async () => {
  await wmtrPost(`${wmtr.net.server}/disableSubnetworkController`, { networkSourceId: place.source, featureGlobalId: place.globalId, terminalId: place.controller.terminal || place.terminal || 1 });
  await wmtrReadController(place);
  wmtrStale();
  wmtrSay(await wmtrUnvalidated() ? wmtrT("{0} is no longer a controller. Validate the network, then update the subnetwork.", place.name) : wmtrT("{0} is no longer a controller. Update the subnetwork next.", place.name), false, true);
});

/** Whether the network has edits that are not validated. */
async function wmtrUnvalidated() {
  const net = wmtr.net;
  try {
    net.dirtyLayer ??= ((await wmFetch(`${net.root}/${net.id}?f=json`)).systemLayers || {}).dirtyAreasLayerId;
    return (await wmtrPost(`${net.root}/${net.dirtyLayer}/query`, { where: "errorcode = 0", returnCountOnly: true })).count > 0;
  } catch { return true; }
}

const wmtrSave = () => {
  if (wmtr.busy || !wmtrNamed("wmtr-sname", "Name the trace.")) return;
  if (wmtr.choice.type === "isolation" && !wmtr.choice.category) wmtrLacksCategory(); else if (!wmtrUnfinished()) wmtrSaveAs(wm$("wmtr-sname").value.trim());
};
const wmtrSaveAs = name => wmtrChange("Saving the trace…", async () => {
  await wmtrPost(`${wmtr.net.server}/traceConfigurations/create`, { name, description: wm$("wmtr-sabout").value.trim(), traceType: wmtr.choice.type,
    traceConfiguration: JSON.stringify(WMTR.configuration(wmtr.net.read, wmtr.choice)), resultTypes: JSON.stringify([{ type: "elements" }, { type: "aggregatedGeometry" }]) });
  wmtr.saved = (await wmtrPost(`${wmtr.net.server}/traceConfigurations/query`, {})).traceConfigurations || [];
  wmtr.saving = false;
  wmtrSay(wmtrT("Saved: {0}. It is listed under What to find for everyone who can see this network.", name));
  setTimeout(() => wm$("wmtr-type")?.focus(), 0);
});

const wmtrForgetNamed = named => wmtrChange("Deleting the trace…", async () => {
  await wmtrPost(`${wmtr.net.server}/traceConfigurations/delete`, { globalIds: JSON.stringify([named.globalId]) });
  wmtr.saved = wmtr.saved.filter(s => s !== named);
  wmtr.choice.type = "connected";
  wmtrStale();
  wmtrSay(wmtrT("Deleted: {0}.", named.name));
});

// ------------------------------------------------------------------------------------------------------------- listening

wm$("pane-trace").addEventListener("click", event => {
  const button = event.target.closest("[data-wmtr]");
  if (!button) return;
  const act = button.dataset.wmtr, at = Number(button.dataset.at), place = wmtr.places[at], c = wmtr.choice;
  if (act === "again") wmtrUse(wmtr.net);
  else if (act === "stop") wmtrStop();
  else if (act === "run") wmtrRun();
  else if (act === "clear") {
    wmtrForget();
    wmtrDraw();
    wmtrSay(wmtrT("The starting points, the barriers and the result were cleared."));
    wm$("traceBody").querySelector('[data-focus="wmtr-pick-startingPoint"]')?.focus();
  } else if (act === "pick") {
    const kind = button.dataset.kind;
    wmtr.picking = wmtr.picking === kind ? null : kind;
    if (wmtr.picking && typeof wmCloseIdentify === "function" && !wm$("identify").hidden) wmCloseIdentify();
    wmtrDraw();
    wmtrSay(!wmtr.picking ? wmtrT("Adding stopped.") : matchMedia("(pointer: coarse)").matches ? wmtrT("Tap a feature of the network on the map. Press Stop adding when you have all of them.") : wmtrT("Click a feature of the network on the map. With the keyboard, move the map with the arrow keys and press Enter: the feature at the cross is taken. Escape stops."));
    // The text above takes room from the panel, and on a phone the button that was pressed went under it.
    wm$("traceBody").querySelector(`[data-focus="wmtr-pick-${kind}"]`)?.scrollIntoView({ block: "nearest" });
    // Pressed with the keyboard: the next keys are for the map.
    if (wmtr.picking && event.detail === 0) wm$("map").focus();
  } else if (act === "drop" && place) {
    wmtr.places.splice(at, 1);
    wmtrPlaces.getSource().removeFeature(place.mark);
    wmtrStale();
    wmtrDraw();
    wmtrSay(wmtrT("Removed: {0}.", place.name));
  } else if (act === "condition-add") { c.conditions.push({ name: "", operator: "equal", value: "" }); wmtrDraw(); wm$("traceBody").querySelector(`[data-focus="wmtr-cn-${c.conditions.length - 1}"]`).focus(); }
  else if (act === "function-add") { c.functions.push({ name: "", type: "add" }); wmtrDraw(); wm$("traceBody").querySelector(`[data-focus="wmtr-ft-${c.functions.length - 1}"]`).focus(); }
  else if (act === "condition-drop") { c.conditions.splice(at, 1); wmtrStale(); wmtrDraw(); }
  else if (act === "function-drop") { c.functions.splice(at, 1); wmtrStale(); wmtrDraw(); }
  else if (act === "control" && place) { wmtr.controlling = place; wmtrDraw(); wm$("wmtr-ctier").focus(); }
  else if (act === "control-cancel") { wmtr.controlling = null; wmtrDraw(); wm$("traceBody").querySelector(`[data-focus="wmtr-control-${at}"]`)?.focus(); }
  else if (act === "control-save" && place) wmtrControl(place, at);
  else if (act === "uncontrol" && place) {
    if (confirm(wmtrT("Stop using {0} as a controller? Subnetwork {1} loses it for everyone.", place.name, place.controller.subnetwork))) wmtrUncontrol(place);
  }
  else if (act === "save-open") { wmtr.saving = true; wmtrDraw(); wm$("wmtr-sname").focus(); }
  else if (act === "save-cancel") { wmtr.saving = false; wmtrDraw(); wm$("traceBody").querySelector('[data-focus="wmtr-save-open"]')?.focus(); }
  else if (act === "save") wmtrSave();
  else if (act === "forget") {
    const named = wmtr.saved.find(s => c.type === `saved:${s.globalId}`);
    if (named && confirm(wmtrT("Delete the saved trace “{0}”? Everyone who uses this network loses it.", named.name))) wmtrForgetNamed(named);
  } else if (act === "zoom") wmFit(wmtrFound.getSource().getExtent(), 0, [40, 40, 40 + Math.max(0, wm$("map").getBoundingClientRect().height - 2 * wmtrMiddle()[1]), 40]);
  else if (act === "csv") wmtrCsv();
});

wm$("pane-trace").addEventListener("change", event => {
  const t = event.target, c = wmtr.choice;
  if (t.dataset.wmtrTerm !== undefined) wmtr.places[Number(t.dataset.wmtrTerm)].terminal = Number(t.value);
  else if (t.dataset.wmtrList) c[t.dataset.wmtrList][Number(t.dataset.at)][t.dataset.part] = t.value;
  else if (t.dataset.wmtrSet === "net") { wmtrUse(wmtr.nets[Number(t.value)]); return; }
  else if (t.dataset.wmtrSet) c[t.dataset.wmtrSet] = t.type === "checkbox" ? t.checked : t.value;
  else return;
  // The control's own value becomes what its markup says, so a redraw does not carry it as an unapplied edit.
  if (t.type === "checkbox") t.defaultChecked = t.checked; else if (t.tagName === "SELECT") for (const o of t.options) o.defaultSelected = o.selected; else t.defaultValue = t.value;
  if (t.dataset.part === "name" && t.dataset.wmtrList === "conditions") c.conditions[Number(t.dataset.at)].value = "";
  wmtrSay("");
  wmtrStale();
  // A typed value changes as it is left, before the next control has the keyboard or the press that left it is over.
  if (t.tagName === "INPUT" && t.type !== "checkbox") wmtrSoon(); else wmtrDraw();
});

wm$("pane-trace").addEventListener("pointerdown", () => { wmtrPressed = true; }, true);
for (const end of ["pointerup", "pointercancel"]) document.addEventListener(end, () => { if (wmtrPressed) setTimeout(() => { wmtrPressed = false; wmtrFlush(); }, 0); }, true);

wm$("pane-trace").addEventListener("toggle", event => { if (event.target.id === "wmtrMore") wmtr.more = event.target.open; }, true);

wm$("pane-trace").addEventListener("input", event => {
  const t = event.target;
  if (t.getAttribute("aria-invalid")) { t.removeAttribute("aria-invalid"); wmtrSay(""); }
});

wm$("pane-trace").addEventListener("keydown", event => {
  // Enter in the last thing to type does what the form's own button does.
  if (event.key === "Enter" && !event.isComposing && event.target.matches("#wmtr-cname, #wmtr-sname, #wmtr-sabout")) {
    event.preventDefault();
    event.target.closest(".wmtr-form").querySelector(".primary").click();
    return;
  }
  if (event.key === "Escape" && wmtrStop()) event.preventDefault();
});
