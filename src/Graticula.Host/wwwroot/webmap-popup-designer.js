/*
  The Pop-up panel's elements — D-604, 2026-12-11, under ADR-110 and ADR-313 §7 (w) and (y). D-569 let the panel name
  and keep the elements of a pop-up ArcGIS Map Viewer wrote (`popupInfo.popupElements`); this file lets a reader author
  them as Map Viewer's *Configure pop-ups* does: add a text, fields, media (an image or a bar, column, line or pie
  chart), attachments, related-records or Arcade element, move it up and down, edit it, and remove it. The elements
  are held in the panel's draft and written by *Apply to this map*, after popup-elements-author.js has checked them.

  After the UX review of 2026-12-11: every fields element owns its field list — which fields, in what order, under what
  label and in what format — edited inside it, as Map Viewer's are, and switching to Elements moves the panel's shared
  table into the first fields element; a refused Apply opens the first element at fault and puts the keyboard on the
  control to mend, and lists each fault with *Go to element n*; an unapplied draft is said beside Apply and in the
  header, and closing the panel or choosing another layer asks first; on a phone an open element takes the whole
  screen, and a map click that opens the identify card folds the panel down to its heading.

  INFERRED (ADR-313 §7 (y)): ArcGIS Map Viewer applies a pop-up's changes to the map as they are made; Studio keeps
  its *Apply to this map* model and says when there is something not applied (to be put to the owner).

  wmPopupPanel, wmApplyPopup, wmDrawSaved, wmOpenTool, wmCloseTool and wmSelectLayer (webmap.js) call `wmpdMarkup`,
  `wmpdElements`, `wmpdProblems`, `wmpdRefuse`, `wmpdFocus`, `wmpdProblemsMarkup`, `wmpdDirtyText`, `wmpdDirtyLabel`, `wmpdPopup`,
  `wmpdForget`, `wmpdAnyDirty`, `wmpdMayLeave` and `wmpdLeft`; webmap-popup-panel.js calls `wmpdPopup` before it lets an
  expression be deleted. Every name here starts with `wmpd`: Studio's classic scripts share one namespace. It uses the
  map viewer's globals (wmRuntime, wmEscape, wmUserFields, WM_FILTER_TYPES, WM_NUMBER_TYPES, WM_DATE_FORMATS,
  wmLayerById, wmFetch, wmEditsIn, wmDrawSaved, wmSide, wmMap, WM_PHONE) and the panel's (wmppList, wmppRedraw, wmppSay,
  wmppEvaluate, wmppFeatureName, wmppCompileError, wmppForget).
*/
"use strict";

/** Each layer's draft of elements, by layer id; started again when the map's pop-up changes. */
const wmpdDrafts = new Map();
/** The layer whose Pop-up panel was drawn last: the one an unapplied draft belongs to. */
let wmpdShownLayer = null;
/** A related table's fields, by its address: { fields } | { pending: true } | { error }. */
const wmpdTables = new Map();

function wmpdDraft(layer) {
  const PA = window.GraticulaPopupAuthor;
  const popup = layer.popupInfo || null;
  const fields = wmUserFields((wmRuntime.get(layer) || {}).info);
  let draft = wmpdDrafts.get(layer.id);
  // A draft started before the layer's fields were known is started again once they are, if nothing was changed.
  const stale = draft && draft.unseeded && fields.length && JSON.stringify(draft.elements) === draft.baseline;
  if (!draft || draft.source !== popup || stale) {
    const elements = PA.starting(popup, fields);
    draft = {
      source: popup, elements, baseline: JSON.stringify(elements), unseeded: !fields.length,
      open: null, addKind: "text", mediaKind: "image", says: new Map(), busy: false, checked: false, tableTaken: false,
    };
    wmpdDrafts.set(layer.id, draft);
  }
  return draft;
}

/** The pop-up as the panel holds it: the map's, with the draft's elements. */
function wmpdPopup(layer) {
  return { ...(layer.popupInfo || {}), popupElements: wmpdDraft(layer).elements };
}

/** The elements Apply writes: the draft's, cleaned. */
function wmpdElements(layer) {
  return wmpdDraft(layer).elements.map(e => window.GraticulaPopupAuthor.clean(e));
}

/** After Apply, Every field again or a discard: the draft starts again from what the map now holds. */
function wmpdForget(layer) {
  wmpdDrafts.delete(layer.id);
}

/** What the layer describes for the checks: its fields, the panel's expressions, its relationships. */
function wmpdLayerFacts(layer) {
  const info = (wmRuntime.get(layer) || {}).info || {};
  const expressions = typeof wmppList === "function" ? wmppList(layer) : ((layer.popupInfo || {}).expressionInfos || []);
  return {
    info,
    fields: wmUserFields(info),
    relationships: (info.relationships || []).filter(r => r && r.id !== undefined && r.id !== null),
    expressions: expressions.filter(e => e && typeof e.name === "string"),
  };
}

/** Why the draft cannot be applied, as `{ index, media, control, text }` (popup-elements-author.js). */
function wmpdProblems(layer) {
  const facts = wmpdLayerFacts(layer);
  return window.GraticulaPopupAuthor.problems(wmpdDraft(layer).elements, {
    fieldNames: (facts.info.fields || []).map(f => f.name),
    expressionNames: facts.expressions.map(e => e.name),
    relationshipIds: facts.relationships.map(r => r.id),
    popupMediaInfos: (layer.popupInfo || {}).mediaInfos || [],
    compile: code => window.GraticulaArcade.compile(code),
  });
}

// ------------------------------------------------------------------------------------------- unapplied changes

/**
 * Whether the panel holds something Apply has not written: the elements, the expressions, or — with `controls` — a
 * control's edit.
 */
function wmpdIsDirty(layer, controls = true) {
  if (!layer) return false;
  const draft = wmpdDrafts.get(layer.id);
  if (draft && draft.source === (layer.popupInfo || null) && JSON.stringify(draft.elements) !== draft.baseline) return true;
  if (typeof wmppList === "function") {
    const was = ((layer.popupInfo || {}).expressionInfos || []).filter(e => e && typeof e.name === "string").map(e => ({ ...e }));
    if (JSON.stringify(wmppList(layer)) !== JSON.stringify(was)) return true;
  }
  if (!controls) return false;
  const panel = document.getElementById(`pop-${layer.id}`);
  return !!(panel && typeof wmEditsIn === "function" && wmEditsIn(panel).length);
}

/** Whether the open Pop-up panel has an unapplied draft. */
function wmpdAnyDirty() {
  if (typeof wmSide === "undefined" || wmSide.tool !== "popup" || !wmpdShownLayer) return false;
  return wmpdIsDirty(wmLayerById(wmpdShownLayer));
}

