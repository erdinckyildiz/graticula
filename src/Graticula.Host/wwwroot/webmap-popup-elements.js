/*
  The map viewer's pop-up elements — D-569, 2026-12-10. popup-elements.js draws a pop-up Map Viewer wrote as
  `popupInfo.popupElements`; this file lends it what the page has: a field's value as the pop-up formats it, an
  expression element's answer (webmap-popup-arcade.js), and — fetched once per click and drawn again when they arrive —
  the feature's attachments (`<layer>/<oid>/attachments`) and its related records (`<layer>/queryRelatedRecords`, with
  the related table's display field from its own description). An image attachment's thumbnail and Open read the file
  with the map's token, as the editing card's attachment question does (form-attachments.js).

  wmPopupMarkup (webmap.js) calls `wmpeUses` and `wmpeMarkup`; wmIdentify calls `wmpeSettle` after the card is shown.
  Every name here starts with `wmpe`: Studio's classic scripts share one namespace. It uses the map viewer's globals
  (wmRuntime, wmIdentified, wmIdentifyTurn, wmFetch, wmParams, wmToken, wmOwnOrigin, wmEscape, wmFormatValue,
  wmSystemField, wmPopupMarkup).
*/
"use strict";

/** What has been read for the current click: `${key}|att` and `${key}|rel|${id}`. Cleared when the click changes. */
const wmpeKept = new Map();
/** The cards waiting for a read, by card key. */
const wmpeWaiting = new Map();
/** A related table's description, by its address: kept across clicks. */
const wmpeTables = new Map();
/** Thumbnails read for the current click, by `${key}|${id}`: an object URL, or "" when the read failed. */
const wmpeThumbUrls = new Map();
let wmpeTurn = -1;

function wmpeFreshTurn() {
  const turn = typeof wmIdentifyTurn === "number" ? wmIdentifyTurn : 0;
  if (turn !== wmpeTurn) {
    wmpeTurn = turn;
    wmpeKept.clear();
    wmpeWaiting.clear();
    for (const url of wmpeThumbUrls.values()) if (url) URL.revokeObjectURL(url);
    wmpeThumbUrls.clear();
  }
}

function wmpeUses(popup) {
  const PE = window.GraticulaPopupElements;
  return !!(PE && PE.usesElements(popup));
}

function wmpeWait(key, need) {
  if (!key) return;
  if (!wmpeWaiting.has(key)) wmpeWaiting.set(key, new Set());
  wmpeWaiting.get(key).add(need);
}

/** A field's or an expression's value without formatting, found without regard to case. */
function wmpeRaw(attributes, expressions, name) {
  const said = expressions ? expressions.get(name) : undefined;
  if (said) return said.value ?? null;
  const own = attributes || {};
  if (Object.prototype.hasOwnProperty.call(own, name)) return own[name];
  const lower = String(name).toLowerCase();
  const found = Object.keys(own).find(k => k.toLowerCase() === lower);
  return found === undefined ? null : own[found];
}

