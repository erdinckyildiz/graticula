/*
  The Pop-up panel's Arcade expressions — D-569, 2026-12-10, under ADR-110 and ADR-313 §7 (w). D-552 let the panel
  list a map's `popupInfo.expressionInfos` and name them in the title and the text; this file lets it write one: a
  title, what it returns (text or a number) and the expression, tested against a feature of the layer with the pop-up
  profile (popup-arcade.js, `$layer`, `$map` and `$datastore` lent by webmap-form-featuresets.js as the pop-up does),
  kept in the panel's draft, and written into `expressionInfos` by *Apply to this map* with the rest of the panel
  (developers.arcgis.com/web-map-specification/objects/popupExpressionInfo/: name, title, expression, returnType).

  It also names the elements of a pop-up Map Viewer wrote as `popupElements` (popup-elements.js), which the panel keeps
  as they are unless the reader chooses a list of fields or text in their place.

  INFERRED (ADR-313 §7 (w)): a new expression is named `expr<n>`, the first number no expression of the pop-up has; an
  expression is kept in the panel only once it compiles; deleting one that the title or the text still names is
  refused by Apply, as any unknown `{…}` is.

  wmPopupPanel and wmApplyPopup (webmap.js) call `wmppList`, `wmppMarkup`, `wmppElementsMarkup` and `wmppForget`. Every
  name here starts with `wmpp`: Studio's classic scripts share one namespace.
*/
"use strict";

/** The panel's draft of each layer's expressions, by layer id; started from the map's when the pop-up changes. */
const wmppDrafts = new Map();

function wmppDraft(layer) {
  const popup = layer.popupInfo || null;
  let draft = wmppDrafts.get(layer.id);
  if (!draft || draft.source !== popup) {
    draft = {
      source: popup,
      list: ((popup && popup.expressionInfos) || []).filter(e => e && typeof e.name === "string").map(e => ({ ...e })),
      editing: null, title: "", expression: "", returnType: "string", answer: "", answerBad: false, busy: false,
    };
    wmppDrafts.set(layer.id, draft);
  }
  return draft;
}

/** The expressions the panel holds for a layer: the map's, with what was written here and not applied yet. */
function wmppList(layer) {
  return wmppDraft(layer).list;
}

/** After Apply or Every field again: the draft starts again from what the map now holds. */
function wmppForget(layer) {
  wmppDrafts.delete(layer.id);
}

function wmppNextName(list) {
  const taken = new Set(list.map(e => String(e.name).toLowerCase()));
  let n = 0;
  while (taken.has(`expr${n}`)) n++;
  return `expr${n}`;
}

/** The Content choice's third option and the list of elements, for a pop-up Map Viewer wrote as elements. */
function wmppElementsMarkup(popup, k) {
  const PE = window.GraticulaPopupElements;
  if (!PE || !PE.usesElements(popup)) return "";
  const items = PE.elementsOf(popup);
  return `<div class="popelementspart">
    <p class="lkind">This pop-up is made of ${items.length} element${items.length === 1 ? "" : "s"}, written in ArcGIS Map Viewer, shown in this order:</p>
    <ol class="pp-elements">${items.map(({ element }) => `<li>${wmEscape(PE.describe(element))}</li>`).join("")}</ol>
    <p class="lkind">Studio keeps them as they are. A fields element without a list of its own shows the fields chosen
      below. Choosing <b>A list of fields</b> or <b>Text</b> replaces the elements when you apply.</p>
  </div>`;
}

