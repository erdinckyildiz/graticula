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

  /** The fields a row's form keeps out of the table's controls: read-only for that row, or calculated. */
  function tfLocked(result) {
    const locked = new Set();
    for (const state of result.elements) {
      if (state.type !== "field" || !state.field) continue;
      if (!state.editable || state.calculated) locked.add(state.field.name);
    }
    return locked;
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

  /** The sentence a refused row gets, in the card's words. */
  function tfRequiredSentence(fieldsByName, empty, rowName) {
    const names = empty.map(n => (fieldsByName.get(n) || {}).alias || n);
    return `${names.join(", ")} ${names.length === 1 ? "is" : "are"} required by this layer's form${rowName ? ` (${rowName})` : ""}.`;
  }

  const pure = { tfEvaluate, tfLocked, tfCheck, tfRequiredSentence };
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
        return new Set();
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
      const { empty, calculated } = tfCheck(compiled, info.fields || [], feature.attributes || {}, change.changed, info, feature.geometry || null);
      Object.assign(change.changed, calculated);
      if (empty.length) {
        change.formProblem = tfRequiredSentence(byName, empty, named ? named(feature) : "");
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
