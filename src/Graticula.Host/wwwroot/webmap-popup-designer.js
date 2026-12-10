/*
  The Pop-up panel's elements — D-604, 2026-12-11, under ADR-110 and ADR-313 §7 (w) and (y). D-569 let the panel name
  and keep the elements of a pop-up ArcGIS Map Viewer wrote (`popupInfo.popupElements`); this file lets a reader author
  them as Map Viewer's *Configure pop-ups* does: add a text, fields, media (an image or a bar, column, line or pie
  chart), attachments, related-records or Arcade element, move it up and down, edit it, and remove it. The elements
  are held in the panel's draft and written by *Apply to this map*, after popup-elements-author.js has checked them.

  wmPopupPanel and wmApplyPopup (webmap.js) call `wmpdMarkup`, `wmpdElements`, `wmpdProblems`, `wmpdPopup` and
  `wmpdForget`; webmap-popup-panel.js calls `wmpdPopup` before it lets an expression be deleted. Every name here starts
  with `wmpd`: Studio's classic scripts share one namespace. It uses the map viewer's globals (wmRuntime, wmEscape,
  wmUserFields, WM_FILTER_TYPES, wmLayerById) and the panel's (wmppList, wmppRedraw, wmppSay, wmppEvaluate,
  wmppFeatureName, wmppCompileError).
*/
"use strict";

/** Each layer's draft of elements, by layer id; started again when the map's pop-up changes. */
const wmpdDrafts = new Map();