function wmppMarkup(layer, k) {
  const draft = wmppDraft(layer);
  const list = draft.list;
  const editing = draft.editing;
  const editor = editing === null ? "" : `<div class="pp-editor" role="group" aria-labelledby="ppHead-${k}">
      <p class="pp-edhead" id="ppHead-${k}">${editing === "new" ? "New expression" : `Expression ${wmEscape((list[editing] || {}).title || "")}`}</p>
      <label class="lkind" for="ppTitle-${k}">Title — what the pop-up calls it</label>
      <input type="text" id="ppTitle-${k}" data-pp-field="title" data-pp-layer="${k}" data-focus="ppTitle:${k}" value="${wmEscape(draft.title)}">
      <label class="lkind" for="ppType-${k}">It returns</label>
      <select id="ppType-${k}" data-pp-field="returnType" data-pp-layer="${k}" data-focus="ppType:${k}">
        <option value="string"${draft.returnType === "number" ? "" : " selected"}>Text</option>
        <option value="number"${draft.returnType === "number" ? " selected" : ""}>A number</option>
      </select>
      <label class="lkind" for="ppCode-${k}">Arcade expression — <code>$feature.field</code> reads this feature</label>
      <textarea id="ppCode-${k}" class="wmf-code" rows="5" spellcheck="false" data-pp-field="expression" data-pp-layer="${k}"
        data-focus="ppCode:${k}" aria-describedby="ppSays-${k}">${wmEscape(draft.expression)}</textarea>
      <div class="row">
        <button type="button" class="tiny" data-pp-act="test" data-pp-layer="${k}" data-focus="ppTest:${k}"
          aria-disabled="${draft.busy ? "true" : "false"}">Test on a feature</button>
        <button type="button" class="tiny" data-pp-act="keep" data-pp-layer="${k}" data-focus="ppKeep:${k}">Keep</button>
        <button type="button" class="tiny" data-pp-act="cancel" data-pp-layer="${k}" data-focus="ppCancel:${k}">Cancel</button>
      </div>
      <p class="lsnote pp-says${draft.answerBad ? " bad" : ""}" id="ppSays-${k}" role="status" aria-live="polite">${wmEscape(draft.answer)}</p>
    </div>`;
  return `<fieldset class="pp-exprs"><legend>Arcade expressions</legend>
    <p class="lkind">An expression is named in the title or the text as {expression/name}, or shown as a row of the list.</p>
    ${list.length ? `<ul class="pp-list">${list.map((e, i) => `<li${editing === i ? ` class="pp-on"` : ""}>
        <span class="pp-name"><b translate="no">${wmEscape(e.title || e.name)}</b> <code>{expression/${wmEscape(e.name)}}</code>
          <span class="lkind">${e.returnType === "number" ? "a number" : "text"}</span></span>
        <span class="pp-acts"><button type="button" class="tiny" data-pp-act="edit" data-pp-layer="${k}" data-pp-index="${i}"
            data-focus="ppEdit:${k}:${wmEscape(e.name)}" aria-label="Edit the expression ${wmEscape(e.title || e.name)}">Edit</button>
          <button type="button" class="tiny danger" data-pp-act="delete" data-pp-layer="${k}" data-pp-index="${i}"
            data-focus="ppDelete:${k}:${wmEscape(e.name)}" aria-label="Delete the expression ${wmEscape(e.title || e.name)}">Delete</button></span></li>`).join("")}</ul>`
      : `<p class="lkind">None yet.</p>`}
    ${editing === null ? `<button type="button" class="tiny" data-pp-act="new" data-pp-layer="${k}" data-focus="ppNew:${k}">New expression</button>` : editor}
  </fieldset>`;
}

/**
 * Says `text` in the pop-up panel's own status line (popSays-<layer>), under its Apply button — not in the layer list's,
 * which a phone hides and a desktop shows far from the panel (UX review of 2026-12-10). Written after the redraw, so the
 * live region announces it.
 */
function wmppSay(layer, text, bad = false) {
  const run = wmRuntime.get(layer);
  if (run) run.popupSaid = text;
  const says = document.getElementById(`popSays-${layer.id}`);
  if (!says) return;
  says.textContent = "";
  says.textContent = text;
  says.classList.toggle("bad", !!bad);
}

/**
 * Where an expression is still named — by an element Map Viewer wrote, or by the panel's title — as the sentence that
 * refuses its deletion, or "" when nothing names it.
 */
function wmppStillNamed(layer, entry) {
  const name = String(entry.name).toLowerCase();
  const label = entry.title || entry.name;
  const PE = window.GraticulaPopupElements;
  const mode = (document.querySelector(`input[name="popMode-${layer.id}"]:checked`) || {}).value;
  if (PE && mode === "elements") {
    // D-604: the elements as the panel holds them, which may differ from the map's until Apply.
    const popup = typeof wmpdPopup === "function" ? wmpdPopup(layer) : (layer.popupInfo || {});
    const use = PE.expressionUses(popup).find(u => u.name === name);
    if (use) return `${label} is used by element ${use.index + 1} (${use.kind}). Remove it there first.`;
  }
  const typed = [document.getElementById(`popTitle-${layer.id}`), mode === "text" ? document.getElementById(`popText-${layer.id}`) : null]
    .map(n => (n && n.value) || "").join(" ");
  for (const m of typed.matchAll(/\{\s*expression\/([^}]+)\}/gi)) {
    if (m[1].trim().toLowerCase() === name) return `${label} is named in the pop-up's title or text. Remove it there first.`;
  }
  return "";
}

/** Redraws the panel and puts the focus on `focus` (a data-focus value) when it is given. */
function wmppRedraw(focus = null) {
  wmDrawLayerList();
  if (focus) {
    const target = document.querySelector(`#layerTool [data-focus="${CSS.escape(focus)}"]`);
    if (target) target.focus();
  }
}