/** The markup of a pop-up drawn from its elements, for one feature. */
function wmpeMarkup(layer, popup, { attributes, info, feature, key, value, formats, types, expressions }) {
  const PE = window.GraticulaPopupElements;
  wmpeFreshTurn();
  const fields = (info && info.fields) || [];
  const labels = new Map((popup.fieldInfos || []).filter(f => f && f.fieldName && f.label).map(f => [f.fieldName.toLowerCase(), f.label]));
  const label = name => labels.get(String(name).toLowerCase())
    || (fields.find(f => f.name.toLowerCase() === String(name).toLowerCase()) || {}).alias
    || (expressions && expressions.title(name)) || name;
  const oid = info && (attributes || {})[info.objectIdField || "objectid"];
  const ctx = {
    key,
    attributes: attributes || {},
    value,
    raw: name => wmpeRaw(attributes, expressions, name),
    number: name => {
      const v = wmpeRaw(attributes, expressions, name);
      return v === null || v === "" || typeof v === "boolean" ? NaN : Number(v);
    },
    label,
    formatNumber: (n, name) => wmFormatValue(n, formats.get(name), types.get(name) === "esriFieldTypeInteger" ? types.get(name) : "esriFieldTypeDouble"),
    isSystem: name => wmSystemField(name, info),
    element: index => (expressions && expressions.element ? expressions.element(index) : null),
    attachments: () => {
      if (!info || !info.hasAttachments) return { infos: [] };
      if (oid === null || oid === undefined || !key) return { error: "the feature has no object id to read them by" };
      const kept = wmpeKept.get(`${key}|att`);
      if (kept) return kept;
      wmpeWait(key, "att");
      return { pending: true };
    },
    related: element => {
      const id = element.relationshipId;
      const relation = ((info && info.relationships) || []).find(r => String(r.id) === String(id));
      if (!relation) return { error: `this layer has no relationship ${id}` };
      if (oid === null || oid === undefined || !key) return { error: "the feature has no object id to read them by" };
      const kept = wmpeKept.get(`${key}|rel|${id}`);
      if (kept) return kept;
      wmpeWait(key, `rel|${id}`);
      return { pending: true };
    },
  };
  let html = PE.render(popup, ctx);
  // A thumbnail read already is drawn with it, so a redraw does not blank it.
  html = html.replace(/<img class="pe-thumb" alt="([^"]*)" data-pe-thumb="([^"]*)" data-pe-key="([^"]*)">/g, (whole, alt, id, k) => {
    const url = wmpeThumbUrls.get(`${k}|${id}`);
    return url ? `<img class="pe-thumb" alt="${alt}" data-pe-thumb="${id}" data-pe-key="${k}" src="${url}">` : whole;
  });
  return html;
}

function wmpeServiceOf(layerUrl) {
  return String(layerUrl || "").replace(/\/\d+\/?$/, "");
}

async function wmpeRead(key, need) {
  const held = wmIdentified.get(key);
  if (!held) return { error: "the feature is no longer in the card" };
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const oid = (held.feature.attributes || {})[info.objectIdField || "objectid"];
  if (need === "att") {
    const answer = await wmFetch(`${held.layer.url}/${encodeURIComponent(oid)}/attachments?f=json`);
    return { infos: (answer && answer.attachmentInfos) || [] };
  }
  const id = need.slice(4);
  const relation = (info.relationships || []).find(r => String(r.id) === String(id)) || {};
  const element = (held.layer.popupInfo.popupElements || []).find(e => e && e.type === "relationship" && String(e.relationshipId) === String(id)) || {};
  const order = (Array.isArray(element.orderByFields) ? element.orderByFields
    : ((held.layer.popupInfo.relatedRecordsInfo || {}).orderByFields || [])).filter(o => o && o.field)
    .map(o => `${o.field} ${String(o.order || "asc").toUpperCase() === "DESC" ? "DESC" : "ASC"}`).join(",");
  const tableUrl = `${wmpeServiceOf(held.layer.url)}/${relation.relatedTableId}`;
  let table = wmpeTables.get(tableUrl);
  if (!table) {
    try {
      const d = await wmFetch(`${tableUrl}?f=json`);
      table = { displayField: d && d.displayField, name: d && d.name };
    } catch {
      table = { displayField: null, name: null };
    }
    wmpeTables.set(tableUrl, table);
  }
  const answer = await wmFetch(`${held.layer.url}/queryRelatedRecords?` + wmParams({
    objectIds: String(oid), relationshipId: String(id), outFields: "*", returnGeometry: "false",
    ...(order ? { orderByFields: order } : {}), f: "json",
  }));
  const group = ((answer && answer.relatedRecordGroups) || [])[0];
  return { records: (group && group.relatedRecords) || [], displayField: table.displayField || null, table: table.name || relation.name || null };
}

/** Draws a feature's pop-up again, keeping the focus on the control that had it. */
function wmpeRedraw(node, held, key) {
  const had = node.contains(document.activeElement) ? document.activeElement.getAttribute("data-pe-open") : null;
  node.innerHTML = wmPopupMarkup(held.layer, held.feature.attributes, (wmRuntime.get(held.layer) || {}).info, held.feature, key);
  if (had !== null) {
    const again = node.querySelector(`[data-pe-open="${CSS.escape(had)}"]`);
    if (again) again.focus({ preventScroll: true });
  }
}