/**
 * The words beside Apply, as the panel is drawn. The panel in the page is the one being replaced, so its controls'
 * edits are read again once the new one is in place.
 */
function wmpdDirtyText(layer) {
  wmpdRefreshDirty();
  return wmpdDirtyLabel(layer);
}

/**
 * The marker's words, and nothing else: the refresh calls this, not wmpdDirtyText, which schedules a refresh and so
 * would schedule one for ever. Counts the panel's controls too, as the header and the discard confirm do.
 */
function wmpdDirtyLabel(layer) {
  return wmpdIsDirty(layer) ? "Unapplied changes" : "";
}

/** Says beside Apply and in the header whether the draft is applied — after the other handlers have run. */
function wmpdRefreshDirty() {
  setTimeout(() => {
    if (!wmpdShownLayer) return;
    const layer = wmLayerById(wmpdShownLayer);
    const mark = document.getElementById(`popDirty-${wmpdShownLayer}`);
    if (mark && layer) mark.textContent = wmpdDirtyLabel(layer);
    if (typeof wmDrawSaved === "function") wmDrawSaved();
  }, 0);
}

/**
 * Before the Pop-up panel closes or shows another layer: asks whether to discard an unapplied draft, and discards it
 * when the reader agrees. Answers whether to go on.
 */
function wmpdMayLeave(nextTool, nextLayerId) {
  if (typeof wmSide === "undefined" || wmSide.tool !== "popup" || !wmpdShownLayer) return true;
  if (nextTool === "popup" && nextLayerId === wmpdShownLayer) return true;
  const layer = wmLayerById(wmpdShownLayer);
  if (!layer || !wmpdIsDirty(layer)) return true;
  if (!window.confirm(`The pop-up of ${layer.title || "this layer"} has changes you have not applied. Discard them?`)) return false;
  wmpdForget(layer);
  if (typeof wmppForget === "function") wmppForget(layer);
  const panel = document.getElementById(`pop-${layer.id}`);
  if (panel && typeof wmForgetEdits === "function") wmForgetEdits(panel);
  return true;
}

/** After the Pop-up panel closes or another tool opens: the phone's full-height and folded states go with it. */
function wmpdLeft() {
  document.body.classList.remove("pd-editing", "pd-sheetdown");
  wmpdShownLayer = null;
  if (typeof wmDrawSaved === "function") setTimeout(wmDrawSaved, 0);
}

// ----------------------------------------------------------------------------------------------------- markup

const wmpdE = value => wmEscape(String(value ?? ""));

/** A labelled text input or textarea writing `prop` of element `i` (or of its media `m`). */
function wmpdText(k, i, prop, label, value, { area = false, m = null, hint = "", rows = 3, code = false } = {}) {
  const id = `pd-${k}-${i}${m === null ? "" : `-${m}`}-${prop}`;
  const data = `data-pd-prop="${prop}" data-pd-layer="${k}" data-pd-index="${i}"${m === null ? "" : ` data-pd-media="${m}"`} data-focus="${id}"`;
  const described = hint ? ` aria-describedby="${id}-hint"` : "";
  return `<label class="lkind" for="${id}">${label}</label>
    ${area ? `<textarea id="${id}" rows="${rows}"${code ? ` class="wmf-code" spellcheck="false"` : ""} ${data}${described}>${wmpdE(value)}</textarea>`
      : `<input type="text" id="${id}" value="${wmpdE(value)}" ${data}${described}>`}
    ${hint ? `<p class="lkind" id="${id}-hint">${hint}</p>` : ""}`;
}

/** A labelled select writing `prop`. */
function wmpdSelect(k, i, prop, label, options, chosen, m = null) {
  const id = `pd-${k}-${i}${m === null ? "" : `-${m}`}-${prop}`;
  return `<label class="lkind" for="${id}">${label}</label>
    <select id="${id}" data-pd-prop="${prop}" data-pd-layer="${k}" data-pd-index="${i}"${m === null ? "" : ` data-pd-media="${m}"`} data-focus="${id}">
      ${options.map(([value, text]) => `<option value="${wmpdE(value)}"${String(value) === String(chosen ?? "") ? " selected" : ""}>${wmpdE(text)}</option>`).join("")}
    </select>`;
}

/** A checkbox writing `prop` with `value`. */
function wmpdCheck(k, i, prop, value, text, checked, m = null) {
  const id = `pd-${k}-${i}${m === null ? "" : `-${m}`}-${prop}-${value}`;
  return `<label class="check"><input type="checkbox" id="${id}" data-pd-prop="${prop}" data-pd-value="${wmpdE(value)}" data-pd-layer="${k}"
    data-pd-index="${i}"${m === null ? "" : ` data-pd-media="${m}"`} data-focus="${id}"${checked ? " checked" : ""}> ${wmpdE(text)}</label>`;
}

/** The buttons that insert `{name}` into a text element's text: the layer's fields by alias, then the expressions. */
function wmpdInserts(k, i, facts) {
  const names = [...facts.fields.map(f => ({ name: f.name, text: f.alias || f.name })),
    ...facts.expressions.map(e => ({ name: `expression/${e.name}`, text: e.title || e.name }))];
  if (!names.length) return "";
  return `<p class="lkind pd-inserts">Insert: ${names.map(n => `<button type="button" class="tiny" data-pd-act="insert" data-pd-layer="${k}"
    data-pd-index="${i}" data-pd-name="${wmpdE(n.name)}" data-focus="pdIns:${k}:${i}:${wmpdE(n.name)}"
    aria-label="Insert ${wmpdE(n.text)}" title="{${wmpdE(n.name)}}">${wmpdE(n.text)}</button>`).join(" ")}</p>`;
}

/** The format controls of a fields element's row: places and a separator for a number, a format for a date. */
function wmpdFormatControls(k, i, field, format) {
  if (!field) return "";
  const n = wmpdE(field.name);
  const id = `pd-${k}-${i}-fmt-${n}`;
  const base = `data-pd-layer="${k}" data-pd-index="${i}" data-pd-value="${n}"`;
  if (WM_NUMBER_TYPES.has(field.type)) {
    const places = format && Number.isFinite(Number(format.places)) ? String(format.places) : "";
    return `<div class="pd-fmt"><label class="lkind" for="${id}-places">Decimal places</label>
      <select id="${id}-places" data-pd-prop="fPlaces" ${base} data-focus="${id}-places">
        <option value=""${places === "" ? " selected" : ""}>Default</option>
        ${[0, 1, 2, 3, 4].map(p => `<option value="${p}"${places === String(p) ? " selected" : ""}>${p}</option>`).join("")}
      </select>
      <label class="check"><input type="checkbox" id="${id}-sep" data-pd-prop="fSep" ${base} data-focus="${id}-sep"${
        format && format.digitSeparator ? " checked" : ""}> 1,000 separator</label></div>`;
  }
  if (field.type === "esriFieldTypeDate") {
    const chosen = (format && format.dateFormat) || "";
    return `<div class="pd-fmt"><label class="lkind" for="${id}-date">Date format</label>
      <select id="${id}-date" data-pd-prop="fDate" ${base} data-focus="${id}-date">
        <option value=""${chosen ? "" : " selected"}>Default (12/21/1997 6:00 PM)</option>
        ${WM_DATE_FORMATS.map(([key, shown]) => `<option value="${key}"${chosen === key ? " selected" : ""}>${shown}</option>`).join("")}
      </select></div>`;
  }
  return "";
}