function wmpdDraft(layer) {
  const PA = window.GraticulaPopupAuthor;
  const popup = layer.popupInfo || null;
  let draft = wmpdDrafts.get(layer.id);
  if (!draft || draft.source !== popup) {
    draft = { source: popup, elements: PA.starting(popup), open: null, addKind: "text", mediaKind: "image", says: new Map(), busy: false };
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

/** After Apply or Every field again: the draft starts again from what the map now holds. */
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

/** Why the draft cannot be applied, as sentences (popup-elements-author.js). */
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

/** The buttons that insert `{name}` into a text element's text: the layer's fields, then the pop-up's expressions. */
function wmpdInserts(k, i, facts) {
  const names = [...facts.fields.map(f => ({ name: f.name, text: `{${f.name}}` })),
    ...facts.expressions.map(e => ({ name: `expression/${e.name}`, text: e.title || e.name }))];
  if (!names.length) return "";
  return `<p class="lkind pd-inserts">Insert: ${names.map(n => `<button type="button" class="tiny" data-pd-act="insert" data-pd-layer="${k}"
    data-pd-index="${i}" data-pd-name="${wmpdE(n.name)}" data-focus="pdIns:${k}:${i}:${wmpdE(n.name)}"
    aria-label="Insert {${wmpdE(n.name)}}">${wmpdE(n.text)}</button>`).join(" ")}</p>`;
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

/** The property editor of element `i`. */
function wmpdEditor(layer, k, i, element, facts) {
  const PA = window.GraticulaPopupAuthor;
  const draft = wmpdDraft(layer);
  const heading = (element.type === "text" || element.type === "expression") ? ""
    : wmpdText(k, i, "title", "Title (optional)", element.title) + wmpdText(k, i, "description", "Description (optional)", element.description);
  let body = "";
  switch (element.type) {
    case "text":
      body = wmpdText(k, i, "text", "Text — HTML; a field in braces is its value", element.text,
        { area: true, rows: 5, hint: "Scripts, styles and other attributes are not drawn." }) + wmpdInserts(k, i, facts);
      break;
    case "fields": {
      const own = Array.isArray(element.fieldInfos);
      const shown = new Set((element.fieldInfos || []).filter(f => f && f.visible !== false).map(f => String(f.fieldName).toLowerCase()));
      const choices = [...facts.fields.map(f => ({ name: f.name, text: f.alias || f.name })),
        ...facts.expressions.map(e => ({ name: `expression/${e.name}`, text: `${e.title || e.name} (expression)` }))];
      body = `<fieldset class="pd-sub"><legend>Which fields</legend>
          <label class="check"><input type="radio" name="pd-${k}-${i}-own" value="popup" data-pd-prop="fieldsOwn" data-pd-layer="${k}" data-pd-index="${i}"
            id="pd-${k}-${i}-own-popup" data-focus="pd-${k}-${i}-own-popup"${own ? "" : " checked"}> The pop-up's list, in the table below</label>
          <label class="check"><input type="radio" name="pd-${k}-${i}-own" value="own" data-pd-prop="fieldsOwn" data-pd-layer="${k}" data-pd-index="${i}"
            id="pd-${k}-${i}-own-own" data-focus="pd-${k}-${i}-own-own"${own ? " checked" : ""}> A list of its own</label>
          ${own ? `<div class="pd-fields">${choices.map(c => wmpdCheck(k, i, "field", c.name, c.text, shown.has(c.name.toLowerCase()))).join("")}</div>` : ""}
        </fieldset>`;
      break;
    }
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
            ${PA.ATTACHMENT_TYPES.map(t => wmpdCheck(k, i, "attType", t, t[0].toUpperCase() + t.slice(1), types.has(t))).join("")}</fieldset>`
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
  const draft = wmpdDraft(layer);
  const facts = wmpdLayerFacts(layer);
  const list = draft.elements;
  const kinds = PA.ADDABLE.filter(kind => kind !== "relationship" || facts.relationships.length);
  const fromMapViewer = window.GraticulaPopupElements && window.GraticulaPopupElements.usesElements(layer.popupInfo);
  return `<div class="popelementspart">
    <p class="lkind">${fromMapViewer ? "The pop-up's elements, shown in this order." : "Build the pop-up from elements, shown in this order."}
      Apply writes them as ArcGIS Map Viewer does. A fields element without a list of its own shows the table below.</p>
    ${list.length ? `<ol class="pd-list">${list.map((element, i) => {
      const name = PA.describe(element, i).replace(/^\d+\. /, "");
      return `<li${draft.open === i ? ` class="pd-on"` : ""}>
        <div class="pd-row"><span class="pd-name">${wmpdE(PA.describe(element, i))}</span>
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
    ${facts.relationships.length ? "" : `<p class="lkind">Related records can be added when the layer has a relationship.</p>`}
  </div>`;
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
      try {
        fresh = PA.blank(kind, { relationships: wmpdLayerFacts(layer).relationships });
      } catch (e) {
        wmppSay(layer, e.message || String(e), true);
        break;
      }
      list.push(fresh);
      draft.open = list.length - 1;
      const first = { text: "text", fields: "own-popup", media: "pdMAdd", attachments: "displayType", relationship: "relationshipId", expression: "exprTitle" }[kind];
      const n = list.length - 1;
      wmpdRedraw(layer, first === "pdMAdd" ? `pdMAdd:${k}:${n}` : `pd-${k}-${n}-${first}`,
        `${label(n)} was added as element ${n + 1}. Apply to this map to use it.`);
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
      const start = area.selectionStart ?? area.value.length;
      const end = area.selectionEnd ?? start;
      area.value = area.value.slice(0, start) + token + area.value.slice(end);
      area.defaultValue = area.value;
      element.text = area.value;
      area.focus();
      area.setSelectionRange(start + token.length, start + token.length);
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
}

/** A typed or chosen property, written into the draft at once; the control's drawn value follows it. */
function wmpdOnInput(event) {
  const t = event.target;
  if (!(t instanceof HTMLElement) || !t.dataset.pdProp) return;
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
    case "text": case "title": case "description":
      element[prop] = t.value;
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
      break;
    }
    case "displayCount": {
      const n = Number(t.value);
      element.displayCount = Number.isInteger(n) && n > 0 ? n : t.value;
      break;
    }
    case "fieldsOwn":
      if (!t.checked) return;
      if (t.value === "popup") delete element.fieldInfos;
      else {
        // A list of its own starts as what the element showed: the pop-up's visible fields, else every field.
        const popupInfos = ((layer.popupInfo || {}).fieldInfos || []).filter(f => f && f.fieldName && f.visible !== false);
        element.fieldInfos = popupInfos.length ? popupInfos.map(f => ({ fieldName: f.fieldName, label: f.label || f.fieldName, visible: true }))
          : wmpdLayerFacts(layer).fields.map(f => ({ fieldName: f.name, label: f.alias || f.name, visible: true }));
      }
      redraw = t.dataset.focus;
      break;
    case "field": {
      const facts = wmpdLayerFacts(layer);
      const name = t.dataset.pdValue;
      const field = facts.fields.find(f => f.name === name);
      const expression = facts.expressions.find(e => `expression/${e.name}` === name);
      PA.toggleField(element, name, t.checked, field ? (field.alias || field.name) : expression ? (expression.title || expression.name) : name);
      break;
    }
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
  if (redraw) wmppRedraw(redraw);
}

if (typeof document !== "undefined") {
  const tool = document.getElementById("layerTool");
  if (tool) {
    tool.addEventListener("click", wmpdOnClick);
    tool.addEventListener("input", wmpdOnInput);
    tool.addEventListener("change", wmpdOnInput);
  }
}
