/*
  A web map pop-up made of elements — D-569, 2026-12-10, under ADR-110, ADR-122 and ADR-313 §7 (w). ArcGIS's Map
  Viewer writes a pop-up's content as `popupInfo.popupElements`, an ordered list of elements
  (developers.arcgis.com/web-map-specification/objects/popupElement/): `text` (HTML with `{field}` in it), `fields` (a
  table of field infos, its own or the pop-up's), `media` (images and charts, its own `mediaInfos` or the pop-up's),
  `attachments` (the feature's files, filtered by keyword and type), `relationship` (the related records of one
  relationship), `expression` (an Arcade expression answering a dictionary that is itself a text, fields or media
  element — developers.arcgis.com/arcade/profiles/popup-element/) and `utilityNetworkAssociations`. A pop-up that has
  elements is drawn from them; one that has none is drawn as before (ADR-122).

  This file is the drawing, apart from any page, so tests/studio-js runs it in Node: `render(popupInfo, ctx)` answers
  the markup of the elements, asking `ctx` for what a page has — a value, a number, an expression element's answer,
  the feature's attachments and related records. The map viewer's glue is webmap-popup-elements.js.

  INFERRED (ADR-313 §7 (w)):
  - a text element's HTML is drawn as a safe subset: the tags of ArcGIS's supported-HTML list that format text
    (developers.arcgis.com/javascript/latest/supported-html/), `href` only to http, https or mailto and opened in a new
    tab, `img` only from http or https, every other attribute — `style` among them — dropped, and a `script`'s or a
    `style`'s content dropped; a field's value in it is escaped before it goes in;
  - a chart (bar, column, line, pie) is drawn in SVG as Map Viewer draws one — one colour a field, a pie's slices
    named by a legend with each value's share of their sum — and its values are also a table only a screen reader
    reads (UX review of 2026-12-10; until then the table was all there was);
  - a fields element with no field infos of its own and a pop-up with none shows every attribute but the system ones;
  - an attachments element shows images as thumbnails unless its `displayType` is `list`, and every file by name with
    Open; a relationship element shows `displayCount` records (three when it says none), each by the related table's
    display field, with how many there are;
  - an expression element that answers anything but a text, fields or media dictionary is said, not drawn; a
    utility network associations element is named and not drawn.

  One global, GraticulaPopupElements, because Studio's classic scripts share one namespace.
*/
(function (root) {
  "use strict";

  const KINDS = ["text", "fields", "media", "attachments", "relationship", "expression", "utilityNetworkAssociations"];
  const KIND_NAMES = {
    text: "Text", fields: "Fields", media: "Media", attachments: "Attachments", relationship: "Related records",
    expression: "Arcade element", utilityNetworkAssociations: "Utility network associations",
  };

  function esc(value) {
    return String(value ?? "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;").replace(/'/g, "&#39;");
  }

  /** Whether a pop-up is drawn from its elements: it has at least one. */
  function usesElements(popupInfo) {
    return !!(popupInfo && Array.isArray(popupInfo.popupElements) && popupInfo.popupElements.some(e => e && typeof e.type === "string"));
  }

  /** The elements, each with its index, the ones without a type left out. */
  function elementsOf(popupInfo) {
    return (usesElements(popupInfo) ? popupInfo.popupElements : [])
      .map((element, index) => ({ element, index })).filter(({ element }) => element && typeof element.type === "string");
  }

  /** One line naming an element, for the Pop-up panel's list: its kind and its title. */
  function describe(element) {
    const kind = KIND_NAMES[element && element.type] || `An element of type ${(element && element.type) || "unknown"}`;
    const title = element && (element.title || (element.type === "expression" && element.expressionInfo && element.expressionInfo.title));
    return title ? `${kind}: ${title}` : kind;
  }

  // ------------------------------------------------------------------------------------------------- safe HTML

  const ALLOWED = new Set(["a", "b", "strong", "i", "em", "u", "s", "strike", "p", "br", "div", "span", "ul", "ol", "li",
    "h1", "h2", "h3", "h4", "h5", "h6", "table", "thead", "tbody", "tfoot", "tr", "td", "th", "caption", "sub", "sup",
    "hr", "font", "code", "pre", "blockquote", "img", "dl", "dt", "dd", "small", "big"]);
  const VOID = new Set(["br", "hr", "img"]);
  const DROP_CONTENT = new Set(["script", "style", "iframe", "object", "embed", "template", "noscript", "textarea", "select", "svg", "math"]);
  const ENTITY = /^&(#\d{1,7}|#x[0-9a-f]{1,6}|[a-z][a-z0-9]{1,31});/i;

  function attributesOf(text) {
    const out = new Map();
    for (const m of String(text || "").matchAll(/([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*(?:=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?/g)) {
      out.set(m[1].toLowerCase(), m[2] ?? m[3] ?? m[4] ?? "");
    }
    return out;
  }

  /** An attribute value already written with entities: kept as it is, a bare `&`, `<`, `>` or quote escaped. */
  function attributeText(value) {
    let out = "";
    for (let i = 0; i < value.length; i++) {
      const c = value[i];
      if (c === "&") {
        const m = ENTITY.exec(value.slice(i));
        if (m) { out += m[0]; i += m[0].length - 1; } else out += "&amp;";
      } else if (c === "<") out += "&lt;";
      else if (c === ">") out += "&gt;";
      else if (c === '"') out += "&quot;";
      else out += c;
    }
    return out;
  }

  /** Whether a written address goes to the web: its scheme, entities and spaces read as a browser would. */
  function webAddress(value, schemes) {
    const plain = String(value || "").replace(/&#(\d+);?/g, (_, d) => String.fromCodePoint(Number(d)))
      .replace(/&#x([0-9a-f]+);?/gi, (_, h) => String.fromCodePoint(parseInt(h, 16)))
      .replace(/&colon;/gi, ":").replace(/[\u0000- ]/g, "");
    return schemes.test(plain);
  }

  /**
   * HTML as a safe subset: the allowed tags with the allowed attributes, every tag closed in order, text escaped.
   * Whatever it is given, the answer opens nothing it does not close and runs nothing.
   */
  function sanitize(html) {
    const source = String(html ?? "");
    let out = "";
    const open = [];
    let dropping = null;
    const tag = /<!--[\s\S]*?(?:-->|$)|<\/?([a-zA-Z][a-zA-Z0-9]*)\b((?:[^>"']|"[^"]*"|'[^']*')*)>|<[!?][^>]*>/g;
    let at = 0;
    const text = chunk => {
      if (dropping) return;
      for (let i = 0; i < chunk.length; i++) {
        const c = chunk[i];
        if (c === "&") {
          const m = ENTITY.exec(chunk.slice(i));
          if (m) { out += m[0]; i += m[0].length - 1; } else out += "&amp;";
        } else if (c === "<") out += "&lt;";
        else if (c === ">") out += "&gt;";
        else out += c;
      }
    };
    for (const m of source.matchAll(tag)) {
      text(source.slice(at, m.index));
      at = m.index + m[0].length;
      const name = (m[1] || "").toLowerCase();
      if (!name) continue;
      const closing = m[0][1] === "/";
      if (dropping) {
        if (closing && name === dropping) dropping = null;
        continue;
      }
      if (DROP_CONTENT.has(name)) {
        if (!closing && !/\/\s*$/.test(m[2] || "")) dropping = name;
        continue;
      }
      if (!ALLOWED.has(name)) continue;
      if (closing) {
        const found = open.lastIndexOf(name);
        if (found < 0) continue;
        while (open.length > found) out += `</${open.pop()}>`;
        continue;
      }
      const attrs = attributesOf(m[2]);
      let kept = "";
      if (name === "a") {
        const href = attrs.get("href");
        if (href && webAddress(href, /^(https?:|mailto:)/i)) kept += ` href="${attributeText(href)}" target="_blank" rel="noopener noreferrer"`;
      } else if (name === "img") {
        const src = attrs.get("src");
        if (!src || !webAddress(src, /^https?:/i)) continue;
        kept += ` src="${attributeText(src)}" alt="${attributeText(attrs.get("alt") || "")}" loading="lazy" referrerpolicy="no-referrer" class="pimage"`;
      } else if (name === "td" || name === "th") {
        for (const span of ["colspan", "rowspan"]) {
          const n = Number(attrs.get(span));
          if (Number.isInteger(n) && n > 1 && n < 100) kept += ` ${span}="${n}"`;
        }
      }
      out += `<${name}${kept}>`;
      if (!VOID.has(name)) open.push(name);
    }
    text(source.slice(at));
    while (open.length) out += `</${open.pop()}>`;
    return out;
  }

  // ------------------------------------------------------------------------------------------------- drawing

  /** `{name}` in a text replaced by `valueOf(name)`, escaped. */
  function fill(text, valueOf) {
    return String(text ?? "").replace(/\{([^}]+)\}/g, (_, name) => esc(valueOf(name.trim())));
  }

  /** `{name}` in a text replaced, the whole escaped: for titles and captions, which are text. */
  function fillText(text, valueOf) {
    return esc(String(text ?? "").replace(/\{([^}]+)\}/g, (_, name) => String(valueOf(name.trim()) ?? "")));
  }

  function head(element, valueOf) {
    const title = element.title ? `<h5 class="pe-title">${fillText(element.title, valueOf)}</h5>` : "";
    const description = element.description ? `<p class="pe-desc">${fillText(element.description, valueOf)}</p>` : "";
    return title + description;
  }

  /** A lookup that reads `attributes` an expression answered first, then the feature's (an expression element). */
  function overlay(ctx, attributes) {
    if (!attributes || typeof attributes !== "object") return ctx;
    const own = new Map(Object.entries(attributes).map(([k, v]) => [k.toLowerCase(), v]));
    const has = name => own.has(String(name).toLowerCase());
    const raw = name => own.get(String(name).toLowerCase());
    return {
      ...ctx,
      value: (name, format = null) => (has(name) ? (raw(name) === null || raw(name) === undefined ? "—"
        : typeof raw(name) === "number" ? ctx.formatNumber(raw(name), name) : String(raw(name))) : ctx.value(name, format)),
      number: name => (has(name) ? (typeof raw(name) === "number" ? raw(name) : Number(raw(name))) : ctx.number(name)),
      attributes: { ...(ctx.attributes || {}), ...attributes },
    };
  }

  function fieldsMarkup(element, popupInfo, ctx) {
    let infos = Array.isArray(element.fieldInfos) ? element.fieldInfos : (popupInfo && popupInfo.fieldInfos);
    if (!Array.isArray(infos)) {
      infos = Object.keys(ctx.attributes || {}).filter(name => !(ctx.isSystem && ctx.isSystem(name)))
        .map(name => ({ fieldName: name, visible: true }));
    }
    const rows = infos.filter(f => f && f.fieldName && f.visible !== false)
      .map(f => `<tr><th scope="row" translate="no">${esc(f.label || ctx.label(f.fieldName))}</th><td>${esc(ctx.value(f.fieldName, f.format || null))}</td></tr>`).join("");
    return `${head(element, ctx.value)}<table class="feature">${rows || `<tr><td>No fields are shown here.</td></tr>`}</table>`;
  }

  /** The colours a chart's series take, one per field, in the order the chart names them. */
  const CHART_COLOURS = ["#1f5fa8", "#b8422e", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157", "#a0306b", "#4f5d6b"];

  /** A label short enough for an axis: `max` characters, the rest an ellipsis. */
  const shortLabel = (text, max) => (String(text).length > max ? `${String(text).slice(0, max - 1)}…` : String(text));

  /** Columns, or a line through the same points, over the fields' values from a zero baseline. */
  function columnSvg(rows, line, shown) {
    const W = 300, H = 170, left = 8, right = 292, top = 18, bottom = 136;
    const values = rows.map(r => r.n || 0);
    const hi = Math.max(0, ...values), lo = Math.min(0, ...values);
    const span = hi - lo || 1;
    const y = v => top + (hi - v) / span * (bottom - top);
    const slot = (right - left) / rows.length;
    const width = Math.min(48, slot * 0.6);
    const max = Math.max(4, Math.floor(slot / 6));
    let marks = "";
    const points = [];
    rows.forEach((r, i) => {
      const cx = left + slot * (i + 0.5);
      const v = r.n || 0;
      if (line) points.push(`${cx.toFixed(1)},${y(v).toFixed(1)}`);
      else if (r.n !== null) {
        const y0 = y(Math.max(v, 0)), y1 = y(Math.min(v, 0));
        marks += `<rect x="${(cx - width / 2).toFixed(1)}" y="${y0.toFixed(1)}" width="${width.toFixed(1)}" height="${Math.max(y1 - y0, v === 0 ? 0 : 1).toFixed(1)}" fill="${CHART_COLOURS[i % CHART_COLOURS.length]}"></rect>`;
      }
      const valueY = v >= 0 ? y(v) - 4 : y(v) + 12;
      marks += `<text x="${cx.toFixed(1)}" y="${valueY.toFixed(1)}" text-anchor="middle" class="pe-cval">${esc(shown(r))}</text>`;
      marks += `<text x="${cx.toFixed(1)}" y="${(bottom + 16).toFixed(1)}" text-anchor="middle" class="pe-clabel">${esc(shortLabel(r.label, max))}</text>`;
    });
    if (line) {
      marks = `<polyline points="${points.join(" ")}" fill="none" stroke="${CHART_COLOURS[0]}" stroke-width="2"></polyline>`
        + points.map(p => `<circle cx="${p.split(",")[0]}" cy="${p.split(",")[1]}" r="3.5" fill="${CHART_COLOURS[0]}"></circle>`).join("") + marks;
    }
    const axis = `<line x1="${left}" x2="${right}" y1="${y(0).toFixed(1)}" y2="${y(0).toFixed(1)}" class="pe-caxis"></line>`;
    return `<svg class="pe-csvg" viewBox="0 0 ${W} ${H}" role="presentation" aria-hidden="true" focusable="false">${axis}${marks}</svg>`;
  }

  /** Bars across, one row a field: its label, its bar from zero, its value. */
  function barSvg(rows, shown) {
    const rowH = 24, W = 300, labelW = 96, valueW = 52;
    const H = rows.length * rowH + 6;
    const values = rows.map(r => r.n || 0);
    const hi = Math.max(0, ...values), lo = Math.min(0, ...values);
    const span = hi - lo || 1;
    const x0 = labelW + 4, x1 = W - valueW;
    const x = v => x0 + (v - lo) / span * (x1 - x0);
    let marks = "";
    rows.forEach((r, i) => {
      const top = 4 + i * rowH;
      const v = r.n || 0;
      marks += `<text x="${labelW}" y="${top + 15}" text-anchor="end" class="pe-clabel">${esc(shortLabel(r.label, 16))}</text>`;
      if (r.n !== null) {
        const a = x(Math.min(v, 0)), b = x(Math.max(v, 0));
        marks += `<rect x="${a.toFixed(1)}" y="${top + 3}" width="${Math.max(b - a, v === 0 ? 0 : 1).toFixed(1)}" height="${rowH - 8}" fill="${CHART_COLOURS[i % CHART_COLOURS.length]}"></rect>`;
      }
      marks += `<text x="${(x(Math.max(v, 0)) + 4).toFixed(1)}" y="${top + 15}" class="pe-cval">${esc(shown(r))}</text>`;
    });
    const axis = `<line x1="${x(0).toFixed(1)}" x2="${x(0).toFixed(1)}" y1="2" y2="${H - 2}" class="pe-caxis"></line>`;
    return `<svg class="pe-csvg" viewBox="0 0 ${W} ${H}" role="presentation" aria-hidden="true" focusable="false">${axis}${marks}</svg>`;
  }

  /** A pie of the fields' positive values, with a legend naming each slice by its colour. */
  function pieMarkup(rows, sum, shown) {
    const R = 54, C = 60;
    let angle = -Math.PI / 2;
    let slices = "";
    rows.forEach((r, i) => {
      const share = sum > 0 && r.n > 0 ? r.n / sum : 0;
      if (!share) return;
      const colour = CHART_COLOURS[i % CHART_COLOURS.length];
      if (share >= 0.9999) { slices += `<circle cx="${C}" cy="${C}" r="${R}" fill="${colour}"></circle>`; return; }
      const end = angle + share * 2 * Math.PI;
      const p = a => `${(C + R * Math.cos(a)).toFixed(2)} ${(C + R * Math.sin(a)).toFixed(2)}`;
      slices += `<path d="M ${C} ${C} L ${p(angle)} A ${R} ${R} 0 ${share > 0.5 ? 1 : 0} 1 ${p(end)} Z" fill="${colour}" stroke="#fff" stroke-width="1"></path>`;
      angle = end;
    });
    if (!slices) slices = `<circle cx="${C}" cy="${C}" r="${R}" fill="none" class="pe-caxis"></circle>`;
    const legend = rows.map((r, i) => `<li><span class="pe-swatch" style="background:${CHART_COLOURS[i % CHART_COLOURS.length]}"></span>
      <span class="pe-lname" translate="no">${esc(r.label)}</span> <span class="pe-num">${esc(shown(r))}</span></li>`).join("");
    return `<div class="pe-pie"><svg class="pe-psvg" viewBox="0 0 120 120" role="presentation" aria-hidden="true" focusable="false">${slices}</svg>
      <ul class="pe-legend" aria-hidden="true">${legend}</ul></div>`;
  }

  /**
   * A chart as Map Viewer draws one — columns, bars, a line or a pie with its legend — in SVG, with the same values as a
   * table that only a screen reader reads (UX review of 2026-12-10: a drawing is not read, a table is).
   */
  function chartMarkup(media, ctx) {
    const value = media.value || {};
    const names = (Array.isArray(value.fields) ? value.fields : []).filter(n => typeof n === "string" && n);
    const norm = value.normalizeField ? ctx.number(value.normalizeField) : null;
    const rows = names.map(name => {
      let n = ctx.number(name);
      if (!Number.isFinite(n)) n = null;
      else if (value.normalizeField) n = Number.isFinite(norm) && norm !== 0 ? n / norm : null;
      return { name, label: ctx.label(name), n };
    });
    if (!rows.length) return `<p class="pe-desc">This chart names no fields.</p>`;
    const pie = media.type === "piechart";
    const sum = rows.reduce((s, r) => s + (r.n && r.n > 0 ? r.n : 0), 0);
    const share = r => (sum > 0 && r.n > 0 ? r.n / sum : 0);
    const shown = r => (r.n === null ? "—" : pie ? `${ctx.formatNumber(r.n, r.name)} (${Math.round(share(r) * 1000) / 10}%)`
      : ctx.formatNumber(r.n, r.name));
    const kind = { piechart: "Pie chart", barchart: "Bar chart", columnchart: "Column chart", linechart: "Line chart" }[media.type];
    const drawn = pie ? pieMarkup(rows, sum, shown)
      : media.type === "barchart" ? barSvg(rows, shown)
        : columnSvg(rows, media.type === "linechart", shown);
    const table = `<table class="pe-chart pe-sr"><caption>${esc(kind)}</caption>
      <tbody>${rows.map(r => `<tr><th scope="row" translate="no">${esc(r.label)}</th><td>${esc(shown(r))}</td></tr>`).join("")}</tbody></table>`;
    return `<div class="pe-chartbox">${drawn}${table}</div>`;
  }

  function mediaMarkup(element, popupInfo, ctx) {
    const infos = Array.isArray(element.mediaInfos) ? element.mediaInfos : ((popupInfo && popupInfo.mediaInfos) || []);
    const items = infos.filter(m => m && typeof m.type === "string").map(media => {
      const title = media.title ? `<p class="pe-mtitle">${fillText(media.title, ctx.value)}</p>` : "";
      const caption = media.caption ? `<p class="pe-desc">${fillText(media.caption, ctx.value)}</p>` : "";
      if (media.type === "image") {
        const address = String((media.value || {}).sourceURL || "").replace(/\{([^}]+)\}/g, (_, n) => String(ctx.raw(n.trim()) ?? "")).trim();
        if (!/^https?:\/\//i.test(address)) return title ? `${title}${caption}` : "";
        const alt = media.altText ? fillText(media.altText, ctx.value) : fillText(media.title || media.caption || "Image", ctx.value);
        const link = String((media.value || {}).linkURL || "").replace(/\{([^}]+)\}/g, (_, n) => String(ctx.raw(n.trim()) ?? "")).trim();
        const img = `<img class="pimage" src="${esc(address)}" alt="${alt}" loading="lazy" referrerpolicy="no-referrer">`;
        return `<figure class="pe-media">${title}${/^https?:\/\//i.test(link)
          ? `<a href="${esc(link)}" target="_blank" rel="noopener noreferrer">${img}</a>` : img}${caption}</figure>`;
      }
      if (["barchart", "columnchart", "linechart", "piechart"].includes(media.type)) {
        return `<figure class="pe-media">${title}${chartMarkup(media, ctx)}${caption}</figure>`;
      }
      return `${title}<p class="pe-desc">A ${esc(media.type)} is not drawn here.</p>`;
    }).join("");
    return `${head(element, ctx.value)}${items || `<p class="pe-desc">No media for this feature.</p>`}`;
  }

  /** The attachments an element shows: by exact keyword, and by the first part of their content type. */
  function attachmentsFor(element, infos) {
    const keywords = Array.isArray(element.attachmentKeywords) ? element.attachmentKeywords.filter(k => typeof k === "string" && k) : [];
    const types = Array.isArray(element.attachmentTypes) ? element.attachmentTypes.map(t => String(t).toLowerCase()) : [];
    let out = (infos || []).filter(a => {
      if (keywords.length) {
        const own = String(a.keywords || "").split(",").map(k => k.trim());
        if (!keywords.some(k => own.includes(k))) return false;
      }
      if (types.length) {
        const kind = String(a.contentType || "").split("/")[0].toLowerCase();
        if (!types.includes(kind)) return false;
      }
      return true;
    });
    const order = Array.isArray(element.orderByFields) ? element.orderByFields.filter(o => o && o.field) : [];
    if (order.length) {
      out = [...out].sort((x, y) => {
        for (const o of order) {
          const field = String(o.field).toLowerCase();
          const key = field === "att_name" || field === "name" ? "name" : field === "data_size" || field === "size" ? "size"
            : field === "content_type" || field === "contenttype" ? "contentType" : field === "attachmentid" || field === "id" ? "id" : null;
          if (!key) continue;
          const a = x[key], b = y[key];
          const c = typeof a === "number" && typeof b === "number" ? a - b : String(a ?? "").localeCompare(String(b ?? ""));
          if (c) return String(o.order || "asc").toLowerCase() === "desc" ? -c : c;
        }
        return 0;
      });
    }
    return out;
  }

  function sizeText(bytes) {
    const n = Number(bytes);
    if (!Number.isFinite(n) || n < 0) return "";
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${Math.round(n / 102.4) / 10} KB`;
    return `${Math.round(n / (1024 * 102.4)) / 10} MB`;
  }

  function attachmentsMarkup(element, index, ctx) {
    const said = ctx.attachments ? ctx.attachments(element, index) : { error: "this page does not read attachments" };
    let body;
    if (!said || said.pending) body = `<p class="pe-desc">Reading the attachments…</p>`;
    else if (said.error) body = `<p class="pe-desc">The attachments could not be read: ${esc(said.error)}</p>`;
    else {
      const mine = attachmentsFor(element, said.infos);
      const thumbs = element.displayType !== "list";
      body = mine.length ? `<ul class="pe-files">${mine.map(a => {
        const image = thumbs && /^image\//i.test(String(a.contentType || ""));
        const name = a.name || `Attachment ${a.id}`;
        return `<li>${image ? `<img class="pe-thumb" alt="" data-pe-thumb="${esc(a.id)}" data-pe-key="${esc(ctx.key || "")}">` : ""}<div class="pe-frow">
          <span class="pe-fname" translate="no">${esc(name)}</span> <span class="lkind">${esc(sizeText(a.size))}</span>
          <button type="button" class="tiny" data-pe-open="${esc(a.id)}" data-pe-key="${esc(ctx.key || "")}" aria-label="Open ${esc(name)}">Open</button></div></li>`;
      }).join("")}</ul>` : `<p class="pe-desc">No attachments.</p>`;
    }
    return `${head(element, ctx.value)}${body}`;
  }

  function relationshipMarkup(element, index, ctx) {
    const said = ctx.related ? ctx.related(element, index) : { error: "this page does not read related records" };
    let body;
    if (!said || said.pending) body = `<p class="pe-desc">Reading the related records…</p>`;
    else if (said.error) body = `<p class="pe-desc">The related records could not be read: ${esc(said.error)}</p>`;
    else {
      const records = said.records || [];
      const count = Number.isInteger(element.displayCount) && element.displayCount > 0 ? element.displayCount : 3;
      const shown = records.slice(0, count);
      const name = r => {
        const a = r.attributes || r;
        const value = said.displayField ? a[said.displayField] : Object.values(a).find(v => v !== null && v !== undefined && v !== "");
        return value === null || value === undefined || value === "" ? "(no name)" : String(value);
      };
      body = records.length
        ? `<p class="pe-desc">${records.length} record${records.length === 1 ? "" : "s"}${
            records.length > shown.length ? `, the first ${shown.length} shown` : ""}.</p><ul class="pe-related">${shown.map(r => `<li>${esc(name(r))}</li>`).join("")}</ul>`
        : `<p class="pe-desc">No related records${said.table ? ` in ${esc(said.table)}` : ""}.</p>`;
    }
    return `${head(element, ctx.value)}${body}`;
  }

  /** One element; an expression's answer is drawn as the element it describes. */
  function elementMarkup(element, index, popupInfo, ctx, nested = false) {
    switch (element.type) {
      case "text":
        return `<div class="ptext pe-text">${sanitize(fill(element.text, ctx.value))}</div>`;
      case "fields":
        return fieldsMarkup(element, popupInfo, ctx);
      case "media":
        return mediaMarkup(element, popupInfo, ctx);
      case "attachments":
        return nested ? "" : attachmentsMarkup(element, index, ctx);
      case "relationship":
        return nested ? "" : relationshipMarkup(element, index, ctx);
      case "expression": {
        if (nested) return "";
        const said = ctx.element ? ctx.element(index) : null;
        const title = element.expressionInfo && element.expressionInfo.title;
        if (!said) return `<p class="pe-desc">${esc(title || "An Arcade element")} is not calculated here.</p>`;
        if (said.pending) return `<p class="pe-desc">Calculating ${esc(title || "an Arcade element")}…</p>`;
        if (said.error) return "";
        const answer = said.value;
        if (!answer || typeof answer !== "object" || !["text", "fields", "media"].includes(answer.type)) {
          return `<p class="pe-desc">${esc(title || "An Arcade element")} answered no text, fields or media, so nothing is shown for it.</p>`;
        }
        const scoped = overlay(ctx, answer.attributes);
        return elementMarkup(answer, index, popupInfo, scoped, true);
      }
      case "utilityNetworkAssociations":
        return `${head(element, ctx.value)}<p class="pe-desc">Utility network associations are not drawn in Studio.</p>`;
      default:
        return `<p class="pe-desc">An element of type ${esc(element.type)} is not drawn here.</p>`;
    }
  }

  /**
   * The markup of a pop-up's elements, in order, each in its own section. `ctx`:
   * - `value(name)` → the text a `{name}` shows (a field, formatted, or an expression's answer); `raw(name)` → the
   *   feature's own value, for addresses; `number(name)` → a number for a chart; `label(name)`; `formatNumber(n, name)`;
   * - `attributes` and `isSystem(name)` for a fields element with no field infos anywhere;
   * - `element(index)` → an expression element's answer: { pending } | { error } | { value: plain object };
   * - `attachments(element, index)` → { pending } | { error } | { infos }; `related(element, index)` → { pending } |
   *   { error } | { records, displayField, table }; `key`, the feature's card key, written on Open buttons.
   */
  function render(popupInfo, ctx) {
    return elementsOf(popupInfo).map(({ element, index }) => {
      const inner = elementMarkup(element, index, popupInfo, ctx);
      return inner ? `<section class="pe pe-${esc(element.type)}" data-pe-index="${index}">${inner}</section>` : "";
    }).join("");
  }

  /** Which elements of a pop-up need the feature's attachments, and which relationships its related records. */
  function needs(popupInfo) {
    const out = { attachments: false, relationships: [] };
    for (const { element } of elementsOf(popupInfo)) {
      if (element.type === "attachments") out.attachments = true;
      if (element.type === "relationship" && element.relationshipId !== undefined && element.relationshipId !== null
        && !out.relationships.includes(element.relationshipId)) out.relationships.push(element.relationshipId);
    }
    return out;
  }

  /**
   * The expressions the elements name, as `[{ name, element }]` — `name` lower-cased, `element` as `describe` says it:
   * `{expression/name}` in any of an element's strings (text, titles, descriptions, media values), and a fields
   * element's row whose `fieldName` is `expression/name`. An Arcade element's own script is not read: it names none.
   */
  function expressionUses(popup) {
    const out = [];
    for (const { element, index } of elementsOf(popup)) {
      const seen = new Set();
      const walk = (value, key) => {
        if (key === "expressionInfo") return;
        if (typeof value === "string") {
          for (const m of value.matchAll(/\{\s*expression\/([^}]+)\}/gi)) seen.add(m[1].trim().toLowerCase());
          if (key === "fieldName" && /^expression\//i.test(value)) seen.add(value.slice(11).trim().toLowerCase());
        } else if (Array.isArray(value)) value.forEach(v => walk(v, key));
        else if (value && typeof value === "object") for (const [k, v] of Object.entries(value)) walk(v, k);
      };
      walk(element, "");
      // `index` and `kind` since D-604's review: the guard names the element by its number, as the panel lists it.
      for (const name of seen) out.push({ name, element: describe(element), index, kind: KIND_NAMES[element.type] || element.type });
    }
    return out;
  }

  const api = { KINDS, KIND_NAMES, usesElements, elementsOf, describe, expressionUses, sanitize, fill, fillText, attachmentsFor, render, needs, sizeText };

  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaPopupElements = api;
})(typeof globalThis !== "undefined" ? globalThis : this);