/** A fields element's own list: the shown rows in order, each with its label, format and Up/Down; then the rest. */
function wmpdFieldsEditor(k, i, element, facts) {
  const choices = [...facts.fields.map(f => ({ name: f.name, text: f.alias || f.name, field: f })),
    ...facts.expressions.map(e => ({ name: `expression/${e.name}`, text: `${e.title || e.name} (expression)`,
      field: { name: `expression/${e.name}`, type: e.returnType === "number" ? "esriFieldTypeDouble" : "esriFieldTypeString" } }))];
  const byName = new Map(choices.map(c => [c.name.toLowerCase(), c]));
  const rows = (element.fieldInfos || []).filter(f => f && f.fieldName && f.visible !== false);
  const shownNames = new Set(rows.map(f => String(f.fieldName).toLowerCase()));
  const shown = rows.map((f, r) => {
    const c = byName.get(String(f.fieldName).toLowerCase()) || { name: f.fieldName, text: f.fieldName, field: null };
    const n = wmpdE(c.name);
    return `<li class="pd-frow">
      ${wmpdCheck(k, i, "field", c.name, c.text, true)}
      <label class="lkind" for="pd-${k}-${i}-lbl-${n}">Label</label>
      <input type="text" id="pd-${k}-${i}-lbl-${n}" data-pd-prop="fLabel" data-pd-layer="${k}" data-pd-index="${i}" data-pd-value="${n}"
        data-focus="pd-${k}-${i}-lbl-${n}" value="${wmpdE(f.label || c.text)}">
      ${wmpdFormatControls(k, i, c.field, f.format)}
      <div class="pd-acts">
        <button type="button" class="tiny" data-pd-act="fUp" data-pd-layer="${k}" data-pd-index="${i}" data-pd-value="${n}"
          data-focus="pdFUp:${k}:${i}:${n}" aria-disabled="${r === 0}" aria-label="Move ${wmpdE(c.text)} up">Up</button>
        <button type="button" class="tiny" data-pd-act="fDown" data-pd-layer="${k}" data-pd-index="${i}" data-pd-value="${n}"
          data-focus="pdFDown:${k}:${i}:${n}" aria-disabled="${r === rows.length - 1}" aria-label="Move ${wmpdE(c.text)} down">Down</button>
      </div></li>`;
  }).join("");
  const rest = choices.filter(c => !shownNames.has(c.name.toLowerCase()))
    .map(c => `<li class="pd-frow pd-off">${wmpdCheck(k, i, "field", c.name, c.text, false)}</li>`).join("");
  return `<fieldset class="pd-sub"><legend>Fields, in the order shown</legend>
      ${shown || rest ? `<ul class="pd-fields">${shown}${rest}</ul>` : `<p class="lkind">This layer has no fields to show.</p>`}
    </fieldset>`;
}

/** One media of a media element: its kind, its words, and its address or its fields. */
function wmpdMediaMarkup(k, i, m, media, count, facts) {
  const PA = window.GraticulaPopupAuthor;
  const value = media.value || {};
  const numbers = facts.fields.filter(f => WM_FILTER_TYPES[f.type] === "number");
  const name = PA.MEDIA_NAMES[media.type] || media.type;
  const body = media.type === "image"
    ? wmpdText(k, i, "mSource", "Image address — https://…, or a field in braces", value.sourceURL, { m, hint: "Shown only when it starts with http:// or https://." })
      + wmpdText(k, i, "mLink", "Opens when the image is clicked (optional)", value.linkURL, { m })
      + wmpdText(k, i, "mAlt", "Alternative text — what the image shows", media.altText, { m })
    : PA.MEDIA_TYPES.includes(media.type)
      ? `<fieldset class="pd-sub"><legend>Fields the chart shows</legend>
          ${numbers.length ? numbers.map(f => wmpdCheck(k, i, "mField", f.name, f.alias || f.name, (value.fields || []).includes(f.name), m)).join("")
            : `<p class="lkind">This layer has no number fields to chart.</p>`}</fieldset>
        ${wmpdSelect(k, i, "mNormalize", "Divide each value by", [["", "Nothing"], ...numbers.map(f => [f.name, f.alias || f.name])], value.normalizeField, m)}`
      : `<p class="lkind">A ${wmpdE(media.type)} is kept as it is.</p>`;
  return `<li class="pd-media"><fieldset class="pd-sub"><legend>${wmpdE(`${m + 1}. ${name}`)}</legend>
      ${PA.MEDIA_TYPES.includes(media.type) ? wmpdSelect(k, i, "mType", "Kind", PA.MEDIA_TYPES.map(t => [t, PA.MEDIA_NAMES[t]]), media.type, m) : ""}
      ${wmpdText(k, i, "mTitle", "Title", media.title, { m })}
      ${wmpdText(k, i, "mCaption", "Caption", media.caption, { m })}
      ${body}
      <div class="pd-acts">
        <button type="button" class="tiny" data-pd-act="mUp" data-pd-layer="${k}" data-pd-index="${i}" data-pd-media="${m}"
          data-focus="pdMUp:${k}:${i}:${m}" data-focus-fallback="pdMDown:${k}:${i}:${m}" aria-disabled="${m === 0}"
          aria-label="Move ${wmpdE(name)} ${m + 1} up">Up</button>
        <button type="button" class="tiny" data-pd-act="mDown" data-pd-layer="${k}" data-pd-index="${i}" data-pd-media="${m}"
          data-focus="pdMDown:${k}:${i}:${m}" data-focus-fallback="pdMUp:${k}:${i}:${m}" aria-disabled="${m === count - 1}"
          aria-label="Move ${wmpdE(name)} ${m + 1} down">Down</button>
        <button type="button" class="tiny danger" data-pd-act="mRemove" data-pd-layer="${k}" data-pd-index="${i}" data-pd-media="${m}"
          data-focus="pdMRemove:${k}:${i}:${m}" aria-label="Remove ${wmpdE(name)} ${m + 1}">Remove</button>
      </div></fieldset></li>`;
}

