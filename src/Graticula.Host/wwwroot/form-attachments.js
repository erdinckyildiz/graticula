/*
  A form's attachment element in the map viewer's editing card — D-477, 2026-12-10, under ADR-313 §5.4 and ADR-134.
  The card drew an attachment element as a note ("photos and files are added in Field Maps"); it now lists the
  feature's attachments that answer the element — those whose keywords are its `attachmentKeyword`, or all of them
  when it has none — opens each, adds one through the layer's own `addAttachment` with that keyword, and deletes one
  through `deleteAttachments`. From the web map specification's formAttachmentElement and its input types
  (developers.arcgis.com/web-map-specification/objects/formAttachmentElement/, formImageInput/ …):
  - the input type sets what the file picker offers — an image, a video, an audio file, a document, or any of the
    `inputTypes` a formAttachmentInput lists — and `inputMethod: "capture"` asks the device's camera;
  - `maxAttachmentCount` stops adding at that many, and `minAttachmentCount` refuses the save of a feature whose shown
    element has fewer;
  - `useOriginalFilename: false` names a new file after the keyword and the time, as the specification says of a form
    without `filenameExpression`;
  - the element's `editableExpression` (evaluated by form-info.js) makes it read-only: listed and opened, not changed.
  INFERRED (ADR-313 §7 (v), (x)): a feature not created yet takes no files — the card says to create it first; with
  `useOriginalFilename: false` a `filenameExpression` names the file (run against the card's values now, its
  extension added when it has none, and the keyword-and-time name when it fails, which is said); an image is scaled
  so its longest side is at most its input's `maxImageSize`, in its own type, before it is sent (2026-12-10); a
  signature input is named and not drawn; the card keeps no queue, so each add and delete is sent at once and is not
  undone by Cancel, as the attachment endpoints are separate from applyEdits.

  The logic is GraticulaFormAttachments (tested in Node, tests/studio-js/form-attachments.test.js); the card's glue
  below it runs only in a page, and every name in it starts with `wmat`: Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const ACCEPT = { image: "image/*", video: "video/*", audio: "audio/*", document: "", signature: null };

  /**
   * What an element's input type takes: { accept, capture, signature, kinds }. `accept` is the file picker's accept
   * attribute ("" for any file); `signature` says the element asks for a drawn signature, which is not drawn here.
   */
  function inputOf(element) {
    const input = (element && element.inputType) || { type: "attachment" };
    const kinds = input.type === "attachment"
      ? (Array.isArray(input.inputTypes) && input.inputTypes.length ? input.inputTypes : [])
      : [input];
    const types = kinds.map(k => k && k.type).filter(Boolean);
    const accepts = types.map(t => ACCEPT[t]).filter(a => a !== null && a !== undefined);
    const any = !types.length || accepts.includes("");
    const methods = [input.inputMethod, ...kinds.map(k => k && k.inputMethod)].filter(Boolean);
    return {
      accept: any ? "" : [...new Set(accepts)].join(","),
      capture: methods.length > 0 && methods.every(m => m === "capture") && types.length > 0 && types.every(t => t === "image" || t === "video"),
      signature: types.length > 0 && types.every(t => t === "signature"),
      kinds: types,
    };
  }

  /** The attachments that answer an element: those whose keywords are its keyword, without regard to case; all without one. */
  function answering(element, infos) {
    const keyword = String((element && element.attachmentKeyword) || "").trim().toLowerCase();
    if (!keyword) return [...(infos || [])];
    return (infos || []).filter(a => String(a.keywords || "").split(",").map(k => k.trim().toLowerCase()).includes(keyword));
  }

  /** Whether another file may be added, and the sentence when it may not. */
  function canAdd(element, count) {
    const max = Number(element && element.maxAttachmentCount);
    if (Number.isFinite(max) && max > 0 && count >= max) {
      return { ok: false, said: `This takes up to ${max} ${max === 1 ? "file" : "files"}.` };
    }
    return { ok: true, said: "" };
  }

  /** The sentence a save is refused with when a shown element has fewer files than its minimum, or "". */
  function tooFew(element, count) {
    const min = Number(element && element.minAttachmentCount);
    if (!Number.isFinite(min) || min <= 0 || count >= min) return "";
    const input = inputOf(element);
    const noun = input.kinds.length && input.kinds.every(k => k === "image") ? "photo" : "file";
    return `Add at least ${min} ${noun}${min === 1 ? "" : "s"}.`;
  }

  /** A new file's name: as chosen, or — `useOriginalFilename: false` — the keyword and the time, keeping its extension. */
  function fileName(element, original, now = new Date(), named = null) {
    if (!element || element.useOriginalFilename !== false) return original;
    const dot = String(original).lastIndexOf(".");
    const extension = dot > 0 ? String(original).slice(dot) : "";
    // D-477: the name the element's filenameExpression answered, without a path, the file's extension added when it
    // has none of its own (INFERRED, ADR-313 §7 (x)).
    const own = named === null || named === undefined ? "" : String(named).replace(/[\\/:*?"<>|\u0000-\u001f]+/g, "_").trim();
    if (own) return /\.[A-Za-z0-9]{1,8}$/.test(own) ? own : `${own}${extension}`;
    const pad = n => String(n).padStart(2, "0");
    const stamp = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
    const base = String(element.attachmentKeyword || "attachment").replace(/[^A-Za-z0-9_-]+/g, "_") || "attachment";
    return `${base}-${stamp}${extension}`;
  }

  /** A size as a person reads it. */
  function sizeText(bytes) {
    const n = Number(bytes);
    if (!Number.isFinite(n) || n < 0) return "";
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(n < 10240 ? 1 : 0)} KB`;
    return `${(n / 1024 / 1024).toFixed(1)} MB`;
  }

  /**
   * The longest side an image may be sent with: the element's image input's `maxImageSize` (the formAttachmentElement
   * page's example puts it on an `image` inputType), or that of the image among a formAttachmentInput's `inputTypes`;
   * null when none is set (D-477).
   */
  function imageLimit(element) {
    const input = (element && element.inputType) || {};
    const kinds = input.type === "attachment" && Array.isArray(input.inputTypes) ? input.inputTypes : [input];
    for (const kind of kinds) {
      const n = Number(kind && kind.maxImageSize);
      if (kind && (kind.type === "image" || kind === input) && Number.isFinite(n) && n > 0) return Math.trunc(n);
    }
    return null;
  }

  /** An image's size scaled so its longest side is at most `limit`, or null when it already is. */
  function scaled(width, height, limit) {
    if (!limit || !(width > 0) || !(height > 0) || Math.max(width, height) <= limit) return null;
    const k = limit / Math.max(width, height);
    return { width: Math.max(1, Math.round(width * k)), height: Math.max(1, Math.round(height * k)) };
  }

  const api = { inputOf, answering, canAdd, tooFew, fileName, sizeText, imageLimit, scaled };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaFormAttachments = api;
})(typeof globalThis !== "undefined" ? globalThis : this);

// ------------------------------------------------------------------------------------------- the card (page only)

/** What each drawn element holds now, by its uid: {element, infos, editable, busy}. */
const wmatState = new Map();

/** An attachment element's markup in the card (and in the designer's preview, where nothing is read). */
function wmatMarkup(state, uid) {
  const FA = window.GraticulaFormAttachments;
  const element = state.element;
  const label = element.label || "Attachments";
  const input = FA.inputOf(element);
  const id = `wmat-${uid}`;
  return `<div class="editfield wmf-el wmat" data-wmf-uid="${uid}" data-wmat="${uid}" role="group" aria-labelledby="${id}-label">
    <span class="field" id="${id}-label">${wmEscape(label)}</span>
    <span class="wmat-ro hint" hidden>Read-only</span>
    ${element.description ? `<p class="hint wmf-desc" translate="no" dir="auto">${wmEscape(element.description)}</p>` : ""}
    <ul class="wmat-list" id="${id}-list"><li class="hint">The feature's files are listed here when it is edited.</li></ul>
    ${input.signature ? `<p class="hint">A signature is drawn in Field Maps; this card does not draw one.</p>` : `<div class="wmat-add" hidden>
      <input type="file" id="${id}-file" class="wmat-file" data-wmat-file="${uid}"${input.accept ? ` accept="${wmEscape(input.accept)}"` : ""}${
        input.capture ? ` capture="environment"` : ""} tabindex="-1" aria-hidden="true">
      <button type="button" class="tiny" data-wmat-add="${uid}" data-focus="wmat-add-${uid}" aria-describedby="${id}-says">${
        input.kinds.length === 1 && input.kinds[0] === "image" ? "Add a photo" : "Add a file"}</button>
      <p class="hint wmat-now">Files are added and deleted straight away. Cancel does not undo them.</p>
    </div>`}
    <p class="fieldsays wmat-says" id="${id}-says" role="status" aria-live="polite"></p>
  </div>`;
}

/** The attachment URL base of the card's feature. */
function wmatBase(held) {
  const info = wmfInfo(held.layer);
  const oid = (held.feature.attributes || {})[info.objectIdField || "objectid"];
  return `${held.layer.url}/${oid}`;
}

/** Draws one element's list from what is held for it. */
function wmatDraw(form, uid) {
  const FA = window.GraticulaFormAttachments;
  const held = wmatState.get(uid);
  const node = form.querySelector(`[data-wmat="${CSS.escape(uid)}"]`);
  if (!held || !node) return;
  const list = node.querySelector(".wmat-list");
  const mine = FA.answering(held.element, held.infos);
  const hadFocus = list.contains(document.activeElement) ? document.activeElement.dataset.focus : null;
  list.innerHTML = mine.length
    ? mine.map(a => `<li><span class="wmat-name">${wmEscape(a.name || `Attachment ${a.id}`)}</span><span class="wmat-acts">
        <span class="lkind">${wmEscape(FA.sizeText(a.size))}</span>
        <button type="button" class="tiny" data-wmat-open="${a.id}" data-wmat-of="${uid}" data-focus="wmat-open-${uid}-${a.id}"
          aria-label="Open ${wmEscape(a.name || `attachment ${a.id}`)}">Open</button>${held.editable ? `
        <button type="button" class="tiny danger" data-wmat-delete="${a.id}" data-wmat-of="${uid}" data-focus="wmat-del-${uid}-${a.id}"
          aria-label="Delete ${wmEscape(a.name || `attachment ${a.id}`)}">Delete</button>` : ""}</span></li>`).join("")
    : `<li class="hint">No files yet.</li>`;
  const ro = node.querySelector(".wmat-ro");
  if (ro) ro.hidden = !!held.editable || !!held.isNew;
  const add = node.querySelector(".wmat-add");
  if (add) {
    add.hidden = !held.editable || held.isNew;
    const button = add.querySelector("[data-wmat-add]");
    const can = FA.canAdd(held.element, mine.length);
    button.setAttribute("aria-disabled", String(!can.ok || !!held.busy));
    button.title = can.ok ? "" : can.said;
  }
  if (hadFocus) {
    const again = list.querySelector(`[data-focus="${CSS.escape(hadFocus)}"]`);
    (again || node.querySelector("[data-wmat-add]") || node).focus({ preventScroll: true });
  }
}

/** Reads the feature's attachments for each attachment element of the open card. */
async function wmatLoad(form, held) {
  const nodes = [...form.querySelectorAll("[data-wmat]")];
  if (!nodes.length) return;
  const info = wmfInfo(held.layer);
  for (const node of nodes) {
    const uid = node.dataset.wmat;
    const element = (WMF_F.walk(wmfEditing.compiled.formInfo || {}).find(e => e.element && wmfUid(e.element) === uid) || {}).element;
    const prior = wmatState.get(uid);
    wmatState.set(uid, { element, infos: [], editable: prior && prior.key === form.dataset.editing ? prior.editable : true,
      isNew: !!held.isNew, key: form.dataset.editing });
    if (held.isNew) {
      node.querySelector(".wmat-list").innerHTML = `<li class="hint">Create the feature first; its photos and files are added here once it is saved.</li>`;
      continue;
    }
    if (!info.hasAttachments) {
      node.querySelector(".wmat-list").innerHTML = `<li class="hint">This layer keeps no attachments, so this question cannot be answered here.</li>`;
      wmatState.get(uid).editable = false;
      continue;
    }
    node.querySelector(".wmat-list").innerHTML = `<li class="hint">Reading the files…</li>`;
  }
  if (held.isNew || !info.hasAttachments) return;
  try {
    const answer = await wmFetch(`${wmatBase(held)}/attachments?f=json`);
    for (const node of nodes) {
      const state = wmatState.get(node.dataset.wmat);
      if (!state || state.key !== form.dataset.editing) continue;
      state.infos = answer.attachmentInfos || [];
      wmatDraw(form, node.dataset.wmat);
    }
  } catch (e) {
    for (const node of nodes) {
      node.querySelector(".wmat-list").innerHTML = `<li class="hint">The files could not be read: ${wmEscape(e.message || String(e))}</li>`;
    }
  }
}

/** After each evaluation: an element's editableExpression decides whether its files can be changed. */
function wmatFollow(form, result, preview) {
  if (preview) return;
  for (const state of result.elements) {
    if (state.type !== "attachment") continue;
    const uid = wmfUid(state.element);
    const editable = state.editable !== false;
    const held = wmatState.get(uid);
    if (!held || held.key !== form.dataset.editing) {
      wmatState.set(uid, { element: state.element, infos: [], editable, isNew: false, key: form.dataset.editing, unread: true });
    } else if (held.editable !== editable) {
      held.editable = editable;
      if (!held.unread) wmatDraw(form, uid);
    }
  }
}

async function wmatAdd(form, uid, file) {
  const FA = window.GraticulaFormAttachments;
  const state = wmatState.get(uid);
  const held = wmIdentified.get(form.dataset.editing);
  const node = form.querySelector(`[data-wmat="${CSS.escape(uid)}"]`);
  if (!state || !held || !node || !file) return;
  const said = node.querySelector(".wmat-says");
  // D-477: a new file's name from the element's filenameExpression, and an image no larger than its maxImageSize.
  const named = wmatNamed(form, held, state.element);
  const name = FA.fileName(state.element, file.name, new Date(), named.value);
  file = await wmatShrink(file, FA.imageLimit(state.element));
  const body = new FormData();
  // The keyword goes before the file: the server writes the file's bytes as they arrive, so a part after them is not
  // read (AttachmentEndpoints, ADR-287 §5.2), and the file would answer no question.
  if (state.element.attachmentKeyword) body.append("keywords", state.element.attachmentKeyword);
  body.append("f", "json");
  body.append("attachment", name === file.name ? file : new File([file], name, { type: file.type }));
  state.busy = true;
  wmatDraw(form, uid);
  said.textContent = `Adding ${name}…`;
  try {
    const answer = await wmFetch(`${wmatBase(held)}/addAttachment`, { method: "POST", body });
    const result = answer && answer.addAttachmentResult;
    if (!result || result.success === false) throw new Error((result && result.error && result.error.description) || "the layer did not add it");
    const list = await wmFetch(`${wmatBase(held)}/attachments?f=json`);
    state.infos = list.attachmentInfos || [];
    said.textContent = `${name} was added.${named.error ? ` Its name expression failed (${named.error}), so it was named after the keyword and the time.` : ""}`;
  } catch (e) {
    said.textContent = `${name} was not added: ${e.message || e}`;
  } finally {
    state.busy = false;
    wmatDraw(form, uid);
  }
}

/** The element's filenameExpression answered against the card's values now: { value } | { error } | {}. */
function wmatNamed(form, held, element) {
  if (!element || element.useOriginalFilename !== false || typeof element.filenameExpression !== "string") return {};
  const found = wmfEditing.compiled && wmfEditing.compiled.byName.get(element.filenameExpression);
  if (!found) return { error: `the form has no expression named '${element.filenameExpression}'` };
  if (found.error) return { error: found.error };
  try {
    const info = wmfInfo(held.layer);
    const values = wmfReadValues(form, held);
    const dict = new WMF_A.ArcDict();
    for (const f of info.fields || []) dict.set(f.name, WMF_F.toArcade(values[f.name], f, "local"));
    const $feature = new WMF_A.ArcFeature(dict, null, true, { fields: info.fields || [] });
    const value = WMF_A.run(found.program, { $feature, $originalFeature: $feature,
      $editContext: new WMF_A.ArcDict({ editType: held.isNew ? "INSERT" : "UPDATE", editTag: "" }, true) }, { zone: "local" }).value;
    return { value: value === null || value === undefined ? null : WMF_A.toText(value) };
  } catch (e) {
    return { error: String(e.message || e).replace(/ \(line \d+\)$/, "") };
  }
}

/** An image scaled down so its longest side is at most `limit`, in its own type; any other file, or a failure, as given. */
async function wmatShrink(file, limit) {
  const FA = window.GraticulaFormAttachments;
  if (!limit || !/^image\/(jpeg|png|webp)$/i.test(file.type) || typeof createImageBitmap !== "function") return file;
  try {
    const bitmap = await createImageBitmap(file);
    const size = FA.scaled(bitmap.width, bitmap.height, limit);
    if (!size) { bitmap.close?.(); return file; }
    const canvas = document.createElement("canvas");
    canvas.width = size.width;
    canvas.height = size.height;
    canvas.getContext("2d").drawImage(bitmap, 0, 0, size.width, size.height);
    bitmap.close?.();
    const blob = await new Promise(done => canvas.toBlob(done, file.type, 0.9));
    return blob ? new File([blob], file.name, { type: file.type }) : file;
  } catch {
    return file;
  }
}

async function wmatDelete(form, uid, id) {
  const state = wmatState.get(uid);
  const held = wmIdentified.get(form.dataset.editing);
  const node = form.querySelector(`[data-wmat="${CSS.escape(uid)}"]`);
  if (!state || !held || !node) return;
  const said = node.querySelector(".wmat-says");
  const found = (state.infos || []).find(a => String(a.id) === String(id));
  const name = (found && found.name) || `attachment ${id}`;
  if (!window.confirm(`Delete ${name}? It is removed from the feature at once.`)) return;
  try {
    const answer = await wmFetch(`${wmatBase(held)}/deleteAttachments`, { method: "POST", body: new URLSearchParams({ attachmentIds: String(id), f: "json" }) });
    const result = ((answer && answer.deleteAttachmentResults) || [])[0];
    if (result && result.success === false) throw new Error((result.error && result.error.description) || "the layer did not delete it");
    state.infos = (state.infos || []).filter(a => String(a.id) !== String(id));
    said.textContent = `${name} was deleted.`;
  } catch (e) {
    said.textContent = `${name} was not deleted: ${e.message || e}`;
  }
  // Focus goes to the next file's Open, else Add, else the question (its row is gone).
  wmatDraw(form, uid);
  (node.querySelector("[data-wmat-open]") || node.querySelector("[data-wmat-add]") || said).focus?.({ preventScroll: true });
}

async function wmatOpen(form, uid, id) {
  const held = wmIdentified.get(form.dataset.editing);
  const node = form.querySelector(`[data-wmat="${CSS.escape(uid)}"]`);
  if (!held || !node) return;
  // A new tab opened now, before the read, so the browser does not take it for a pop-up; filled when the file arrives.
  const tab = window.open("", "_blank");
  try {
    // The layer can be on another server: the session token stays on this one (webmap.js's wmOwnOrigin).
    const address = `${wmatBase(held)}/attachments/${encodeURIComponent(id)}`;
    const response = await fetch(address, wmOwnOrigin(address)
      ? { headers: wmToken ? { Authorization: "Bearer " + wmToken } : {} } : { credentials: "omit" });
    if (!response.ok) throw new Error(`${response.status} ${response.statusText || ""}`.trim());
    const url = URL.createObjectURL(await response.blob());
    if (tab) tab.location.href = url; else window.location.assign(url);
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  } catch (e) {
    if (tab) tab.close();
    node.querySelector(".wmat-says").textContent = `The file could not be opened: ${e.message || e}`;
  }
}

if (typeof document !== "undefined") {
  document.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    const form = target && target.closest("form.wmf-form");
    if (!form) return;
    const add = target.closest("[data-wmat-add]");
    if (add) {
      if (add.getAttribute("aria-disabled") === "true") {
        const node = add.closest("[data-wmat]");
        if (add.title && node) node.querySelector(".wmat-says").textContent = add.title;
        return;
      }
      form.querySelector(`[data-wmat-file="${CSS.escape(add.dataset.wmatAdd)}"]`)?.click();
      return;
    }
    const open = target.closest("[data-wmat-open]");
    if (open) { wmatOpen(form, open.dataset.wmatOf, open.dataset.wmatOpen); return; }
    const del = target.closest("[data-wmat-delete]");
    if (del) wmatDelete(form, del.dataset.wmatOf, del.dataset.wmatDelete);
  });
  document.addEventListener("change", event => {
    const input = event.target instanceof HTMLInputElement && event.target.dataset.wmatFile ? event.target : null;
    const form = input && input.closest("form.wmf-form");
    if (!form || !input.files || !input.files[0]) return;
    // The card's own input listener must not take the picker for a field.
    event.stopPropagation();
    const file = input.files[0];
    input.value = "";
    form.querySelector(`[data-wmat-add="${CSS.escape(input.dataset.wmatFile)}"]`)?.focus({ preventScroll: true });
    wmatAdd(form, input.dataset.wmatFile, file);
  }, true);
  // A shown attachment question with fewer files than its minimum refuses the save, as a required field does.
  document.addEventListener("submit", event => {
    const form = event.target instanceof HTMLFormElement && event.target.matches("form.wmf-form") ? event.target : null;
    if (!form) return;
    const FA = window.GraticulaFormAttachments;
    const held = wmIdentified.get(form.dataset.editing);
    if (!held || held.isNew) return;
    let count = 0;
    let first = null;
    for (const node of form.querySelectorAll("[data-wmat]")) {
      if (node.closest("[hidden]") || node.hidden) continue;
      const state = wmatState.get(node.dataset.wmat);
      if (!state || state.unread) continue;
      const problem = FA.tooFew(state.element, FA.answering(state.element, state.infos).length);
      node.querySelector(".wmat-says").textContent = problem;
      if (!problem) continue;
      count++;
      if (!first) first = node;
    }
    if (!count) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    // The question's own line says what; the card's status only how many, so the sentence is not spoken twice.
    const said = form.querySelector("#editSays");
    if (said) said.textContent = `Not saved: ${count} ${count === 1 ? "question needs" : "questions need"} attention.`;
    const group = first.closest("details");
    if (group) group.open = true;
    (first.querySelector("[data-wmat-add]") || said)?.focus();
  }, true);
}
