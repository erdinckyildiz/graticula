/*
  The map viewer's pop-up expressions — D-552, 2026-12-10. popup-arcade.js evaluates a layer's
  `popupInfo.expressionInfos` against one feature; this file lends it what the page has — the feature's geometry, the
  clicked point as `$userInput`, the map's scale and time window as `$view`, and the layers `$layer`, `$map` and
  `$datastore` read, fetched by webmap-form-featuresets.js's `wmfsRead` once per click — and draws a pop-up again once
  what it was waiting for has arrived.

  wmPopupMarkup (webmap.js) calls `wmpaEvaluate`; wmIdentify calls `wmpaSettle` after the card is shown.

  Its own file, and every name in it starts with `wmpa`: Studio's classic scripts share one namespace. It uses the map
  viewer's own globals (wmRuntime, wmIdentified, wmIdentifyTurn, wmLastClick, wmTime, wmTimeAt, wmCurrentScale,
  wmPopupMarkup, wmEscape) and, for the layers, wmfsRead.
*/
"use strict";

/** Compiled pop-ups, by the popupInfo object they came from. */
const wmpaCompiled = new WeakMap();
/** What has been fetched for the current click, by layer and request; cleared when the click changes. */
const wmpaKept = new Map();
let wmpaTurn = -1;
/** What each feature's pop-up is waiting for, by its card key. */
const wmpaWaiting = new Map();

function wmpaCompile(popup) {
  let compiled = wmpaCompiled.get(popup);
  if (!compiled) {
    compiled = window.GraticulaPopupArcade.compile(popup);
    wmpaCompiled.set(popup, compiled);
  }
  return compiled;
}

function wmpaRequestKey(layer, request) {
  const FS = window.GraticulaArcadeFeatureSets;
  return `${layer.id}|${FS && FS.formRequestKey ? FS.formRequestKey(request) : JSON.stringify(request)}`;
}

function wmpaFreshTurn() {
  const turn = typeof wmIdentifyTurn === "number" ? wmIdentifyTurn : 0;
  if (turn !== wmpaTurn) {
    wmpaTurn = turn;
    wmpaKept.clear();
    wmpaWaiting.clear();
  }
}

/**
 * The pop-up's expressions for one feature, or null when it names none. Answers { get(name) → undefined for a field,
 * else {pending} | {error} | {value}; title(fieldName); notes() → the markup saying which failed and why }.
 * `key` is the feature's card key (wmRemember), so the card can be drawn again when a layer arrives.
 */
function wmpaEvaluate(layer, attributes, info, feature, key) {
  const PA = window.GraticulaPopupArcade;
  const popup = layer && layer.popupInfo;
  if (!PA || !popup) return null;
  // D-569: an expression element carries its own expression, so a pop-up with one has expressions without expressionInfos.
  const hasInfos = Array.isArray(popup.expressionInfos) && popup.expressionInfos.length > 0;
  const hasElements = PA.usesElements(popup) && popup.popupElements.some(e => e && e.type === "expression" && e.expressionInfo);
  if (!hasInfos && !hasElements) return null;
  const compiled = wmpaCompile(popup);
  if (!compiled.referenced.size) return null;
  wmpaFreshTurn();

  const canLend = typeof wmfsRead === "function" && window.GraticulaArcadeFeatureSets;
  const result = PA.evaluate(compiled, {
    attributes: attributes || {},
    geometry: feature && feature.geometry ? { spatialReference: { wkid: 102100, latestWkid: 3857 }, ...feature.geometry } : null,
    fields: (info && info.fields) || [],
    layer: { objectIdField: info && info.objectIdField, globalIdField: info && info.globalIdField, geometryType: info && info.geometryType },
    featureSets: canLend ? request => wmpaKept.get(wmpaRequestKey(layer, request)) || null : null,
    userInput: Array.isArray(wmLastClick) ? { x: wmLastClick[0], y: wmLastClick[1], spatialReference: { wkid: 102100, latestWkid: 3857 } } : null,
    scale: typeof wmCurrentScale === "function" ? wmCurrentScale() : null,
    time: wmTime && wmTime.span ? { start: wmTimeAt(wmTime.start), end: wmTimeAt(wmTime.end) } : null,
    locale: navigator.language || "en-US",
  });
  if (key) {
    if (result.needed.length) wmpaWaiting.set(key, result.needed);
    else wmpaWaiting.delete(key);
  }

  const lookup = fieldName => {
    const name = PA.expressionName(fieldName);
    return name === null ? null : name;
  };
  return {
    pending: result.pending.size > 0,
    get(fieldName) {
      const name = lookup(fieldName);
      if (name === null) return undefined;
      if (result.pending.has(name)) return { pending: true };
      if (result.errors.has(name)) return { error: result.errors.get(name).message };
      return { value: PA.display(result.values.get(name)) };
    },
    /** D-569: an expression element's answer — { pending } | { error } | { value: the element it describes }. */
    element(index) {
      const name = PA.elementKey(index);
      if (!compiled.byName.has(name)) return null;
      if (result.pending.has(name)) return { pending: true };
      if (result.errors.has(name)) return { error: result.errors.get(name).message };
      if (!result.values.has(name)) return null;
      try {
        return { value: PA.elementValue(result.values.get(name)) };
      } catch (e) {
        if (!result.errors.has(name)) result.errors.set(name, { message: e.message || String(e) });
        return { error: e.message || String(e) };
      }
    },
    title(fieldName) {
      const name = lookup(fieldName);
      const entry = name === null ? null : compiled.byName.get(name);
      return entry ? entry.title : null;
    },
    notes() {
      if (!result.errors.size) return "";
      const lines = [...result.errors].map(([name, { message, failedLayer }]) => {
        // The row's own label, as the reader sees it above; else the expression's title (design review, item 3).
        const row = (popup.fieldInfos || []).find(f => f && PA.expressionName(f.fieldName) === name);
        const entry = compiled.byName.get(name);
        const label = (row && row.label) || (entry && entry.title) || name;
        return `<li><b>${wmEscape(label)}</b>: ${wmEscape(PA.readerNote(message, failedLayer))}</li>`;
      });
      return `<div class="pnote"><p>${result.errors.size === 1 ? "An expression in this pop-up was" : `${result.errors.size} expressions in this pop-up were`} not calculated, and ${result.errors.size === 1 ? "its value is" : "their values are"} shown as a dash:</p><ul>${lines.join("")}</ul></div>`;
    },
  };
}

