/*
  A form's `multiple-choice` input, drawn in Studio's editing card as a group of checkboxes — D-477, ADR-313 §5.3.
  It was drawn as a text box, where the delimited string had to be typed by hand.

  The input, as the web map specification publishes it
  (https://developers.arcgis.com/web-map-specification/objects/formMultipleChoiceInput/, read 2026-12-10): a string
  field's `choices` (formChoice: `label`, `value` — .../objects/formChoice/), in their order; `choiceDelimiter`, a comma
  when absent, which joins the chosen values and which no value may contain; `minimumChoices` (unset: one for a field
  that cannot be null, none otherwise) and `maximumChoices` (unset: no limit); `includeSelectAllChoices`, an option
  that chooses or clears every choice; `otherChoice` (.../objects/formOtherChoice/), a typed answer kept in another field.

  What this file decides where the page is silent (INFERRED, ADR-313 §7 (s)):
  - the stored string is split on the delimiter with the spaces around each value trimmed, and joined in the choices'
    order, not the order they were ticked;
  - a stored value that is not among the choices is kept, after the chosen ones, rather than dropped by a save that
    never touched it;
  - nothing chosen is stored as null, and a minimum is not applied to an empty answer on a field that can be null
    (whether an empty answer is allowed is the required check's question);
  - the "Other" choice is not drawn: its answer lives in a second field the card does not tie to this one, so a
    form that has one is drawn without it and says so. A choice list that cannot be stored — no choices, a value
    holding the delimiter, a field that is not text — is drawn as the text box it was.

  Its own file, and every name in it starts with `wmmc` (the page's glue) or `mc` (the logic Node tests): Studio's
  classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const delimiterOf = input => (typeof input.choiceDelimiter === "string" && input.choiceDelimiter !== "" ? input.choiceDelimiter : ",");
  const choicesOf = input => (Array.isArray(input.choices) ? input.choices.filter(c => c && c.value !== undefined && c.value !== null) : []);

  /** Whether the card can draw this input as checkboxes for this field. */
  function mcUsable(input, field) {
    if (!input || input.type !== "multiple-choice" || !field || field.type !== "esriFieldTypeString") return false;
    const delimiter = delimiterOf(input);
    const choices = choicesOf(input);
    return choices.length > 0 && choices.every(c => !String(c.value).includes(delimiter));
  }

  /** A stored value's parts: those among the choices, and those that are not, each in its own order. */
  function mcSplit(input, value) {
    const known = new Set(choicesOf(input).map(c => String(c.value)));
    const parts = value === null || value === undefined ? [] : String(value).split(delimiterOf(input)).map(s => s.trim()).filter(Boolean);
    return { chosen: parts.filter(p => known.has(p)), extra: parts.filter(p => !known.has(p)) };
  }

  /** The value to store: the chosen values in the choices' order, then any kept value not among them; null for none. */
  function mcJoin(input, chosen, extra = []) {
    const picked = new Set([...chosen].map(String));
    const parts = [...choicesOf(input).map(c => String(c.value)).filter(v => picked.has(v)), ...extra];
    return parts.length ? parts.join(delimiterOf(input)) : null;
  }

  /** The fewest and most choices the input allows for this field. */
  function mcBounds(input, field) {
    const whole = n => (Number.isInteger(Number(n)) && Number(n) >= 0 && n !== null && n !== "" ? Number(n) : null);
    const least = whole(input.minimumChoices) ?? (field && field.nullable === false ? 1 : 0);
    return { least, most: whole(input.maximumChoices) };
  }

  /** What is wrong with this many choices, in the card's words; "" when nothing is. */
  function mcProblem(input, field, count, label) {
    const { least, most } = mcBounds(input, field);
    const name = label || (field && (field.alias || field.name)) || "This question";
    if (most !== null && count > most) return `${name}: choose at most ${most}.`;
    if (count === 0 && (!field || field.nullable !== false)) return "";
    if (count < least) return `${name}: choose at least ${least}.`;
    return "";
  }

  const api = { mcUsable, mcSplit, mcJoin, mcBounds, mcProblem };
  if (typeof module === "object" && module.exports) { module.exports = api; return; }
  root.GraticulaMultiChoice = api;

  // ------------------------------------------------------------------------------------------------- the card's glue

  const esc = s => String(s).replace(/[&<>"']/g, ch => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[ch]));

  /** The checkbox group for a field's control, or null when the input cannot be drawn so (it stays a text box). */
  root.wmmcMarkup = function (element, field, value, input, described, id) {
    if (!mcUsable(input, field)) return null;
    const name = esc(field.name);
    const { chosen, extra } = mcSplit(input, value);
    const ticked = new Set(chosen);
    const choices = choicesOf(input);
    const all = input.includeSelectAllChoices
      ? `<label class="check wmmc-all"><input type="checkbox" id="wmmc-${name}-all" data-wmf-proxy="${name}" data-wmmc-all="1"${
        choices.every(c => ticked.has(String(c.value))) ? " checked" : ""}> Select all</label>` : "";
    const { least, most } = mcBounds(input, field);
    const rule = most !== null && least > 0 ? `Choose ${least === most ? least : `${least} to ${most}`}.`
      : most !== null ? `Choose up to ${most}.` : least > 1 ? `Choose at least ${least}.` : "";
    const other = input.otherChoice ? `“${esc(input.otherChoice.label || "Other")}” is answered in Map Viewer or Field Maps.` : "";
    const note = [rule, other].filter(Boolean).join(" ");
    return `<input type="hidden" id="${esc(id)}" data-field="${name}" data-wmmc-extra="${esc(JSON.stringify(extra))}" value="${
      esc(value === null || value === undefined ? "" : String(value))}">
      <div class="wmf-radios wmmc" role="group" aria-labelledby="${esc(id)}-label" aria-describedby="${described}${note ? ` wmmc-${name}-note` : ""}">${all}${
      choices.map((c, i) => `<label class="check"><input type="checkbox" id="wmmc-${name}-${i}" data-wmf-proxy="${name}" data-wmmc="${
        esc(String(c.value))}"${ticked.has(String(c.value)) ? " checked" : ""}> ${esc(c.label ?? c.value)}</label>`).join("")}</div>
      ${note ? `<p class="hint" id="wmmc-${name}-note">${note}</p>` : ""}`;
  };

  const elementOf = name => {
    const compiled = typeof wmfEditing === "object" && wmfEditing && wmfEditing.compiled;
    return compiled && root.GraticulaFormInfo
      ? root.GraticulaFormInfo.walk(compiled.formInfo).map(e => e.element).find(e => e && e.type === "field" && e.fieldName === name) || null
      : null;
  };
  const inputOf = name => (elementOf(name) || {}).inputType || null;
  const fieldOf = name => ((typeof wmfEditing === "object" && wmfEditing && wmfEditing.info && wmfEditing.info.fields) || []).find(f => f.name === name);

  /** A box ticked or cleared: its field's control gets the joined value, and "Select all" follows the boxes. */
  root.wmmcRead = function (form, box, control) {
    const name = control.dataset.field;
    const boxes = [...form.querySelectorAll(`[data-wmmc][data-wmf-proxy="${CSS.escape(name)}"]`)];
    if (box.dataset.wmmcAll) for (const b of boxes) b.checked = box.checked;
    const input = inputOf(name) || { type: "multiple-choice", choices: boxes.map(b => ({ value: b.dataset.wmmc })) };
    let extra = [];
    try { extra = JSON.parse(control.dataset.wmmcExtra || "[]"); } catch { extra = []; }
    const value = mcJoin(input, boxes.filter(b => b.checked).map(b => b.dataset.wmmc), extra);
    control.value = value === null ? "" : value;
    root.wmmcShow(box, control, form);
    root.wmmcCheck(form, name);
  };

  /** A box shown as its field's control says — after a calculated value is written, or "Select all" changed. */
  root.wmmcShow = function (proxy, control, form = proxy.closest("form")) {
    const name = control.dataset.field;
    const input = inputOf(name);
    const parts = input ? mcSplit(input, control.value).chosen : String(control.value || "").split(",").map(s => s.trim());
    if (proxy.dataset.wmmc !== undefined) proxy.checked = parts.includes(proxy.dataset.wmmc);
    const all = form && form.querySelector(`[data-wmmc-all][data-wmf-proxy="${CSS.escape(name)}"]`);
    if (all) all.checked = [...form.querySelectorAll(`[data-wmmc][data-wmf-proxy="${CSS.escape(name)}"]`)].every(b => b.checked);
  };

  /** Too few or too many choices said under the question and marked; true when it is wrong. */
  root.wmmcCheck = function (form, name) {
    const input = inputOf(name);
    const field = fieldOf(name);
    const control = form.querySelector(`[data-field="${CSS.escape(name)}"]`);
    if (!input || !field || !control || control.closest("[hidden]")) return false;
    const count = mcSplit(input, control.value).chosen.length;
    const problem = mcProblem(input, field, count, (elementOf(name) || {}).label || null);
    const says = form.querySelector(`#${CSS.escape(`edit-${name}-says`)}`);
    const boxes = form.querySelectorAll(`[data-wmmc][data-wmf-proxy="${CSS.escape(name)}"]`);
    if (problem) {
      for (const b of boxes) b.setAttribute("aria-invalid", "true");
      if (says && !says.dataset.wmfRequired) { says.textContent = problem; says.dataset.wmmcSaid = "1"; }
    } else {
      for (const b of boxes) b.removeAttribute("aria-invalid");
      if (says && says.dataset.wmmcSaid) { says.textContent = ""; delete says.dataset.wmmcSaid; }
      // The card's "Not saved" goes once nothing in it is marked any more, as a number box's does.
      const said = form.querySelector("#editSays");
      if (said && /too few or too many choices\.$/.test(said.textContent) && !form.querySelector('[aria-invalid="true"]')) said.textContent = "";
    }
    return !!problem;
  };

  // The save refuses a choice count the input does not allow, after the required check (capture, as wmfOnSubmit is).
  document.addEventListener("submit", event => {
    const form = event.target instanceof HTMLFormElement && event.target.matches("form.wmf-form") ? event.target : null;
    if (!form) return;
    const names = [...new Set([...form.querySelectorAll("[data-wmmc]")].map(b => b.dataset.wmfProxy))];
    const wrong = names.filter(n => root.wmmcCheck(form, n));
    if (!wrong.length || event.defaultPrevented) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    const said = form.querySelector("#editSays");
    if (said) said.textContent = `Not saved: ${wrong.length === 1 ? "a question has" : `${wrong.length} questions have`} too few or too many choices.`;
    const first = form.querySelector(`[data-wmmc][data-wmf-proxy="${CSS.escape(wrong[0])}"]`);
    const group = first && first.closest("details");
    if (group) group.open = true;
    (first || said)?.focus();
  }, true);
})(typeof globalThis !== "undefined" ? globalThis : this);
