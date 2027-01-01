/*
  One feature's pop-up as a web map describes it — ADR-110 (`popupInfo`: a title written with `{field}`, the fields
  shown in order under their labels), ADR-118 (each field's format), ADR-122 (text with its fields filled in, an image
  from a field) and D-569 (a pop-up written as `popupElements`, drawn by popup-elements.js). Until 2026-12-22 this was
  the map viewer's alone (webmap.js's wmPopupMarkup); dashboards and experiences drew every attribute of a feature
  whatever the web map said (ADR-361 §5.35 step 6). It is now one drawing for the three, apart from any page, so
  tests/studio-js runs it in Node.

  `markup(popup, options)` answers the card's markup. What a page has and this file does not — the Arcade expressions'
  answers and the elements' attachments and related records — is lent through `options.expressions` and
  `options.elements`, as webmap.js and dashboard.js each do.

  One global, GraticulaPopupCard, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const NUMBER_TYPES = new Set(["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeBigInteger",
    "esriFieldTypeSingle", "esriFieldTypeDouble"]);

  function esc(value) {
    return String(value ?? "").replace(/[&<>"']/g,
      c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }

  /**
   * The page's language where it is not English, for dates and numbers written in it (ADR-361 ux review 29: a Turkish
   * page wrote 3,25 beside 12/24/2025); null on an English page, whose words below are ArcGIS's own.
   */
  function pageLocale() {
    const lang = typeof document !== "undefined" && document.documentElement ? String(document.documentElement.lang || "") : "";
    if (!lang || /^en\b/i.test(lang)) return null;
    try { return Intl.DateTimeFormat.supportedLocalesOf([lang]).length ? lang : null; } catch { return null; }
  }

  /** A value in its format: a number with its places and separators, a date in the format named. */
  function formatValue(value, format, type) {
    const here = pageLocale();
    if (type === "esriFieldTypeDate" && Number.isFinite(Number(value)) && here) {
      const d = new Date(Number(value));
      const time = { hour: "numeric", minute: "2-digit" };
      const ways = { shortDate: { year: "numeric", month: "numeric", day: "numeric" }, dayShortMonthYear: { day: "numeric", month: "short", year: "numeric" },
        longMonthDayYear: { month: "long", day: "numeric", year: "numeric" }, longDate: { weekday: "long", month: "long", day: "numeric", year: "numeric" } };
      ways.shortDateShortTime = { ...ways.shortDate, ...time };
      ways.shortDateLE = ways.shortDate;
      ways.shortDateLEShortTime = ways.shortDateShortTime;
      return d.toLocaleString(here, ways[(format && format.dateFormat) || "shortDateShortTime"] || ways.shortDateShortTime);
    }
    if (type === "esriFieldTypeDate" && Number.isFinite(Number(value))) {
      const d = new Date(Number(value));
      const months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October",
        "November", "December"];
      const days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
      const [day, month, year] = [d.getDate(), d.getMonth(), d.getFullYear()];
      const h12 = d.getHours() % 12 || 12;
      const time = `${h12}:${String(d.getMinutes()).padStart(2, "0")} ${d.getHours() < 12 ? "AM" : "PM"}`;
      const us = `${month + 1}/${day}/${year}`;
      const le = `${day}/${month + 1}/${year}`;
      return ({
        shortDate: us,
        dayShortMonthYear: `${day} ${months[month].slice(0, 3)} ${year}`,
        longMonthDayYear: `${months[month]} ${day}, ${year}`,
        longDate: `${days[d.getDay()]}, ${months[month]} ${day}, ${year}`,
        shortDateShortTime: `${us} ${time}`,
        shortDateLE: le,
        shortDateLEShortTime: `${le} ${time}`,
      })[(format && format.dateFormat) || "shortDateShortTime"] || `${us} ${time}`;
    }
    if (NUMBER_TYPES.has(type) && format && Number.isFinite(Number(value))) {
      const places = Number.isFinite(Number(format.places)) ? Number(format.places) : undefined;
      return Number(value).toLocaleString(here || "en-US", {
        minimumFractionDigits: places, maximumFractionDigits: places ?? 20, useGrouping: !!format.digitSeparator,
      });
    }
    return String(value);
  }

  /**
   * Whether an attribute is the database's bookkeeping rather than something about the feature — the object id, the
   * global id, and the area and length a geodatabase keeps beside the shape. ArcGIS's pop-ups leave them out by default.
   */
  function systemField(name, info) {
    const lower = String(name).toLowerCase();
    if (info) {
      if ([info.objectIdField, info.globalIdField].filter(Boolean).some(n => n.toLowerCase() === lower)) return true;
      const field = (info.fields || []).find(f => f.name && f.name.toLowerCase() === lower);
      if (field && ["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry"].includes(field.type)) return true;
    }
    return /^(objectid|fid|globalid|shape__?(area|length)|shape_(area|length)|st_(area|length)\(.*\))$/i.test(lower);
  }

  /**
   * A field's value as a person reads it: a coded value's name from the field's domain — the subtype's own when the
   * feature's subtype gives the field one — and otherwise the value itself (ADR-312 design re-review 2026-11-23, N5).
   */
  function codedName(info, name, value, attributes = null) {
    if (value === null || value === undefined || !info) return value;
    const field = (info.fields || []).find(f => f.name && f.name.toLowerCase() === String(name).toLowerCase());
    if (!field) return value;
    let domain = field.domain;
    const typeField = info.subtypeField || info.typeIdField;
    // The field that says which type a feature is holds the type's number; what is read is its name.
    if (typeField && field.name.toLowerCase() === String(typeField).toLowerCase()) {
      const type = (info.types || []).find(t => String(t.id) === String(value));
      if (type && type.name) return type.name;
    }
    const typeCode = typeField && attributes ? attributes[typeField] : null;
    if (typeCode !== null && typeCode !== undefined) {
      const kind = (info.types || []).find(t => String(t.id) === String(typeCode));
      const own = kind && kind.domains && kind.domains[field.name];
      if (own && own.type === "codedValue") domain = own;
    }
    if (!domain || domain.type !== "codedValue") return value;
    const coded = (domain.codedValues || []).find(c => String(c.code) === String(value));
    return coded ? coded.name : value;
  }

  /** The field an image media info is drawn from, when its address is one `{field}` (ADR-122). */
  function imageField(popup) {
    const media = popup && Array.isArray(popup.mediaInfos) ? popup.mediaInfos.find(m => m && m.type === "image") : null;
    const url = media && media.value && media.value.sourceURL;
    const m = /^\s*\{([^}]+)\}\s*$/.exec(url || "");
    return m ? m[1].trim() : null;
  }

  /** Every attribute but the system ones, as table rows: a feature whose layer has no pop-up of its own. */
  function attributeRows(attributes, info) {
    const aliases = new Map(((info && info.fields) || []).map(f => [f.name, f.alias || f.name]));
    const types = new Map(((info && info.fields) || []).map(f => [f.name, f.type]));
    return Object.keys(attributes || {}).filter(key => !systemField(key, info)).map(key => {
      const v = attributes[key];
      const named = codedName(info, key, v, attributes);
      return `<tr><th scope="row" translate="no">${esc(aliases.get(key) || key)}</th>
    <td translate="no">${esc(v === null ? "—" : named !== v ? String(named) : formatValue(v, null, types.get(key)))}</td></tr>`;
    }).join("");
  }

  /** Whether the web map's pop-up decides what a card shows: it has elements or a field list. */
  function hasOwn(popup, byElements = false) {
    return !!(popup && (byElements || Array.isArray(popup.fieldInfos)));
  }

  /**
   * The pieces a card is made of, for one feature: `value(name, ownFormat)` — a field's or an expression's value as
   * text — the formats and the field types, and the title with its fields filled in.
   */
  function parts(popup, { attributes, info, expressions = null }) {
    const formats = new Map((popup.fieldInfos || []).filter(f => f && f.format).map(f => [f.fieldName, f.format]));
    const types = new Map(((info && info.fields) || []).map(f => [f.name, f.type]));
    // D-604: a fields element's own field info may carry its own format, which wins over the pop-up's.
    const value = (name, own = null) => {
      const format = own || formats.get(name);
      const said = expressions ? expressions.get(name) : undefined;
      if (said) {
        if (said.pending) return "…";
        if (said.error || said.value === null || said.value === undefined) return "—";
        return typeof said.value === "number" ? formatValue(said.value, format, "esriFieldTypeDouble") : String(said.value);
      }
      const v = (attributes || {})[name];
      if (v === null || v === undefined) return "—";
      const named = codedName(info, name, v, attributes);
      return named !== v ? String(named) : formatValue(v, format, types.get(name));
    };
    const title = popup.title ? String(popup.title).replace(/\{([^}]+)\}/g, (_, name) => value(name.trim())) : "";
    return { value, formats, types, title };
  }

  /**
   * One feature's card. `options`: `attributes`, `info` (its layer's description), `expressions` (the pop-up's Arcade
   * answers: `get(name)`, `title(name)`, `notes()`, `element(index)`), and `elements` — called with the card's parts
   * when the pop-up is drawn from its elements, answering their markup. Without a pop-up of its own, every attribute
   * but the system ones is listed.
   */
  function markup(popup, { attributes, info, expressions = null, elements = null } = {}) {
    if (!hasOwn(popup, !!elements)) {
      return `<table class="feature">${attributeRows(attributes, info)
        || `<tr><td>No attributes besides its identifiers.</td></tr>`}</table>`;
    }
    const { value, formats, types, title } = parts(popup, { attributes, info, expressions });
    // What the author wrote and what the feature holds is never put through the page's translation (ux review of step 6).
    const heading = title ? `<h4 class="ptitle" translate="no">${esc(title)}</h4>` : "";
    const notes = expressions ? expressions.notes() : "";
    if (elements) return `${heading}<div translate="no">${elements({ value, formats, types })}</div>${notes}`;
    const rows = popup.fieldInfos.filter(f => f && f.visible !== false && f.fieldName)
      .map(f => `<tr><th scope="row" translate="no">${esc(f.label || (expressions && expressions.title(f.fieldName)) || f.fieldName)}</th><td translate="no">${esc(value(f.fieldName))}</td></tr>`).join("");
    // ADR-122: text with its fields filled in — drawn as text, whatever markup it holds — and an image from a field.
    const body = popup.description
      ? `<p class="ptext" translate="no">${esc(String(popup.description).replace(/\{([^}]+)\}/g, (_, name) => value(name.trim())))
          .replace(/\n/g, "<br>")}</p>`
      : `<table class="feature">${rows || `<tr><td>This map's pop-up shows no fields for this layer.</td></tr>`}</table>`;
    const field = imageField(popup);
    const source = field ? String((attributes || {})[field] ?? "") : "";
    const image = /^https?:\/\//i.test(source)
      ? `<img class="pimage" src="${esc(source)}" alt="${esc(title || "Image")}" loading="lazy" referrerpolicy="no-referrer">`
      : "";
    return `${heading}${body}${image}${notes}`;
  }

  /** The card's title as plain text — for its dialog's name — or "" when the pop-up has none. */
  function titleText(popup, { attributes, info, expressions = null } = {}) {
    return popup && popup.title ? parts(popup, { attributes, info, expressions }).title : "";
  }

  const api = { NUMBER_TYPES, esc, formatValue, systemField, codedName, imageField, attributeRows, hasOwn, parts, markup, titleText };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaPopupCard = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