/** The address of a relationship's related table. */
function wmpdRelatedTableUrl(layer, relation) {
  return `${String(layer.url || "").replace(/\/\d+\/?$/, "")}/${relation.relatedTableId}`;
}

/** The related table's fields, read once; the open editor is drawn again when they arrive. */
function wmpdRelatedFields(layer, relation) {
  if (!relation || relation.relatedTableId === undefined || relation.relatedTableId === null) return { error: "the relationship names no related table" };
  const url = wmpdRelatedTableUrl(layer, relation);
  const kept = wmpdTables.get(url);
  if (kept) return kept;
  wmpdTables.set(url, { pending: true });
  wmFetch(`${url}?f=json`).then(d => ({ fields: ((d && d.fields) || []).filter(f => f && f.name) }), e => ({ error: e.message || String(e) }))
    .then(said => {
      wmpdTables.set(url, said);
      const active = document.activeElement;
      wmppRedraw(active && active.dataset ? active.dataset.focus || null : null);
    });
  return { pending: true };
}

/** The relationship element's sort: a field of the related table, ascending or descending. */
function wmpdOrderControls(layer, k, i, element, facts) {
  const relation = facts.relationships.find(r => String(r.id) === String(element.relationshipId));
  if (!relation) return "";
  const said = wmpdRelatedFields(layer, relation);
  if (said.pending) return `<p class="lkind" role="status" aria-live="polite">Reading the related table's fields…</p>`;
  if (said.error) return `<p class="lkind">The related table's fields could not be read: ${wmpdE(said.error)}</p>`;
  const first = (Array.isArray(element.orderByFields) ? element.orderByFields : [])[0] || {};
  return wmpdSelect(k, i, "orderField", "Sort the records by", [["", "As the table returns them"], ...said.fields.map(f => [f.name, f.alias || f.name])], first.field || "")
    + (first.field ? wmpdSelect(k, i, "orderDir", "Order", [["asc", "Ascending"], ["desc", "Descending"]], String(first.order || "asc").toLowerCase()) : "");
}

/** The property editor of element `i`. */
function wmpdEditor(layer, k, i, element, facts) {
  const PA = window.GraticulaPopupAuthor;
  const draft = wmpdDraft(layer);
  const heading = (element.type === "text" || element.type === "expression") ? ""
    : wmpdText(k, i, "title", "Title (optional)", element.title) + wmpdText(k, i, "description", "Description (optional)", element.description);
  let body = "";
  switch (element.type) {
    case "text":
      // D-619: a rich-text editor over the same property; its HTML view is the textarea this used to be.
      if (typeof wmrtMarkup === "function") {
        const id = `pd-${k}-${i}-text`;
        const area = `<label class="lkind" for="${id}">The text as HTML</label>
          <textarea id="${id}" rows="6" class="wmf-code" spellcheck="false" data-pd-prop="text" data-pd-layer="${k}" data-pd-index="${i}"
            data-focus="${id}">${wmpdE(element.text)}</textarea>`;
        body = wmrtMarkup(id, "Text — a field in braces is its value", element.text, area,
          "What a pop-up does not draw — scripts, styles, colors set by a page you paste from — is removed. Edit HTML shows the text as HTML.",
          window.GraticulaPopupElements.sanitize) + wmpdInserts(k, i, facts);
      } else {
        body = wmpdText(k, i, "text", "Text — a field in braces is its value", element.text,
          { area: true, rows: 5, hint: "Basic HTML is allowed. Scripts and styles are removed." }) + wmpdInserts(k, i, facts);
      }
      break;
    case "fields":
      body = wmpdFieldsEditor(k, i, element, facts);
      break;
    case "media": {
      const list = Array.isArray(element.mediaInfos) ? element.mediaInfos : null;
      body = list
        ? `${list.length ? `<ol class="pd-medialist">${list.map((m, n) => wmpdMediaMarkup(k, i, n, m, list.length, facts)).join("")}</ol>`
            : `<p class="lkind">No image or chart yet.</p>`}
          <div class="row pd-add">
            ${wmpdSelect(k, i, "mediaKind", "Add", PA.MEDIA_TYPES.map(t => [t, PA.MEDIA_NAMES[t]]), draft.mediaKind)}
            <button type="button" class="tiny" data-pd-act="mAdd" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdMAdd:${k}:${i}">Add media</button>
          </div>`
        : `<p class="lkind">It shows the pop-up's own ${((layer.popupInfo || {}).mediaInfos || []).length} media.</p>
          <button type="button" class="tiny" data-pd-act="mOwn" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdMOwn:${k}:${i}">Give it media of its own</button>`;
      break;
    }
    case "attachments": {
      const types = new Set((element.attachmentTypes || []).map(t => String(t).toLowerCase()));
      body = wmpdSelect(k, i, "displayType", "Show them as",
        [["auto", "Chosen by the viewer"], ["preview", "Previews"], ["carousel", "A carousel"], ["list", "A list"]], element.displayType || "auto")
        + wmpdText(k, i, "keywords", "Only with these keywords (optional, separated by commas)", (element.attachmentKeywords || []).join(", "),
          { hint: "A file is shown when one of its keywords is one of these, exactly." })
        + `<fieldset class="pd-sub"><legend>Only of these kinds (none ticked: every kind)</legend>
            ${PA.ATTACHMENT_TYPES.map(t => wmpdCheck(k, i, "attType", t, PA.ATTACHMENT_TYPE_NAMES[t] || t, types.has(t))).join("")}</fieldset>`
        + (facts.info.hasAttachments === false ? `<p class="lkind">This layer has no attachments, so the element shows none.</p>` : "");
      break;
    }
    case "relationship":
      body = facts.relationships.length
        ? wmpdSelect(k, i, "relationshipId", "Relationship",
            [...(facts.relationships.some(r => String(r.id) === String(element.relationshipId)) ? [] : [["", "Choose one"]]),
              ...facts.relationships.map(r => [r.id, r.name || `Relationship ${r.id}`])], element.relationshipId)
          + `<label class="lkind" for="pd-${k}-${i}-displayCount">How many records to show</label>
            <input type="number" min="1" max="50" step="1" id="pd-${k}-${i}-displayCount" data-pd-prop="displayCount" data-pd-layer="${k}"
              data-pd-index="${i}" data-focus="pd-${k}-${i}-displayCount" value="${wmpdE(element.displayCount ?? 3)}">`
          + wmpdOrderControls(layer, k, i, element, facts)
        : `<p class="lkind">This layer has no relationships. Remove the element, or publish the layer with one.</p>`;
      break;
    case "expression": {
      const info = element.expressionInfo || {};
      const said = draft.says.get(i) || { text: "", bad: false };
      body = wmpdText(k, i, "exprTitle", "Title — what the pop-up calls it", info.title)
        + wmpdText(k, i, "exprCode", "Arcade expression — it returns a dictionary describing a text, fields or media element", info.expression,
          { area: true, rows: 6, code: true, hint: "For example: return { type: 'text', text: 'Built in ' + $feature.year };" })
        + `<div class="row"><button type="button" class="tiny" data-pd-act="test" data-pd-layer="${k}" data-pd-index="${i}"
            data-focus="pdTest:${k}:${i}" aria-disabled="${draft.busy ? "true" : "false"}">Test on a feature</button></div>
          <p class="lsnote pp-says${said.bad ? " bad" : ""}" id="pdSays-${k}-${i}" role="status" aria-live="polite">${wmpdE(said.text)}</p>`;
      break;
    }
    default:
      body = `<p class="lkind">Studio keeps this element as it is; it can be moved or removed.</p>`;
  }
  return `<div class="pd-editor" role="group" aria-label="${wmpdE(`Edit ${PA.describe(element, i)}`)}">${heading}${body}
      <div class="row"><button type="button" class="tiny" data-pd-act="done" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdDone:${k}:${i}">Done</button></div>
    </div>`;
}

