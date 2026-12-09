/*
  The map viewer's attribute table edits by the layer's form — D-478, ADR-313 §6. A layer whose web map holds a
  `formInfo` is edited in the card through the form (webmap-form.js); its table (ADR-134) wrote cells by field type and
  domain only, so a value the form calculates or keeps read-only was typed freely there, and a required one left empty.
  Now, for each row in the table's edit mode:
  - a field the form makes read-only for that row, or calculates, is not a control but its value, marked as the form's;
  - a changed row is evaluated with the form as the card evaluates it: a visible required field left empty refuses the
    row, said beside it as the card says it, and the values the form calculates from what was typed are sent with it.

  What the table still does not do (INFERRED, ADR-313 §7 (r)): it hides no column for a question the form hides — a
  row of cells has nowhere to hide one, and ArcGIS's own table edits by field — and a hidden field's value is not
  cleared, since the table never showed it as a question. Expressions that read a FeatureSet are not lent layers here
  and count as absent.

  Its own file, and every name in it starts with `wmtf` (the page's glue) or `tf` (the logic Node tests): Studio's classic
  scripts share one namespace.
*/
(function (root) {
  "use strict";

  const FI = typeof module === "object" && module.exports ? require("./form-info.js") : root.GraticulaFormInfo;

  /** The form evaluated for one row's values, as the card evaluates it for an update. */
  function tfEvaluate(compiled, fields, attributes, original, info, geometry = null) {
    return FI.evaluate(compiled, { fields, values: { ...(attributes || {}) }, original: original || attributes || {},
      editType: "UPDATE", layer: info || {}, geometry });
  }

  /**
   * The fields a row's form keeps out of the table's controls, each with why: `calculated`, `read-only` for that row, or
   * `card` — a multiple-choice question, answered in the feature card's checkboxes, since a cell would take any text
   * and save a value the choices and their limits refuse (UX review 2026-12-10, M1). Each says its label and whether it
   * is required.
   */
  function tfLocked(result) {
    const locked = new Map();
    for (const state of result.elements) {
      if (state.type !== "field" || !state.field) continue;
      const input = (state.element && state.element.inputType) || {};
      const reason = state.calculated ? "calculated" : !state.editable ? "read-only" : input.type === "multiple-choice" ? "card" : null;
      if (reason) locked.set(state.field.name, { reason, label: (state.element && state.element.label) || state.field.alias || state.field.name, required: !!state.required });
    }
    return locked;
  }

  /** What a locked cell says to a screen reader and in its tooltip. */
  function tfLockWords(lock) {
    const said = lock.reason === "card" ? `Answer ${lock.label} in the feature card.`
      : lock.reason === "calculated" ? "Calculated by this layer's form." : "Read-only in this layer's form.";
    return lock.required ? `${said} Required.` : said;
  }

  /** The header tag of a column the form locks in every row for one reason, or "". */
  function tfColumnTag(locks, name) {
    if (!locks.length) return "";
    const reasons = new Set(locks.map(row => (row && row.get(name) ? row.get(name).reason : null)));
    if (reasons.size !== 1 || reasons.has(null)) return "";
    const [reason] = reasons;
    return reason === "card" ? "in the card" : reason;
  }

  /**
   * A changed row checked by the form: the visible required fields left empty, and the values the form calculates from
   * what was typed (only those that differ from what the row held).
   */
  function tfCheck(compiled, fields, before, changed, info, geometry = null) {
    const after = { ...(before || {}), ...(changed || {}) };
    const result = tfEvaluate(compiled, fields, after, before, info, geometry);
    const empty = FI.missing(result);
    const calculated = {};
    for (const name of result.calculated) {
      const value = result.values[name];
      const was = before ? before[name] : undefined;
      if (!(value === was || (value === null && was === undefined))) calculated[name] = value;
    }
    return { empty, calculated, result };
  }

  /** The sentence a refused row gets, by the form's labels: "Enter Reading for Station 1 to save." (M6). */
  function tfRequiredSentence(labels, rowName) {
    const list = labels.length > 1 ? `${labels.slice(0, -1).join(", ")} and ${labels[labels.length - 1]}` : labels[0] || "";
    return `Enter ${list} for ${rowName || "this row"} to save.`;
  }

  const pure = { tfEvaluate, tfLocked, tfLockWords, tfColumnTag, tfCheck, tfRequiredSentence };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }
  root.GraticulaTableForm = pure;

  /** The compiled form of the table's layer, kept while the layer and its form are the same. */
  let wmtfCompiled = null;
  function wmtfFormOf(layer) {
    const form = typeof wmfFormOf === "function" ? wmfFormOf(layer) : null;
    if (!form || !FI) return null;
    const text = JSON.stringify(form);
    if (!wmtfCompiled || wmtfCompiled.layer !== layer || wmtfCompiled.text !== text) wmtfCompiled = { layer, text, compiled: FI.compile(form) };
    return wmtfCompiled.compiled;
  }

  /** Per row, the fields its form keeps out of the controls; null where the layer has no form. */
  root.wmtfLocked = function wmtfLocked(layer, info, rows) {
    const compiled = wmtfFormOf(layer);
    if (!compiled) return null;
    return rows.map(feature => {
      try {
        return tfLocked(tfEvaluate(compiled, info.fields || [], feature.attributes || {}, feature.attributes || {}, info, feature.geometry || null));
      } catch {
        return new Map();
      }
    });
  };

  /**
   * The changed rows of the table, checked by the form: a required field left empty becomes the row's problem, which
   * keeps Save unavailable and is said where the table says a cell's problem; the calculated values go with the row.
   */
  root.wmtfCheck = function wmtfCheck(layer, info, changes, rows, named) {
    const compiled = wmtfFormOf(layer);
    if (!compiled) return;
    const byName = new Map((info.fields || []).map(f => [f.name, f]));
    for (const change of changes) {
      const feature = rows[change.index];
      if (!feature || change.problems.length) continue;
      const { empty, calculated, result } = tfCheck(compiled, info.fields || [], feature.attributes || {}, change.changed, info, feature.geometry || null);
      Object.assign(change.changed, calculated);
      if (empty.length) {
        const labels = empty.map(n => ((result.byField.get(n) || {}).element || {}).label || (byName.get(n) || {}).alias || n);
        change.formProblem = tfRequiredSentence(labels, named ? named(feature) : "");
        change.problems.push(change.formProblem);
        const controls = [...document.querySelectorAll(`#tableGrid [data-cell="${change.index}"]`)];
        const control = controls.find(c => empty.includes(c.dataset.field)) || controls[0] || null;
        if (control) {
          control.setAttribute("aria-invalid", "true");
          control.title = change.problems[change.problems.length - 1];
        }
        change.first = change.first || control;
      }
    }
  };
})(typeof globalThis !== "undefined" ? globalThis : this);
