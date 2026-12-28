/*
  The Style panel's *Symbol layers* — ADR-373: a layer drawn with several lines, fills and marks laid over each other,
  each with its colour, its width or size, its place in the order, whether it keeps its colour when the classes colour
  the rest, and, for marks, how far apart they stand and how they move.

  What it edits is the CIM symbol itself (cim-symbols.js), kept in the panel's draft until *Apply to this map* writes it
  into the layer's renderer, where ArcGIS clients read it. webmap.js calls `wmsyMarkup`, `wmsyDraftOf`, `wmsyPut`,
  `wmsyOnChange` and `wmsyOnClick`. Every name here starts with `wmsy`: Studio's classic scripts share one namespace.
*/
"use strict";

const WMSY_NAMES = { CIMSolidStroke: "Line", CIMSolidFill: "Fill", CIMHatchFill: "Hatching", CIMVectorMarker: "Mark", CIMPictureMarker: "Picture" };

const WMSY_SHAPES = { circle: "Circle", arrow: "Arrow", square: "Square", diamond: "Diamond", triangle: "Triangle" };

/** The kinds of style that can be drawn in layers. */
const wmsyFits = how => how === "single" || how === "unique" || how === "breaks";

const wmsyRound = n => String(Math.round((Number(n) || 0) * 100) / 100);

/** What a renderer of the map says of symbol layers, for the panel's first drawing. */
function wmsyDraftOf(renderer) {
  const symbol = renderer.type === "uniqueValue" ? ((renderer.uniqueValueInfos || [])[0] || {}).symbol
    : renderer.type === "classBreaks" ? ((renderer.classBreakInfos || [])[0] || {}).symbol : renderer.symbol;
  if (!GraticulaCim.isCim(symbol)) return {};
  const known = GraticulaCim.colourOf(symbol);
  const sizes = GraticulaCim.layersOf(symbol).map(l => Number(l.size ?? l.width) || 0);
  return { symbol: JSON.parse(JSON.stringify(symbol)), preset: "own",
    across: !!(renderer.symbolLayerDrawing && renderer.symbolLayerDrawing.useSymbolLayerDrawing),
    ...(renderer.type === "simple" ? { colour: known ? GraticulaCim.hex(known) : undefined, size: Math.max(0, ...sizes) || undefined } : {}) };
}

/** The panel's draft as it stands: what the map has, with what was changed since. */
function wmsyDraft(layer) {
  const run = wmRuntime.get(layer);
  return { ...wmDraftFromRenderer(layer), ...((run && run.styleDraft) || {}) };
}

/** How a mark moves, as the panel names it. */
function wmsyMotion(part) {
  const kinds = GraticulaCim.animationsOf(part).map(a => a.type.slice("CIMSymbolAnimation".length)).sort().join("+");
  return { "": "", MoveAlongLine: "along", "Scale+Transparency": "swell", Rotation: "turn" }[kinds] ?? "own";
}

/** The shape of a vector mark, or "own" for a drawing that is not one of the panel's. */
function wmsyShape(part) {
  const graphics = part.markerGraphics || [];
  if (graphics.length !== 1) return "own";
  const drawn = JSON.stringify(graphics[0].geometry);
  return Object.keys(WMSY_SHAPES).find(name => JSON.stringify(GraticulaCim.SHAPES[name]()) === drawn) || "own";
}

const wmsyOption = (value, label, chosen) => `<option value="${wmEscape(value)}"${value === chosen ? " selected" : ""}>${wmEscape(label)}</option>`;