/** The Content choice's elements part: the ordered list, each element's editor, and Add. */
function wmpdMarkup(layer, run, k) {
  const PA = window.GraticulaPopupAuthor;
  if (!PA) return "";
  wmpdShownLayer = layer.id;
  const draft = wmpdDraft(layer);
  const facts = wmpdLayerFacts(layer);
  const list = draft.elements;
  const kinds = PA.ADDABLE.filter(kind => kind !== "relationship" || facts.relationships.length);
  const fromMapViewer = window.GraticulaPopupElements && window.GraticulaPopupElements.usesElements(layer.popupInfo);
  // On a phone an open element takes the screen (UX review of 2026-12-11), unless a map click folded the panel down.
  document.body.classList.toggle("pd-editing", draft.open !== null && !document.body.classList.contains("pd-sheetdown"));
  return `<div class="popelementspart">
    <p class="lkind">${fromMapViewer ? "The pop-up's elements, shown in this order." : "Build the pop-up from elements, shown in this order."}
      Apply writes them as ArcGIS Map Viewer does.</p>
    ${list.length ? `<ol class="pd-list">${list.map((element, i) => {
      const name = PA.describe(element, i).replace(/^\d+\. /, "");
      return `<li${draft.open === i ? ` class="pd-on"` : ""}>
        <div class="pd-row"><span class="pd-name" id="pdName-${k}-${i}">${wmpdE(PA.describe(element, i))}</span>
        <span class="pd-acts">
          <button type="button" class="tiny" data-pd-act="up" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdUp:${k}:${i}"
            data-focus-fallback="pdDown:${k}:${i}" aria-disabled="${i === 0}" aria-label="Move ${wmpdE(name)} up">Up</button>
          <button type="button" class="tiny" data-pd-act="down" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdDown:${k}:${i}"
            data-focus-fallback="pdUp:${k}:${i}" aria-disabled="${i === list.length - 1}" aria-label="Move ${wmpdE(name)} down">Down</button>
          <button type="button" class="tiny" data-pd-act="edit" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdEdit:${k}:${i}"
            aria-expanded="${draft.open === i}" aria-label="Edit ${wmpdE(name)}">Edit</button>
          <button type="button" class="tiny danger" data-pd-act="remove" data-pd-layer="${k}" data-pd-index="${i}" data-focus="pdRemove:${k}:${i}"
            aria-label="Remove ${wmpdE(name)}">Remove</button>
        </span></div>
        ${draft.open === i ? wmpdEditor(layer, k, i, element, facts) : ""}</li>`;
    }).join("")}</ol>` : `<p class="lkind">No elements yet. Add one.</p>`}
    <div class="row pd-add">
      <label class="lkind" for="pdKind-${k}">Add an element</label>
      <select id="pdKind-${k}" data-pd-prop="addKind" data-pd-layer="${k}" data-pd-index="-1" data-focus="pdKind:${k}">
        ${kinds.map(kind => `<option value="${kind}"${draft.addKind === kind ? " selected" : ""}>${wmpdE(PA.KIND_NAMES[kind])}</option>`).join("")}
      </select>
      <button type="button" class="tiny" data-pd-act="add" data-pd-layer="${k}" data-focus="pdAdd:${k}">Add</button>
    </div>
  </div>`;
}

/** What Apply refused, under its sentence: each fault with a button that goes to it. Empty until Apply was tried. */
function wmpdProblemsMarkup(layer, k) {
  const draft = wmpdDrafts.get(layer.id);
  if (!draft || !draft.checked) return "";
  const mode = (document.querySelector(`input[name="popMode-${CSS.escape(layer.id)}"]:checked`) || {}).value;
  if (mode && mode !== "elements") return "";
  const problems = wmpdProblems(layer);
  if (!problems.length) return "";
  return `<ul class="pd-problems" aria-label="What to mend before Apply">${problems.map((p, n) => `<li><span id="pdProb-${k}-${n}">${wmpdE(p.text)}</span>
      <button type="button" class="tiny" data-pd-act="goto" data-pd-layer="${k}" data-pd-index="${p.index}" data-pd-media="${p.media ?? ""}"
        data-pd-control="${wmpdE(p.control || "")}" data-focus="pdGoto:${k}:${n}" aria-describedby="pdProb-${k}-${n}">${
        p.index >= 0 ? `Go to element ${p.index + 1}` : "Go to Add an element"}</button></li>`).join("")}</ul>`;
}

/** The selectors of the control a fault is mended in, the best first. */
function wmpdControlSelector(k, p) {
  const i = p.index;
  const m = p.media;
  const at = `#layerTool`;
  if (i < 0) return `${at} [data-focus="pdKind:${CSS.escape(k)}"]`;
  const media = m === null || m === undefined || m === "" ? "" : `-${m}`;
  switch (p.control) {
    case "field": return `${at} [data-pd-prop="field"][data-pd-index="${i}"]`;
    case "mField": return [`${at} [data-pd-prop="mField"][data-pd-index="${i}"][data-pd-media="${m}"]`, `${at} [data-focus="pd-${CSS.escape(k)}-${i}${media}-mNormalize"]`];
    case "mOwn": return `${at} [data-focus="pdMOwn:${CSS.escape(k)}:${i}"]`;
    case "remove": return `${at} [data-focus="pdRemove:${CSS.escape(k)}:${i}"]`;
    case "add": return `${at} [data-focus="pdKind:${CSS.escape(k)}"]`;
    default: return [`${at} [data-focus="pd-${CSS.escape(k)}-${i}${media}-${CSS.escape(p.control || "")}"]`, `${at} [data-focus="pdEdit:${CSS.escape(k)}:${i}"]`];
  }
}