/**
 * Fetches what the card's pop-ups are waiting for — each layer once per click — and draws those pop-ups again, until
 * none waits or nothing new arrives. A newer click abandons it.
 */
async function wmpaSettle(card) {
  const turn = wmpaTurn;
  for (let round = 0; round < 6 && wmpaWaiting.size; round++) {
    const asks = new Map();
    for (const [key, needed] of wmpaWaiting) {
      const held = wmIdentified.get(key);
      if (!held) continue;
      for (const request of needed) {
        const k = wmpaRequestKey(held.layer, request);
        if (!wmpaKept.has(k) && !asks.has(k)) asks.set(k, { request, held });
      }
    }
    if (!asks.size) break;
    await Promise.all([...asks].map(async ([k, { request, held }]) => {
      let answer;
      try {
        answer = await wmfsRead(request, held);
      } catch (e) {
        answer = { error: e.message || String(e) };
      }
      if (answer && answer.error && typeof wmfsTitle === "function") answer.title = wmfsTitle(request, held);
      if (turn === wmpaTurn) wmpaKept.set(k, answer);
    }));
    if (turn !== wmpaTurn) return;
    for (const key of [...wmpaWaiting.keys()]) {
      const held = wmIdentified.get(key);
      const node = [...card.querySelectorAll(".pbody[data-pbody]")].find(n => n.dataset.pbody === key);
      if (!held || !node) { wmpaWaiting.delete(key); continue; }
      const info = (wmRuntime.get(held.layer) || {}).info;
      node.innerHTML = wmPopupMarkup(held.layer, held.feature.attributes, info, held.feature, key);
      node.setAttribute("aria-busy", wmpaWaiting.has(key) ? "true" : "false");
    }
    if (typeof wmTitleOnce === "function") wmTitleOnce();
  }
  if (turn !== wmpaTurn) return;
  // Whatever still waits (an expression that names a new layer each round) is said as not calculated rather than
  // left as "…" for ever.
  for (const [key, needed] of [...wmpaWaiting]) {
    const held = wmIdentified.get(key);
    const node = [...card.querySelectorAll(".pbody[data-pbody]")].find(n => n.dataset.pbody === key);
    if (!held || !node) continue;
    for (const request of needed) {
      const k = wmpaRequestKey(held.layer, request);
      if (!wmpaKept.has(k)) wmpaKept.set(k, { error: "the pop-up asked for more layers than one click reads.", title: "A layer" });
    }
    node.innerHTML = wmPopupMarkup(held.layer, held.feature.attributes, (wmRuntime.get(held.layer) || {}).info, held.feature, key);
    node.setAttribute("aria-busy", "false");
  }
  if (typeof wmTitleOnce === "function") wmTitleOnce();
}