/** One symbol layer: its name and place, then what it looks like. */
function wmsyLayerMarkup(part, i, count, k, geometry, byClass) {
  const n = i + 1;
  const at = (what, more = "") => `id="sym-${i}-${what}-${k}" data-sym="${what}" data-at="${i}" data-layer="${k}" data-focus="sym:${k}:${i}:${what}"${more}`;
  const colour = GraticulaCim.colourOfLayer(part);
  const mark = part.type === "CIMVectorMarker", picture = part.type === "CIMPictureMarker";
  const line = part.type === "CIMSolidStroke";
  const motion = mark || picture ? wmsyMotion(part) : "";
  const step = part.markerPlacement && Array.isArray(part.markerPlacement.placementTemplate) ? part.markerPlacement.placementTemplate[0] : null;
  const move = GraticulaCim.animationsOf(part)[0];
  const button = (act, sign, says, off) => `<button type="button" class="tiny" data-act="sym${act}" data-at="${i}" data-layer="${k}"
    data-focus="sym${act}:${k}:${i}" aria-label="${says}" title="${says}"${off ? " disabled" : ""}>${sign}</button>`;

  return `<li class="symlayer${part.enable === false ? " off" : ""}">
    <div class="symhead">
      <input type="checkbox" aria-label="Draw symbol layer ${n}" ${at("on", part.enable === false ? "" : " checked")}>
      <span class="symname">${wmEscape(WMSY_NAMES[part.type] || "Another kind of layer")}</span>
      ${button("Up", "&uarr;", `Move symbol layer ${n} up`, i === 0)}
      ${button("Down", "&darr;", `Move symbol layer ${n} down`, i === count - 1)}
      ${button("Remove", "&times;", `Remove symbol layer ${n}`, count === 1)}
    </div>
    <div class="row">
      ${colour && (!byClass || part.colorLocked) ? `<label class="symfield"><span>Color</span><input type="color" ${at("colour")} value="${GraticulaCim.hex(colour)}"></label>` : ""}
      ${line ? `<label class="symfield"><span>Width (pt)</span><input type="number" min="0.25" max="60" step="0.25" ${at("width")} value="${wmsyRound(part.width)}"></label>` : ""}
      ${mark || picture ? `<label class="symfield"><span>Size (pt)</span><input type="number" min="1" max="120" step="0.5" ${at("size")} value="${wmsyRound(part.size)}"></label>` : ""}
      ${part.type === "CIMHatchFill" ? `<label class="symfield"><span>Spacing (pt)</span><input type="number" min="2" max="60" step="0.5" ${at("separation")} value="${wmsyRound(part.separation)}"></label>
      <label class="symfield"><span>Angle</span><input type="number" min="-180" max="180" step="5" ${at("rotation")} value="${wmsyRound(part.rotation)}"></label>` : ""}
      ${mark ? `<label class="symfield"><span>Shape</span><select ${at("shape")}>${wmsyShape(part) === "own" ? wmsyOption("own", "As it is in the map", "own") : ""}${
        Object.entries(WMSY_SHAPES).map(([name, label]) => wmsyOption(name, label, wmsyShape(part))).join("")}</select></label>` : ""}
      ${step !== null && !/Polygon/.test(geometry) ? `<label class="symfield"><span>Spacing (pt)</span><input type="number" min="4" max="1000" step="1" ${at("step")} value="${wmsyRound(step)}"></label>` : ""}
      ${mark || picture ? `<label class="symfield"><span>Motion</span><select ${at("motion")}>
        ${wmsyOption("", "Still", motion)}
        ${/line/i.test(geometry) ? wmsyOption("along", "Along the line", motion) : ""}
        ${wmsyOption("swell", "Grow and fade", motion)}
        ${wmsyOption("turn", "Turn", motion)}
        ${motion === "own" ? wmsyOption("own", "As it is in the map", motion) : ""}
      </select></label>` : ""}
      ${motion === "along" && move.movementType === "Speed" ? `<label class="symfield"><span>Speed (pt a second)</span><input type="number" min="1" max="500" step="1" ${at("speed")} value="${wmsyRound(move.speed)}"></label>` : ""}
      ${motion && motion !== "own" && !(motion === "along" && move.movementType === "Speed")
        ? `<label class="symfield"><span>Seconds a round</span><input type="number" min="0.5" max="120" step="0.5" ${at("seconds")} value="${wmsyRound((move.animatedSymbolProperties || {}).duration ?? 3)}"></label>` : ""}
    </div>
    ${colour ? `<label class="check"><input type="checkbox" ${at("lock", part.colorLocked ? " checked" : "")}> Keep this layer's color</label>` : ""}
  </li>`;
}

/** The section of the Style panel, empty for a style that has no symbol of its own. */
function wmsyMarkup(layer, k, draft, geometry) {
  if (!wmsyFits(draft.how)) return "";
  const kind = GraticulaCim.kindOf(geometry);
  const symbol = draft.symbol;
  const parts = symbol ? GraticulaCim.layersOf(symbol) : [];
  const byClass = draft.how !== "single";
  const chosen = symbol ? draft.preset || "own" : "";
  const shown = symbol && GraticulaCim.swatch(symbol, 64, 26);
  const add = (what, label) => `<button type="button" class="tiny" data-act="symAdd" data-kind="${what}" data-layer="${k}" data-focus="symAdd:${k}:${what}">${label}</button>`;

  return `<div class="symlayers">
    <label class="lkind" for="symPreset-${k}">Symbol</label>
    <div class="row">
      <select id="symPreset-${k}" data-sym="preset" data-layer="${k}" data-focus="symPreset:${k}">
        ${wmsyOption("", "Plain", chosen)}
        ${Object.entries(GraticulaCim.PRESETS[kind]).map(([name, one]) => wmsyOption(name, one.label, chosen)).join("")}
        ${chosen === "own" ? wmsyOption("own", "As it is in this map", chosen) : ""}
      </select>
      ${shown ? `<img class="sympreview" alt="" src="${shown}">` : ""}
    </div>
    ${symbol ? `<p class="lkind" id="symNote-${k}"><span>Symbol layers, the top one first.</span>${
      byClass ? " <span>Each class colors the layers that do not keep their own.</span>" : ""}</p>
    <ol class="symlist" aria-describedby="symNote-${k}">${parts.map((part, i) => wmsyLayerMarkup(part, i, parts.length, k, geometry, byClass)).join("")}</ol>
    <div class="row">
      ${kind === "point" ? "" : add("stroke", "Add a line")}
      ${kind === "polygon" ? add("fill", "Add a fill") : ""}
      ${add("mark", "Add a mark")}
    </div>
    ${kind === "point" ? "" : `<label class="check"><input type="checkbox" id="symAcross-${k}" data-sym="across" data-layer="${k}"
      data-focus="symAcross:${k}"${draft.across ? " checked" : ""}> <span>${
        kind === "line" ? "Draw each symbol layer across all features, so that crossing lines join"
          : "Draw each symbol layer across all features, so that neighboring edges join"}</span></label>`}` : ""}
  </div>`;
}

/** Writes the draft's symbol into a renderer of the map: as it is, or in each class's colour. */
function wmsyPut(renderer, draft) {
  if (!draft.symbol) return renderer;
  const classed = (symbol, otherwise) => {
    const colour = symbol && Array.isArray(symbol.color) ? symbol.color.slice(0, 3) : null;
    return colour ? GraticulaCim.tint(draft.symbol, colour) : otherwise;
  };
  if (renderer.type === "simple") renderer.symbol = JSON.parse(JSON.stringify(draft.symbol));
  for (const one of [...(renderer.uniqueValueInfos || []), ...(renderer.classBreakInfos || [])]) one.symbol = classed(one.symbol, one.symbol);
  if (renderer.defaultSymbol) renderer.defaultSymbol = classed(renderer.defaultSymbol, renderer.defaultSymbol);
  if (draft.across) renderer.symbolLayerDrawing = { type: "CIMSymbolLayerDrawing", useSymbolLayerDrawing: true };
  return renderer;
}

/** Keeps a change of the draft and draws the panel again. */
function wmsyKeep(layer, change) {
  const run = wmRuntime.get(layer);
  if (!run) return;
  run.styleDraft = { ...(run.styleDraft || {}), ...change };
  wmDrawLayerList();
}

const wmsyTimes = duration => ({ type: "CIMAnimatedSymbolProperties", playAnimation: true, duration, repeatType: "Loop", repeatDelay: 0,
  randomizeStartTime: false, startTimeOffset: 0, easing: "Linear" });

/** The colour and the size the panel's own boxes hold, for a symbol made from them. */
function wmsyBase(k, draft, kind) {
  const colour = (wm$(`styColour-${k}`) || {}).value || draft.colour || "#1f5fa8";
  const size = Number((wm$(`stySize-${k}`) || {}).value) || draft.size || (kind === "point" ? 8 : 1.5);
  return { colour, size };
}

/** A change in the section; true when it was this section's. */
function wmsyOnChange(event) {
  const t = event.target;
  const k = t.dataset.layer || (/^sty(?:Colour|Size)-(.+)$/.exec(t.id || "") || [])[1];
  const layer = k && wmLayerById(k);
  const run = layer && wmRuntime.get(layer);
  if (!run) return false;

  // The panel's own colour and size are those of the whole symbol: a layer that keeps its colour keeps it.
  if (/^sty(Colour|Size)-/.test(t.id || "")) {
    const draft = wmsyDraft(layer);
    if (!draft.symbol || draft.how !== "single") return false;
    if (t.id.startsWith("styColour-")) wmsyKeep(layer, { colour: t.value, symbol: GraticulaCim.tint(draft.symbol, t.value) });
    else if (Number(t.value) > 0) wmsyKeep(layer, { size: Number(t.value), symbol: GraticulaCim.resize(draft.symbol, Number(t.value)) });
    return true;
  }

  const what = t.dataset.sym;
  if (!what) return false;
  const draft = wmsyDraft(layer);
  const kind = GraticulaCim.kindOf((run.info && run.info.geometryType) || "");

  if (what === "preset") {
    const { colour, size } = wmsyBase(k, draft, kind);
    const make = GraticulaCim.PRESETS[kind][t.value];
    if (t.value === "own") return true;
    wmsyKeep(layer, { colour, size, preset: t.value, symbol: make ? make.make(GraticulaCim.fromHex(colour), size) : null, across: make ? draft.across : false });
    return true;
  }
  if (what === "across") { wmsyKeep(layer, { across: t.checked }); return true; }

  const symbol = JSON.parse(JSON.stringify(draft.symbol || {}));
  const part = GraticulaCim.layersOf(symbol)[Number(t.dataset.at)];
  if (!part) return true;
  const number = Number(t.value);
  // A number outside the box's bounds is brought inside them, and an empty one leaves the layer as it was.
  const held = () => Math.min(Number(t.max), Math.max(Number(t.min), number));
  const isNumber = t.value !== "" && Number.isFinite(number);

  if (what === "on") part.enable = t.checked;
  else if (what === "lock") part.colorLocked = t.checked;
  else if (what === "colour") GraticulaCim.paint(part, GraticulaCim.fromHex(t.value));
  else if (what === "width" || what === "size" || what === "separation" || what === "rotation") { if (isNumber) part[what] = held(); }
  else if (what === "step") { if (isNumber) part.markerPlacement.placementTemplate = [held()]; }
  else if (what === "shape") {
    if (GraticulaCim.SHAPES[t.value]) {
      const colour = GraticulaCim.colourOfLayer(part) || [31, 95, 168, 1];
      part.markerGraphics = GraticulaCim.marker(t.value, colour.slice(0, 3), 10).markerGraphics;
      part.frame = { xmin: -5, ymin: -5, xmax: 5, ymax: 5 };
    }
  } else if (what === "motion") {
    if (t.value === "") delete part.animations;
    else if (t.value === "along") {
      part.animations = [GraticulaCim.travel(20)];
      if (!part.markerPlacement) part.markerPlacement = GraticulaCim.along(40);
    } else if (t.value === "swell") part.animations = GraticulaCim.swell(3, 2);
    else if (t.value === "turn") part.animations = [{ type: "CIMSymbolAnimationRotation", toRotation: 360, clockwise: true, animatedSymbolProperties: wmsyTimes(4) }];
  } else if (what === "speed") { if (isNumber) part.animations[0].speed = held(); }
  else if (what === "seconds") {
    if (isNumber) for (const one of part.animations) one.animatedSymbolProperties = { ...wmsyTimes(3), ...(one.animatedSymbolProperties || {}), duration: held() };
  }

  wmsyKeep(layer, { symbol });
  return true;
}

/** A press in the section; true when it was this section's. */
function wmsyOnClick(button, layer) {
  const act = button.dataset.act;
  if (!/^sym(Up|Down|Remove|Add)$/.test(act)) return false;
  const run = wmRuntime.get(layer);
  const draft = wmsyDraft(layer);
  const k = layer.id;
  const symbol = JSON.parse(JSON.stringify(draft.symbol || {}));
  const list = GraticulaCim.inner(symbol).symbolLayers || [];
  const i = Number(button.dataset.at);
  let focus = null, says = "";

  if (act === "symUp" || act === "symDown") {
    const by = act === "symUp" ? -1 : 1;
    if (!GraticulaCim.reorder(symbol, i, by)) return true;
    const to = i + by, edge = to === 0 ? "symDown" : to === list.length - 1 ? "symUp" : act;
    focus = `${edge}:${k}:${to}`;
    says = `Symbol layer ${i + 1} is now layer ${to + 1}.`;
  } else if (act === "symRemove") {
    if (list.length < 2) return true;
    list.splice(i, 1);
    focus = `sym:${k}:${Math.min(i, list.length - 1)}:on`;
    says = `Symbol layer ${i + 1} was removed.`;
  } else {
    const kind = GraticulaCim.kindOf((run && run.info && run.info.geometryType) || "");
    const known = GraticulaCim.colourOf(symbol) || [31, 95, 168, 1];
    list.unshift(GraticulaCim.newLayer(kind, button.dataset.kind, known.slice(0, 3)));
    focus = `sym:${k}:0:on`;
    says = "A symbol layer was added on top.";
  }

  wmsyKeep(layer, { symbol });
  wm$("layerTool").querySelector(`[data-focus="${CSS.escape(focus)}"]`)?.focus();
  wmSayIn("layersStatus", says);
  return true;
}
