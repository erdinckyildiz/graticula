/*
  Map Viewer's assistant — ADR-346, ADR-348 §3. assistant-studio.js draws the panel and runs the conversation; this is
  what is particular to a map:

    · what the assistant is told of it (asstContext): the view, the layers, the selection and the point or shape the
      user marked;
    · marking, drawn on a layer of its own that is not part of the Web Map and is not saved with it;
    · what the assistant did to the map (asstAfterTurn, asstAfterUndo): a layer an analysis made is added the way a
      person adds one, and is not saved until the person saves the map;
    · the helpers beside an Arcade expression and a layer's filter (assistant-help.js).

  The parts that need no page — building and trimming the account, reading a tool's answer for the layer it made — are
  webmap-assistant-core.js, which runs under node in tests/studio-js. Every name here starts with `wma`: Map Viewer's
  classic scripts share one namespace, and webmap.js owns `wm`.
*/
(function (root) {
  "use strict";

  const C = root.wmaCore;
  if (!C || typeof wmMap === "undefined") return;

  // ------------------------------------------------------------------------------- the request helper

  /**
   * Console.js's api(), for a page without it: the parsed body, or an Error carrying `.status`, `.message` and
   * `.details`, with the tab's token. assistant-studio.js asks the page for it as root.api.
   */
  if (typeof root.api !== "function") {
    root.api = async function api(path, options = {}) {
      const headers = { Accept: "application/json", ...(options.headers || {}) };
      let token = typeof wmToken !== "undefined" ? wmToken : null;
      if (!token) { try { token = sessionStorage.getItem("gis-token"); } catch { /* storage refused */ } }
      if (token) headers.Authorization = "Bearer " + token;
      const response = await fetch(path, { ...options, headers });
      const text = await response.text();
      let body = null;
      try { body = text ? JSON.parse(text) : null; } catch { /* not json */ }
      if (!response.ok) {
        const failure = new Error((body && body.error && body.error.message) || `${response.status} ${path}`);
        failure.status = response.status;
        failure.details = (body && body.error && body.error.details) || [];
        failure.body = body;
        throw failure;
      }
      return body;
    };
  }

  // ------------------------------------------------------------------------------- the panel and the toolbar

  /** Whether the assistant has the right-hand panel. */
  root.wmaIsOpen = () => typeof root.asstIsOpen === "function" && root.asstIsOpen();

  /** A map tool is opening, or the left panel needs the room: the assistant gives the place up, and a drawing is let go. */
  root.wmaLeave = () => {
    wmaStopDraw();
    if (root.wmaIsOpen()) root.asstHide(true);
  };

  /** Whether a mark is being drawn, or was placed a moment ago, so its click is not also a question about what is there. */
  let wmaQuietUntil = 0;
  root.wmaMarking = () => !!wmaMark.draw || Date.now() < wmaQuietUntil;

  // Opening: a tool in the right panel is closed first, and the left panel gives its column back where there is no room
  // for both, as opening a tool does (wmOpenTool). A tool that will not close (an unapplied pop-up draft, asked about)
  // keeps the panel, and the assistant stays shut rather than opening over it.
  document.addEventListener("click", event => {
    const opener = event.target instanceof Element ? event.target.closest("#asstOpen") : null;
    if (!opener || root.wmaIsOpen()) return;
    wmaStopDraw();
    if (wmSide.tool) wmCloseTool();
    if (wmSide.tool) { event.stopPropagation(); return; }
    if ((WM_PHONE.matches || window.innerWidth < 1100) && wmLeftOpen) wmOpenSheet(false);
  }, true);

  // The map gives the panel its column, or takes it back.
  new MutationObserver(() => wmResized()).observe(document.documentElement, { attributes: true, attributeFilter: ["data-assistant"] });

  // ------------------------------------------------------------------------------- marking

  const wmaMark = { source: new ol.source.Vector(), layer: null, draw: null, type: null, marked: null, hid: false, placed: 0 };
  const WMA_COLOUR = "#b5179e";
  const wmaStyle = [
    new ol.style.Style({
      fill: new ol.style.Fill({ color: "rgba(181, 23, 158, .16)" }),
      stroke: new ol.style.Stroke({ color: "#ffffff", width: 6 }),
      image: new ol.style.Circle({ radius: 11, fill: new ol.style.Fill({ color: "#ffffff" }) }),
    }),
    new ol.style.Style({
      stroke: new ol.style.Stroke({ color: WMA_COLOUR, width: 3 }),
      image: new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: WMA_COLOUR }), stroke: new ol.style.Stroke({ color: "#ffffff", width: 2 }) }),
    }),
  ];
  // Not an operational layer of the Web Map, so Save never sees it; added to the map as the sketch and the measuring are.
  wmaMark.layer = new ol.layer.Vector({ source: wmaMark.source, zIndex: 1002, style: wmaStyle });
  wmMap.addLayer(wmaMark.layer);

  const wmaLonLat = coordinate => {
    const [lon, lat] = ol.proj.toLonLat(coordinate);
    return [((lon + 180) % 360 + 360) % 360 - 180, lat];
  };

  /** A sentence in the marking's own live region, or in the header while the panel is out of the way (a phone). */
  function wmaSayMark(text, bad = false) {
    const line = wm$("asstMarkSays");
    if (root.wmaIsOpen()) {
      line.textContent = "";
      line.classList.toggle("bad", bad);
      setTimeout(() => { line.textContent = text; }, 30);
    } else {
      wmSay(text, bad);
    }
  }

  /** Words for what is marked. */
  function wmaMarkWords(marked) {
    if (!marked) return "Nothing marked.";
    if (marked.type === "point") return `A point is marked, at lat ${marked.geometry.y.toFixed(5)}, lon ${marked.geometry.x.toFixed(5)}.`;
    if (marked.type === "polygon") return `A shape of ${marked.geometry.rings[0].length - 1} corners is marked.`;
    return "A line is marked.";
  }

  /** The buttons as the state leaves them. */
  function wmaDrawMarkUi() {
    const type = wmaMark.draw ? wmaMark.type : null;
    wm$("asstMarkPoint").setAttribute("aria-pressed", String(type === "Point"));
    wm$("asstMarkShape").setAttribute("aria-pressed", String(type === "Polygon"));
    wm$("asstMarkClear").disabled = !wmaMark.marked;
    wm$("asstMarkDrawing").hidden = !type;
    wm$("asstMarkCentre").textContent = type === "Polygon" ? "Add a corner at the center" : "Mark the center";
    wm$("asstMarkFinish").hidden = type !== "Polygon";
    wm$("asstMarkFinish").disabled = wmaMark.placed < 3;
  }

  /** Lets go of a drawing in progress, without touching what is marked. */
  function wmaStopDraw() {
    if (wmaMark.draw) wmMap.removeInteraction(wmaMark.draw);
    wmaMark.draw = null;
    wmaMark.type = null;
    wmaMark.placed = 0;
    wmaDrawMarkUi();
  }

  /** The panel comes back after a phone's drawing, with what it was told. */
  function wmaComeBack() {
    if (!wmaMark.hid) return false;
    wmaMark.hid = false;
    if (!root.wmaIsOpen()) root.asstShow();
    // Opening puts the cursor in the message box, which scrolls a short sheet past its marking buttons.
    wm$("asstPanel").scrollTop = 0;
    return true;
  }

  function wmaFinish(feature, type) {
    const geometry = feature.getGeometry();
    const lonLat = type === "Point" ? [wmaLonLat(geometry.getCoordinates())] : geometry.getCoordinates()[0].map(wmaLonLat);
    const marked = C.wmaMarked(type === "Point" ? "point" : "polygon", lonLat);
    wmaStopDraw();
    wmaQuietUntil = Date.now() + 500;
    if (!marked) {
      wmaComeBack();
      wmaSayMark("That could not be marked: a shape needs at least three corners.", true);
      return;
    }
    wmaMark.source.clear();
    wmaMark.source.addFeature(feature);
    wmaMark.marked = marked;
    wmaDrawMarkUi();
    // The header still said how to mark when the panel was out of the way: it says what was marked instead.
    if (wmaComeBack()) wmSay(wmaMarkWords(marked));
    wm$("asstMarkSays").textContent = "";
    wmaSayMark(wmaMarkWords(marked));
    if (typeof root.asstRedraw === "function") root.asstRedraw();
  }

  function wmaBegin(type) {
    // Pressing the button of the drawing in progress puts it down.
    if (wmaMark.draw && wmaMark.type === type) {
      wmaStopDraw();
      wmaComeBack();
      wmaSayMark("Marking stopped.");
      return;
    }
    wmaStopDraw();
    if (typeof wmStopMeasuring === "function") wmStopMeasuring();
    if (typeof wmStopAdding === "function") wmStopAdding();
    wm$("identify").hidden = true;

    const draw = new ol.interaction.Draw({ type, style: wmaStyle });
    wmaMark.draw = draw;
    wmaMark.type = type;
    wmaMark.placed = 0;
    draw.on("drawstart", event => {
      const g = event.feature.getGeometry();
      if (type !== "Polygon") return;
      g.on("change", () => {
        // OpenLayers keeps the moving pointer and the closing point in the sketch's ring; placed corners are the rest.
        const placed = Math.max(0, (g.getCoordinates()[0] || []).length - 2);
        if (placed !== wmaMark.placed) {
          wmaMark.placed = placed;
          wmaDrawMarkUi();
        }
      });
    });
    draw.on("drawend", event => wmaFinish(event.feature, type));
    wmMap.addInteraction(draw);
    wmaDrawMarkUi();

    // A phone's panel is a sheet over the map, which would cover what is to be drawn on: it steps aside and comes back.
    if (WM_PHONE.matches && root.wmaIsOpen()) {
      wmaMark.hid = true;
      root.asstHide(true);
    }
    wmaSayMark(type === "Point"
      ? "Tap or click the map to mark the point, or use Mark the center. Escape stops."
      : "Tap or click each corner, and double-tap or double-click the last one; or add corners at the center and press Finish the shape. Escape stops.");
  }

  function wmaClear() {
    wmaStopDraw();
    wmaMark.source.clear();
    wmaMark.marked = null;
    wmaDrawMarkUi();
    wmaSayMark("Mark cleared.");
    if (typeof root.asstRedraw === "function") root.asstRedraw();
    wm$("asstMarkPoint").focus();
  }

  wm$("asstMarkPoint").addEventListener("click", () => wmaBegin("Point"));
  wm$("asstMarkShape").addEventListener("click", () => wmaBegin("Polygon"));
  wm$("asstMarkClear").addEventListener("click", wmaClear);
  wm$("asstMarkCancel").addEventListener("click", () => {
    const type = wmaMark.type;
    wmaStopDraw();
    wmaComeBack();
    wmaSayMark("Marking stopped.");
    wm$(type === "Polygon" ? "asstMarkShape" : "asstMarkPoint").focus();
  });
  wm$("asstMarkCentre").addEventListener("click", () => {
    const centre = wmMap.getView().getCenter();
    if (!wmaMark.draw || !centre) return;
    if (wmaMark.type === "Point") {
      wmaFinish(new ol.Feature(new ol.geom.Point(centre)), "Point");
      return;
    }
    wmaMark.draw.appendCoordinates([centre]);
    wmaSayMark(`Corner ${wmaMark.placed} placed.`);
  });
  wm$("asstMarkFinish").addEventListener("click", () => {
    if (wmaMark.draw && wmaMark.type === "Polygon" && wmaMark.placed >= 3) wmaMark.draw.finishDrawing();
  });
  // Escape puts a drawing down before the page's own Escape (which would close a tool) or the panel's (which would close it).
  document.addEventListener("keydown", event => {
    if (event.key !== "Escape" || !wmaMark.draw) return;
    event.preventDefault();
    event.stopPropagation();
    wm$("asstMarkCancel").click();
  }, true);

  // ------------------------------------------------------------------------------- what the assistant is told

  /** The map as the account of this screen (webmap-assistant-core.js has the shape and the trimming). */
  root.asstContext = function wmaContext() {
    let extent = null;
    let center = null;
    let scale = null;
    const view = wmMap.getView();
    const size = wmMap.getSize();
    if (size && size[0] && size[1]) {
      const box = ol.proj.transformExtent(view.calculateExtent(size), WM_MERCATOR, "EPSG:4326");
      extent = [Math.max(box[0], -180), Math.max(box[1], -85.0511), Math.min(box[2], 180), Math.min(box[3], 85.0511)];
      center = wmaLonLat(view.getCenter());
      scale = view.getResolution() * 96 / 0.0254;
    }
    const layers = wmLayers().map(layer => {
      const run = wmRuntime.get(layer);
      return {
        title: layer.title || "", url: layer.url || layer.styleUrl || "", visible: layer.visibility !== false,
        filter: layer.layerDefinition && layer.layerDefinition.definitionExpression,
        geometryType: C.wmaGeometryWord(run && run.info && run.info.geometryType),
      };
    });
    // The features the open card shows are the map's selection: what a person clicked on.
    const byLayer = new Map();
    for (const held of wmIdentified.values()) {
      if (!held.layer || !held.layer.url || !Number.isFinite(held.oid)) continue;
      if (!byLayer.has(held.layer.url)) byLayer.set(held.layer.url, []);
      byLayer.get(held.layer.url).push(held.oid);
    }
    return C.wmaBuildContext({
      map: { id: wmState.id, title: wmState.meta && wmState.meta.title },
      view: { extent, center, scale },
      layers,
      selection: [...byLayer].map(([url, objectIds]) => ({ url, objectIds })),
      marked: wmaMark.marked,
    });
  };

  // ------------------------------------------------------------------------------- what the assistant did to the map

  /** A sentence about the map the assistant changed, with room for a button; a region of its own because asstStatus is rewritten each turn. */
  function wmaSayMap(text, button) {
    const line = wm$("asstMapSays");
    line.textContent = "";
    setTimeout(() => {
      line.textContent = text;
      if (button) {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "tiny";
        b.textContent = button.label;
        b.addEventListener("click", button.go);
        line.append(" ", b);
      }
    }, 30);
    wmSay(text);
  }

  /** The layers of this map that are an analysis's output at `service`. */
  function wmaLayersOf(service) {
    return wmLayers().filter(layer => {
      const own = C.wmaServiceOf(layer.url || "", location.origin);
      return own && own.name.toLowerCase() === service.name.toLowerCase() && own.type === service.type
        && (service.layer === null || own.layer === service.layer);
    });
  }

  async function wmaAddOutput(out) {
    const service = C.wmaServiceOf(out.url, location.origin);
    if (!service) return { said: "An analysis made a layer, but its address is not one this map can add. It is in Content." };
    if (wmaLayersOf(service).length) return null;
    const before = new Set(wmLayers().map(layer => layer.id));
    const count = await wmAddService(service.name, service.type, service.layer);
    if (!count) return { said: `${service.name.split("/").pop()} was made, but it has no layer to draw.` };
    wmMarkDirty();
    const added = wmLayers().filter(layer => !before.has(layer.id)).map(layer => `“${layer.title}”`);
    return { said: `Added ${added.join(", ")} to the map. It is not saved with the map until you save the map.` };
  }

  /** The map was changed in its item, not in this page: the page offers to read it again. */
  function wmaOfferReload(why) {
    const lost = wmState.dirty ? " Changes you have not saved in this page will be lost." : "";
    wmaSayMap(`${why} This page still shows the map as it was.${lost}`, { label: "Reload the map", go: () => location.reload() });
  }

  root.asstAfterTurn = async function wmaAfterTurn(results) {
    let plan;
    try { plan = C.wmaPlan(results, wmState.id); } catch { return; }
    const said = [];
    for (const out of plan.add) {
      try {
        const done = await wmaAddOutput(out);
        if (done) said.push(done.said);
      } catch (e) {
        said.push(`An analysis made a layer; it could not be added to the map: ${e && e.message ? e.message : e}`);
      }
    }
    if (plan.reload) wmaOfferReload("The assistant changed this map's item.");
    else if (said.length) wmaSayMap(said.join(" "));
  };

  root.asstAfterUndo = function wmaAfterUndo(item) {
    if (item && item.name === "update_web_map" && wmState.id && item.input && item.input.id === wmState.id) {
      wmaOfferReload("The change to this map's item was undone.");
      return;
    }
    const gone = [];
    for (const out of C.wmaOutputs(item && item.result)) {
      const service = C.wmaServiceOf(out.url, location.origin);
      if (!service) continue;
      for (const layer of wmaLayersOf(service)) {
        const layers = wmLayers();
        wmRemoveFromMap(layer);
        layers.splice(layers.indexOf(layer), 1);
        if (wmTable.layer === layer) wmCloseTable();
        gone.push(`“${layer.title}”`);
      }
    }
    if (!gone.length) return;
    wmApplyAll();
    wmMarkDirty();
    wmDrawTime();
    wmDrawLayerList();
    wmaSayMap(`Removed ${gone.join(", ")} from the map.`);
  };

  /**
   * "Show on the map" under a query's table (assistant-studio.js calls it when a page defines it): the rows' features are
   * read again with their shapes and drawn on the map's highlight layer, the one search results and identified features
   * use, which is not saved with the map. A layer the map holds is asked at its own address, so its filter is not what
   * decides which features are drawn: the ids are.
   */
  root.asstShowResult = async function wmaShowResult(item) {
    const found = C.wmaQueryResult(item, location.origin);
    if (!found) { wmaSayMap("That answer has no features to show.", null); return; }
    const held = wmaLayersOf(found.service)[0];
    const url = held && held.url ? held.url : found.url;
    try {
      const payload = await wmFetch(`${url}/query?` + wmParams({
        objectIds: found.objectIds.join(","), outFields: "*", returnGeometry: true, outSR: 102100, f: "json",
      }));
      const features = WM_ESRI.readFeatures(payload, { featureProjection: WM_MERCATOR });
      const drawn = features.filter(f => f.getGeometry());
      if (!drawn.length) { wmaSayMap("These features have no shape to show.", null); return; }
      wm$("identify").hidden = true;
      wmHighlight.getSource().clear();
      wmHighlight.getSource().addFeatures(drawn);
      const box = ol.extent.createEmpty();
      for (const f of drawn) ol.extent.extend(box, f.getGeometry().getExtent());
      wmFit(box, 0, 60);
      wmaSayMap(`${drawn.length} of ${found.objectIds.length} features are shown on the map${held ? "" : ", from a layer that is not on it"}. They are not part of the map and are cleared when you click it.`);
    } catch (e) {
      wmaSayMap(`They could not be shown: ${e && e.message ? e.message : e}`, null);
    }
  };

  // ------------------------------------------------------------------------------- the helpers beside a field

  /** What a helper's box held when its field was drawn again: a redraw of the panel is not the user's doing. */
  const wmaDrafts = new Map();

  function wmaLayerFor(field, place) {
    if (place === "filter") return wmLayerById(field.dataset.filter);
    if (field.dataset.ppLayer) return wmLayerById(field.dataset.ppLayer);
    return wmSelectedLayer();
  }

  function wmaDispatch(field, value) {
    field.value = value;
    field.dispatchEvent(new Event("input", { bubbles: true }));
    field.dispatchEvent(new Event("change", { bubbles: true }));
  }

  function wmaHelp(field, place) {
    if (!field.id || field.dataset.asstHelp || typeof root.asstHelpAttach !== "function") return;
    const id = field.id;
    const profile = place === "arcade" ? (field.dataset.ppField === "expression" ? "popup" : "form") : undefined;
    // The panel is drawn again on every arrival (wmRedraw), so an answer is written into the field as it is then, by its
    // id, and not into the one the request was made from.
    const live = () => document.getElementById(id);
    const anchor = place === "filter" ? (field.closest(".row") || field) : field;
    const attached = root.asstHelpAttach(field, {
      place,
      after: anchor,
      context: () => {
        const layer = wmaLayerFor(live() || field, place);
        const run = layer && wmRuntime.get(layer);
        return C.wmaHelperContext(place, layer, run && run.info, profile);
      },
      snapshot: () => (live() ? live().value : ""),
      apply: answer => {
        const f = live();
        if (!f) return;
        wmaDispatch(f, (answer && answer.text) || "");
        wmSay(place === "filter" ? "The assistant wrote a filter. Check it, then press Apply." : "The assistant wrote an expression. Check it before you keep it.");
      },
      restore: value => { const f = live(); if (f) wmaDispatch(f, value); },
    });
    Promise.resolve(attached).then(() => {
      const open = anchor.nextElementSibling;
      const box = open && open.classList.contains("assthelp-open") ? open.nextElementSibling : null;
      const draft = wmaDrafts.get(id);
      if (!box || !draft) return;
      const keep = document.activeElement;
      box.querySelector("textarea").value = draft;
      open.click();
      if (keep && keep !== document.body && keep.isConnected) keep.focus();
    });
  }

  document.addEventListener("input", event => {
    const ask = event.target instanceof Element ? event.target.closest(".assthelp textarea") : null;
    if (!ask) return;
    const open = ask.closest(".assthelp").previousElementSibling;
    const anchor = open && open.previousElementSibling;
    const field = anchor && (anchor.matches("input, textarea") ? anchor : anchor.querySelector("input[data-filter]"));
    if (field && field.id) wmaDrafts.set(field.id, ask.value);
  });

  document.addEventListener("click", event => {
    const close = event.target instanceof Element ? event.target.closest(".assthelp [data-close]") : null;
    const open = close && close.closest(".assthelp").previousElementSibling;
    const anchor = open && open.previousElementSibling;
    const field = anchor && (anchor.matches("input, textarea") ? anchor : anchor.querySelector("input[data-filter]"));
    if (field && field.id) wmaDrafts.delete(field.id);
  });

  let wmaScan = 0;
  function wmaAttachHelpers() {
    wmaScan = 0;
    for (const area of document.querySelectorAll('#side textarea[data-pp-field="expression"], #side textarea[data-wmf-expr]')) wmaHelp(area, "arcade");
    for (const input of document.querySelectorAll("#side input[data-filter]")) wmaHelp(input, "filter");
  }
  // The layer tools are drawn into #side again and again; each new field is offered its helper once.
  new MutationObserver(() => { if (!wmaScan) wmaScan = requestAnimationFrame(wmaAttachHelpers); })
    .observe(wm$("side"), { childList: true, subtree: true });
  wmaAttachHelpers();
})(typeof globalThis !== "undefined" ? globalThis : this);
