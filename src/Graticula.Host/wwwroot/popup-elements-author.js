/*
  Authoring a pop-up made of elements — D-604, 2026-12-11, under ADR-110 and ADR-313 §7 (w) and (y). D-569 let Studio
  draw a pop-up Map Viewer wrote as `popupInfo.popupElements` (popup-elements.js) and keep it; this file is what lets
  the Pop-up panel write one: a new element of each kind, the elements moved and removed, and the checks Apply makes
  before it writes them. The panel's page glue is webmap-popup-designer.js.

  Every property written is one the public Web Map Specification names
  (developers.arcgis.com/web-map-specification/objects/popupElement/ and the pages of each kind):
  - text: `text`;
  - fields: `title`, `description`, `fieldInfos` — each `fieldName`, `label`, `visible` and `format` (absent: the
    pop-up's own `fieldInfos` are shown, as for an element Map Viewer wrote without them);
  - media: `title`, `description`, `mediaInfos` — each `type` (image, barchart, columnchart, linechart, piechart),
    `title`, `caption`, `altText`, and `value` (`sourceURL`, `linkURL` for an image; `fields`, `normalizeField` for a
    chart; mediaInfo/ and value/);
  - attachments: `title`, `description`, `displayType` (auto, carousel, list, preview), `attachmentKeywords`,
    `attachmentTypes` (application, audio, image, model, text, video);
  - relationship: `title`, `description`, `relationshipId`, `displayCount`, `orderByFields` (`field`, `order` asc or
    desc);
  - expression: `expressionInfo` — `title`, `expression`, `returnType` always `dictionary`.

  INFERRED (ADR-313 §7 (y)):
  - a pop-up that had no elements and is switched to elements starts with what it showed before: its text as a text
    element, else one fields element, and a media element without its own list when the pop-up has `mediaInfos`;
  - every fields element the panel writes owns its list — the fields shown, in order, with their labels and formats —
    as Map Viewer's does, seeded from the fields the pop-up showed (else every field); switched to elements, the
    panel's shared table moves into the first fields element (UX review of 2026-12-11, which retired the choice
    between an element's own list and the pop-up's);
  - a new relationship element names the layer's first relationship and three records; a new attachments element
    shows `auto`;
  - Apply refuses — and names the element by its number and kind — an empty pop-up, a text element without text, a
    media element with nothing to show, an image without an address, a chart without a field, a fields element with an
    empty list of its own, a relationship the layer does not have, an expression element that does not compile, and a
    `{name}` that is neither a field nor an expression of the pop-up;
  - a title, a description, a caption or an alternative text left empty is not written; nor is an empty keyword or
    type list, which would show no attachment rather than every one.

  Pure: no page, no network, so tests/studio-js runs it in Node. One global, GraticulaPopupAuthor, because Studio's
  classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  /** The kinds the panel adds, in the order its Add list offers them; utilityNetworkAssociations is kept, never added. */
  const ADDABLE = ["text", "fields", "media", "attachments", "relationship", "expression"];
  const MEDIA_TYPES = ["image", "columnchart", "barchart", "linechart", "piechart"];
  const MEDIA_NAMES = { image: "Image", columnchart: "Column chart", barchart: "Bar chart", linechart: "Line chart", piechart: "Pie chart" };
  const DISPLAY_TYPES = ["auto", "preview", "carousel", "list"];
  const ATTACHMENT_TYPES = ["image", "video", "audio", "application", "text", "model"];
  /** What a reader calls each kind of file (UX review of 2026-12-11: not the MIME type's first part). */
  const ATTACHMENT_TYPE_NAMES = { image: "Images", video: "Videos", audio: "Audio", application: "Documents (PDF, Office)", text: "Text files", model: "3D models" };
  const KIND_NAMES = {
    text: "Text", fields: "Fields", media: "Media", attachments: "Attachments", relationship: "Related records",
    expression: "Arcade element", utilityNetworkAssociations: "Utility network associations",
  };

  const clone = value => (value === undefined ? undefined : JSON.parse(JSON.stringify(value)));

  /**
   * A new element of `kind`. `layer` is what the layer describes: { relationships: [{ id, name }] }.
   */
  function blank(kind, layer = {}) {
    switch (kind) {
      case "text": return { type: "text", text: "" };
      case "fields": return { type: "fields" };
      case "media": return { type: "media", mediaInfos: [] };
      case "attachments": return { type: "attachments", displayType: "auto" };
      case "relationship": {
        const first = ((layer && layer.relationships) || [])[0];
        return { type: "relationship", relationshipId: first ? first.id : null, displayCount: 3 };
      }
      case "expression": return { type: "expression", expressionInfo: { title: "", expression: "", returnType: "dictionary" } };
      default: throw new Error(`An element of type '${kind}' cannot be added.`);
    }
  }

  /** A new image or chart for a media element. */
  function blankMedia(type) {
    if (!MEDIA_TYPES.includes(type)) throw new Error(`A media of type '${type}' cannot be added.`);
    return type === "image"
      ? { type, title: "", caption: "", value: { sourceURL: "", linkURL: "" } }
      : { type, title: "", caption: "", value: { fields: [] } };
  }

  /**
   * A media changed to another type: a chart stays a chart with its fields, an image and a chart swap their value for
   * a blank one, the title and caption kept.
   */
  function retypeMedia(media, type) {
    if (!MEDIA_TYPES.includes(type)) throw new Error(`A media of type '${type}' cannot be chosen.`);
    const wasImage = media.type === "image";
    const isImage = type === "image";
    if (wasImage === isImage) return { ...media, type };
    const fresh = blankMedia(type);
    return { ...media, type, value: fresh.value };
  }

  /**
   * The field infos a fields element starts with when it has none of its own: the pop-up's shown ones, with their
   * labels and formats, else every field of `fields` ([{ name, alias }]) — what the element showed until now.
   */
  function seedFieldInfos(popupInfo, fields = []) {
    const shown = ((popupInfo && popupInfo.fieldInfos) || []).filter(f => f && f.fieldName && f.visible !== false);
    if (shown.length) return shown.map(f => ({ fieldName: f.fieldName, label: f.label || f.fieldName, visible: true, ...(f.format ? { format: clone(f.format) } : {}) }));
    return (fields || []).filter(f => f && f.name).map(f => ({ fieldName: f.name, label: f.alias || f.name, visible: true }));
  }

  /**
   * The starting elements of a pop-up switched to elements: its own, copied; else what it showed — its text as a text
   * element, or a fields element — and a media element reading its `mediaInfos` if it has any. Every fields element
   * owns its field infos, as Map Viewer's do (UX review of 2026-12-11): one without them takes the pop-up's.
   */
  function starting(popupInfo, fields = []) {
    const own = popupInfo && Array.isArray(popupInfo.popupElements)
      ? popupInfo.popupElements.filter(e => e && typeof e.type === "string") : [];
    let out;
    if (own.length) out = clone(own);
    else {
      const text = popupInfo && typeof popupInfo.description === "string" && popupInfo.description.trim();
      out = [text ? { type: "text", text: popupInfo.description } : { type: "fields" }];
      if (popupInfo && Array.isArray(popupInfo.mediaInfos) && popupInfo.mediaInfos.length) out.push({ type: "media" });
    }
    for (const element of out) {
      if (element.type === "fields" && !Array.isArray(element.fieldInfos)) element.fieldInfos = seedFieldInfos(popupInfo, fields);
    }
    return out;
  }

  /** Moves `list[index]` by `delta` (−1 up, +1 down) in place; answers the new index, or the old one at an end. */
  function move(list, index, delta) {
    const to = index + delta;
    if (index < 0 || index >= list.length || to < 0 || to >= list.length) return index;
    const [item] = list.splice(index, 1);
    list.splice(to, 0, item);
    return to;
  }

  /** A comma-separated list as an array: trimmed, empties and repeats left out. */
  function listOf(text) {
    const out = [];
    for (const part of String(text ?? "").split(",")) {
      const t = part.trim();
      if (t && !out.includes(t)) out.push(t);
    }
    return out;
  }

  /** One line naming an element: its number, its kind and its title. */
  function describe(element, index) {
    const kind = KIND_NAMES[element && element.type] || `An element of type ${(element && element.type) || "unknown"}`;
    const title = element && (element.title || (element.type === "expression" && element.expressionInfo && element.expressionInfo.title));
    return `${index + 1}. ${kind}${title ? `: ${title}` : ""}`;
  }

  /**
   * The `{name}`s an element's strings use: [{ name, where, control, media }], `control` the property that holds it.
   * An Arcade element's script is not read.
   */
  function namesUsed(element) {
    const out = [];
    const add = (text, where, control, media = null) => {
      for (const m of String(text ?? "").matchAll(/\{([^}]+)\}/g)) out.push({ name: m[1].trim(), where, control, media });
    };
    if (!element) return out;
    if (element.type === "text") add(element.text, "its text", "text");
    add(element.title, "its title", "title");
    add(element.description, "its description", "description");
    if (element.type === "media") {
      (element.mediaInfos || []).forEach((m, i) => {
        if (!m) return;
        add(m.title, `the title of media ${i + 1}`, "mTitle", i);
        add(m.caption, `the caption of media ${i + 1}`, "mCaption", i);
        add(m.altText, `the alternative text of media ${i + 1}`, "mAlt", i);
        add((m.value || {}).sourceURL, `the address of media ${i + 1}`, "mSource", i);
        add((m.value || {}).linkURL, `the link of media ${i + 1}`, "mLink", i);
      });
    }
    return out;
  }

  /**
   * Why the elements cannot be applied, as `{ index, media, control, text }` — the element (−1 for the pop-up), the
   * media within it or null, the property the reader is taken to, and the sentence; empty when they can. `ctx`:
   * - `fieldNames` — the layer's fields; `expressionNames` — the pop-up's expressions (each without `expression/`);
   * - `relationshipIds` — the layer's relationships; `popupMediaInfos` — the pop-up's own `mediaInfos`;
   * - `compile(code)` — throws on a script that does not compile (GraticulaArcade.compile).
   */
  function problems(elements, ctx = {}) {
    const out = [];
    const list = (elements || []).filter(e => e && typeof e.type === "string");
    if (!list.length) return [{ index: -1, media: null, control: "add", text: "The pop-up has no elements. Add one, or choose A list of fields." }];
    const fieldNames = new Set((ctx.fieldNames || []).map(n => String(n).toLowerCase()));
    const expressionNames = new Set((ctx.expressionNames || []).map(n => String(n).toLowerCase()));
    const known = name => {
      const lower = String(name).toLowerCase();
      if (/^expression\//.test(lower)) return expressionNames.has(lower.slice(11).trim());
      return fieldNames.has(lower);
    };
    const relationships = new Set((ctx.relationshipIds || []).map(String));
    list.forEach((element, index) => {
      const who = `Element ${index + 1} (${KIND_NAMES[element.type] || element.type})`;
      const say = (text, control, media = null) => out.push({ index, media, control, text });
      switch (element.type) {
        case "text":
          if (!String(element.text ?? "").trim()) say(`${who} has no text.`, "text");
          break;
        case "fields":
          if (Array.isArray(element.fieldInfos) && !element.fieldInfos.some(f => f && f.visible !== false)) {
            say(`${who} shows no fields. Tick one.`, "field");
          }
          for (const f of element.fieldInfos || []) {
            if (f && f.fieldName && !known(f.fieldName)) say(`${who} shows ${f.fieldName}, which is not a field or an expression of this pop-up.`, "field");
          }
          break;
        case "media": {
          const own = Array.isArray(element.mediaInfos) ? element.mediaInfos : null;
          const shown = own || ctx.popupMediaInfos || [];
          if (!shown.length) say(`${who} has no image or chart. Add one.`, own ? "mediaKind" : "mOwn");
          (own || []).forEach((m, i) => {
            if (!m || !MEDIA_TYPES.includes(m.type)) return;
            const value = m.value || {};
            if (m.type === "image") {
              if (!String(value.sourceURL ?? "").trim()) say(`${who}: image ${i + 1} has no address.`, "mSource", i);
            } else {
              const fields = Array.isArray(value.fields) ? value.fields : [];
              if (!fields.length) say(`${who}: ${MEDIA_NAMES[m.type].toLowerCase()} ${i + 1} shows no field.`, "mField", i);
              for (const name of [...fields, ...(value.normalizeField ? [value.normalizeField] : [])]) {
                if (!known(name)) say(`${who}: ${MEDIA_NAMES[m.type].toLowerCase()} ${i + 1} names ${name}, which is not a field of this layer.`, "mField", i);
              }
            }
          });
          break;
        }
        case "relationship":
          if (element.relationshipId === null || element.relationshipId === undefined || !relationships.has(String(element.relationshipId))) {
            say(relationships.size
              ? `${who} names no relationship of this layer. Choose one.`
              : `${who} needs a relationship, and this layer has none.`, relationships.size ? "relationshipId" : "remove");
          }
          break;
        case "expression": {
          const code = String(((element.expressionInfo || {}).expression) ?? "").trim();
          if (!code) say(`${who} has no expression.`, "exprCode");
          else if (typeof ctx.compile === "function") {
            try { ctx.compile(code); } catch (e) { say(`${who} does not compile: ${e.message || e}`, "exprCode"); }
          }
          break;
        }
        default:
      }
      for (const { name, where, control, media } of namesUsed(element)) {
        if (!known(name)) say(`${who}: {${name}} in ${where} is not a field or an expression of this pop-up.`, control, media);
      }
    });
    return out;
  }

  /** An element as Apply writes it: copied, its empty optional strings and lists left out. */
  function clean(element) {
    const out = clone(element);
    for (const key of ["title", "description"]) {
      if (key in out && !String(out[key] ?? "").trim()) delete out[key];
    }
    if (out.type === "media" && Array.isArray(out.mediaInfos)) {
      out.mediaInfos = out.mediaInfos.map(m => {
        const media = { ...m };
        for (const key of ["title", "caption"]) media[key] = String(media[key] ?? "");
        if (!String(media.altText ?? "").trim()) delete media.altText;
        const value = { ...(media.value || {}) };
        if (media.type === "image") {
          value.sourceURL = String(value.sourceURL ?? "").trim();
          if (!String(value.linkURL ?? "").trim()) delete value.linkURL;
        } else if (!value.normalizeField) delete value.normalizeField;
        media.value = value;
        return media;
      });
    }
    if (out.type === "attachments") {
      for (const key of ["attachmentKeywords", "attachmentTypes"]) {
        if (key in out && (!Array.isArray(out[key]) || !out[key].length)) delete out[key];
      }
    }
    if (out.type === "relationship") {
      const n = Number(out.displayCount);
      if (Number.isInteger(n) && n > 0) out.displayCount = n; else delete out.displayCount;
      if (Array.isArray(out.orderByFields)) {
        out.orderByFields = out.orderByFields.filter(o => o && o.field).map(o => ({ field: o.field, order: String(o.order).toLowerCase() === "desc" ? "desc" : "asc" }));
        if (!out.orderByFields.length) delete out.orderByFields;
      }
    }
    if (out.type === "expression") {
      out.expressionInfo = { ...(out.expressionInfo || {}), returnType: "dictionary" };
      out.expressionInfo.expression = String(out.expressionInfo.expression ?? "").trim();
      if (!String(out.expressionInfo.title ?? "").trim()) delete out.expressionInfo.title;
    }
    return out;
  }

  /**
   * A fields element's own list with `name` shown or not: a row it had keeps its label and format, a new one is
   * labelled `label`; the list keeps its order and takes a new row at the end.
   */
  function toggleField(element, name, shown, label) {
    const infos = Array.isArray(element.fieldInfos) ? element.fieldInfos.map(f => ({ ...f })) : [];
    const at = infos.findIndex(f => f && String(f.fieldName).toLowerCase() === String(name).toLowerCase());
    if (shown) {
      if (at < 0) infos.push({ fieldName: name, label: label || name, visible: true });
      else infos[at].visible = true;
    } else if (at >= 0) infos.splice(at, 1);
    element.fieldInfos = infos;
    return element;
  }

  /** A fields element's row `name` moved up (−1) or down (+1) among the shown rows; answers whether it moved. */
  function moveField(element, name, delta) {
    const infos = Array.isArray(element.fieldInfos) ? element.fieldInfos : [];
    // Among the rows shown: a hidden row Map Viewer kept is stepped over, so a press always moves what is seen.
    const shown = infos.map((f, n) => (f && f.fieldName && f.visible !== false ? n : -1)).filter(n => n >= 0);
    const at = shown.findIndex(n => String(infos[n].fieldName).toLowerCase() === String(name).toLowerCase());
    const to = at + delta;
    if (at < 0 || to < 0 || to >= shown.length) return false;
    const [a, b] = [shown[at], shown[to]];
    [infos[a], infos[b]] = [infos[b], infos[a]];
    return true;
  }

  /** A shown row's label or format; a format that says nothing is removed. */
  function setFieldProperty(element, name, key, value) {
    const row = (element.fieldInfos || []).find(f => f && String(f.fieldName).toLowerCase() === String(name).toLowerCase());
    if (!row) return false;
    if (key === "format" && (!value || !Object.keys(value).length)) delete row.format;
    else row[key] = value;
    return true;
  }

  /** A chart's fields with `name` added or taken away, in the order they were chosen. */
  function toggleChartField(media, name, on) {
    const value = { ...(media.value || {}) };
    const fields = (Array.isArray(value.fields) ? value.fields : []).filter(n => n !== name);
    if (on) fields.push(name);
    value.fields = fields;
    media.value = value;
    return media;
  }

  const api = {
    ADDABLE, MEDIA_TYPES, MEDIA_NAMES, DISPLAY_TYPES, ATTACHMENT_TYPES, ATTACHMENT_TYPE_NAMES, KIND_NAMES,
    blank, blankMedia, retypeMedia, seedFieldInfos, starting, move, listOf, describe, namesUsed, problems, clean, toggleField,
    moveField, setFieldProperty, toggleChartField,
  };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaPopupAuthor = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
