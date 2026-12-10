/*
  A form's relationship element and its dynamic-choice input in the map viewer's editing card — D-477, 2026-12-10,
  under ADR-313 §5.4 and ADR-134. Both were drawn as a note or a text box.

  - A relationship element (developers.arcgis.com/web-map-specification/objects/formRelationshipElement/:
    `relationshipId`, `displayCount`, `orderByFields`, `label`, `description`) lists the feature's related records
    through the layer's own `queryRelatedRecords`: how many there are and the first `displayCount`, each by the related
    table's display field. INFERRED (ADR-313 §7 (x)): the card lists them and does not add, edit or remove one —
    a related record is edited from its own layer or table — and says so; a feature not created yet has none; three
    are shown when the element gives no count.
  - A dynamic-choice input (developers.arcgis.com/web-map-specification/objects/formDynamicChoiceInput/) is a select
    whose options are what its `choiceExpression` answers (form-info.js's `dynamicChoices`), with a "no value" option
    as `showNoValueOption` and `noValueOptionLabel` say; the options follow the expression each time the form is
    evaluated. INFERRED: a stored value the choices do not hold is kept as an option saying so, rather than dropped by a
    save that never touched it; while the expression waits for a layer, the stored value is the only option.

  Every name here starts with `wmrl` (relationship) or `wmdc` (dynamic choice): Studio's classic scripts share one
  namespace. It uses the map viewer's globals (wmFetch, wmParams, wmEscape, wmIdentified, wmRuntime) and the form's
  (WMF_F, wmfInfo).
*/
"use strict";

// --------------------------------------------------------------------------------------------- relationship element

/** A relationship element's markup in the card (and in the designer's preview, where nothing is read). */
function wmrlMarkup(state, uid) {
  const element = state.element;
  const label = element.label || "Related records";
  const id = `wmrl-${uid}`;
  return `<div class="editfield wmf-el wmrl" data-wmf-uid="${uid}" data-wmrl="${uid}" role="group" aria-labelledby="${id}-label">
    <span class="field" id="${id}-label">${wmEscape(label)}</span>
    ${element.description ? `<p class="hint wmf-desc">${wmEscape(element.description)}</p>` : ""}
    <p class="hint wmrl-says" id="${id}-says" role="status" aria-live="polite"></p>
    <ul class="wmrl-list" id="${id}-list"><li class="hint">The feature's related records are listed here when it is edited.</li></ul>
    <p class="hint wmrl-note">Related records are added and changed from their own layer or table.</p>
  </div>`;
}

/** The related table's description, by its address, kept across cards. */
const wmrlTables = new Map();

async function wmrlTable(layer, relation) {
  const url = `${String(layer.url).replace(/\/\d+\/?$/, "")}/${relation.relatedTableId}`;
  if (!wmrlTables.has(url)) {
    let table = { displayField: null, name: relation.relatedTableName || relation.name || null };
    try {
      const d = await wmFetch(`${url}?f=json`);
      table = { displayField: (d && d.displayField) || null, name: (d && d.name) || table.name, objectIdField: d && d.objectIdField };
    } catch { /* the records are still listed, by their first value */ }
    wmrlTables.set(url, table);
  }
  return wmrlTables.get(url);
}

/** The layer's relationships no relationship element of the form names yet, groups included, in the layer's order. */
function wmrlFree(form, relations) {
  const used = new Set();
  const walk = list => {
    for (const el of list || []) {
      if (!el) continue;
      if (el.type === "relationship") used.add(String(el.relationshipId));
      if (el.type === "group") walk(el.formElements);
    }
  };
  walk(form && form.formElements);
  return (relations || []).filter(r => !used.has(String(r.id)));
}

/** A related record's name: the table's display field, else its first value that is not empty. */
function wmrlName(record, table) {
  const a = (record && record.attributes) || {};
  const value = table.displayField && a[table.displayField] !== undefined ? a[table.displayField]
    : Object.values(a).find(v => v !== null && v !== undefined && v !== "");
  return value === null || value === undefined || value === "" ? "(no name)" : String(value);
}

/** Reads and lists the related records of every relationship element of the open card. */
async function wmrlLoad(form, held) {
  const nodes = [...form.querySelectorAll("[data-wmrl]")];
  if (!nodes.length) return;
  const info = wmfInfo(held.layer);
  const elements = WMF_F.walk(wmfEditing.compiled.formInfo || {}).map(e => e.element).filter(e => e && e.type === "relationship");
  for (const node of nodes) {
    const element = elements.find(e => wmfUid(e) === node.dataset.wmrl);
    const list = node.querySelector(".wmrl-list");
    const says = node.querySelector(".wmrl-says");
    if (!element) continue;
    if (held.isNew) {
      list.innerHTML = `<li class="hint">A feature not created yet has no related records.</li>`;
      continue;
    }
    const relation = (info.relationships || []).find(r => String(r.id) === String(element.relationshipId));
    if (!relation) {
      list.innerHTML = `<li class="hint">This layer has no relationship ${wmEscape(String(element.relationshipId))}, so nothing is listed.</li>`;
      continue;
    }
    list.innerHTML = `<li class="hint">Reading the related records…</li>`;
    node.setAttribute("aria-busy", "true");
    try {
      const oid = (held.feature.attributes || {})[info.objectIdField || "objectid"];
      const order = (Array.isArray(element.orderByFields) ? element.orderByFields : []).filter(o => o && o.field)
        .map(o => `${o.field} ${String(o.order || "asc").toUpperCase() === "DESC" ? "DESC" : "ASC"}`).join(",");
      const [table, answer] = await Promise.all([wmrlTable(held.layer, relation), wmFetch(`${held.layer.url}/queryRelatedRecords?` + wmParams({
        objectIds: String(oid), relationshipId: String(relation.id), outFields: "*", returnGeometry: "false",
        ...(order ? { orderByFields: order } : {}), f: "json",
      }))]);
      if (form.dataset.editing !== wmfEditing.key) return;
      const records = (((answer && answer.relatedRecordGroups) || [])[0] || {}).relatedRecords || [];
      const count = Number.isInteger(element.displayCount) && element.displayCount > 0 ? element.displayCount : 3;
      const shown = records.slice(0, count);
      list.innerHTML = records.length
        ? shown.map(r => `<li>${wmEscape(wmrlName(r, table))}</li>`).join("")
        : `<li class="hint">No related records${table.name ? ` in ${wmEscape(table.name)}` : ""}.</li>`;
      says.classList.remove("bad");
      says.textContent = records.length
        ? `${records.length} record${records.length === 1 ? "" : "s"}${table.name ? ` in ${table.name}` : ""}${records.length > shown.length ? `, the first ${shown.length} shown` : ""}.`
        : "";
    } catch (e) {
      list.innerHTML = "";
      says.classList.add("bad");
      says.textContent = `The related records could not be read: ${e.message || e}`;
    } finally {
      node.setAttribute("aria-busy", "false");
    }
  }
}