/** Apply refused: opens the first element at fault and answers the selector of the control to mend. */
function wmpdRefuse(layer, problems) {
  const draft = wmpdDraft(layer);
  draft.checked = true;
  const first = problems[0];
  if (!first) return null;
  if (first.index >= 0) draft.open = first.index;
  return wmpdControlSelector(layer.id, first);
}

/** Puts the keyboard on the first control the selectors name, tried in order, after the redraw. */
function wmpdFocus(selectors) {
  if (!selectors) return;
  const target = [].concat(selectors).map(s => document.querySelector(s)).find(Boolean);
  if (target) {
    target.focus();
    if (typeof target.scrollIntoView === "function") target.scrollIntoView({ block: "nearest" });
  }
}

/** Redraws with focus on `focus`, then says `text` under the panel's Apply button. */
function wmpdRedraw(layer, focus, text = "") {
  wmppRedraw(focus);
  if (text) wmppSay(layer, text);
}

/** The answer of an Arcade element's test, as a sentence. */
async function wmpdTest(layer, element) {
  const PA = window.GraticulaPopupArcade;
  const ran = await wmppEvaluate(layer, { popupElements: [element] });
  if (!ran) return { text: "The layer has no feature to test on.", bad: true };
  const { held, result } = ran;
  const name = wmppFeatureName(held);
  const key = PA.elementKey(0);
  if (result.errors.has(key)) return { text: `On ${name}: ${PA.readerNote(result.errors.get(key).message, result.errors.get(key).failedLayer)}`, bad: true };
  if (result.pending.has(key)) return { text: `On ${name}: it reads more layers than a test reads.`, bad: true };
  let answer;
  try {
    answer = PA.elementValue(result.values.get(key));
  } catch (e) {
    return { text: `On ${name}: ${e.message || e}`, bad: true };
  }
  if (answer.type === "text") {
    const plain = String(answer.text ?? "").replace(/<[^>]*>/g, "").replace(/\s+/g, " ").trim();
    return { text: `On ${name} it answers a text element: ${JSON.stringify(plain.length > 120 ? `${plain.slice(0, 119)}…` : plain)}.`, bad: false };
  }
  if (answer.type === "fields") {
    const n = (answer.fieldInfos || []).length || Object.keys(answer.attributes || {}).length;
    return { text: `On ${name} it answers a fields element of ${n} row${n === 1 ? "" : "s"}.`, bad: false };
  }
  const n = (answer.mediaInfos || []).length;
  return { text: `On ${name} it answers a media element of ${n} image${n === 1 ? "" : "s"} or chart${n === 1 ? "" : "s"}.`, bad: false };
}

// ----------------------------------------------------------------------------------------------------- events

