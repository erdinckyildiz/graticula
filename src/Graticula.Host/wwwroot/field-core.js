/*
  What Graticula Field asks of a web map, apart from any page — ADR-399. The app draws its map with Studio's own engine (field-map.js)
  and fills in every form with one native filler, which reads `graticula-form/1`. This file turns a layer and its web map form
  (`formInfo`, ADR-313) into that model, and one feature into what its card says. tests/studio-js runs it in Node.

  A form's Arcade stays Arcade: the model holds what is fixed, and `rules` answers the rest from the values as they are, with the
  engine Studio's editing card uses (form-info.js). Two evaluators of one form would end up disagreeing about data.
*/
(function (root) {
  "use strict";

  const inNode = typeof module === "object" && module.exports;
  const F = () => (inNode ? require("./form-info.js") : root.GraticulaFormInfo);
  const PA = () => (inNode ? require("./popup-arcade.js") : root.GraticulaPopupArcade);
  const PC = () => (inNode ? require("./popup-card.js") : root.GraticulaPopupCard);

  const PLACE = "__place", PHOTO = "__photo";
  const same = (a, b) => String(a).toLowerCase() === String(b).toLowerCase();
  const can = (info, what) => String((info && info.capabilities) || "").split(",").some(c => same(c.trim(), what));
  const PLACES = { esriGeometryPoint: "geopoint", esriGeometryPolyline: "geotrace", esriGeometryPolygon: "geoshape" };

  /** How a field's answer is asked for and how it is written back: null for a type nobody types in. */
  function kindOf(field) {
    switch (field.type) {
      case "esriFieldTypeSmallInteger": case "esriFieldTypeInteger": case "esriFieldTypeBigInteger": return { type: "integer", as: "integer" };
      case "esriFieldTypeSingle": case "esriFieldTypeDouble": return { type: "decimal", as: "decimal" };
      case "esriFieldTypeDate": return { type: "dateTime", as: "dateTime" };
      case "esriFieldTypeDateOnly": return { type: "date", as: "dateText" };
      case "esriFieldTypeTimeOnly": return { type: "time", as: "timeText" };
      case "esriFieldTypeString": case "esriFieldTypeGUID": return { type: "text", as: "text" };
      default: return null;
    }
  }

  /** The fields a person fills in: editable, and neither the database's bookkeeping nor who edited and when. */
  function askable(info) {
    const tracking = Object.values((info && info.editFieldsInfo) || {}).filter(v => typeof v === "string");
    return ((info && info.fields) || []).filter(f => f && f.name && f.editable !== false && kindOf(f) && !PC().systemField(f.name, info) && !tracking.some(t => same(t, f.name)));
  }

  const typeFieldOf = info => {
    const named = info && (info.subtypeField || info.subtypeFieldName || info.typeIdField);
    return named ? ((info.fields || []).find(f => same(f.name, named)) || {}).name || null : null;
  };

  /** What may be added to a layer: its templates, those of its types, or the layer itself when it names none. */
  function templates(info) {
    const typeField = typeFieldOf(info), out = [];
    const put = (t, type) => out.push({ key: String(out.length), name: (t && t.name) || (type && type.name) || "", attributes: {
      ...((t && t.prototype && t.prototype.attributes) || {}), ...(type && typeField ? { [typeField]: type.id } : {}) } });
    for (const t of (info && info.templates) || []) put(t, null);
    for (const type of (info && info.types) || []) { if ((type.templates || []).length) type.templates.forEach(t => put(t, type)); else put(null, type); }
    return out.length ? out : [{ key: "0", name: "", attributes: {} }];
  }

  /** true or false when an expression is one of the two, whatever its name; null when it has to be calculated. */
  function fixed(formInfo, name, otherwise) {
    if (typeof name !== "string") return otherwise;
    if (name === "expr/system/true") return true;
    if (name === "expr/system/false") return false;
    const found = F().expressionInfo(formInfo, name), text = String((found && found.expression) || "").trim().replace(/;$/, "").toLowerCase();
    return text === "true" ? true : text === "false" ? false : null;
  }

  /**
   * A layer's form as the filler reads one. `o`: `id`, `title`, `url`, `info` (the layer's description), `formInfo` (the web map's form,
   * or none), `attributes` (what a new feature starts with), `editing`, `place` (false leaves the location out), `words` ({location, photo}).
   * Answers `{ doc, arcade, left }`: whether `rules` has to be asked, and what of the form the app does not have.
   */
  function formDoc(o) {
    const info = o.info || {}, own = o.formInfo && Array.isArray(o.formInfo.formElements) && o.formInfo.formElements.length ? o.formInfo : null;
    const form = own || F().fromFields(askable(info), o.title);
    const fieldOf = name => (info.fields || []).find(f => same(f.name, name));
    const typeField = typeFieldOf(info), choices = {}, columns = {}, left = new Set(), asked = new Set();
    let arcade = false;
    const dynamic = (name, otherwise) => { const v = fixed(form, name, otherwise); if (v === null) arcade = true; return v; };

    /** A field's list: its types, its coded values, and those its types give it, each shown for its own type only. */
    function listOf(field) {
      if (typeField && same(field.name, typeField) && (info.types || []).length) return { list: (info.types || []).map(t => ({ name: String(t.id), labels: { "": String(t.name) } })) };
      const coded = d => (d && d.type === "codedValue" && Array.isArray(d.codedValues) ? d.codedValues : null);
      const line = (c, extra) => ({ name: String(c.code), labels: { "": String(c.name) }, ...extra });
      const base = coded(field.domain), byType = typeField && !same(field.name, typeField) ? (info.types || []).filter(t => coded(t.domains && t.domains[field.name])) : [];
      if (!byType.length) return base ? { list: base.map(c => line(c)) } : null;
      const list = byType.flatMap(t => coded(t.domains[field.name]).map(c => line(c, { filters: { kind: String(t.id) } })));
      for (const t of (info.types || []).filter(t => !byType.includes(t))) for (const c of base || []) list.push(line(c, { filters: { kind: String(t.id) } }));
      if (base) for (const c of base) list.push(line(c, { filters: { kind: "" } }));
      return { list, filter: `kind = \${${typeField}}` };
    }

    function question(element) {
      const field = fieldOf(element.fieldName), kind = field && kindOf(field);
      if (!field || !kind || asked.has(field.name)) return null;
      asked.add(field.name);
      columns[field.name] = field.name;
      const input = element.inputType || {}, own = listOf(field), q = { kind: "question", name: field.name, type: kind.type, labels: { "": String(element.label || field.alias || field.name) }, appearance: [], parameters: { as: kind.as } };
      const hint = element.hint || element.description;
      if (hint) q.hints = { "": String(hint) };
      if (own || input.type === "dynamic-choice") {
        q.type = "select_one"; q.list = field.name; choices[field.name] = own ? own.list : [];
        if (own && own.filter) q.choiceFilter = own.filter;
        if (input.type === "dynamic-choice") arcade = true;
        if (input.type !== "radio-buttons" && input.type !== "switch" && choices[field.name].length > 5) q.appearance.push("minimal");
      } else if (input.type === "barcode-scanner") q.type = "barcode";
      else if (input.type === "text-area" || (field.type === "esriFieldTypeString" && Number(field.length) > 255)) q.appearance.push("multiline");
      else if (field.type === "esriFieldTypeDate" && (input.includeTime === false || input.type === "date-picker")) q.type = "date";
      const rules = [], range = field.domain && field.domain.type === "range" && Array.isArray(field.domain.range) ? field.domain.range : null;
      const whole = { esriFieldTypeSmallInteger: [-32768, 32767], esriFieldTypeInteger: [-2147483648, 2147483647] }[field.type], most = Number(input.maxLength) || Number(field.length);
      if (!own && range) rules.push(`. >= ${range[0]} and . <= ${range[1]}`); else if (!own && whole) rules.push(`. >= ${whole[0]} and . <= ${whole[1]}`);
      if (!own && field.type === "esriFieldTypeString" && most > 0) rules.push(`string-length(.) <= ${most}`);
      if (!own && Number(input.minLength) > 0) rules.push(`string-length(.) >= ${Number(input.minLength)}`);
      if (rules.length) {
        q.constraint = rules.join(" and ");
        const say = o.words || {};
        const text = range ? say.between : most > 0 && field.type === "esriFieldTypeString" ? say.length : null, parts = range || [Number(input.minLength) || 0, most];
        if (text) q.constraintMessages = { "": text.replace("{0}", parts[0]).replace("{1}", parts[1]) };
      }
      const shown = dynamic(element.visibilityExpression, true), open = field.editable === false ? false : dynamic(element.editableExpression, true);
      if (open === false) { q.readOnly = "yes"; if (typeof element.valueExpression === "string" && field.editable !== false) arcade = true; }
      if (field.nullable === false || dynamic(element.requiredExpression, false) === true) q.required = "yes";
      if (shown === false) q.type = "hidden";
      return q;
    }

    const body = [];
    F().walk(form).forEach(({ key, element, group }) => {
      if (!element || typeof element !== "object") return;
      const into = group ? (body.find(n => n.element === group) || { body: [] }).body : body;
      if (element.type === "group") {
        const shown = dynamic(element.visibilityExpression, true);
        if (shown === false) return;
        body.push({ kind: "group", name: `g${key}`, labels: { "": String(element.label || "") }, body: [], element });
      } else if (element.type === "field") { const q = question(element); if (q) into.push(q); else if (!fieldOf(element.fieldName)) left.add("field"); }
      else if (element.type === "text") {
        const shown = dynamic(element.visibilityExpression, true), text = String(element.text || "");
        if (/\{[^}]+\}/.test(text)) arcade = true;
        if (shown !== false) into.push({ kind: "question", name: `t${key}`, type: "note", labels: { "": text } });
      } else if (element.type === "relationship") left.add("related");
    });
    for (const n of body) delete n.element;

    // What a new feature's template gives and the form does not ask is kept all the same.
    for (const name of Object.keys(o.attributes || {})) {
      const field = fieldOf(name), kind = field && kindOf(field);
      if (!o.editing && kind && !asked.has(field.name) && field.editable !== false && o.attributes[name] !== null && o.attributes[name] !== undefined) {
        asked.add(field.name); columns[field.name] = field.name;
        body.push({ kind: "question", name: field.name, type: "hidden", labels: {}, parameters: { as: kind.as } });
      }
    }
    // A type the form does not ask still decides the lists.
    const place = o.place === false ? null : PLACES[info.geometryType];
    if (place) body.unshift({ kind: "question", name: PLACE, type: place, labels: { "": (o.words && o.words.location) || "Location" }, required: "yes" });
    if (info.hasAttachments) body.push({ kind: "question", name: PHOTO, type: "image", labels: { "": (o.words && o.words.photo) || "Photo" } });

    const start = {};
    for (const f of (o.editing ? [] : info.fields || [])) if (columns[f.name] && f.defaultValue !== null && f.defaultValue !== undefined) start[f.name] = f.defaultValue;
    for (const [name, v] of Object.entries(o.attributes || {})) { const f = fieldOf(name); if (f && columns[f.name] && v !== null && v !== undefined) start[f.name] = v; }
    return {
      arcade: !!own && arcade, left: [...left],
      doc: {
        id: o.id, title: o.title,
        form: { format: "graticula-form/1", title: o.title, languages: [], basemap: o.basemap || "osm", root: { kind: "group", name: "", labels: {}, body }, choices },
        publication: { layers: [{ repeat: "", url: o.url, location: place ? PLACE : null, columns, attachments: info.hasAttachments ? [PHOTO] : [], globalId: info.supportsApplyEditsWithGlobalIds === false ? "" : info.globalIdField || "" }] },
      },
      start,
    };
  }

  /**
   * What a form's Arcade says of the values as they are. `o`: `form` (compiled, kept by the caller), `info`, `values` (attributes),
   * `original`, `geometry`, `editing`, `before` (the last answer's `shown`). Answers each element's state by the name it has in the model.
   */
  function rules(o) {
    const info = o.info || {}, previous = o.before ? new Map(Object.entries(o.before)) : null;
    const got = F().evaluate(o.form, { fields: info.fields || [], values: o.values, original: o.original || {}, geometry: o.geometry || null, layer: info, editType: o.editing ? "UPDATE" : "INSERT", previousVisible: previous });
    const out = { rules: {}, values: {}, problems: [], shown: {} };
    for (const s of got.elements) {
      const name = s.type === "field" ? s.field && s.field.name : s.type === "group" ? `g${s.key}` : s.type === "text" ? `t${s.key}` : null;
      if (!name) continue;
      const r = out.rules[name] = { visible: !!s.visible };
      if (s.type === "field") {
        r.required = !!s.required; r.editable = !!s.editable; out.shown[name] = !!s.visible;
        if (s.choices) r.choices = s.choices.map(c => ({ name: String(c.code), label: String(c.name) }));
      }
      if (s.type === "text") r.label = s.text;
    }
    for (const name of [...got.calculated, ...got.cleared]) out.values[name] = got.values[name] === undefined ? null : got.values[name];
    // Said once each: what an expression names, and not where in it.
    out.problems = [...new Set(got.errors.map(e => String(e.message).replace(/ \(line \d+\)$/, "")))].slice(0, 5);
    if (got.needed.length) out.problems.push("other-layers");
    return out;
  }

  const plain = html => String(html || "").replace(/<br\s*\/?>|<\/(p|div|li|h\d|tr)>/gi, "\n").replace(/<[^>]+>/g, "")
    .replace(/&nbsp;/g, " ").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, "&").replace(/[ \t]+/g, " ").replace(/\n{3,}/g, "\n\n").trim();

  /**
   * One feature's card: its title and its parts in the pop-up's order, each a list of `{ label, value, link }` or a text. What a card
   * in the app does not draw (charts, pictures from an address, related records) is left out and counted in `left`.
   */
  function card(o) {
    const { popup, attributes, info } = o, parts = [], C = PC();
    let left = 0;
    const title = () => {
      const name = info && info.displayField && Object.keys(attributes).find(k => same(k, info.displayField)), v = name ? attributes[name] : null;
      return v === null || v === undefined || v === "" ? o.title || "" : String(C.codedName(info, name, v, attributes));
    };
    const link = v => (/^https?:\/\/\S+$/i.test(v) ? v : undefined);
    const byElements = !!(popup && Array.isArray(popup.popupElements) && popup.popupElements.length);
    if (!C.hasOwn(popup, byElements)) {
      const types = new Map(((info && info.fields) || []).map(f => [f.name, f]));
      parts.push({ rows: Object.keys(attributes).filter(k => !C.systemField(k, info)).map(k => {
        const f = types.get(k) || {}, v = attributes[k], named = C.codedName(info, k, v, attributes), text = v === null || v === undefined ? "—" : named !== v ? String(named) : C.formatValue(v, null, f.type);
        return { label: f.alias || k, value: text, link: link(text) };
      }) });
      return { title: title(), parts, left };
    }
    const compiled = PA().compile(popup), ran = PA().evaluate(compiled, { attributes, geometry: o.geometry, fields: (info && info.fields) || [], layer: info || {}, scale: o.scale });
    const expressions = { get: name => {
      const n = PA().expressionName(name);
      if (!n) return undefined;
      if (ran.errors.has(n) || ran.pending.has(n)) return { error: true };
      return { value: PA().display(ran.values.get(n)) };
    } };
    const P = C.parts(popup, { attributes, info, expressions });
    const fill = text => plain(String(text || "").replace(/\{([^}]+)\}/g, (_, name) => P.value(name.trim())));
    const rowsOf = infos => (infos || []).filter(f => f && f.visible !== false && f.fieldName).map(f => {
      const n = PA().expressionName(f.fieldName), e = n && compiled.byName.get(n), field = ((info && info.fields) || []).find(x => same(x.name, f.fieldName)), v = P.value(f.fieldName);
      return { label: f.label || (e && e.title) || (field && field.alias) || f.fieldName, value: v, link: link(v) };
    });
    if (byElements) for (const e of popup.popupElements) {
      if (!e) continue;
      if (e.type === "fields") parts.push({ title: e.title ? fill(e.title) : undefined, rows: rowsOf(e.fieldInfos || popup.fieldInfos) });
      else if (e.type === "text") { const text = fill(e.text); if (text) parts.push({ text }); }
      else if (e.type !== "attachments") left++;
    }
    else if (popup.description) parts.push({ text: fill(popup.description) });
    else parts.push({ rows: rowsOf(popup.fieldInfos) });
    if (!byElements) left += (popup.mediaInfos || []).length;
    return { title: plain(P.title) || title(), parts: parts.filter(p => p.text || (p.rows && p.rows.length)), left };
  }

  /** The layers of a web map that draw, bottom first, groups opened; a hidden group hides what is in it. */
  function layersOf(webmap) {
    const out = [];
    const walk = (list, hidden) => { for (const l of list || []) {
      if (!l || typeof l !== "object") continue;
      const off = hidden || l.visibility === false;
      if (Array.isArray(l.layers) && /^GroupLayer$/i.test(l.layerType || "")) walk(l.layers, off); else out.push({ op: l, visible: !off });
    } };
    walk(webmap && webmap.operationalLayers, false);
    return out;
  }

  /** A line or an area the filler can be given to change: one part, and few enough corners to read as a list. */
  function editablePlace(geometry) {
    if (!geometry) return true;
    if (geometry.x !== undefined) return true;
    const parts = geometry.paths || geometry.rings;
    return !!parts && parts.length === 1 && parts[0].length <= 60 && parts[0].every(p => p.length < 3);
  }

  // ------------------------------------------------------------------- an area kept on the phone (ADR-402)

  const HALF = 20037508.342789244;
  const mercator = ([lon, lat]) => [lon / 180 * HALF, Math.log(Math.tan((90 + Math.max(-89.9, Math.min(89.9, lat))) * Math.PI / 360)) / Math.PI * HALF];
  const degrees = ([x, y]) => [x / HALF * 180, Math.atan(Math.exp(y / HALF * Math.PI)) * 360 / Math.PI - 90];
  const lonLat = p => [...degrees(p), ...p.slice(2)];
  const parts = g => (g ? g.paths || g.rings || (g.points ? [g.points] : g.x !== undefined ? [[[g.x, g.y]]] : []) : []);

  function boxOf(g) {
    const b = [Infinity, Infinity, -Infinity, -Infinity];
    for (const part of parts(g)) for (const [x, y] of part) { if (x < b[0]) b[0] = x; if (y < b[1]) b[1] = y; if (x > b[2]) b[2] = x; if (y > b[3]) b[3] = y; }
    return b;
  }

  function inDegrees(g) {
    if (!g) return g;
    if (g.x !== undefined) { const [x, y] = degrees([g.x, g.y]); return { ...g, x, y }; }
    const out = { ...g };
    for (const k of ["paths", "rings"]) if (g[k]) out[k] = g[k].map(part => part.map(lonLat));
    if (g.points) out.points = g.points.map(lonLat);
    return out;
  }

  /**
   * What a layer's `query` answers, from the rows of an area on the phone: those with the ids asked for, or those whose box meets the one
   * asked about. The rows are in Web Mercator. Everything else a query may ask was settled when the rows were taken.
   * @param {{ features: object[] }} rows @param {URLSearchParams} q
   */
  function keptAnswer(rows, q) {
    const all = rows.features || [], id = rows.objectIdFieldName || "objectid", most = Number(q.get("resultRecordCount")) || Infinity;
    let found;
    if (q.get("objectIds")) { const asked = new Set(q.get("objectIds").split(",").map(Number)); found = all.filter(f => asked.has(Number(f.attributes[id]))); }
    else if (q.get("geometry")) {
      const a = q.get("geometry").split(",").map(Number);
      found = all.filter(f => { const b = f.box || (f.box = boxOf(f.geometry)); return b[0] <= a[2] && b[2] >= a[0] && b[1] <= a[3] && b[3] >= a[1]; });
    } else found = all;
    const cut = found.length > most, geographic = Number(q.get("outSR")) === 4326;
    return { ...rows, spatialReference: geographic ? { wkid: 4326 } : { wkid: 102100, latestWkid: 3857 }, exceededTransferLimit: cut || undefined,
      features: found.slice(0, most).map(f => ({ attributes: { ...f.attributes }, geometry: geographic ? inDegrees(f.geometry) : f.geometry })) };
  }

  /** How many tiles lie in a box of Web Mercator from zoom 0 to `zoom`, in a grid whose first tile is the world. */
  function tilesIn([x0, y0, x1, y1], zoom, each) {
    let n = 0;
    for (let z = 0; z <= zoom; z++) {
      const size = 2 * HALF / 2 ** z, last = 2 ** z - 1, at = v => Math.max(0, Math.min(last, v));
      const a = at(Math.floor((x0 + HALF) / size)), b = at(Math.ceil((x1 + HALF) / size) - 1), c = at(Math.floor((HALF - y1) / size)), d = at(Math.ceil((HALF - y0) / size) - 1);
      if (each) for (let x = a; x <= b; x++) for (let y = c; y <= d; y++) each(z, x, y);
      n += (b - a + 1) * (d - c + 1);
    }
    return n;
  }

  const api = { keptAnswer, tilesIn, mercator, degrees, PLACE, PHOTO, PLACES, can, askable, templates, typeFieldOf, formDoc, rules, card, layersOf, editablePlace };
  if (inNode) module.exports = api; else root.GraticulaFieldCore = api;
})(typeof window !== "undefined" ? window : globalThis);
