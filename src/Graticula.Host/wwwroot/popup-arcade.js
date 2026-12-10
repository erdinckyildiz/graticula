/*
  A web map pop-up's Arcade expressions — D-552, 2026-12-10, under ADR-110 and ADR-313. A layer's
  `popupInfo.expressionInfos` (developers.arcgis.com/web-map-specification/objects/popupExpressionInfo/) are named
  scripts; a pop-up's title, its description and its field list name one as `{expression/<name>}` or as a field info
  whose `fieldName` is `expression/<name>`. This file compiles them and evaluates the ones a pop-up names against one
  feature, with Studio's Arcade (arcade.js), apart from any page: the map viewer (webmap-popup-arcade.js) calls it, and
  tests/studio-js runs it in Node.

  The pop-up profile (developers.arcgis.com/arcade/profiles/popup/) gives `$feature`, `$layer`, `$map`, `$datastore`,
  `$userInput` (where the reader clicked) and `$view` (the map's scale and time extent), and returns Text or a Number.
  `$layer`, `$map` and `$datastore` are FeatureSets that the caller lends (arcade-featureset.js's `formProfile`, as the
  editing card does for a form, D-476): an expression that reads one not fetched yet is *pending* — the caller shows it
  as being calculated, fetches what `needed` names and evaluates again. `$graph` (a knowledge graph) is refused by name.

  INFERRED (ADR-313 §7 (t)): an expression that fails shows as an empty value, as a value the feature does not have,
  and its error is answered beside it so the page can say which expression failed and why; only the expressions the
  pop-up names are evaluated, each once per feature; an expression's name is matched without regard to case.

  One global, GraticulaPopupArcade, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const inNode = typeof module === "object" && module.exports;
  const Arcade = inNode ? require("./arcade.js") : root.GraticulaArcade;
  // Read when evaluating, not when loading: the page may load these after this file.
  const fsLibrary = () => (inNode ? require("./arcade-featureset.js") : root.GraticulaArcadeFeatureSets);
  const formLibrary = () => (inNode ? require("./form-info.js") : root.GraticulaFormInfo);

  const PREFIX = "expression/";

  /** The variables the pop-up profile has and Studio does not give, with the reason. */
  const POPUP_REFUSED_VARIABLES = {
    $graph: "a knowledge graph is not served by this server",
    $featureset: "it belongs to other profiles, not to a pop-up",
  };

  /** The expression name a `{…}` or a `fieldName` holds, lower-cased, or null when it names a field. */
  function expressionName(text) {
    const t = String(text || "").trim();
    return t.toLowerCase().startsWith(PREFIX) ? t.slice(PREFIX.length).trim().toLowerCase() : null;
  }

  /** The key an expression element is compiled under (D-569): its index, in a form no `{expression/…}` can name. */
  function elementKey(index) {
    return `#element/${index}`;
  }

  /** Whether a pop-up is drawn from `popupElements` (D-569): it has at least one. */
  function usesElements(popupInfo) {
    return !!(popupInfo && Array.isArray(popupInfo.popupElements) && popupInfo.popupElements.some(e => e && typeof e.type === "string"));
  }

  function namesIn(text, out) {
    for (const m of String(text || "").matchAll(/\{([^}]+)\}/g)) {
      const name = expressionName(m[1]);
      if (name) out.add(name);
    }
  }

  function fieldNames(infos, out) {
    for (const f of infos || []) {
      if (!f || f.visible === false) continue;
      const name = expressionName(f.fieldName);
      if (name) out.add(name);
    }
  }

  function mediaNames(infos, out) {
    for (const m of infos || []) {
      if (!m) continue;
      for (const text of [m.title, m.caption, m.altText, (m.value || {}).sourceURL, (m.value || {}).linkURL]) namesIn(text, out);
      const value = m.value || {};
      for (const name of [...(Array.isArray(value.fields) ? value.fields : []), value.normalizeField, value.tooltipField]) {
        const n = expressionName(name);
        if (n) out.add(n);
      }
    }
  }

  /**
   * The names of the expressions a pop-up shows: in its title, its description and its visible field infos — or, when
   * it is drawn from `popupElements` (D-569), in its title and its elements, each expression element under its
   * `elementKey`.
   */
  function referenced(popupInfo) {
    const out = new Set();
    if (!popupInfo) return out;
    namesIn(popupInfo.title, out);
    if (usesElements(popupInfo)) {
      popupInfo.popupElements.forEach((element, index) => {
        if (!element) return;
        namesIn(element.title, out);
        namesIn(element.description, out);
        if (element.type === "text") namesIn(element.text, out);
        if (element.type === "fields") fieldNames(Array.isArray(element.fieldInfos) ? element.fieldInfos : popupInfo.fieldInfos, out);
        if (element.type === "media") mediaNames(Array.isArray(element.mediaInfos) ? element.mediaInfos : popupInfo.mediaInfos, out);
        if (element.type === "expression" && element.expressionInfo) out.add(elementKey(index));
      });
      return out;
    }
    namesIn(popupInfo.description, out);
    // The description replaces the field list when there is one (ADR-122), so its fields are not evaluated then.
    if (!popupInfo.description) fieldNames(popupInfo.fieldInfos, out);
    // An image's address may name one too.
    mediaNames(popupInfo.mediaInfos, out);
    return out;
  }

  /**
   * Compiles a pop-up's expressions once. Answers { byName: Map(lower name → {name, title, returnType, program | error}),
   * referenced: Set(lower name) }. A syntax error is kept as that expression's error.
   */
  function compile(popupInfo) {
    const byName = new Map();
    for (const info of (popupInfo && popupInfo.expressionInfos) || []) {
      if (!info || typeof info.name !== "string") continue;
      const entry = { name: info.name, title: info.title || info.name, returnType: info.returnType || "string" };
      try {
        entry.program = Arcade.compile(String(info.expression || ""));
      } catch (e) {
        entry.error = e.message || String(e);
      }
      byName.set(info.name.toLowerCase(), entry);
    }
    // D-569: an expression element carries its own expression, which answers a dictionary describing an element.
    if (usesElements(popupInfo)) {
      popupInfo.popupElements.forEach((element, index) => {
        if (!element || element.type !== "expression" || !element.expressionInfo) return;
        const info = element.expressionInfo;
        const entry = { name: elementKey(index), title: info.title || "An Arcade element", returnType: "dictionary", element: true };
        try {
          entry.program = Arcade.compile(String(info.expression || ""));
        } catch (e) {
          entry.error = e.message || String(e);
        }
        byName.set(elementKey(index), entry);
      });
    }
    return { byName, referenced: referenced(popupInfo) };
  }

  /** `$view`: the map's scale and its time extent, as the profile describes them. */
  function viewOf(context, zone) {
    const time = context.time || {};
    const at = ms => (Number.isFinite(ms) ? new Arcade.ArcDate(ms, zone) : null);
    return new Arcade.ArcDict({
      scale: Number.isFinite(context.scale) ? context.scale : null,
      timeProperties: new Arcade.ArcDict({
        currentStart: at(time.start), currentEnd: at(time.end),
        startIncluded: time.startIncluded !== false, endIncluded: time.endIncluded !== false,
      }, true),
    }, true);
  }

  /**
   * Evaluates the expressions a pop-up names against one feature. `context`:
   * - `attributes`, `geometry` (ArcGIS JSON) — the feature; `fields` and `layer` ({objectIdField, globalIdField,
   *   geometryType}) — its layer's description;
   * - `featureSets` — `request => {fields, features, geometryType, truncated} | {error} | null`, what the caller has
   *   fetched for `$layer`, `$map` and `$datastore`; without it those variables are refused by name;
   * - `userInput` — the clicked point (ArcGIS JSON); `scale`; `time` ({start, end} epoch ms); `zone`; `locale`.
   * Answers { values: Map, errors: Map(name → {message, failedLayer}), pending: Set, needed: [request] }.
   */
  function evaluate(compiled, context = {}) {
    const zone = context.zone || "local";
    const fields = context.fields || [];
    const FI = formLibrary();
    const toArcade = FI && FI.toArcade ? FI.toArcade : v => v;
    const known = new Set(fields.map(f => String(f.name).toLowerCase()));
    const dict = new Arcade.ArcDict();
    for (const f of fields) dict.set(f.name, toArcade((context.attributes || {})[f.name], f, zone));
    for (const [k, v] of Object.entries(context.attributes || {})) if (!known.has(k.toLowerCase())) dict.set(k, v);
    const layer = context.layer || {};
    const schema = { fields, objectIdField: layer.objectIdField, globalIdField: layer.globalIdField, geometryType: layer.geometryType };
    const $feature = new Arcade.ArcFeature(dict, context.geometry ? new Arcade.ArcGeometry(context.geometry) : null, true, schema);

    const source = typeof context.featureSets === "function" ? context.featureSets : null;
    const FS = source ? fsLibrary() : null;
    const lent = FS && FS.formProfile ? FS.formProfile(source, Arcade.zoneOf(zone)) : {};
    const profile = {
      ...lent,
      $feature,
      $userInput: context.userInput ? new Arcade.ArcGeometry(context.userInput) : null,
      $view: viewOf(context, Arcade.zoneOf(zone)),
    };
    const refusedVariables = { ...POPUP_REFUSED_VARIABLES };
    if (!source) {
      const why = "the layers of the map are not lent to the pop-up here";
      Object.assign(refusedVariables, { $layer: why, $map: why, $datastore: why });
    }

    const values = new Map();
    const errors = new Map();
    const pending = new Set();
    const needed = new Map();
    for (const name of compiled.referenced) {
      const entry = compiled.byName.get(name);
      if (!entry) {
        errors.set(name, { message: `The pop-up has no expression named '${name}'.` });
        continue;
      }
      if (entry.error) {
        errors.set(name, { message: said(entry.error) });
        continue;
      }
      try {
        const value = Arcade.run(entry.program, profile, { zone, featureSets: source, refusedVariables, locale: context.locale }).value;
        values.set(name, value);
      } catch (error) {
        if (error && error.name === "FeatureSetNeeded" && error.request) {
          pending.add(name);
          needed.set(FS.formRequestKey(error.request), error.request);
        } else {
          errors.set(name, { message: said(error.message || String(error)), failedLayer: error.failedLayer || null });
        }
      }
    }
    return { values, errors, pending, needed: [...needed.values()] };
  }

  /**
   * An engine error as a pop-up's reader reads it: the engine speaks of a form (it is the form engine of ADR-313), of
   * Field Maps and of a line number; a pop-up is not a form, ArcGIS's map viewer runs what Studio does not, and the
   * line is the map author's business.
   */
  function said(message) {
    return String(message || "")
      .replace(/Studio's form engine/g, "Studio's Arcade")
      .replace(/Field Maps runs (them|it)/g, "ArcGIS's map viewer runs $1")
      .replace(/ \(line \d+\)$/, "");
  }

  /**
   * The sentence a pop-up's reader is given for an expression that was not calculated, after its label: what it uses
   * and where to see the value, with no register ids (design review of 2026-12-10, item 3).
   */
  function readerNote(message, failedLayer = null) {
    const text = String(message || "");
    const fn = /The Arcade function (\w+) /.exec(text);
    const variable = /The profile variable '(\$\w+)'/.exec(text);
    const what = fn ? fn[1] : variable ? variable[1] : null;
    if (what && !failedLayer && /not built|not available in Studio/.test(text)) {
      return `uses ${what}, which Studio cannot calculate yet. Open the map in ArcGIS Map Viewer to see this value.`;
    }
    if (failedLayer) return `reads the layer '${failedLayer}', which could not be read. Close the pop-up and click again to retry.`;
    if (/has no expression named/.test(text)) return "the pop-up names an expression the map does not hold.";
    return `its expression failed: ${said(text).replace(/\s*\((?:ADR|D)-[^)]*\)/g, "")}`;
  }

  /**
   * An expression element's answer as the element it describes (D-569): a dictionary whose `type` is text, fields or
   * media, as plain JSON; anything else is an error naming what it answered.
   */
  function elementValue(value) {
    if (!(value instanceof Arcade.ArcDict)) {
      throw new Error(`An expression element answers a dictionary; this one answered ${Arcade.typeOf(value)}.`);
    }
    const json = Arcade.toJson(value);
    if (!["text", "fields", "media"].includes(json.type)) {
      throw new Error(`An expression element answers a text, fields or media element; this one answered type '${json.type ?? "none"}'.`);
    }
    return json;
  }

  /** An expression's value as the pop-up writes it: null as empty, a number as a number, the rest as Arcade's text. */
  function display(value) {
    if (value === null || value === undefined) return null;
    if (typeof value === "number") return value;
    return Arcade.toText(value);
  }

  const api = { PREFIX, POPUP_REFUSED_VARIABLES, expressionName, elementKey, usesElements, referenced, compile, evaluate, display,
    elementValue, said, readerNote };

  if (inNode) module.exports = api;
  else root.GraticulaPopupArcade = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
