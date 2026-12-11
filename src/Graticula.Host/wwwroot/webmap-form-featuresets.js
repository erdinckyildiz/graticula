/*
  The FeatureSets a form's expressions read in the map viewer's editing card — D-476, ADR-313. arcade.js makes no
  request; arcade-featureset.js gives `$layer`, `$map`, FeatureSetByName, FeatureSetById and
  FeatureSetByRelationshipName, each read from what the caller lends; form-info.js leaves an expression that reads one
  not lent yet pending and names it in `needed`. This file is the lender: it fetches each named layer once per open
  form — through the layer's own query, with the reader's token, in Web Mercator as the card's features are, at most
  GraticulaArcadeFeatureSets.RECORD_CAP records, the map's filter applied — and the card evaluates the form again.

  INFERRED (ADR-313 §7 (q)): FeatureSetByName finds the map's layer by its title, exactly and then without regard to
  case, groups included; the layer's filter in the map (its definition expression) applies, as it does to what the map
  draws; a layer that cannot be read makes the expression fail with the reason, beside its element.

  Its own file, and every name in it starts with `wmfs`: Studio's classic scripts share one namespace. It uses the map
  viewer's own globals (wmLayers, wmFetch, wmParams, wmWhere, wmfInfo).
*/
"use strict";

/** What has been fetched for the open form, by request key, and for which feature. */
const wmfsKept = new Map();
let wmfsHeld = null;

/** The library's request key, or JSON as a fallback. */
function wmfsKey(request) {
  const FS = window.GraticulaArcadeFeatureSets;
  return FS && FS.formRequestKey ? FS.formRequestKey(request) : JSON.stringify(request);
}

/** The lender form-info.js calls: what was fetched for this feature's form, or null. A new feature starts afresh. */
function wmfsSource(held) {
  if (!window.GraticulaArcadeFeatureSets) return null;
  if (wmfsHeld !== held) {
    wmfsHeld = held;
    wmfsKept.clear();
  }
  return request => wmfsKept.get(wmfsKey(request)) || null;
}

/** Every layer of the map, groups opened. */
function wmfsAllLayers(list = wmLayers()) {
  const out = [];
  for (const layer of list || []) {
    out.push(layer);
    if (Array.isArray(layer.layers)) out.push(...wmfsAllLayers(layer.layers));
  }
  return out;
}

/** The map's layer a request names: by id, or by title exactly and then without regard to case. */
function wmfsMapLayer(request) {
  const layers = wmfsAllLayers().filter(l => l && l.url);
  if (request.id !== undefined && request.id !== null) return layers.find(l => String(l.id) === String(request.id)) || null;
  return layers.find(l => l.title === request.title)
    || layers.find(l => String(l.title || "").toLowerCase() === String(request.title || "").toLowerCase()) || null;
}

/** A query's answer as the library takes it. */
function wmfsAnswer(payload, fields) {
  return {
    fields: fields || payload.fields || [],
    features: payload.features || [],
    geometryType: payload.geometryType || null,
    truncated: !!payload.exceededTransferLimit,
  };
}