function wmpdOnClick(event) {
  const button = event.target instanceof Element ? event.target.closest("[data-pd-act]") : null;
  if (!button) return;
  const layer = wmLayerById(button.dataset.pdLayer);
  if (!layer) return;
  if (button.getAttribute("aria-disabled") === "true" && button.dataset.pdAct !== "test") return;
  const PA = window.GraticulaPopupAuthor;
  const draft = wmpdDraft(layer);
  const k = layer.id;
  const list = draft.elements;
  const i = Number(button.dataset.pdIndex);
  const m = Number(button.dataset.pdMedia);
  const element = list[i];
  const label = n => PA.describe(list[n], n).replace(/^\d+\. /, "");
  switch (button.dataset.pdAct) {
    case "add": {
      const kind = draft.addKind || "text";
      let fresh;
      const facts = wmpdLayerFacts(layer);
      try {
        fresh = PA.blank(kind, { relationships: facts.relationships });
      } catch (e) {
        wmppSay(layer, e.message || String(e), true);
        break;
      }
      // A new fields element owns its list from the start: every field of the layer, as Map Viewer's does.
      if (kind === "fields") fresh.fieldInfos = facts.fields.map(f => ({ fieldName: f.name, label: f.alias || f.name, visible: true }));
      list.push(fresh);
      draft.open = list.length - 1;
      const n = list.length - 1;
      const first = { text: `pd-${k}-${n}-text`, fields: `pd-${k}-${n}-title`, media: `pdMAdd:${k}:${n}`, attachments: `pd-${k}-${n}-title`,
        relationship: `pd-${k}-${n}-title`, expression: `pd-${k}-${n}-exprTitle` }[kind];
      wmpdRedraw(layer, first, `${label(n)} was added as element ${n + 1}. Apply to this map to use it.`);
      break;
    }
    case "up":
    case "down": {
      if (!element) break;
      const to = PA.move(list, i, button.dataset.pdAct === "up" ? -1 : 1);
      if (to === i) break;
      if (draft.open === i) draft.open = to;
      else if (draft.open === to) draft.open = i;
      // The focus stays on the button pressed, which follows the element — aria-disabled at an end, so a second press
      // does nothing rather than send it back.
      wmpdRedraw(layer, `${button.dataset.pdAct === "up" ? "pdUp" : "pdDown"}:${k}:${to}`,
        `${label(to)} is now element ${to + 1} of ${list.length}.`);
      break;
    }
    case "edit":
      draft.open = draft.open === i ? null : i;
      wmpdRedraw(layer, `pdEdit:${k}:${i}`);
      break;
    case "done":
      draft.open = null;
      wmpdRedraw(layer, `pdEdit:${k}:${i}`);
      break;
    case "goto": {
      const p = { index: i, media: button.dataset.pdMedia === "" ? null : m, control: button.dataset.pdControl };
      if (i >= 0) draft.open = i;
      wmppRedraw(null);
      wmpdFocus(wmpdControlSelector(k, p));
      break;
    }
    case "remove": {
      if (!element) break;
      const name = label(i);
      list.splice(i, 1);
      if (draft.open === i) draft.open = null;
      else if (typeof draft.open === "number" && draft.open > i) draft.open--;
      draft.says.clear();
      const next = list.length ? Math.min(i, list.length - 1) : null;
      wmpdRedraw(layer, next === null ? `pdKind:${k}` : `pdRemove:${k}:${next}`,
        `${name} was removed. Apply to this map to remove it from the pop-up.`);
      break;
    }
    case "insert": {
      const area = document.getElementById(`pd-${k}-${i}-text`);
      if (!element || !area) break;
      const token = `{${button.dataset.pdName}}`;
      // The rich editor takes it at its caret, and writes the textarea itself (D-619).
      if (typeof wmrtInsert === "function" && wmrtInsert(area.id, token)) break;
      const start = area.selectionStart ?? area.value.length;
      const end = area.selectionEnd ?? start;
      area.value = area.value.slice(0, start) + token + area.value.slice(end);
      area.defaultValue = area.value;
      element.text = area.value;
      area.focus();
      area.setSelectionRange(start + token.length, start + token.length);
      break;
    }
    case "fUp":
    case "fDown": {
      if (!element) break;
      const name = button.dataset.pdValue;
      if (!PA.moveField(element, name, button.dataset.pdAct === "fUp" ? -1 : 1)) break;
      const rows = (element.fieldInfos || []).filter(f => f && f.visible !== false);
      const at = rows.findIndex(f => String(f.fieldName).toLowerCase() === String(name).toLowerCase());
      wmpdRedraw(layer, `${button.dataset.pdAct === "fUp" ? "pdFUp" : "pdFDown"}:${k}:${i}:${name}`,
        `${(rows[at] || {}).label || name} is now field ${at + 1} of ${rows.length}.`);
      break;
    }
    case "mOwn":
      if (!element) break;
      element.mediaInfos = [];
      wmpdRedraw(layer, `pdMAdd:${k}:${i}`);
      break;
    case "mAdd": {
      if (!element) break;
      if (!Array.isArray(element.mediaInfos)) element.mediaInfos = [];
      element.mediaInfos.push(PA.blankMedia(draft.mediaKind || "image"));
      const n = element.mediaInfos.length - 1;
      wmpdRedraw(layer, `pd-${k}-${i}-${n}-mTitle`, `${PA.MEDIA_NAMES[element.mediaInfos[n].type]} ${n + 1} was added to element ${i + 1}.`);
      break;
    }
    case "mUp":
    case "mDown": {
      if (!element || !Array.isArray(element.mediaInfos)) break;
      const to = PA.move(element.mediaInfos, m, button.dataset.pdAct === "mUp" ? -1 : 1);
      if (to === m) break;
      const last = element.mediaInfos.length - 1;
      wmpdRedraw(layer, `${button.dataset.pdAct === "mUp" ? "pdMUp" : "pdMDown"}:${k}:${i}:${to}`,
        `${PA.MEDIA_NAMES[element.mediaInfos[to].type] || "The media"} is now ${to + 1} of ${last + 1} in element ${i + 1}.`);
      break;
    }
    case "mRemove": {
      if (!element || !Array.isArray(element.mediaInfos)) break;
      const [gone] = element.mediaInfos.splice(m, 1);
      const left = element.mediaInfos.length;
      wmpdRedraw(layer, left ? `pdMRemove:${k}:${i}:${Math.min(m, left - 1)}` : `pdMAdd:${k}:${i}`,
        `${PA.MEDIA_NAMES[gone.type] || "The media"} ${m + 1} was removed from element ${i + 1}.`);
      break;
    }
    case "test": {
      if (!element || draft.busy) break;
      const refused = wmppCompileError(String(((element.expressionInfo || {}).expression) ?? "").trim());
      const show = (text, bad) => {
        draft.says.set(i, { text, bad });
        const says = document.getElementById(`pdSays-${k}-${i}`);
        if (says) { says.textContent = text; says.classList.toggle("bad", bad); }
      };
      if (refused) { show(refused, true); break; }
      draft.busy = true;
      button.setAttribute("aria-disabled", "true");
      show("Testing…", false);
      wmpdTest(layer, PA.clean(element)).catch(e => ({ text: `The test could not run: ${e.message || e}`, bad: true })).then(({ text, bad }) => {
        draft.busy = false;
        show(text, bad);
        const again = document.querySelector(`#layerTool [data-pd-act="test"][data-pd-layer="${CSS.escape(k)}"][data-pd-index="${i}"]`);
        if (again) again.setAttribute("aria-disabled", "false");
      });
      break;
    }
    default:
  }
  wmpdRefreshDirty();
}

/** A fields element's row format, read from its controls. */
function wmpdReadRowFormat(k, i, name) {
  const id = `pd-${k}-${i}-fmt-${name}`;
  const places = document.getElementById(`${id}-places`);
  if (places) {
    const separator = !!(document.getElementById(`${id}-sep`) || {}).checked;
    if (places.value === "" && !separator) return null;
    return { ...(places.value === "" ? {} : { places: Number(places.value) }), digitSeparator: separator };
  }
  const date = document.getElementById(`${id}-date`);
  return date && date.value ? { dateFormat: date.value } : null;
}

/**
 * Switching a pop-up without elements to Elements moves the panel's shared field table — with what the reader has
 * changed in it and not applied — into the first fields element, which owns its list from then on.
 */
function wmpdTakeTable(layer, panel) {
  const draft = wmpdDraft(layer);
  const PE = window.GraticulaPopupElements;
  if (draft.tableTaken || (PE && PE.usesElements(layer.popupInfo))) return;
  const target = draft.elements.find(e => e.type === "fields");
  if (!target) return;
  const rows = [...panel.querySelectorAll("[data-pop-field]")].filter(box => box.checked).map(box => {
    const name = box.dataset.popField;
    const format = typeof wmReadFormat === "function" ? wmReadFormat(panel, name) : null;
    return { fieldName: name, label: (panel.querySelector(`[data-pop-label="${CSS.escape(name)}"]`) || {}).value || name, visible: true, ...(format ? { format } : {}) };
  });
  if (rows.length) target.fieldInfos = rows;
  draft.tableTaken = true;
  const part = panel.querySelector(".popelementspart");
  if (part) part.outerHTML = wmpdMarkup(layer, wmRuntime.get(layer), layer.id);
}