/** Why an expression cannot be kept or tested — written in one place for both — or "" when it compiles. */
function wmppCompileError(code) {
  if (!code) return "Write the expression first.";
  try {
    window.GraticulaArcade.compile(code);
    return "";
  } catch (e) {
    // The interpreter's message ends with "(line n)", which is kept: it says where to look.
    return `It does not compile: ${e.message || e}`;
  }
}

/** A feature of the layer to test on: the one clicked last, else the layer's first. */
async function wmppSample(layer) {
  const clicked = [...wmIdentified.values()].find(h => h.layer === layer && !h.isNew);
  if (clicked) return clicked;
  const info = (wmRuntime.get(layer) || {}).info || {};
  const answer = await wmFetch(`${layer.url}/query?` + wmParams({
    where: wmWhere(layer), outFields: "*", returnGeometry: "true", outSR: 3857, resultRecordCount: 1,
    orderByFields: info.objectIdField || "", f: "json",
  }));
  const feature = ((answer || {}).features || [])[0];
  return feature ? { layer, feature, oid: (feature.attributes || {})[info.objectIdField || "objectid"] } : null;
}

/**
 * Evaluates `popup`'s expressions against a feature of the layer — the one clicked last, else its first — fetching the
 * layers they read. Answers { held, result } or null when the layer has no feature. D-604: the Pop-up panel's Arcade
 * elements are tested through it too (webmap-popup-designer.js).
 */
async function wmppEvaluate(layer, popup) {
  const PA = window.GraticulaPopupArcade;
  const held = await wmppSample(layer);
  if (!held) return null;
  const info = (wmRuntime.get(layer) || {}).info || {};
  const compiled = PA.compile(popup);
  const kept = new Map();
  const FS = window.GraticulaArcadeFeatureSets;
  const keyOf = request => (FS && FS.formRequestKey ? FS.formRequestKey(request) : JSON.stringify(request));
  const canLend = typeof wmfsRead === "function" && FS;
  let result = null;
  for (let round = 0; round < 6; round++) {
    result = PA.evaluate(compiled, {
      attributes: held.feature.attributes || {},
      geometry: held.feature.geometry ? { spatialReference: { wkid: 102100, latestWkid: 3857 }, ...held.feature.geometry } : null,
      fields: info.fields || [],
      layer: { objectIdField: info.objectIdField, globalIdField: info.globalIdField, geometryType: info.geometryType },
      featureSets: canLend ? request => kept.get(keyOf(request)) || null : null,
      userInput: null,
      scale: typeof wmCurrentScale === "function" ? wmCurrentScale() : null,
      locale: navigator.language || "en-US",
    });
    if (!result.needed.length) break;
    await Promise.all(result.needed.map(async request => {
      try {
        kept.set(keyOf(request), await wmfsRead(request, held));
      } catch (e) {
        kept.set(keyOf(request), { error: e.message || String(e) });
      }
    }));
  }
  return { held, result };
}

/** A feature's name in a test's answer. */
function wmppFeatureName(held) {
  return typeof wmFeatureName === "function" ? wmFeatureName(held) : `feature ${held.oid}`;
}

/** Runs the draft's expression against a feature, fetching the layers it reads, and answers the sentence to show. */
async function wmppTest(layer, draft) {
  const PA = window.GraticulaPopupArcade;
  const popup = { title: "{expression/test}", expressionInfos: [{ name: "test", expression: draft.expression, returnType: draft.returnType }] };
  const ran = await wmppEvaluate(layer, popup);
  if (!ran) return { text: "The layer has no feature to test on.", bad: true };
  const { held, result } = ran;
  const name = wmppFeatureName(held);
  if (result.errors.has("test")) return { text: `On ${name}: ${PA.readerNote(result.errors.get("test").message, result.errors.get("test").failedLayer)}`, bad: true };
  if (result.pending.has("test")) return { text: `On ${name}: it reads more layers than a test reads.`, bad: true };
  const value = PA.display(result.values.get("test"));
  if (draft.returnType === "number" && value !== null && typeof value !== "number") {
    return { text: `On ${name} it answers ${JSON.stringify(value)}, which is not a number. Choose Text, or answer a number.`, bad: true };
  }
  return { text: `On ${name} it answers ${value === null ? "nothing (shown as a dash)" : JSON.stringify(value)}.`, bad: false };
}