/** Reads one request's layer. Answers what the library takes, or {error}. */
async function wmfsRead(request, held) {
  const cap = (window.GraticulaArcadeFeatureSets || {}).RECORD_CAP || 5000;
  const outFields = (request.fields || ["*"]).join(",") || "*";
  const query = (url, where) => wmFetch(`${url}/query?` + wmParams({
    where: where || "1=1", outFields, returnGeometry: request.geometry !== false, outSR: 3857, resultRecordCount: cap, f: "json",
  }));

  if (request.kind === "layer") {
    return wmfsAnswer(await query(held.layer.url, wmWhere(held.layer)));
  }
  if (request.kind === "map") {
    const layer = wmfsMapLayer(request);
    if (!layer) {
      return { error: request.title !== undefined
        ? `this map has no layer titled '${request.title}'.` : `this map has no layer with the id '${request.id}'.` };
    }
    return wmfsAnswer(await query(layer.url, wmWhere(layer)));
  }
  if (request.kind === "datastore") {
    // $datastore (2026-12-10): a layer or table of the service the feature's own layer is in, by its id there or its
    // name, exactly and then without regard to case (INFERRED, ADR-313 §7 (q)).
    const base = String(held.layer.url).replace(/\/\d+\/?$/, "");
    const service = await wmFetch(`${base}?f=json`);
    const all = [...(service.layers || []), ...(service.tables || [])];
    const found = request.id !== undefined && request.id !== null
      ? all.find(l => String(l.id) === String(request.id))
      : all.find(l => l.name === request.title)
        || all.find(l => String(l.name || "").toLowerCase() === String(request.title || "").toLowerCase());
    if (!found) {
      return { error: request.title !== undefined
        ? `this layer's service has no layer named '${request.title}'.` : `this layer's service has no layer with the id '${request.id}'.` };
    }
    return wmfsAnswer(await query(`${base}/${found.id}`));
  }
  if (request.kind === "related") {
    const info = wmfInfo(held.layer);
    const relation = (info.relationships || []).find(r => String(r.name || "").toLowerCase() === String(request.name || "").toLowerCase());
    if (!relation) return { error: `the layer has no relationship named '${request.name}'.` };
    const base = String(held.layer.url).replace(/\/\d+\/?$/, "");
    const [related, payload] = await Promise.all([
      wmFetch(`${base}/${relation.relatedTableId}?f=json`),
      wmFetch(`${held.layer.url}/queryRelatedRecords?` + wmParams({
        objectIds: request.objectId, relationshipId: relation.id, outFields, returnGeometry: request.geometry !== false,
        outSR: 3857, f: "json",
      })),
    ]);
    const group = (payload.relatedRecordGroups || []).find(g => Number(g.objectId) === Number(request.objectId));
    return { fields: payload.fields || related.fields || [], features: (group && group.relatedRecords) || [],
      geometryType: related.geometryType || null, truncated: !!payload.exceededTransferLimit };
  }
  return { error: `a request of kind '${request.kind}' is not read here.` };
}

/** The title the reader knows a request's layer by: the map's layer, this layer, or the relationship's name. */
function wmfsTitle(request, held) {
  if (!request) return "a layer";
  if (request.kind === "layer") return (held && held.layer && held.layer.title) || "this layer";
  if (request.kind === "map") return (wmfsMapLayer(request) || {}).title || request.title || String(request.id ?? "a layer");
  if (request.kind === "related") return request.name || "the related records";
  if (request.kind === "datastore") return request.title || String(request.id ?? "a layer of this service");
  return "a layer";
}

/** Forgets the reads that failed, so the next evaluation asks for them again (the card's Retry). */
function wmfsForgetFailed() {
  for (const [key, answer] of [...wmfsKept]) if (answer && answer.error) wmfsKept.delete(key);
}

/** Fetches what the form named and has not been fetched for this feature. Resolves true when something new arrived. */
async function wmfsFetch(needed, held) {
  if (wmfsHeld !== held) return false;
  const fresh = (needed || []).filter(r => !wmfsKept.has(wmfsKey(r)));
  if (!fresh.length) return false;
  await Promise.all(fresh.map(async request => {
    let answer;
    try {
      answer = await wmfsRead(request, held);
    } catch (e) {
      answer = { error: e.message || String(e) };
    }
    if (answer && answer.error) answer.title = wmfsTitle(request, held);
    if (wmfsHeld === held) wmfsKept.set(wmfsKey(request), answer);
  }));
  return wmfsHeld === held;
}

// Retry, beside a value a layer that did not load kept from being calculated (UX review 2026-12-10, M5): the failed reads
// are forgotten and the form is evaluated again, which asks for them again.
document.addEventListener("click", event => {
  const button = event.target instanceof Element ? event.target.closest("[data-wmf-retry]") : null;
  const form = button && button.closest("form.wmf-form");
  if (!form || typeof wmfApplyResult !== "function") return;
  const held = wmIdentified.get(form.dataset.editing);
  if (!held || wmfEditing.key !== form.dataset.editing) return;
  wmfsForgetFailed();
  // The button goes while the layer is read again; focus moves to the field it was for, not to the page.
  const node = button.closest(".editfield");
  const box = node && node.querySelector("input:not([type=hidden]), textarea, select");
  (box || form.querySelector(".wmf-title") || form.querySelector("#editSays"))?.focus();
  const live = form.querySelector("#wmfLive");
  if (live) live.textContent = "Reading the layer again…";
  wmfApplyResult(form, held, true);
});