// ------------------------------------------------------------------------------------------ dynamic-choice input

/** A dynamic-choice input's select, holding the stored value until the expression's choices arrive. */
function wmdcMarkup(element, field, value, input, described, id) {
  const has = value !== null && value !== undefined && value !== "";
  return `<select id="${wmEscape(id)}" data-field="${wmEscape(field.name)}" data-wmdc="${wmEscape(field.name)}" aria-describedby="${wmEscape(described)}">
    ${has ? `<option value="${wmEscape(String(value))}" selected>${wmEscape(String(value))}</option>` : `<option value="" selected>${wmEscape(input.noValueOptionLabel || "—")}</option>`}
  </select>`;
}

/** The options a dynamic-choice select is given for one evaluation, as [value, label] pairs. */
function wmdcOptions(state, current) {
  const input = state.element.inputType || {};
  const field = state.field;
  const out = [];
  const noValue = field.nullable !== false && input.showNoValueOption !== false;
  if (noValue || current === "") out.push(["", input.noValueOptionLabel || "—"]);
  const choices = state.choices || [];
  for (const c of choices) out.push([String(c.code), c.name]);
  if (current !== "" && !choices.some(c => String(c.code) === current)) {
    out.push([current, state.choices ? `${current} (not one of the choices)` : current]);
  }
  return out;
}

/**
 * Whether a dynamic-choice field's value has dropped out of the choices its expression now answers — "" is never
 * stale, and nothing is stale while the choices are still being read or when the field is hidden. Such a value is
 * refused by Save the way an empty required field is (INFERRED, ADR-313 §7 (x)).
 */
function wmdcStale(state, current) {
  if (current === "" || current === null || current === undefined) return false;
  if (!state.choices || state.choicesPending || state.visible === false) return false;
  return !state.choices.some(c => String(c.code) === String(current));
}

/** The sentence under a field whose value is no longer one of its choices. */
const wmdcStaleSentence = value => `${value} is no longer a choice here. Choose another.`;

/** The dynamic-choice fields whose value is no longer a choice, as [{ name, select }]. */
function wmdcStaleFields(form, result) {
  const out = [];
  for (const state of result.elements) {
    if (state.type !== "field" || !state.field || !state.element.inputType || state.element.inputType.type !== "dynamic-choice") continue;
    const select = form.querySelector(`select[data-wmdc="${CSS.escape(state.field.name)}"]`);
    if (select && wmdcStale(state, select.value)) out.push({ name: state.field.name, select });
  }
  return out;
}

/** After each evaluation: every dynamic-choice select takes the choices its expression answered. */
function wmdcFollow(form, result) {
  for (const state of result.elements) {
    if (state.type !== "field" || !state.field || !state.element.inputType || state.element.inputType.type !== "dynamic-choice") continue;
    const select = form.querySelector(`select[data-wmdc="${CSS.escape(state.field.name)}"]`);
    if (!select) continue;
    const current = select.value;
    // A value the choices no longer hold is said under the field, and Save refuses it (wmfOnSubmit).
    const says = form.querySelector(`#${CSS.escape(`edit-${state.field.name}-says`)}`);
    if (says) {
      if (wmdcStale(state, current)) {
        const sentence = wmdcStaleSentence(current);
        if (says.textContent !== sentence) says.textContent = sentence;
        says.dataset.wmdcStale = "1";
        delete says.dataset.wmfRequired;
        select.setAttribute("aria-invalid", "true");
      } else if (says.dataset.wmdcStale) {
        says.textContent = "";
        delete says.dataset.wmdcStale;
        select.removeAttribute("aria-invalid");
      }
    }
    const options = wmdcOptions(state, current);
    const signature = JSON.stringify(options);
    if (select.dataset.wmdcDrawn === signature) continue;
    select.dataset.wmdcDrawn = signature;
    select.innerHTML = options.map(([value, label]) => `<option value="${wmEscape(value)}"${value === current ? " selected" : ""}>${wmEscape(label)}</option>`).join("");
    select.value = current;
    select.setAttribute("aria-busy", String(!!state.choicesPending));
  }
}

if (typeof module === "object" && module.exports) module.exports = { wmdcOptions, wmdcStale, wmdcStaleSentence, wmrlFree, wmrlName };