function wmppOnClick(event) {
  const button = event.target instanceof Element ? event.target.closest("[data-pp-act]") : null;
  if (!button) return;
  const layer = wmLayerById(button.dataset.ppLayer);
  if (!layer) return;
  const draft = wmppDraft(layer);
  const k = layer.id;
  const index = Number(button.dataset.ppIndex);
  switch (button.dataset.ppAct) {
    case "new":
      Object.assign(draft, { editing: "new", title: `Expression ${draft.list.length + 1}`, expression: "", returnType: "string", answer: "", answerBad: false });
      wmppRedraw(`ppCode:${k}`);
      break;
    case "edit": {
      const e = draft.list[index];
      if (!e) break;
      Object.assign(draft, { editing: index, title: e.title || e.name, expression: e.expression || "", returnType: e.returnType === "number" ? "number" : "string", answer: "", answerBad: false });
      wmppRedraw(`ppCode:${k}`);
      break;
    }
    case "delete": {
      const e = draft.list[index];
      if (!e) break;
      const named = wmppStillNamed(layer, e);
      if (named) { wmppSay(layer, named, true); break; }
      draft.list.splice(index, 1);
      if (draft.editing === index) draft.editing = null;
      else if (typeof draft.editing === "number" && draft.editing > index) draft.editing--;
      const next = draft.list[Math.min(index, draft.list.length - 1)];
      wmppRedraw(next ? `ppDelete:${k}:${next.name}` : `ppNew:${k}`);
      wmppSay(layer, `${e.title || e.name} was taken out of the panel. Apply to this map to remove it from the pop-up.`);
      break;
    }
    case "cancel": {
      const was = draft.editing;
      draft.editing = null;
      draft.answer = "";
      const e = typeof was === "number" ? draft.list[was] : null;
      wmppRedraw(e ? `ppEdit:${k}:${e.name}` : `ppNew:${k}`);
      break;
    }
    case "keep": {
      const code = String(draft.expression || "").trim();
      const bad = text => {
        draft.answer = text;
        draft.answerBad = true;
        const says = document.getElementById(`ppSays-${k}`);
        if (says) { says.textContent = text; says.classList.add("bad"); }
      };
      const refused = wmppCompileError(code);
      if (refused) { bad(refused); break; }
      const entry = typeof draft.editing === "number" ? draft.list[draft.editing] : { name: wmppNextName(draft.list) };
      entry.title = String(draft.title || "").trim() || entry.name;
      entry.expression = code;
      entry.returnType = draft.returnType === "number" ? "number" : "string";
      if (draft.editing === "new") draft.list.push(entry);
      draft.editing = null;
      draft.answer = "";
      wmppRedraw(`ppEdit:${k}:${entry.name}`);
      wmppSay(layer, `${entry.title} is kept as {expression/${entry.name}}. Apply to this map to use it.`);
      break;
    }
    case "test": {
      if (draft.busy) break;
      // Compiled first, refused in Keep's own words — with the line the fault is on (UX review of 2026-12-10).
      const refused = wmppCompileError(String(draft.expression || "").trim());
      if (refused) {
        draft.answer = refused;
        draft.answerBad = true;
        const says = document.getElementById(`ppSays-${k}`);
        if (says) { says.textContent = refused; says.classList.add("bad"); }
        break;
      }
      draft.busy = true;
      button.setAttribute("aria-disabled", "true");
      const says = document.getElementById(`ppSays-${k}`);
      if (says) { says.textContent = "Testing…"; says.classList.remove("bad"); }
      wmppTest(layer, draft).catch(e => ({ text: `The test could not run: ${e.message || e}`, bad: true })).then(({ text, bad }) => {
        draft.busy = false;
        draft.answer = text;
        draft.answerBad = bad;
        const now = document.getElementById(`ppSays-${k}`);
        if (now) { now.textContent = text; now.classList.toggle("bad", bad); }
        const again = document.querySelector(`#layerTool [data-pp-act="test"][data-pp-layer="${CSS.escape(k)}"]`);
        if (again) again.setAttribute("aria-disabled", "false");
      });
      break;
    }
    default:
  }
}

function wmppOnInput(event) {
  const t = event.target;
  if (!(t instanceof HTMLElement) || !t.dataset.ppField) return;
  const layer = wmLayerById(t.dataset.ppLayer);
  if (!layer) return;
  const draft = wmppDraft(layer);
  draft[t.dataset.ppField] = t.value;
  // What is typed is the draft's now: a redraw draws it as the control's own value, so it is not taken for an edit.
  if ("defaultValue" in t) t.defaultValue = t.value;
  if (t instanceof HTMLSelectElement) for (const o of t.options) o.defaultSelected = o.selected;
  if (draft.answer) {
    draft.answer = "";
    const says = document.getElementById(`ppSays-${layer.id}`);
    if (says) says.textContent = "";
  }
}

if (typeof document !== "undefined") {
  const tool = document.getElementById("layerTool");
  if (tool) {
    tool.addEventListener("click", wmppOnClick);
    tool.addEventListener("input", wmppOnInput);
    tool.addEventListener("change", wmppOnInput);
  }
}