/** Reads what the card's pop-ups wait for — once per click — draws them again, and then fills their thumbnails. */
async function wmpeSettle(card) {
  const turn = wmpeTurn;
  const asks = [];
  for (const [key, needs] of wmpeWaiting) for (const need of needs) asks.push([key, need]);
  wmpeWaiting.clear();
  if (asks.length) {
    let failed = 0;
    await Promise.all(asks.map(async ([key, need]) => {
      let answer;
      try {
        answer = await wmpeRead(key, need);
      } catch (e) {
        answer = { error: e.message || String(e) };
        failed++;
      }
      if (turn === wmpeTurn) wmpeKept.set(`${key}|${need}`, answer);
    }));
    if (turn !== wmpeTurn) return;
    for (const key of new Set(asks.map(([key]) => key))) {
      const held = wmIdentified.get(key);
      const node = [...card.querySelectorAll(".pbody[data-pbody]")].find(n => n.dataset.pbody === key);
      if (held && node) wmpeRedraw(node, held, key);
    }
    if (typeof wmTitleOnce === "function") wmTitleOnce();
    // Said only when something failed: what was read is in the card, and saying it on every click is noise (UX review
    // of 2026-12-10).
    if (failed) wmpeSay("Some of the pop-up's attachments or related records could not be read.");
  }
  await wmpeThumbs(card, turn);
}

function wmpeSay(text) {
  let line = document.getElementById("wmpeSays");
  if (!line) {
    line = document.createElement("p");
    line.id = "wmpeSays";
    line.className = "pe-sr";
    line.setAttribute("role", "status");
    line.setAttribute("aria-live", "polite");
    document.body.appendChild(line);
  }
  line.textContent = text;
}

async function wmpeFile(key, id) {
  const held = wmIdentified.get(key);
  if (!held) throw new Error("the feature is no longer in the card");
  const info = (wmRuntime.get(held.layer) || {}).info || {};
  const oid = (held.feature.attributes || {})[info.objectIdField || "objectid"];
  // The layer can be on another server: the session token stays on this one (webmap.js's wmOwnOrigin).
  const address = `${held.layer.url}/${encodeURIComponent(oid)}/attachments/${encodeURIComponent(id)}`;
  const response = await fetch(address, wmOwnOrigin(address)
    ? { headers: wmToken ? { Authorization: "Bearer " + wmToken } : {} } : { credentials: "omit" });
  if (!response.ok) throw new Error(`${response.status} ${response.statusText || ""}`.trim());
  return response.blob();
}

async function wmpeThumbs(card, turn = wmpeTurn) {
  const images = [...card.querySelectorAll("img.pe-thumb[data-pe-thumb]:not([src])")].slice(0, 12);
  await Promise.all(images.map(async img => {
    const k = `${img.dataset.peKey}|${img.dataset.peThumb}`;
    let url = wmpeThumbUrls.get(k);
    if (url === undefined) {
      try {
        url = URL.createObjectURL(await wmpeFile(img.dataset.peKey, img.dataset.peThumb));
      } catch {
        url = "";
      }
      if (turn !== wmpeTurn) { if (url) URL.revokeObjectURL(url); return; }
      wmpeThumbUrls.set(k, url);
    }
    // Every copy of the thumbnail in the card (a redraw may have made a new one meanwhile).
    for (const node of card.querySelectorAll(`img.pe-thumb[data-pe-thumb="${CSS.escape(img.dataset.peThumb)}"][data-pe-key="${CSS.escape(img.dataset.peKey)}"]`)) {
      if (url) node.src = url; else node.remove();
    }
  }));
}

if (typeof document !== "undefined") {
  document.addEventListener("click", async event => {
    const button = event.target instanceof Element ? event.target.closest("[data-pe-open]") : null;
    if (!button) return;
    // A new tab opened now, before the read, so the browser does not take it for a pop-up; filled when the file arrives.
    const tab = window.open("", "_blank");
    try {
      const url = URL.createObjectURL(await wmpeFile(button.dataset.peKey, button.dataset.peOpen));
      if (tab) tab.location.href = url; else window.location.assign(url);
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) {
      if (tab) tab.close();
      wmpeSay(`The file could not be opened: ${e.message || e}`);
    }
  });
}