/** A typed or chosen property, written into the draft at once; the control's drawn value follows it. */
function wmpdOnInput(event) {
  const t = event.target;
  if (t instanceof HTMLInputElement && t.type === "radio" && /^popMode-/.test(t.name) && t.checked && event.type === "change") {
    const layer = wmLayerById(t.name.slice("popMode-".length));
    const panel = t.closest(".lstyle");
    if (layer && panel && t.value === "elements") wmpdTakeTable(layer, panel);
    wmpdRefreshDirty();
    return;
  }
  if (!(t instanceof HTMLElement) || !t.dataset.pdProp) {
    if (t instanceof HTMLElement && t.closest(".lstyle[id^='pop-']")) wmpdRefreshDirty();
    return;
  }
  // A typed value was written by its input event; the change event a blur sends after it — as when a confirmation to
  // discard the draft takes the focus — would write it again into a draft started afresh.
  if (event.type === "change" && (t instanceof HTMLTextAreaElement || (t instanceof HTMLInputElement && t.type !== "checkbox" && t.type !== "radio"))) return;
  if (!t.isConnected) return;
  const layer = wmLayerById(t.dataset.pdLayer);
  if (!layer) return;
  const PA = window.GraticulaPopupAuthor;
  const draft = wmpdDraft(layer);
  const k = layer.id;
  const i = Number(t.dataset.pdIndex);
  const element = draft.elements[i];
  const prop = t.dataset.pdProp;
  const media = element && Array.isArray(element.mediaInfos) ? element.mediaInfos[Number(t.dataset.pdMedia)] : null;
  let redraw = null;
  // What is typed is the draft's now: a redraw draws it as the control's own value, so it is not taken for an edit.
  if ("defaultValue" in t && t.type !== "checkbox" && t.type !== "radio") t.defaultValue = t.value;
  if (t instanceof HTMLSelectElement) for (const o of t.options) o.defaultSelected = o.selected;
  if (t.type === "checkbox" || t.type === "radio") {
    if (event.type !== "change") return;
    if (t.type === "checkbox") t.defaultChecked = t.checked;
    else for (const r of document.querySelectorAll(`input[type=radio][name="${CSS.escape(t.name)}"]`)) r.defaultChecked = r.checked;
  }
  if (prop === "addKind") { draft.addKind = t.value; return; }
  if (prop === "mediaKind") { draft.mediaKind = t.value; return; }
  if (!element) return;
  switch (prop) {
    case "text": case "description":
      element[prop] = t.value;
      break;
    case "title":
      element.title = t.value;
      break;
    case "exprTitle": case "exprCode":
      element.expressionInfo = { returnType: "dictionary", ...(element.expressionInfo || {}) };
      element.expressionInfo[prop === "exprTitle" ? "title" : "expression"] = t.value;
      if (draft.says.has(i)) {
        draft.says.delete(i);
        const says = document.getElementById(`pdSays-${k}-${i}`);
        if (says) says.textContent = "";
      }
      break;
    case "displayType":
      element.displayType = t.value;
      break;
    case "keywords":
      element.attachmentKeywords = PA.listOf(t.value);
      break;
    case "attType": {
      const kinds = new Set(element.attachmentTypes || []);
      if (t.checked) kinds.add(t.dataset.pdValue); else kinds.delete(t.dataset.pdValue);
      element.attachmentTypes = PA.ATTACHMENT_TYPES.filter(x => kinds.has(x));
      break;
    }
    case "relationshipId": {
      const relation = wmpdLayerFacts(layer).relationships.find(r => String(r.id) === t.value);
      element.relationshipId = relation ? relation.id : null;
      delete element.orderByFields;
      redraw = t.dataset.focus;
      break;
    }
    case "displayCount": {
      const n = Number(t.value);
      element.displayCount = Number.isInteger(n) && n > 0 ? n : t.value;
      break;
    }
    case "orderField": {
      const was = (Array.isArray(element.orderByFields) ? element.orderByFields : [])[0] || {};
      if (t.value) element.orderByFields = [{ field: t.value, order: was.order === "desc" ? "desc" : "asc" }];
      else delete element.orderByFields;
      if (!!t.value !== !!was.field) redraw = t.dataset.focus;
      break;
    }
    case "orderDir": {
      const was = (Array.isArray(element.orderByFields) ? element.orderByFields : [])[0];
      if (was) was.order = t.value === "desc" ? "desc" : "asc";
      break;
    }
    case "field": {
      const facts = wmpdLayerFacts(layer);
      const name = t.dataset.pdValue;
      const field = facts.fields.find(f => f.name === name);
      const expression = facts.expressions.find(e => `expression/${e.name}` === name);
      PA.toggleField(element, name, t.checked, field ? (field.alias || field.name) : expression ? (expression.title || expression.name) : name);
      redraw = t.dataset.focus;
      break;
    }
    case "fLabel":
      PA.setFieldProperty(element, t.dataset.pdValue, "label", t.value);
      break;
    case "fPlaces": case "fSep": case "fDate":
      PA.setFieldProperty(element, t.dataset.pdValue, "format", wmpdReadRowFormat(k, i, t.dataset.pdValue));
      break;
    case "mType":
      if (!media) return;
      element.mediaInfos[Number(t.dataset.pdMedia)] = PA.retypeMedia(media, t.value);
      redraw = t.dataset.focus;
      break;
    case "mTitle": if (media) media.title = t.value; break;
    case "mCaption": if (media) media.caption = t.value; break;
    case "mAlt": if (media) media.altText = t.value; break;
    case "mSource": if (media) media.value = { ...(media.value || {}), sourceURL: t.value }; break;
    case "mLink": if (media) media.value = { ...(media.value || {}), linkURL: t.value }; break;
    case "mNormalize": if (media) media.value = { ...(media.value || {}), normalizeField: t.value || undefined }; break;
    case "mField": if (media) PA.toggleChartField(media, t.dataset.pdValue, t.checked); break;
    default:
  }
  // The row's name follows its title as it is typed, in place (UX review of 2026-12-11).
  if (prop === "title" || prop === "exprTitle") {
    const name = document.getElementById(`pdName-${k}-${i}`);
    if (name) name.textContent = PA.describe(element, i);
  }
  if (redraw) wmppRedraw(redraw);
  wmpdRefreshDirty();
}

if (typeof document !== "undefined") {
  const tool = document.getElementById("layerTool");
  if (tool) {
    tool.addEventListener("click", wmpdOnClick);
    tool.addEventListener("input", wmpdOnInput);
    tool.addEventListener("change", wmpdOnInput);
  }
  // On a phone, a map click that opens the identify card folds the Pop-up panel down to its heading, so the card is
  // seen; touching the panel unfolds it (UX review of 2026-12-11).
  const card = document.getElementById("identify");
  const side = document.getElementById("side");
  if (card && side && typeof MutationObserver === "function") {
    new MutationObserver(() => {
      if (card.hidden || typeof WM_PHONE === "undefined" || !WM_PHONE.matches || typeof wmSide === "undefined" || wmSide.tool !== "popup") return;
      document.body.classList.add("pd-sheetdown");
      document.body.classList.remove("pd-editing");
    }).observe(card, { attributes: true, attributeFilter: ["hidden"] });
    const unfold = () => {
      if (!document.body.classList.contains("pd-sheetdown")) return;
      document.body.classList.remove("pd-sheetdown");
      const layer = wmpdShownLayer && wmLayerById(wmpdShownLayer);
      const draft = layer && wmpdDrafts.get(layer.id);
      if (draft && draft.open !== null) document.body.classList.add("pd-editing");
    };
    side.addEventListener("pointerdown", unfold);
    side.addEventListener("focusin", unfold);
  }
}
