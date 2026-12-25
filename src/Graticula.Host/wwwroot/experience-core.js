/*
  Studio's Experience Builder runtime, the part with no page in it — ADR-361. It reads a Web Experience item's
  configuration as docs/research/web-experience-format.md describes it: which layout a page draws at a screen size, where
  an element of a layout goes, what a widget is, and which of Studio's colours a theme variable is. Written without the
  DOM so that it runs, and is tested, in Node. One global, GraticulaExperience, because Studio's classic scripts share one
  namespace.
*/
(function (root) {
  "use strict";

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);

  // ------------------------------------------------------------------------------------------- screen sizes

  /**
   * The three sizes an experience keeps a layout for. The widths are INFERRED (ADR-361 §5.5 (e)) until they are
   * measured from Portal: a phone below 600 px, a tablet below 1024.
   */
  const SIZES = ["LARGE", "MEDIUM", "SMALL"];
  const sizeFor = width => (width < 600 ? "SMALL" : width < 1024 ? "MEDIUM" : "LARGE");

  /**
   * The layout id a `{ LARGE, MEDIUM, SMALL }` map gives for a size. A size with no entry takes the next larger one's,
   * then the main size's, then any (format §3: which one Portal takes is still to be measured).
   */
  function layoutFor(map, size, mainSize = "LARGE") {
    if (!isObject(map)) return null;
    if (map[size]) return map[size];
    const larger = SIZES.slice(0, Math.max(0, SIZES.indexOf(size))).reverse();
    for (const s of larger) if (map[s]) return map[s];
    if (map[mainSize]) return map[mainSize];
    for (const s of SIZES) if (map[s]) return map[s];
    const any = Object.values(map).find(v => typeof v === "string");
    return any || null;
  }

  // ------------------------------------------------------------------------------------------- reading

  /** The kind a widget's `uri` names: `widgets/common/text/` is `common/text`. */
  const kindOf = uri => String(uri || "").replace(/^widgets\//, "").replace(/\/+$/, "");

  /** A configuration made safe to walk: every keyed collection an object, whatever the item held. */
  function read(json) {
    const c = isObject(json) ? json : {};
    const obj = k => (isObject(c[k]) ? c[k] : {});
    const pages = obj("pages");
    const pageIds = Object.keys(pages);
    // `pageStructure` is `[{ "page_0": ["page_1", "page_2"] }, …]`: a page or a folder and the pages under it, in menu
    // order — the corpus writes those under as ids (all 1,916 of them), and an older shape nests `{ "page_1": [] }`.
    // These are the menu's two levels (ADR-361 §5.35 step 41); a page nested deeper, which Portal's builder does not
    // make, is listed under the top-level entry it is inside, and a page the structure forgets is listed last.
    const tree = [];
    const placed = new Set();
    const under = list => {
      const out = [];
      const go = l => { if (!Array.isArray(l)) return; for (const p of l) { if (typeof p === "string") { if (pages[p] && !placed.has(p)) { placed.add(p); out.push(p); } continue; } if (!isObject(p)) continue; for (const [id, more] of Object.entries(p)) { if (pages[id] && !placed.has(id)) { placed.add(id); out.push(id); } go(more); } } };
      go(list);
      return out;
    };
    if (Array.isArray(c.pageStructure)) {
      for (const p of c.pageStructure) {
        if (!isObject(p)) continue;
        for (const [id, more] of Object.entries(p)) {
          if (!pages[id] || placed.has(id)) continue;
          placed.add(id);
          tree.push({ id, under: under(more) });
        }
      }
    }
    for (const id of pageIds) if (!placed.has(id)) { placed.add(id); tree.push({ id, under: [] }); }
    const order = tree.flatMap(n => [n.id, ...n.under]);
    const drawn = id => pageKind(pages[id]) === "NORMAL";
    const home = order.find(id => pages[id].isDefault && drawn(id)) || order.find(drawn) || null;
    return {
      raw: c,
      version: String(c.exbVersion || ""),
      mainSize: SIZES.includes(c.mainSizeMode) ? c.mainSizeMode : "LARGE",
      theme: String(c.theme || "themes/default/"),
      pages, pageOrder: order, pageTree: tree, home,
      layouts: obj("layouts"), widgets: obj("widgets"), views: obj("views"), sections: obj("sections"),
      dataSources: obj("dataSources"), messageConfigs: obj("messageConfigs"), dialogs: obj("dialogs"),
      screens: obj("screens"), screenGroups: obj("screenGroups"),
      header: isObject(c.header) ? c.header : null,
      footer: isObject(c.footer) ? c.footer : null,
    };
  }

  /** The pages a page menu lists, in their order: every page not hidden from it. */
  const visiblePages = model => model.pageOrder.filter(id => model.pages[id].isVisible !== false);

  /**
   * What a page is (format §3, ADR-361 §5.35 step 41): `NORMAL`, a page with a layout; `FOLDER`, a heading for the
   * pages under it with nothing of its own to show (122 in the corpus); or `LINK`, an address (657).
   */
  function pageKind(p) {
    const k = isObject(p) ? p.type : null;
    return k === "FOLDER" || k === "LINK" ? k : "NORMAL";
  }

  /** Whether a page is drawn: a folder or a link has no layout to draw. */
  const isDrawnPage = (model, id) => !!(model.pages[id] && pageKind(model.pages[id]) === "NORMAL");

  /**
   * The page an address naming this one shows: itself when it is drawn; a folder's first drawn page; else the home
   * page — so a link to a folder, or one a folder replaced, still arrives somewhere.
   */
  function shownPage(model, id) {
    if (isDrawnPage(model, id)) return id;
    const node = model.pageTree.find(n => n.id === id);
    const first = node ? node.under.find(u => isDrawnPage(model, u)) : null;
    return first || model.home;
  }

  /**
   * A link page's address, or null: web addresses and mail only — `#`, which 57 of the corpus's 657 carry as a
   * placeholder, and any other scheme are no link.
   */
  function linkAddress(p) {
    const s = isObject(p) ? String(p.linkUrl || "").trim() : "";
    if (!/^(https?:\/\/|mailto:)/i.test(s)) return null;
    try { return new URL(s.replace(/^(mailto:)\s+/i, "$1")).href; } catch { return null; }
  }

  /** Whether a link page opens in a new tab: `_blank` (362 of 601 that say), as Portal's builder writes by default. */
  const opensNewTab = p => !isObject(p) || !["_self", "_top"].includes(p.openTarget);

  /**
   * The menu a reader sees (ADR-361 §5.35 step 41): the page tree with the hidden left out. A folder with nothing left
   * under it is left out too, since it would open onto nothing.
   */
  function menuTree(model) {
    const shown = id => model.pages[id] && model.pages[id].isVisible !== false;
    return model.pageTree.filter(n => shown(n.id)).map(n => ({ id: n.id, under: n.under.filter(shown) }))
      .filter(n => pageKind(model.pages[n.id]) !== "FOLDER" || n.under.length);
  }

  /** The top-level entry a page is under, or null. */
  const parentPage = (model, id) => (model.pageTree.find(n => n.under.includes(id)) || {}).id || null;

  /** A layout's elements in drawing order, each with its key; an element the order forgets is drawn after. */
  function elements(layout) {
    if (!isObject(layout)) return [];
    const content = isObject(layout.content) ? layout.content : {};
    const order = Array.isArray(layout.order) ? layout.order.map(String).filter(k => content[k]) : [];
    for (const k of Object.keys(content)) if (!order.includes(k)) order.push(k);
    return order.map(k => ({ key: k, ...content[k] })).filter(e => !e.isPending || e.widgetId);
  }

  // ------------------------------------------------------------------------------------------- placement

  /** A bbox length as CSS: `"22.4%"` and `"300px"` as they are, a bare number as pixels. */
  function length(v) {
    if (v === null || v === undefined || v === "") return null;
    if (typeof v === "number" && Number.isFinite(v)) return `${v}px`;
    const s = String(v).trim();
    if (/^-?\d+(\.\d+)?(px|%|rem|em|vh|vw)$/.test(s)) return s;
    if (/^-?\d+(\.\d+)?$/.test(s)) return `${s}px`;
    if (s === "auto") return "auto";
    return null;
  }

  /**
   * Where an element of a FIXED layout goes (format §4): absolutely, by the edges `autoProps` holds, with the size the
   * bbox gives. Without `autoProps` the left and top edges are held, as an element dragged onto the page is.
   */
  function fixedStyle(el) {
    const b = isObject(el.bbox) ? el.bbox : {};
    const s = isObject(el.setting) ? el.setting : {};
    const auto = isObject(s.autoProps) ? s.autoProps : null;
    const out = { position: "absolute" };
    const w = length(b.width), hgt = length(b.height);
    const hold = side => (auto ? auto[side] === true : side === "left" || side === "top");
    // An edge held is placed by it; a free axis keeps the size. Holding both edges stretches between them.
    const horizontal = hold("left") && hold("right") ? ["left", "right"] : hold("right") ? ["right"] : ["left"];
    const vertical = hold("top") && hold("bottom") ? ["top", "bottom"] : hold("bottom") ? ["bottom"] : ["top"];
    for (const side of horizontal) { const v = length(b[side]); if (v) out[side] = v; }
    for (const side of vertical) { const v = length(b[side]); if (v) out[side] = v; }
    if (horizontal.length === 1 && w) out.width = w;
    if (vertical.length === 1 && hgt) out.height = hgt;
    // A held edge with no value still needs one, or the element jumps to the corner.
    if (horizontal.length === 1 && !out[horizontal[0]]) out[horizontal[0]] = "0px";
    if (vertical.length === 1 && !out[vertical[0]]) out[vertical[0]] = "0px";
    if (s.hCenter) { delete out.left; delete out.right; out.left = "50%"; out.transform = "translateX(-50%)"; }
    if (s.vCenter) { delete out.top; delete out.bottom; out.top = "50%"; out.transform = `${out.transform ? out.transform + " " : ""}translateY(-50%)`; }
    return out;
  }

  /** Widgets as tall as what they hold when stacked: their desktop height would leave a phone mostly empty space. */
  const FITS_CONTENT = new Set(["common/text", "common/filter", "common/select", "common/menu", "common/button", "common/divider", "arcgis/coordinates"]);

  /**
   * A FIXED layout read top to bottom, for a phone the page has no layout of its own for (ADR-361 §5.5, INFERRED (g)):
   * its elements in reading order, each the full width. The order cuts the page into columns where a gap runs from
   * top to bottom, and into rows where none does, and reads each part the same way: a column is read to its end before
   * the next, so a table under its map stays under it rather than after the side column (UX review 2), and a title
   * or footer across the page stays first or last. A widget that holds a control or text is as tall as what it holds;
   * any other is as tall as it was, a percentage of the page's height read as one of the window's, never under 120 px.
   */
  function stacked(layout, widgets = {}) {
    const at = (b, side) => { const v = parseFloat(isObject(b) ? b[side] : NaN); return Number.isFinite(v) ? v : 0; };
    const placed = elements(layout).map(el => {
      const b = isObject(el.bbox) ? el.bbox : {};
      const hgt = String(b.height ?? "");
      const tall = /%$/.test(hgt) ? parseFloat(hgt) || 0 : 0;
      const top = isObject(el.setting) && isObject(el.setting.autoProps) && el.setting.autoProps.bottom && !el.setting.autoProps.top
        ? 100 - at(b, "bottom") - tall : at(b, "top");
      const w = isObject(widgets) && el.widgetId ? widgets[el.widgetId] : null;
      const height = w && FITS_CONTENT.has(kindOf(w.uri)) ? "auto"
        : tall ? `max(120px, ${tall}vh)` : length(b.height) || "240px";
      const wide = /%$/.test(String(b.width ?? "")) ? parseFloat(b.width) || 0 : 0;
      return { el, top, bottom: top + tall, left: at(b, "left"), right: at(b, "left") + wide, height };
    });
    // Groups of `items` split wherever nothing crosses from one to the next along `from`–`to`.
    const cut = (items, from, to) => {
      const sorted = [...items].sort((a, b) => a[from] - b[from] || a[to] - b[to]);
      const groups = [];
      let end = -Infinity;
      for (const p of sorted) {
        if (!groups.length || p[from] >= end) groups.push([p]); else groups[groups.length - 1].push(p);
        end = Math.max(end, p[to]);
      }
      return groups;
    };
    const read = items => {
      if (items.length < 2) return items;
      const columns = cut(items, "left", "right");
      if (columns.length > 1) return columns.flatMap(read);
      const rows = cut(items, "top", "bottom");
      if (rows.length > 1) return rows.flatMap(read);
      return [...items].sort((a, b) => a.top - b.top || a.left - b.left);
    };
    return read(placed).map(x => ({ ...x.el, stackHeight: x.height }));
  }

  /** A ROW element: a span of the row's twelve columns, from `bbox.left`, with its height (format §4). */
  /**
   * A GRID layout's tree (format §4.1): from `setting.rootItem`, each node a split side by side (`gridType` 0), one
   * above the other (1) — the reading of INFERRED (y) — tabs (2), or a leaf (3) holding a widget or a section; a
   * leaf `isPending` holds nothing. A split's children carry their share as `bbox.width` along the split. A child
   * named but missing, and a node seen twice, are passed over.
   */
  function gridTree(layout) {
    const content = isObject(layout) && isObject(layout.content) ? layout.content : {};
    const setting = isObject(layout && layout.setting) ? layout.setting : {};
    const rootKey = content[setting.rootItem] ? String(setting.rootItem)
      : Object.keys(content).find(k => isObject(content[k]) && content[k].parent === undefined && Array.isArray(content[k].children));
    const seen = new Set();
    const node = key => {
      const e = content[key];
      if (!isObject(e) || seen.has(key)) return null;
      seen.add(key);
      const share = Number(isObject(e.bbox) ? e.bbox.width : NaN);
      const base = { key, share: Number.isFinite(share) && share > 0 ? share : null };
      if (Array.isArray(e.children)) {
        const kind = e.gridType === 2 ? "tabs" : e.gridType === 1 ? "down" : "across";
        const children = e.children.map(String).map(node).filter(Boolean);
        const at = Number(e.activeTab);
        return { ...base, kind, children, activeTab: kind === "tabs" && Number.isInteger(at) && at >= 0 && at < children.length ? at : 0 };
      }
      // A part the reader may expand to fill the grid for a while: its own `expandable` where it has one, else the
      // grid's (ADR-361 §5.21; INFERRED (cccccccc): of the corpus' grids whose setting says false, every part says
      // false too, so the part's value is what the builder wrote last and the grid's is the default for new parts).
      const grows = e.expandable === true || (e.expandable === undefined && setting.expandable === true);
      if (e.type === "SECTION" && e.sectionId) return { ...base, kind: "leaf", sectionId: String(e.sectionId), expandable: grows };
      if (e.widgetId) return { ...base, kind: "leaf", widgetId: String(e.widgetId), expandable: grows };
      return { ...base, kind: "leaf", empty: true };
    };
    return rootKey ? node(rootKey) : null;
  }

  /**
   * A FLEX_ROW element's box (format §4.2): `autoProps` `STRETCH` fills the row, `AUTO` takes its content's size,
   * anything else the bbox's; a height of `heightMode: ratio` follows `aspectRatio`; `style.alignSelf` as it came.
   */
  function flowStyle(el) {
    const b = isObject(el.bbox) ? el.bbox : {};
    const s = isObject(el.setting) ? el.setting : {};
    const a = isObject(s.autoProps) ? s.autoProps : {};
    const out = {};
    out.width = a.width === "STRETCH" ? "100%" : a.width === "AUTO" ? "auto" : length(b.width) || "auto";
    const ratio = Number(s.aspectRatio);
    if (s.heightMode === "ratio" && ratio > 0) out.aspectRatio = String(ratio);
    else out.height = a.height === "STRETCH" ? "100%" : a.height === "AUTO" ? "auto" : length(b.height) || "auto";
    const align = isObject(s.style) ? s.style.alignSelf : null;
    if (["flex-start", "flex-end", "center", "stretch", "baseline"].includes(align)) out.alignSelf = align;
    return out;
  }

  /**
   * An element of a FLOW layout (ADR-361 §5.35 step 45), the layout of 4,493 scrolling pages: as wide as its
   * `setting.width` says (`100%` 3,843, `90%` 3,245, or pixels), the whole width where it says nothing; as tall as
   * its `bbox` where its `heightMode` is `fixed`, and otherwise as its content, no shorter than its `bbox` so that a
   * map or a table is not drawn with no height (INFERRED (nnnnn)). Centred across the page.
   */
  function flowItemStyle(el) {
    const b = isObject(el && el.bbox) ? el.bbox : {};
    const s = isObject(el && el.setting) ? el.setting : {};
    const width = length(s.width);
    const tall = length(b.height);
    const fixed = s.heightMode === "fixed" && tall && tall !== "auto";
    return {
      width: width && width !== "auto" ? width : "100%",
      maxWidth: "100%",
      height: fixed ? tall : "auto",
      minHeight: !fixed && tall && tall !== "auto" && !/%$/.test(tall) ? tall : null,
    };
  }

  /**
   * Where a floating element of a FLOW page stays as the page scrolls (step 45, `isFloating`, 538): one of nine areas,
   * `floatingArea` 1 to 9 read across and down from the top left (INFERRED (nnnnn)), moved inward by `offsetX` and
   * `offsetY`. Returns CSS for the edges and a transform, as a window's place is (§5.35 step 42).
   */
  function flowFloat(el) {
    const s = isObject(el && el.setting) ? el.setting : {};
    if (s.isFloating !== true) return null;
    const n = Math.min(9, Math.max(1, Math.round(Number(s.floatingArea)) || 1)) - 1;
    const across = ["LEFT", "CENTER", "RIGHT"][n % 3], down = ["TOP", "MIDDLE", "BOTTOM"][Math.floor(n / 3)];
    const num = v => (Number.isFinite(Number(v)) ? Number(v) : 0);
    const x = num(s.offsetX), y = num(s.offsetY);
    const out = { top: "auto", bottom: "auto", left: "auto", right: "auto", transform: "" };
    const shift = [];
    if (across === "LEFT") out.left = `${x}px`;
    else if (across === "RIGHT") out.right = `${x}px`;
    else { out.left = `calc(50% + ${x}px)`; shift.push("translateX(-50%)"); }
    if (down === "TOP") out.top = `${y}px`;
    else if (down === "BOTTOM") out.bottom = `${y}px`;
    else { out.top = `calc(50% + ${y}px)`; shift.push("translateY(-50%)"); }
    out.transform = shift.join(" ");
    return out;
  }

  /** How an element of a FLOW page arrives as it is scrolled into sight (`effect.SCROLL_IN`, 721 with one), or "". */
  function flowScrollIn(el) {
    const s = isObject(el && el.setting) ? el.setting : {};
    const e = isObject(s.effect) && isObject(s.effect.SCROLL_IN) ? s.effect.SCROLL_IN : {};
    return { FADE_IN: "fade", FLOAT_IN: "float", FLY_IN: "fly", ZOOM_IN: "zoom", WIPE_IN: "wipe" }[e.type] || "";
  }

  /**
   * A Text widget's dynamic content (ADR-361 §5.35 step 74): the `<exp>` elements of its text — 35,698 in the corpus —
   * each with its data source (`data-dsid`) and its expression (`data-expression`, URL-encoded JSON: a `name` and
   * `parts` of `FIELD`, `FUNCTION`, `OPERATOR`, `NUMBER` and `STRING`, and a `numberFormat`). Answers the text with
   * each element replaced by a mark the reader finds again after the text is made safe, and the expressions.
   */
  const EXP_MARK = "\u2063";
  function textExpressions(html) {
    const items = [];
    const unescape = s => String(s || "").replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&amp;/g, "&");
    const text = String(html || "").replace(/<exp\b([^>]*)>[\s\S]*?<\/exp>/gi, (all, attrs) => {
      const attr = n => { const m = new RegExp(`\\bdata-${n}="([^"]*)"`, "i").exec(attrs); return m ? unescape(m[1]) : ""; };
      let e = null;
      try { e = JSON.parse(decodeURIComponent(attr("expression"))); } catch { e = null; }
      if (!isObject(e) || !Array.isArray(e.parts)) return "";
      const parts = e.parts.filter(isObject);
      const field = parts.find(p => p.type === "FIELD" && p.dataSourceId);
      items.push({ dsid: attr("dsid") || (field ? String(field.dataSourceId) : ""), name: String(e.name || ""), parts,
        format: isObject(e.numberFormat) ? e.numberFormat : null });
      return `${EXP_MARK}xbexp${items.length - 1}${EXP_MARK}`;
    });
    return { html: text, items };
  }

  /** The statistics an expression's functions ask for, by the names the query API takes. */
  const EXP_STATS = { COUNT: "count", SUM: "sum", MAX: "max", MIN: "min", AVERAGE: "avg", STANDARD_DEVIATION: "stddev",
    PERCENTILE_CONTINUOUS: "percentile_cont", PERCENTILE_DISCRETE: "percentile_disc" };
  /** A field part's field: its `jimuFieldName`, else the name between its braces. */
  const expField = p => String((p && p.jimuFieldName) || String((p && p.exp) || "").replace(/^\{|\}$/g, ""));
  /** The parts that mean something: a space written as an operator is none. */
  const expSeq = parts => (Array.isArray(parts) ? parts : []).filter(p => isObject(p) && !(p.type === "OPERATOR" && !String(p.exp ?? "").trim()));

  function expCall(seq, i) {
    const type = EXP_STATS[String(seq[i].exp || "").toUpperCase()];
    if (!type || !seq[i + 1] || String(seq[i + 1].exp).trim() !== "(") return null;
    let j = i + 2, field = "", arg = null;
    if (seq[j] && seq[j].type === "FIELD") { field = expField(seq[j]); j++; }
    if (seq[j] && String(seq[j].exp).trim() === ",") { j++; if (seq[j] && seq[j].type === "NUMBER") { arg = Number(seq[j].exp); j++; } }
    if (!seq[j] || String(seq[j].exp).trim() !== ")") return null;
    if (type.startsWith("percentile") && !(arg >= 0 && arg <= 100)) return null;
    return { stat: { key: `${type}|${field}|${arg ?? ""}`, type, field, arg }, end: j };
  }

  /** What an expression needs to be worked out: whether it reads a record's fields, and which statistics. */
  function expressionNeeds(parts) {
    const seq = expSeq(parts);
    let record = false;
    const stats = [];
    for (let i = 0; i < seq.length; i++) {
      if (seq[i].type === "FUNCTION") { const call = expCall(seq, i); if (call) { if (!stats.some(s => s.key === call.stat.key)) stats.push(call.stat); i = call.end; } }
      else if (seq[i].type === "FIELD" || seq[i].type === "ARCADE") record = true;
    }
    return { record, stats };
  }

  /** A record's value of a field part, its name matched without case. */
  function expRecordValue(record, part) {
    if (!isObject(record)) return undefined;
    for (const name of [expField(part), String(part.exp || "").replace(/^\{|\}$/g, "")]) {
      if (Object.prototype.hasOwnProperty.call(record, name)) return record[name];
      const k = Object.keys(record).find(x => x.toLowerCase() === name.toLowerCase());
      if (k !== undefined) return record[k];
    }
    return undefined;
  }

  /**
   * An expression's value from the first record of its view and its statistics (`{ key: value }`), or null where it
   * cannot be worked out — a value missing, or a part not understood; an `ARCADE` part asks `arcade(script, record)`. `+` joins where either side is text, as the
   * expression builder's strings are joined.
   */
  function expressionValue(parts, record, stats, arcade) {
    const seq = expSeq(parts);
    const toks = [];
    for (let i = 0; i < seq.length; i++) {
      const p = seq[i];
      if (p.type === "FUNCTION") {
        const call = expCall(seq, i);
        if (!call) return null;
        toks.push({ v: isObject(stats) ? stats[call.stat.key] : undefined });
        i = call.end;
      } else if (p.type === "FIELD") toks.push({ v: expRecordValue(record, p) });
      // An Arcade part (step 79) is its script's answer for the record, where the page lends a way to run one.
      else if (p.type === "ARCADE") { if (typeof arcade !== "function" || !isObject(record)) return null; toks.push({ v: arcade(String(p.exp || ""), record) }); }
      else if (p.type === "NUMBER") toks.push({ v: Number(p.exp) });
      else if (p.type === "STRING") toks.push({ v: String(p.exp ?? "").replace(/^"([\s\S]*)"$/, "$1") });
      else if (p.type === "OPERATOR" && ["+", "-", "*", "/", "(", ")"].includes(String(p.exp).trim())) toks.push({ op: String(p.exp).trim() });
      else return null;
    }
    const num = v => (v === null || v === undefined || v === "" || typeof v === "boolean" ? NaN : Number(v));
    let k = 0;
    const prim = () => {
      const tk = toks[k++];
      if (!tk) throw new Error("end");
      if (tk.op === "(") { const v = sum(); if (!toks[k] || toks[k++].op !== ")") throw new Error(")"); return v; }
      if (tk.op === "-") return -num(prim());
      if (tk.op) throw new Error(tk.op);
      return tk.v;
    };
    const prod = () => {
      let v = prim();
      while (toks[k] && (toks[k].op === "*" || toks[k].op === "/")) { const op = toks[k++].op, r = prim(); v = op === "*" ? num(v) * num(r) : num(v) / num(r); }
      return v;
    };
    function sum() {
      let v = prod();
      while (toks[k] && (toks[k].op === "+" || toks[k].op === "-")) {
        const op = toks[k++].op, r = prod();
        v = op === "+" && (typeof v === "string" || typeof r === "string") ? (v === null || v === undefined || r === null || r === undefined ? null : `${v}${r}`)
          : op === "+" ? num(v) + num(r) : num(v) - num(r);
      }
      return v;
    }
    try {
      const v = toks.length ? sum() : null;
      if (k !== toks.length || v === null || v === undefined || v === "") return null;
      return typeof v === "number" && !Number.isFinite(v) ? null : v;
    } catch { return null; }
  }

  /** An expression's number written as its `numberFormat` says: grouping, fraction digits and notation, nothing else. */
  function expressionNumber(v, format, lang) {
    const f = isObject(format) ? format : {};
    const o = {};
    const digits = x => (Number.isInteger(Number(x)) && Number(x) >= 0 && Number(x) <= 20 ? Number(x) : undefined);
    if (typeof f.useGrouping === "boolean") o.useGrouping = f.useGrouping;
    if (["standard", "compact", "scientific", "engineering"].includes(f.notation)) o.notation = f.notation;
    const lo = digits(f.minimumFractionDigits), hi = digits(f.maximumFractionDigits);
    if (lo !== undefined) o.minimumFractionDigits = lo;
    if (hi !== undefined) o.maximumFractionDigits = Math.max(hi, lo ?? 0);
    if (Number.isInteger(Number(f.maximumSignificantDigits)) && f.maximumSignificantDigits >= 1 && f.maximumSignificantDigits <= 21) o.maximumSignificantDigits = Number(f.maximumSignificantDigits);
    try { return Number(v).toLocaleString(lang || undefined, o); } catch { return Number(v).toLocaleString(); }
  }

  /**
   * The view a dynamic content's data source id names (step 74): `<source>-selection`, the records selected at run
   * time; `<source>-<view>`, one of the source's `dataViews`, with its condition (`where.sql`) and order (`orderBy`);
   * else the source itself, all its records. Views are found on a data source and on its `childDataSourceJsons`.
   */
  function dataViewOf(model, dsid) {
    const id = String(dsid || "");
    if (id.endsWith("-selection")) return { main: id.slice(0, -"-selection".length), selection: true, where: "", orderBy: [] };
    const views = new Map();
    const walk = (ds, full, depth) => {
      if (!isObject(ds) || depth > 6) return;
      if (isObject(ds.dataViews)) for (const [vid, v] of Object.entries(ds.dataViews)) if (isObject(v)) views.set(`${full}-${vid}`, { main: full, v });
      if (isObject(ds.childDataSourceJsons)) for (const [cid, child] of Object.entries(ds.childDataSourceJsons)) walk(child, `${full}-${cid}`, depth + 1);
    };
    for (const [rid, ds] of Object.entries(isObject(model && model.dataSources) ? model.dataSources : {})) walk(ds, rid, 0);
    const hit = views.get(id);
    if (!hit) return { main: id, selection: false, where: "", orderBy: [] };
    const v = hit.v;
    const where = isObject(v.where) && typeof v.where.sql === "string" ? v.where.sql.trim() : "";
    const orderBy = (Array.isArray(v.orderBy) ? v.orderBy : []).filter(o => isObject(o) && /^[A-Za-z_][\w.]*$/.test(String(o.jimuFieldName || "")))
      .map(o => `${o.jimuFieldName} ${String(o.order).toUpperCase() === "DESC" ? "DESC" : "ASC"}`);
    return { main: hit.main, selection: false, where, orderBy, label: String(v.label || "") };
  }

  /**
   * A screen group of a scrolling page (ADR-361 §5.35 step 70; 142 groups in 68 of the corpus's experiences): a main
   * stage that stays on the screen while each screen's panel scrolls past it, the stage changing to the screen whose
   * panel has reached the trigger line. `triggerType` places that line — `TOP` 29, `UPPER` 34, `LOWER` 24, `BOTTOM` 55
   * — at the top, a quarter, three quarters or the bottom of the screen (INFERRED (hhhhhhh)); `transitionType` is how
   * the stage changes (`FADE` 91, `COVER` 45, `PUSH` 6), `panelTransitionType` how a panel arrives (`PUSH` 96 scrolls
   * in as it is, `FADE` 46 fades in), `verticalSpace` the space between panels, as a share of the screen's height
   * where it is a percentage, and `stretchPanel` (63 of 142) makes each panel at least a screen tall.
   */
  const SCREEN_TRIGGER = { TOP: 0, UPPER: 0.25, LOWER: 0.75, BOTTOM: 1 };
  function screenGroupLook(group) {
    const g = isObject(group) ? group : {};
    const v = length(g.verticalSpace);
    const space = v && /%$/.test(v) ? { share: Math.min(1, Math.max(0, parseFloat(v) / 100)) }
      : v && /px$/.test(v) ? { px: Math.min(2000, Math.max(0, parseFloat(v))) } : { share: 0 };
    return {
      screens: Array.isArray(g.screens) ? g.screens.filter(x => typeof x === "string" && x) : [],
      label: typeof g.label === "string" ? g.label : "",
      trigger: Object.prototype.hasOwnProperty.call(SCREEN_TRIGGER, g.triggerType) ? SCREEN_TRIGGER[g.triggerType] : 0.5,
      main: ["FADE", "COVER", "PUSH"].includes(g.transitionType) ? g.transitionType.toLowerCase() : "fade",
      panel: g.panelTransitionType === "FADE" ? "fade" : "push",
      stretch: g.stretchPanel === true,
      space,
    };
  }

  /**
   * A screen's panel (step 70), or null where it has none (48 of 334 screens show their main stage alone): its side —
   * `left` 110, `right` 94, `center` 82 —, its width (`size`), its distance from its side (`offset`), whether it lies
   * over the stage (`overlay`, 190) or beside it, its padding, space between its elements, colours and picture.
   */
  function screenPanel(screen) {
    const p = isObject(screen) && isObject(screen.panel) ? screen.panel : null;
    if (!p || !isObject(p.layout)) return null;
    const side = ["left", "right", "center"].includes(p.side) ? p.side : "left";
    const size = length(p.size);
    const off = length(p.offset);
    const gap = Number(p.gap);
    return {
      side,
      size: size && size !== "auto" && !size.startsWith("-") ? size : "30%",
      offset: side !== "center" && off && off !== "auto" && !off.startsWith("-") ? off : "0px",
      overlay: p.overlay === true,
      layout: p.layout,
      padding: padding(p.padding),
      gap: Number.isFinite(gap) && gap >= 0 ? `${Math.min(gap, 200)}px` : null,
      look: screenLook(p),
    };
  }

  /** A screen's main stage or panel as a view's look (step 70): `background.color`, `background.image` placed by its `fillType`, `textColor`. */
  function screenLook(part) {
    const o = isObject(part) ? part : {};
    const bg = isObject(o.background) ? o.background : {};
    return { backgroundColor: bg.color, backgroundIMage: isObject(bg.image) ? bg.image : null, backgroundPosition: bg.fillType === "fit" ? "fit" : bg.fillType === "stretch" ? "stretch" : "fill", textColor: o.textColor };
  }

  /**
   * Where the deployment guide says how Esri's Experience Builder Developer Edition is used with this server
   * (ADR-321, deployment.md §9): the road to a widget this runtime does not draw (step 48).
   */
  const DEVELOPER_EDITION_GUIDE = "https://github.com/erdinckyildiz/graticula/blob/main/docs/deployment.md#9-experience-builder-developer-edition-against-this-portal";

  /**
   * A card's frame in one state, `DEFAULT` or `HOVER` (ADR-361 §5.35 step 46): its border — written by some presets as
   * `border.border` —, its colour and picture, its shadow, its corners (`borderRadius`, 3,132 of 12,051 cards) and its
   * text colour (1,917). A picture (233 at rest, 200 pointed at, nearly all `${appResourceUrl}`) is placed as
   * `fillType` says: `fit` inside the card, `fill` over it, `center` at its own size, `stretch` to its shape.
   * Parts the card does not set are left out, so that a pointed-at state falls back to the resting one.
   */
  function cardLook(look, itemId) {
    const s = isObject(look) && isObject(look.backgroundStyle) ? look.backgroundStyle : {};
    const str = v => (typeof v === "string" && v.trim() ? v.trim() : null);
    const out = {};
    let b = isObject(s.border) ? s.border : {};
    if (isObject(b.border)) b = b.border;
    const width = length(b.width);
    if (width && width !== "0px" && width !== "0") out.border = { width, type: ["solid", "dashed", "dotted"].includes(b.type) ? b.type : "solid", color: str(b.color) };
    const bg = isObject(s.background) ? s.background : {};
    if (str(bg.color)) out.color = str(bg.color);
    const url = isObject(bg.image) ? String(bg.image.url || "").trim() : "";
    if (url) out.picture = { url: resourceUrl(url, itemId), size: { fit: "contain", center: "auto", stretch: "100% 100%" }[bg.fillType] || "cover" };
    const sh = isObject(s.boxShadow) ? s.boxShadow : {};
    if (str(sh.color)) out.shadow = { x: length(sh.offsetX) || "0px", y: length(sh.offsetY) || "0px", blur: length(sh.blur) || "0px", spread: length(sh.spread) || "0px", color: str(sh.color) };
    const r = s.borderRadius;
    if (isObject(r) && Array.isArray(r.number) && r.number.some(n => n !== null && n !== "" && Number.isFinite(Number(n)))) out.radius = padding(r);
    if (str(s.textColor)) out.ink = str(s.textColor);
    return out;
  }

  /**
   * How a card turns to its pointed-at face (step 46, `transitionInfo.transition`): `FADE` 325, `COVER` 48, `CUBE` 24,
   * `BOX` 4, `PUSH` 2, across (`H`) or down (`V`), as a section moves between its views (step 43). `null` for none.
   */
  function cardTransition(config) {
    const ti = isObject(config) && isObject(config.transitionInfo) ? config.transitionInfo : {};
    const tr = isObject(ti.transition) ? ti.transition : {};
    const type = { FADE: "fade", COVER: "cover", CUBE: "cube", BOX: "box", PUSH: "push" }[String(tr.type || "").toUpperCase()];
    return type ? { type, down: tr.direction === "V" } : null;
  }

  /**
   * The second face's widgets arriving one after another (`transitionInfo.oneByOneEffect`, §5.35 step 78): `FLOAT_IN` 5
   * and `FADE_IN` 2 of the survey's 12,051 cards, `NONE` in 97 more. `configType` is how fast: `STIFF`, `GENTLE`,
   * `SLOW`; the milliseconds are this page's, as Esri's documentation gives none (INFERRED (mmmmmmm)). `null` for none.
   */
  function cardOneByOne(config) {
    const ti = isObject(config) && isObject(config.transitionInfo) ? config.transitionInfo : {};
    const o = isObject(ti.oneByOneEffect) ? ti.oneByOneEffect : {};
    const type = { FADE_IN: "fade", FLOAT_IN: "float" }[String(o.type || "").toUpperCase()];
    if (!type) return null;
    const pace = String((isObject(o.option) && o.option.configType) || "").toUpperCase();
    return { type, ms: { STIFF: 300, GENTLE: 600, SLOW: 900 }[pace] || 450 };
  }

  /**
   * A List's row as its Text widgets write it (ADR-361 §5.35 step 79): the texts of its template layout, top to bottom,
   * each as a block, a dynamic content reading the List's record (`isFromRepeatedDataSourceContext`) as the record's
   * value. One field alone is written `{field}`, for the dashboard list's template to fill; an expression of fields,
   * strings, numbers and operators becomes an Arcade formatting expression whose attribute the template names; one asking
   * for statistics, or a part not understood, shows its name, as a Text widget shows it where there is no value
   * (INFERRED (nnnnnnn)). An `ARCADE` part alone is its script, run for each row with the record as `$feature`.
   * Answers `{ text, script, rows, layout }` (`rows`: those scripts by the name the template gives them), or null where
   * the List holds no widget it can draw.
   *
   * Step 104: a List's Image and Button widgets too (2,412 and 1,298 in the survey's 2,672 Lists; 1,236 and 390 read
   * the row's record). Where the template holds one, `layout` is the row as the card places it: its widgets in bands
   * top to bottom, those whose boxes overlap in height side by side, each with its share of the card's width.
   */
  function listRowTemplate(model, widget) {
    const m = isObject(model) ? model : {};
    const w = isObject(widget) ? widget : {};
    const lays = isObject(w.layouts) && isObject(w.layouts.DEFAULT) ? w.layouts.DEFAULT : {};
    const layout = isObject(m.layouts) ? m.layouts[lays.LARGE || Object.values(lays)[0]] : null;
    if (!isObject(layout) || !isObject(layout.content)) return null;
    const pos = v => { const n = parseFloat(String(v ?? "")); return Number.isFinite(n) ? n : 0; };
    const DRAWN = ["common/text", "common/image", "common/button"];
    const all = (Array.isArray(layout.order) ? layout.order : Object.keys(layout.content))
      .map(k => layout.content[k]).filter(e => isObject(e) && e.type === "WIDGET" && !e.isPending)
      .map(e => ({ e, w: isObject(m.widgets) ? m.widgets[e.widgetId] : null }))
      .filter(x => isObject(x.w) && isObject(x.w.config) && DRAWN.includes(kindOf(x.w.uri)))
      .filter(x => kindOf(x.w.uri) !== "common/text" || typeof x.w.config.text === "string")
      .sort((a, b) => pos((a.e.bbox || {}).top) - pos((b.e.bbox || {}).top) || pos((a.e.bbox || {}).left) - pos((b.e.bbox || {}).left));
    if (!all.length) return null;
    const lits = [];
    const rows = {};
    const arcadeOf = parts => {
      const out = [];
      for (const p of expSeq(parts)) {
        if (p.type === "FIELD") { const f = expField(p); if (!f) return null; out.push(/^[A-Za-z_][A-Za-z0-9_]*$/.test(f) ? `$datapoint.${f}` : `$datapoint[${JSON.stringify(f)}]`); }
        else if (p.type === "STRING") out.push(JSON.stringify(String(p.exp ?? "").replace(/^"([\s\S]*)"$/, "$1")));
        else if (p.type === "NUMBER" && Number.isFinite(Number(p.exp))) out.push(String(Number(p.exp)));
        else if (p.type === "OPERATOR" && ["+", "-", "*", "/", "(", ")"].includes(String(p.exp).trim())) out.push(String(p.exp).trim());
        else return null;
      }
      return out.length ? out.join(" ") : null;
    };
    // An expression of the row's record as the template's placeholder, or null where it reads no record, asks for
    // statistics, or holds a part not understood.
    const pieceOf = parts => {
      const seq = expSeq(parts);
      const repeated = seq.some(p => (p.type === "FIELD" || p.type === "ARCADE") && p.isFromRepeatedDataSourceContext === true)
        || (seq.length === 1 && seq[0].type === "ARCADE");
      if (!repeated || expressionNeeds(parts).stats.length) return null;
      if (seq.length === 1 && seq[0].type === "ARCADE") {
        if (!String(seq[0].exp || "").trim()) return null;
        rows[`xba${Object.keys(rows).length}`] = String(seq[0].exp);
        return `{expression/xba${Object.keys(rows).length - 1}}`;
      }
      if (seq.length === 1 && seq[0].type === "FIELD") return `{${expField(seq[0])}}`;
      const a = arcadeOf(parts);
      if (!a) return null;
      lits.push([`xb${lits.length}`, a].join(": "));
      return `{expression/xb${lits.length - 1}}`;
    };
    // An expression of strings alone, as its text; else the record's placeholder; else `fallback`.
    const plainOf = (expr, fallback = "") => {
      const seq = isObject(expr) ? expSeq(expr.parts) : [];
      if (!seq.length) return fallback;
      if (seq.every(p => p.type === "STRING")) return seq.map(p => String(p.exp ?? "").replace(/^"([\s\S]*)"$/, "$1")).join("");
      return pieceOf(expr.parts) ?? fallback;
    };
    const textBlock = tw => {
      const { html, items } = textExpressions(tw.config.text);
      return html.replace(new RegExp(`${EXP_MARK}xbexp(\\d+)${EXP_MARK}`, "g"), (whole, i) => {
        const it = items[Number(i)];
        return pieceOf(it.parts) ?? (it.name || "").replace(/[{}]/g, "");
      });
    };
    const texts = all.filter(x => kindOf(x.w.uri) === "common/text");
    // Each text is worked out once: its expressions are numbered as they are met.
    const blockOf = new Map(texts.map(x => [x.w, textBlock(x.w)]));
    const out = { text: texts.map(x => `<div>${blockOf.get(x.w)}</div>`).join("") };
    if (all.length > texts.length) out.layout = listRowLayout(m, w, all, { textBlock: tw => blockOf.get(tw), plainOf });
    out.script = lits.length ? `return { attributes: { ${lits.join(", ")} } };` : null;
    out.rows = Object.keys(rows).length ? rows : null;
    return out;
  }

  /**
   * A List's card as bands of widgets (step 104), for `listRowTemplate`. The card's size is the List's `cardConfigs`
   * (`DEFAULT.cardSize.LARGE`); a size given in percent, which the card takes from the List's width, is read as 360 by
   * 120 pixels, the List's own default card (INFERRED (jjjjjjjj)). Each widget's box is turned into pixels on that card;
   * boxes whose heights overlap share a band, side by side in the order of their left edges, each with its width as a
   * share of the card's and the gap before it; a band follows the one above it. An Image or a Button keeps its height,
   * kept between 16 and 400 pixels; a text takes the height its words need.
   */
  function listRowLayout(model, widget, all, { textBlock, plainOf }) {
    const c = isObject(widget.config) ? widget.config : {};
    const size = isObject(c.cardConfigs) && isObject(c.cardConfigs.DEFAULT) && isObject(c.cardConfigs.DEFAULT.cardSize)
      ? c.cardConfigs.DEFAULT.cardSize.LARGE : null;
    const px = (v, whole) => {
      const s = String(v ?? "").trim();
      const n = parseFloat(s);
      if (!Number.isFinite(n)) return null;
      return /%$/.test(s) ? n * whole / 100 : n;
    };
    const dim = (v, dflt) => (/%$/.test(String(v ?? "").trim()) ? dflt : px(v, dflt)) || dflt;
    const W = Math.max(40, dim(isObject(size) ? size.width : null, 360));
    const H = Math.max(16, dim(isObject(size) ? size.height : null, 120));
    const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));
    const boxes = all.map(x => {
      const b = isObject(x.e.bbox) ? x.e.bbox : {};
      const left = clamp(px(b.left, W) ?? 0, 0, W);
      const top = clamp(px(b.top, H) ?? 0, 0, H);
      let width = px(b.width, W);
      if (width === null) width = W - left - (px(b.right, W) ?? 0);
      let height = px(b.height, H);
      if (height === null) height = H - top - (px(b.bottom, H) ?? 0);
      return { x, left, top, width: clamp(width, 8, W), height: clamp(height, 8, H) };
    });
    const bands = [];
    for (const b of boxes) {
      const band = bands.find(g => b.top < g.bottom - 2 && b.top + b.height > g.top + 2);
      if (band) { band.items.push(b); band.bottom = Math.max(band.bottom, b.top + b.height); }
      else bands.push({ top: b.top, bottom: b.top + b.height, items: [b] });
    }
    const pct = n => Math.round(clamp(n / W * 100, 0, 100) * 10) / 10;
    const stamp = (b, prevRight) => ({ width: pct(b.width), gap: pct(Math.max(0, b.left - prevRight)) });
    return {
      card: { width: Math.round(W), height: Math.round(H) },
      bands: bands.map(g => {
        let right = 0;
        return g.items.sort((a, b) => a.left - b.left).map(b => {
          const k = kindOf(b.x.w.uri);
          const place = stamp(b, right);
          right = b.left + b.width;
          const tall = Math.round(clamp(b.height, 16, 400));
          if (k === "common/text") return { kind: "text", html: `<div>${textBlock(b.x.w)}</div>`, ...place };
          const f = isObject(b.x.w.config.functionConfig) ? b.x.w.config.functionConfig : {};
          if (k === "common/image") return { kind: "image", src: rowImageSource(f, plainOf), alt: plainOf(f.altTextExpression, String(f.altText || "")),
            tip: plainOf(f.toolTipExpression, String(f.toolTip || "")), round: isObject(f.imageParam) && isObject(f.imageParam.cropParam) && f.imageParam.cropParam.cropShape === "circle",
            fit: /^fill$/i.test(String(f.imageFillMode || "")) ? "cover" : "contain", link: rowLink(model, f.linkParam, plainOf), height: tall, ...place };
          const st = isObject(b.x.w.config.styleConfig) && isObject(b.x.w.config.styleConfig.customStyle) && isObject(b.x.w.config.styleConfig.customStyle.regular)
            ? b.x.w.config.styleConfig.customStyle.regular : {};
          const text = plainOf(f.textExpression, String(f.text || "")) || String(f.text || "") || stripLabel(b.x.w.label);
          return { kind: "button", text, tip: plainOf(f.toolTipExpression, String(f.toolTip || "")), link: rowLink(model, f.linkParam, plainOf),
            look: buttonLook(st), height: tall, ...place };
        });
      }),
    };
  }

  const stripLabel = s => String(s ?? "").replace(/<[^>]*>/g, "").trim();

  /**
   * Where a List's Image takes its picture, for each row (step 104; format §5.1): `BYDYNAMICURL` reads the record — an
   * address from an expression (`srcExpression`, with `dynamicUrlType` null or `EXPRESSION`), the record's first
   * attachment (`ATTACHMENT`, 358), or its symbol in the layer (`SYMBOL`, 514, at `symbolScale`); any other is the
   * picture chosen in the builder (`imageParam.url`), the same in every row. Null where there is none.
   */
  function rowImageSource(f, plainOf) {
    if (f.imgSourceType === "BYDYNAMICURL") {
      if (f.dynamicUrlType === "ATTACHMENT") return { type: "attachment" };
      if (f.dynamicUrlType === "SYMBOL") return { type: "symbol", scale: Number(f.symbolScale) > 0 ? Number(f.symbolScale) : 1 };
      const t = plainOf(f.srcExpression, "");
      return t ? { type: "url", template: t } : null;
    }
    const p = isObject(f.imageParam) ? f.imageParam : {};
    const url = String(p.url || p.originalUrl || "").trim();
    return url ? { type: "static", url } : null;
  }

  /**
   * A link in a List's row (step 104), as the page's own widgets follow one: a web address, from the record where an
   * expression gives it; a page or a view of this experience as the page's address; a window by its id. Null for any
   * other, which the row draws without a link.
   */
  function rowLink(model, link, plainOf) {
    const l = isObject(link) ? link : {};
    if (l.linkType === "WEB_ADDRESS") {
      const href = l.expression ? plainOf(l.expression, "") : String(l.value || "").trim();
      return href ? { href, target: l.openType === "_self" || l.openType === "_top" ? null : "_blank" } : null;
    }
    if (l.linkType === "PAGE" && isObject(model.pages) && isObject(model.pages[l.value])) {
      const p = model.pages[l.value];
      if (pageKind(p) === "LINK") { const href = linkAddress(p); return href ? { href, target: opensNewTab(p) && !/^mailto:/i.test(href) ? "_blank" : null } : null; }
      return { href: `#page=${encodeURIComponent(shownPage(model, l.value))}`, target: null };
    }
    if (l.linkType === "VIEW" && isObject(model.pages) && isObject(model.views) && isObject(model.sections)) {
      const v = viewLink(model, l.value);
      return v ? { href: `#page=${encodeURIComponent(v.page)}&view=${encodeURIComponent(v.view)}`, target: null } : null;
    }
    if (l.linkType === "DIALOG" && isObject(model.dialogs) && isObject(model.dialogs[l.value])) return { dialog: String(l.value) };
    return null;
  }

  /** A row's Button as the author styled it (`styleConfig.customStyle.regular`): its colours, edge, corners and text. */
  function buttonLook(st) {
    const colourOk = v => (typeof v === "string" && /^(#[0-9a-f]{3,8}|rgba?\([\d.,\s%]+\)|var\(--[\w-]+\)|[a-z]+)$/i.test(v.trim()) ? v.trim() : "");
    const bg = isObject(st.background) ? colourOk(st.background.color) : "";
    const tx = isObject(st.text) ? st.text : {};
    const bd = isObject(st.border) ? st.border : {};
    const r = isObject(st.borderRadius) && Array.isArray(st.borderRadius.number) ? st.borderRadius.number.map(Number).filter(Number.isFinite) : [];
    const size = parseFloat(String(tx.size || ""));
    const width = parseFloat(String(bd.width || ""));
    return {
      background: bg, color: colourOk(tx.color), bold: tx.bold === true,
      size: Number.isFinite(size) && size >= 8 && size <= 48 ? size : null,
      border: colourOk(bd.color) && Number.isFinite(width) && width > 0 && width <= 8 && /^(solid|dashed|dotted)$/.test(String(bd.type || "solid")) ? { color: colourOk(bd.color), width, type: String(bd.type || "solid") } : null,
      radius: r.length ? Math.min(40, Math.max(0, r[0])) : null,
    };
  }

  /**
   * The widgets an accordion opens with (format §4.3): those of `expandedItems` it holds, the first of them alone in
   * `singleMode`; none when it lists none (INFERRED (z)).
   */
  function accordionOpen(widget, ids) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const listed = Array.isArray(c.expandedItems) ? c.expandedItems.map(String).filter(id => ids.includes(id)) : [];
    return new Set(c.singleMode === true ? listed.slice(0, 1) : listed);
  }

  function rowStyle(el) {
    const b = isObject(el.bbox) ? el.bbox : {};
    const s = isObject(el.setting) ? el.setting : {};
    const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));
    const left = clamp(Math.round(Number(b.left) || 0), 0, 11);
    const span = clamp(Math.round(Number(b.width) || 12), 1, 12 - left);
    const out = { gridColumn: `${left + 1} / span ${span}` };
    const hgt = length(b.height);
    if (s.heightMode === "fit" || s.heightMode === "FIT") out.alignSelf = "stretch";
    else if (hgt && hgt !== "auto") out.height = hgt;
    return out;
  }

  /** A COLUMN element: stacked, with its height, and its width when it is not the column's. */
  function columnStyle(el) {
    const b = isObject(el.bbox) ? el.bbox : {};
    const out = {};
    const hgt = length(b.height), w = length(b.width);
    if (hgt && hgt !== "auto") out.height = hgt;
    if (w && w !== "auto" && w !== "100%") out.width = w;
    out.flex = "none";
    return out;
  }

  /** `{ number: [t, r, b, l], unit }` as CSS padding. */
  function padding(p) {
    if (!isObject(p) || !Array.isArray(p.number)) return null;
    const unit = /^(px|%|rem|em)$/.test(p.unit) ? p.unit : "px";
    const n = p.number.slice(0, 4).map(x => (Number.isFinite(Number(x)) ? Number(x) : 0));
    while (n.length < 4) n.push(n.length === 1 ? n[0] : n.length === 2 ? n[0] : n[1] ?? 0);
    return n.map(x => `${x}${unit}`).join(" ");
  }

  /** A layout widget's space between elements: a number, or `{ distance, unit }`. */
  function space(v) {
    if (typeof v === "number" && Number.isFinite(v)) return `${v}px`;
    if (isObject(v) && Number.isFinite(Number(v.distance))) return `${Number(v.distance)}${/^(px|%|rem|em)$/.test(v.unit) ? v.unit : "px"}`;
    return "10px";
  }

  // ------------------------------------------------------------------------------------------- theme

  /**
   * The theme variables a configuration writes its colours with (format §2): the forty-one names the seventy templates
   * use. experience.html defines each, as Studio's colours mixed toward white and black, so that an author's
   * `var(--dark-800)` lands on a colour of the same weight. The values are Studio's, not Esri's.
   */
  const THEME_NAMES = ["primary", "secondary", "dark", "light", "black", "white",
    ...["primary", "secondary", "dark", "light"].flatMap(n => [100, 200, 300, 400, 500, 600, 700, 800, 900].map(s => `${n}-${s}`)),
    "ref-palette-white", "ref-palette-neutral-200", "sys-color-primary-main", "sys-color-primary-dark"];

  // ------------------------------------------------------------------------------------------- widgets

  /** The widgets ADR-361 §5.4 draws, by kind; every other kind is drawn as a named box and kept as it came. */
  const FIRST_SET = new Set([
    "layout/fixed", "layout/row", "layout/column", "layout/sidebar",
    "common/text", "common/image", "common/button", "common/divider", "common/embed",
    "arcgis/arcgis-map", "arcgis/legend", "arcgis/map-layers", "arcgis/bookmark", "common/search",
    "common/table", "common/list", "common/chart", "common/filter", "common/select", "common/menu",
    "common/navigator", "common/card", "common/share", "common/controller", "arcgis/basemap-gallery", "arcgis/coordinates",
    "arcgis/feature-info", "layout/grid", "layout/flowrow", "layout/accordion", "arcgis/measurement", "arcgis/query", "common/print", "arcgis/draw", "arcgis/near-me", "arcgis/swipe", "arcgis/my-location", "arcgis/coordinate-conversion", "common/add-data", "arcgis/directions", "common/edit", "arcgis/elevation-profile", "survey123",
    "common/login", "common/language-switcher", "common/theme-mode", "common/timeline", "common/date-filter", "arcgis/analysis",
    "common/feature-report",
  ]);

  /** The widgets' icons, 24-unit line drawings: the builder's tiles and the reader's controller draw the same ones. */
  const ICON = Object.freeze({
    timeline: '<path d="M3 16h18M6 13v6M12 13v6M18 13v6"/><circle cx="12" cy="7" r="3"/><path d="M12 5.5V7l1 1"/>',
    datefilter: '<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4M10 14h4l-2 3"/>',
    login: '<circle cx="12" cy="8" r="4"/><path d="M4 21c0-4 4-6 8-6s8 2 8 6"/>',
    language: '<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18"/>',
    thememode: '<circle cx="12" cy="12" r="8"/><path d="M12 4a8 8 0 0 1 0 16z" fill="currentColor"/>',
    text: '<path d="M5 6h14M12 6v13M9 19h6"/>',
    image: '<rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="9" cy="10" r="2"/><path d="M21 16l-5-5-8 8"/>',
    button: '<rect x="3" y="8" width="18" height="8" rx="4"/><path d="M9 12h6"/>',
    divider: '<path d="M3 12h18"/><path d="M7 7h10M7 17h10" opacity=".4"/>',
    embed: '<path d="M8 8l-4 4 4 4M16 8l4 4-4 4M14 5l-4 14"/>',
    map: '<path d="M9 4L3 6v14l6-2 6 2 6-2V4l-6 2-6-2z"/><path d="M9 4v14M15 6v14"/>',
    legend: '<rect x="4" y="5" width="4" height="4"/><rect x="4" y="15" width="4" height="4"/><path d="M11 7h9M11 17h9"/>',
    layers: '<path d="M12 3l9 5-9 5-9-5 9-5z"/><path d="M3 13l9 5 9-5"/>',
    bookmark: '<path d="M6 3h12v18l-6-4-6 4V3z"/>',
    search: '<circle cx="10.5" cy="10.5" r="6.5"/><path d="M15.5 15.5L21 21"/>',
    table: '<rect x="3" y="4" width="18" height="16" rx="1"/><path d="M3 9h18M3 14h18M9 4v16"/>',
    list: '<path d="M8 6h13M8 12h13M8 18h13"/><circle cx="4" cy="6" r="1"/><circle cx="4" cy="12" r="1"/><circle cx="4" cy="18" r="1"/>',
    chart: '<path d="M4 20V10M10 20V4M16 20v-7M22 20H2"/>',
    filter: '<path d="M3 5h18l-7 8v6l-4 2v-8L3 5z"/>',
    select: '<path d="M4 4h4M4 4v4M20 4h-4M20 4v4M4 20h4M4 20v-4M12 10l7 3-3 1-1 3-3-7z"/>',
    menu: '<path d="M4 7h16M4 12h16M4 17h10"/>',
    section: '<rect x="3" y="5" width="18" height="14" rx="1"/><path d="M7 19v-3h10v3"/><path d="M9 10l-2 2 2 2M15 10l2 2-2 2"/>',
    card: '<rect x="3" y="4" width="18" height="16" rx="2"/><rect x="6" y="7" width="12" height="6" rx="1"/><path d="M6 16h8"/>',
    share: '<circle cx="18" cy="5" r="2.5"/><circle cx="6" cy="12" r="2.5"/><circle cx="18" cy="19" r="2.5"/><path d="M8.2 10.8l7.6-4.4M8.2 13.2l7.6 4.4"/>',
    navigator: '<rect x="3" y="9" width="5" height="6" rx="1"/><rect x="10" y="9" width="5" height="6" rx="1"/><rect x="17" y="9" width="4" height="6" rx="1"/><path d="M4 18h3"/>',
    controller: '<rect x="3" y="8" width="18" height="8" rx="4"/><circle cx="8" cy="12" r="1.5"/><circle cx="12" cy="12" r="1.5"/><circle cx="16" cy="12" r="1.5"/>',
    basemap: '<path d="M12 3l9 5-9 5-9-5 9-5z"/><path d="M7 10.2V15l5 3 5-3v-4.8"/>',
    coordinates: '<path d="M4 3v17h17"/><circle cx="14" cy="9" r="2"/><path d="M14 12v5M7 9h4"/>',
    measure: '<path d="M3 17l14-14 4 4L7 21z"/><path d="M7 13l2 2M10 10l2 2M13 7l2 2"/>',
    swipe: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M12 3v18M9 12h-3M15 12h3"/>',
    directions: '<path d="M6 20V9a3 3 0 0 1 3-3h9"/><path d="M15 3l3 3-3 3"/><circle cx="6" cy="20" r="1.5"/>',
    edit: '<path d="M13 4H4v16h16v-9"/><path d="M18 3l3 3-8 8h-3v-3z"/>',
    profile: '<path d="M3 19l5-8 4 4 4-9 5 13z"/><path d="M3 21h18"/>',
    adddata: '<path d="M12 4v10M7 9l5-5 5 5"/><path d="M4 15v4h16v-4"/>',
    convert: '<path d="M4 8h13l-3-3M20 16H7l3 3"/>',
    mylocation: '<path d="M12 2v4M12 18v4M2 12h4M18 12h4"/><circle cx="12" cy="12" r="5"/><circle cx="12" cy="12" r="1.5"/>',
    nearme: '<circle cx="12" cy="12" r="9" stroke-dasharray="3 3"/><circle cx="12" cy="12" r="2"/><circle cx="17" cy="8" r="1.5"/><circle cx="7.5" cy="15.5" r="1.5"/>',
    draw: '<path d="M3 20c2-4 5-4 7-2s5 1 6-3"/><path d="M14 4l6 6-4 4-6-6z"/>',
    print: '<path d="M7 9V3h10v6"/><rect x="3" y="9" width="18" height="8" rx="2"/><path d="M7 14h10v7H7z"/>',
    query: '<circle cx="10" cy="10" r="6"/><path d="M14.5 14.5L20 20M7.5 10h5"/>',
    analysis: '<path d="M9 3h6M10 3v6l-5 10a1 1 0 001 2h12a1 1 0 001-2l-5-10V3"/><path d="M7 15h10"/>',
    tools3d: '<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9z"/><path d="M12 12l8-4.5M12 12v9M12 12L4 7.5"/>',
    fly: '<path d="M3 11l18-7-7 18-2.5-8z"/><path d="M11.5 14L21 4"/>',
    building: '<path d="M5 21V4h10v17M15 9h4v12M3 21h18"/><path d="M8 7h4M8 11h4M8 15h4"/>',
    templates: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M7 8h10M7 12h10M7 16h10"/><circle cx="10" cy="8" r="1.5"/><circle cx="15" cy="12" r="1.5"/><circle cx="9" cy="16" r="1.5"/>',
    imagecoll: '<rect x="7" y="3" width="14" height="12" rx="1"/><path d="M3 7v14h14"/><path d="M7 12l4-4 3 3 2-2 5 5"/>',
    info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/>',
    report: '<path d="M6 3h9l4 4v14H6z"/><path d="M15 3v4h4"/><path d="M9 12h7M9 15h7M9 18h4"/>',
    survey: '<rect x="5" y="4" width="14" height="17" rx="2"/><path d="M9 4V2.5h6V4"/><path d="M8.5 12.5l2.5 2.5 4.5-5"/>',
    placeholder: '<rect x="4" y="5" width="16" height="14" rx="1" stroke-dasharray="3 2.5"/><path d="M12 9v6M9 12h6"/>',
    fixedpanel: '<rect x="3" y="4" width="18" height="16" rx="1"/><rect x="6" y="7" width="6" height="5"/><rect x="11" y="12" width="7" height="5"/>',
    row: '<rect x="3" y="7" width="5" height="10" rx="1"/><rect x="9.5" y="7" width="5" height="10" rx="1"/><rect x="16" y="7" width="5" height="10" rx="1"/>',
    column: '<rect x="7" y="3" width="10" height="5" rx="1"/><rect x="7" y="9.5" width="10" height="5" rx="1"/><rect x="7" y="16" width="10" height="5" rx="1"/>',
    sidebar: '<rect x="3" y="4" width="18" height="16" rx="1"/><path d="M9 4v16M5.5 8h1.5M5.5 11h1.5"/>',
    grid: '<rect x="3" y="4" width="18" height="16" rx="1"/><path d="M12 4v16M12 12h9"/>',
    flowrow: '<rect x="3" y="6" width="7" height="5" rx="1"/><rect x="12" y="6" width="9" height="5" rx="1"/><rect x="3" y="13" width="10" height="5" rx="1"/>',
    accordion: '<rect x="3" y="4" width="18" height="4" rx="1"/><rect x="3" y="10" width="18" height="7" rx="1"/><rect x="3" y="19" width="18" height="2" rx="1"/>',
    widget: '<rect x="4" y="4" width="16" height="16" rx="2"/><path d="M4 9h16"/>',
  });

  /**
   * A Measurement's choices (format §5.13): distance and area unless one is switched off — and both when both are,
   * as a widget offering nothing would be a box — and the unit each starts in.
   */
  function measureOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const none = c.enableDistance === false && c.enableArea === false;
    return { distance: none || c.enableDistance !== false, area: none || c.enableArea !== false,
      distanceUnit: typeof c.defaultDistanceUnit === "string" ? c.defaultDistanceUnit : "metric",
      areaUnit: typeof c.defaultAreaUnit === "string" ? c.defaultAreaUnit : "metric",
      // `CLASSIC` (all five of the production portal's) or `TOOLBAR` (§5.35 step 80).
      arrangement: String(c.arrangement || "").toUpperCase() === "TOOLBAR" ? "TOOLBAR" : "CLASSIC" };
  }

  /** A widget's icon by its kind; a kind without one of its own gets a plain frame. */
  function iconOf(kind) {
    const by = { "common/text": "text", "common/image": "image", "common/button": "button", "common/divider": "divider", "common/embed": "embed",
      "arcgis/arcgis-map": "map", "arcgis/legend": "legend", "arcgis/map-layers": "layers", "arcgis/bookmark": "bookmark", "common/search": "search",
      "common/table": "table", "common/list": "list", "common/chart": "chart", "common/filter": "filter", "common/select": "select",
      "common/menu": "menu", "common/navigator": "navigator", "common/card": "card", "common/share": "share", "common/controller": "controller",
      "arcgis/basemap-gallery": "basemap", "arcgis/coordinates": "coordinates", "arcgis/feature-info": "info", "arcgis/measurement": "measure", "arcgis/query": "query", "common/print": "print", "arcgis/draw": "draw", "arcgis/near-me": "nearme", "arcgis/swipe": "swipe", "arcgis/my-location": "mylocation", "arcgis/coordinate-conversion": "convert", "common/add-data": "adddata", "arcgis/directions": "directions", "common/edit": "edit", "arcgis/elevation-profile": "profile", survey123: "survey",
      "common/login": "login", "common/language-switcher": "language", "common/theme-mode": "thememode", "common/timeline": "timeline", "common/date-filter": "datefilter", "arcgis/analysis": "analysis", "common/feature-report": "report",
      "arcgis/3d-toolbox": "tools3d", "arcgis/fly-controller": "fly", "arcgis/building-explorer": "building",
      "arcgis/processing-templates": "templates", "arcgis/image-collection-explorer": "imagecoll",
      "layout/fixed": "fixedpanel", "layout/row": "row", "layout/column": "column", "layout/sidebar": "sidebar", "layout/grid": "grid", "layout/flowrow": "flowrow", "layout/accordion": "accordion" };
    return ICON[by[kind]] || ICON.widget;
  }

  /**
   * The widgets a Widget Controller opens, in its order (format §5.9): those its `controller` layout places; the
   * controller's own layout is a list, not a place, so where they sit in it is not read.
   */
  function controllerWidgets(model, widget, size = "LARGE") {
    const lid = widgetLayout(widget, "controller", size, model.mainSize);
    return elements(model.layouts[lid]).map(el => el.widgetId).filter(id => id && isObject(model.widgets[id]));
  }

  /** What the Share widget offers, in Studio's order (format §5.8). */
  const SHARE_ITEMS = ["sharelink", "email", "qrcode", "embed", "facebook", "twitter", "linkedin", "pinterest"];

  /** The items a Share widget shows in its mode (`INLINE` or `POPUP`): those its list enables, or a link alone. */
  function shareItems(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const mode = c.uiMode === "POPUP" ? c.popup : c.inline;
    const list = isObject(mode) && Array.isArray(mode.items) ? mode.items : null;
    if (!list) return ["sharelink"];
    return list.filter(i => isObject(i) && i.enable !== false).map(i => String(i.id)).filter(id => SHARE_ITEMS.includes(id));
  }

  /**
   * How a Share widget draws its ways to share (§5.35 step 66): in a row or a column (`direction`), each a button of
   * the size `size` names with its name under it unless `hideLabel`; the button's own fill (`btnColor`), corners
   * (`btnRad`, only with a fill of its own), icon colour (`iconColor`) and name colour (`labelColor`); and the one
   * button of a pop-up Share with its own icon and tooltip. With no icon colour, the icon is black or white, whichever
   * reads better on the fill drawn over a white page *(INFERRED (fffffff))*. Colours are kept only where they are a
   * colour or the theme's variable.
   */
  function shareDesign(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const d = isObject(c.inline) && isObject(c.inline.design) ? c.inline.design : {};
    const pop = isObject(c.popup) ? c.popup : {};
    const ink = v => {
      const s = String(v === undefined || v === null ? "" : v).trim();
      return /^#[0-9a-f]{3,8}$/i.test(s) || /^(rgb|hsl)a?\([\d\s.,%/]+\)$/i.test(s) || /^var\(--[a-z0-9-]+\)$/i.test(s) || /^(white|black)$/i.test(s) ? s : "";
    };
    const fill = ink(d.btnColor);
    const rad = typeof d.btnRad === "number" && Number.isFinite(d.btnRad) ? `${Math.max(0, Math.min(99, d.btnRad))}px`
      : /^\d{1,2}(\.\d+)?(px|%)$/.test(String(d.btnRad || "").trim()) ? String(d.btnRad).trim() : "0px";
    // A fill over white, as the eye sees a see-through one: its colour, its alpha laid over 255.
    const over = colour => {
      const s = String(colour).trim().toLowerCase();
      if (s === "white") return [255, 255, 255];
      if (s === "black") return [0, 0, 0];
      let m = /^#([0-9a-f]{3,8})$/i.exec(s);
      let rgb = null, a = 1;
      if (m) {
        let hx = m[1];
        if (hx.length <= 4) hx = hx.split("").map(x => x + x).join("");
        if (hx.length !== 6 && hx.length !== 8) return null;
        rgb = [0, 2, 4].map(i => parseInt(hx.slice(i, i + 2), 16));
        if (hx.length === 8) a = parseInt(hx.slice(6, 8), 16) / 255;
      } else if ((m = /^rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:[\s,/]+([\d.]+)(%?))?/i.exec(s))) {
        rgb = [m[1], m[2], m[3]].map(Number);
        if (m[4] !== undefined) a = Number(m[4]) / (m[5] ? 100 : 1);
      }
      if (!rgb) return null;
      a = Math.max(0, Math.min(1, a));
      return rgb.map(v => v * a + 255 * (1 - a));
    };
    const lum = c3 => {
      const [r, g, b] = c3.map(v => { const x = v / 255; return x <= 0.03928 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4; });
      return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    };
    let iconInk = String(d.iconColor || "").trim().toLowerCase() === "default" ? "" : ink(d.iconColor);
    if (!iconInk && fill) {
      const bg = over(fill);
      if (bg) iconInk = (1.05) / (lum(bg) + 0.05) >= (lum(bg) + 0.05) / 0.05 ? "#ffffff" : "#000000";
    }
    return {
      down: d.direction === "VERTICAL",
      hideLabel: d.hideLabel === true,
      size: ["sm", "lg"].includes(d.size) ? d.size : "default",
      fill,
      radius: fill ? rad : "",
      iconInk,
      labelInk: ink(d.labelColor),
      tooltip: typeof pop.tooltip === "string" ? pop.tooltip.trim() : "",
      popupIcon: svgIcon(pop.icon),
    };
  }

  /** Where each social item shares an address, by its public share address (format §5.8). */
  function shareTarget(id, url, title) {
    const u = encodeURIComponent(url), tt = encodeURIComponent(title || "");
    switch (id) {
      case "email": return `mailto:?subject=${tt}&body=${u}`;
      case "facebook": return `https://www.facebook.com/sharer/sharer.php?u=${u}`;
      case "twitter": return `https://x.com/intent/tweet?url=${u}&text=${tt}`;
      case "linkedin": return `https://www.linkedin.com/sharing/share-offsite/?url=${u}`;
      case "pinterest": return `https://www.pinterest.com/pin/create/button/?url=${u}&description=${tt}`;
      default: return null;
    }
  }

  /**
   * The systems a Coordinates widget offers (format §5.11), once each and in its order (§5.35 step 40: every one it
   * lists). Each is `{ wkid, name, how, utm, unit, decimals, separators, lonFirst, datum }`: `how` is `degrees` (WGS 84,
   * read here), `mercator` (Web Mercator, here), `utm` (a UTM zone on WGS 84, ETRS89 or NAD83, read here as on WGS 84,
   * INFERRED (ddddd)) or `server` (any other, projected by this server's GeometryServer, through the datum
   * transformation the widget names). `unit` is the display unit — `dd`, `dms` or `ddm` for degrees, `m`, `km`, `ft` or
   * `ftUS` for a grid — where a Web Mercator system shown in degrees shows WGS 84's. The general decimals, separators
   * and order (longitude first for `XY`) apply unless the system overrides them. Latitude and longitude where it lists
   * none (INFERRED (w)).
   */
  function coordinateSystems(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const list = Array.isArray(c.coordinateSystem) ? c.coordinateSystem : [];
    const general = s => {
      const own = isObject(s) && s.overrideGeneralSettings === true ? s : c;
      const d = Number(own.coordinateDecimal), a = Number(own.altitudeDecimal);
      return { decimals: Number.isInteger(d) && d >= 0 && d <= 10 ? d : null, separators: own.showSeparators !== false,
        // On a scene (step 92): how many places an elevation or an altitude is given to.
        altitudeDecimals: own.altitudeDecimal !== undefined && own.altitudeDecimal !== "" && Number.isInteger(a) && a >= 0 && a <= 10 ? a : 2,
        lonFirst: own.displayOrder === "XY" ? true : own.displayOrder === "YX" ? false : null };
    };
    const out = [];
    for (const s of list) {
      if (!isObject(s)) continue;
      let wkid = Number(s.wkid || (isObject(s.crs) && s.crs.wkid));
      if (!Number.isInteger(wkid) || wkid <= 0) continue;
      if (wkid === 102100 || wkid === 900913 || wkid === 102113) wkid = 3857;
      if (out.some(o => o.wkid === wkid)) continue;
      const shown = String(s.displayUnit || "").toUpperCase();
      const degreesUnit = { DECIMAL_DEGREES: "dd", DEGREE_MINUTE_SECONDS: "dms", DEGREES_DECIMAL_MINUTES: "ddm" }[shown] || null;
      const gridUnit = { METER: "m", METERS: "m", KILOMETER: "km", KILOMETERS: "km", FOOT: "ft", FEET: "ft", FOOT_US: "ftUS" }[shown] || "m";
      const utm = utmOfWkid(wkid);
      const geographic = wkid === 4326 || (wkid >= 4000 && wkid < 5000) || /^GCS_/i.test(String((isObject(s.crs) && s.crs.name) || s.name || ""));
      const how = wkid === 4326 ? "degrees" : wkid === 3857 ? "mercator" : utm ? "utm" : "server";
      const label = String((isObject(s.crs) && s.crs.name) || s.name || "").replace(/_/g, " ").trim();
      const datum = Number(s.datumWkid);
      out.push({ wkid, how, utm, geographic,
        name: wkid === 4326 ? "Latitude and longitude" : wkid === 3857 && degreesUnit ? "Latitude and longitude" : wkid === 3857 ? "Web Mercator" : label || `EPSG ${wkid}`,
        named: wkid !== 4326 && wkid !== 3857,
        unit: geographic ? (degreesUnit || "dd") : wkid === 3857 && degreesUnit ? degreesUnit : gridUnit,
        datum: how === "server" && Number.isInteger(datum) && datum > 0 ? { wkid: datum, forward: s.transformForward !== false } : null,
        elevation: String(s.elevationUnit || "").toUpperCase() === "IMPERIAL" ? "ft" : "m",
        ...general(s) });
    }
    return out.length ? out : [{ wkid: 4326, how: "degrees", utm: null, geographic: true, name: "Latitude and longitude", named: false, unit: "dd", datum: null,
      elevation: "m", ...general(null) }];
  }

  /** The UTM zone an EPSG code names, on WGS 84 (326xx, 327xx), ETRS89 (258xx) or NAD83 (269xx, NAD83 CSRS's 2955–2962), or null. */
  function utmOfWkid(wkid) {
    if (wkid >= 32601 && wkid <= 32660) return { zone: wkid - 32600, south: false };
    if (wkid >= 32701 && wkid <= 32760) return { zone: wkid - 32700, south: true };
    if (wkid >= 25828 && wkid <= 25838) return { zone: wkid - 25800, south: false };
    if (wkid >= 26901 && wkid <= 26923) return { zone: wkid - 26900, south: false };
    const csrs = { 2955: 11, 2956: 12, 2957: 13, 2958: 17, 2959: 18, 2960: 19, 2961: 20, 2962: 21, 2037: 19, 2038: 20 }[wkid];
    return csrs ? { zone: csrs, south: false } : null;
  }

  /**
   * A position as a Coordinates widget writes it in one of `coordinateSystems`' systems. `at` is `[lon, lat]` for a
   * system shown in degrees and `[x, y]` in its own units (metres) otherwise. Degrees carry a hemisphere; a grid's
   * values carry their unit. Degrees put latitude first and a grid x first, unless the widget's order says otherwise. "" where it has no position.
   */
  function coordinateLine(system, at, lang = "en") {
    if (!Array.isArray(at) || !Number.isFinite(at[0]) || !Number.isFinite(at[1])) return "";
    const degrees = system.geographic || system.unit === "dd" || system.unit === "dms" || system.unit === "ddm";
    const fixed = system.decimals;
    const num = (v, places) => new Intl.NumberFormat(lang, { minimumFractionDigits: places, maximumFractionDigits: places, useGrouping: system.separators }).format(v);
    if (degrees) {
      const part = v => {
        const a = Math.abs(v);
        if (system.unit === "dms") {
          const places = fixed === null ? 1 : Math.min(fixed, 3);
          let d = Math.floor(a), m = Math.floor((a - d) * 60), s = ((a - d) * 60 - m) * 60;
          if (Number(s.toFixed(places)) >= 60) { s = 0; m += 1; }
          if (m >= 60) { m = 0; d += 1; }
          return `${d}° ${String(m).padStart(2, "0")}′ ${Number(s.toFixed(places)) < 10 ? new Intl.NumberFormat(lang, { useGrouping: false }).format(0) : ""}${num(s, places)}″`;
        }
        if (system.unit === "ddm") {
          const places = fixed === null ? 3 : fixed;
          let d = Math.floor(a), m = (a - d) * 60;
          if (Number(m.toFixed(places)) >= 60) { m = 0; d += 1; }
          return `${d}° ${num(m, places)}′`;
        }
        return `${num(a, fixed === null ? 5 : fixed)}°`;
      };
      const lat = `${part(at[1])} ${at[1] < 0 ? "S" : "N"}`, lon = `${part(at[0])} ${at[0] < 0 ? "W" : "E"}`;
      return system.lonFirst === true ? `${lon}, ${lat}` : `${lat}, ${lon}`;
    }
    const scale = { m: 1, km: 1000, ft: 0.3048, ftUS: 1200 / 3937 }[system.unit] || 1;
    const sign = { m: "m", km: "km", ft: "ft", ftUS: "ftUS" }[system.unit] || "m";
    const value = v => `${num(v / scale, fixed === null ? (system.unit === "km" ? 3 : 0) : fixed)} ${sign === "ftUS" ? /US ft/.source : sign}`;
    // A grid is written x then y, as its axes are, unless the widget puts latitude first (`YX`).
    return system.lonFirst !== false ? `x ${value(at[0])}  y ${value(at[1])}` : `y ${value(at[1])}  x ${value(at[0])}`;
  }

  /** The kinds a card's link cannot wrap: a control inside a link is two things under one click (HTML forbids it). */
  const CONTROLS = new Set(["common/button", "common/embed", "arcgis/arcgis-map", "common/search", "common/filter", "common/select",
    "common/menu", "common/navigator", "common/table", "common/list", "common/share", "layout/sidebar", "arcgis/map-layers", "arcgis/bookmark",
    "arcgis/feature-info", "arcgis/basemap-gallery", "arcgis/coordinates", "common/controller", "arcgis/measurement", "arcgis/query", "common/print", "arcgis/draw", "arcgis/near-me", "arcgis/swipe", "arcgis/my-location", "arcgis/coordinate-conversion", "common/add-data", "arcgis/directions", "common/edit", "arcgis/elevation-profile", "survey123",
    "common/login", "common/language-switcher", "common/theme-mode", "common/timeline", "common/date-filter", "arcgis/analysis",
    "common/feature-report"]);

  /** Whether a widget's layouts hold a control, or a text or image that links somewhere. */
  function holdsControls(model, widget, seen = new Set()) {
    if (!isObject(widget) || seen.has(widget.id)) return false;
    seen.add(widget.id);
    for (const slot of Object.values(isObject(widget.layouts) ? widget.layouts : {})) {
      for (const lid of Object.values(isObject(slot) ? slot : {})) {
        for (const el of elements(model.layouts[lid])) {
          if (el.sectionId) return true;
          const w = el.widgetId ? model.widgets[el.widgetId] : null;
          if (!isObject(w)) continue;
          const kind = kindOf(w.uri), c = isObject(w.config) ? w.config : {};
          if (CONTROLS.has(kind)) return true;
          if (kind === "common/text" && /<a\b/i.test(String(c.text || ""))) return true;
          if (kind === "common/image" && isObject(c.functionConfig) && isObject(c.functionConfig.linkParam) && c.functionConfig.linkParam.linkType && c.functionConfig.linkParam.linkType !== "NONE") return true;
          if (holdsControls(model, w, seen)) return true;
        }
      }
    }
    return false;
  }

  /** A widget's kind as a reader would name it, for a box saying it is not drawn here yet. */
  function kindName(kind) {
    const last = String(kind || "").split("/").pop() || "widget";
    const named = { "arcgis-map": "Map", "map-layers": "Map layers", "feature-info": "Feature info", "basemap-gallery": "Basemap gallery",
      "fly-controller": "Fly controller", "3d-toolbox": "3D toolbox", "building-explorer": "Building explorer", "feature-report": "Feature report", "add-data": "Add data", "near-me": "Near me", "elevation-profile": "Elevation profile", flowrow: "Flow row", fixed: "Fixed panel",
      "theme-mode": "Theme mode switcher", controller: "Widget controller" };
    return named[last] || last.charAt(0).toUpperCase() + last.slice(1).replace(/-/g, " ");
  }

  /** The layout a widget holds in a slot (`DEFAULT`, `FIRST`, `SECOND`) at a size. */
  function widgetLayout(widget, slot, size, mainSize) {
    const layouts = isObject(widget && widget.layouts) ? widget.layouts : {};
    return layoutFor(layouts[slot], size, mainSize);
  }

  /** `${appResourceUrl}` in an image's address, as the item's resources (format §1). */
  function resourceUrl(url, itemId) {
    const s = String(url || "");
    return s.replace(/\$\{appResourceUrl\}/g, `/sharing/rest/content/items/${encodeURIComponent(itemId || "")}/resources`);
  }

  // ------------------------------------------------------------------------------------------- data widgets

  /**
   * The data source a widget reads, as the dashboard runtime names one (ADR-320, dashboards-item-format.md §4). An
   * experience names a layer of a web map as `<web map's data source>-<operational layer id>` (format §5.2); a feature
   * layer item as its own data source with `itemId` and, perhaps, `layerId`. Null for what is neither.
   */
  function layerSource(model, use, depth = 0) {
    const id = String((use && (use.mainDataSourceId || use.dataSourceId)) || "");
    if (!id) return null;
    const all = model.dataSources;
    const own = all[id];
    // A record set the page makes itself — a chart's statistics, a Search's result, a route, a profile's statistics, a
    // track (ADR-361 §5.35) — held in the page and read from there (`xbPage`, dashboard.js `putPageData`).
    if (pageOutputs(model).has(id)) return { type: "xbPage", itemId: id, layerId: 0 };
    // A Query's or a Near Me's output (step 51): the layer its producer searched, read under the producer's last result
    // (`xbo:` sources, toDashboard).
    const made = outputSources(model).get(id);
    if (made) return depth < 4 ? layerSource(model, made.use, depth + 1) : null;
    if (own && own.type === "FEATURE_LAYER" && own.itemId) return { type: "itemDataSource", itemId: own.itemId, layerId: Number(own.layerId) || 0 };
    const rootId = (use && use.rootDataSourceId && all[use.rootDataSourceId]) ? use.rootDataSourceId
      : Object.keys(all).filter(k => id.startsWith(k + "-")).sort((a, b) => b.length - a.length)[0];
    const root = rootId ? all[rootId] : null;
    if (!root || !root.itemId) return null;
    const rest = id.slice(rootId.length + 1);
    // A web scene's layer is read as a web map's is, from its item's operational layers (step 93).
    if ((root.type === "WEB_MAP" || root.type === "WEB_SCENE") && rest) return { type: "layerDataSource", itemId: root.itemId, layerId: rest };
    if (root.type === "FEATURE_SERVICE" && rest !== "") return { type: "itemDataSource", itemId: root.itemId, layerId: Number(rest) || 0 };
    return null;
  }

  /** The web map a map widget shows: its data source's item (format §5.1). */
  /**
   * The web maps and web scenes a map widget holds, in its order (§5.35 step 88): Portal's widget switches between two.
   * `{ id, type, itemId }` for each data source of the two types with an item.
   */
  function mapSources(model, widget) {
    const uses = Array.isArray(widget && widget.useDataSources) ? widget.useDataSources : [];
    const out = [];
    for (const u of uses) {
      const id = u && u.dataSourceId;
      const ds = id && model.dataSources ? model.dataSources[id] : null;
      if (ds && (ds.type === "WEB_MAP" || ds.type === "WEB_SCENE") && ds.itemId && !out.some(x => x.id === id)) out.push({ id, type: ds.type, itemId: ds.itemId });
    }
    return out;
  }

  /** The source a reader switched a map widget to — or an address named — kept apart from the model, which is saved. */
  const ACTIVE_SOURCES = new WeakMap();
  function setActiveMapSource(model, widgetId, dsId) {
    if (!ACTIVE_SOURCES.has(model)) ACTIVE_SOURCES.set(model, {});
    ACTIVE_SOURCES.get(model)[widgetId] = dsId;
  }
  const mapSourceOrder = (model, widget) => {
    const c = isObject(widget.config) ? widget.config : {};
    const uses = Array.isArray(widget.useDataSources) ? widget.useDataSources : [];
    const chosen = (ACTIVE_SOURCES.get(model) || {})[widget.id];
    return [chosen, c.initialMapDataSourceID, ...uses.map(u => u && u.dataSourceId)].filter(Boolean);
  };

  function webMapOf(model, widget) {
    const ids = mapSourceOrder(model, widget);
    for (const id of ids) {
      const ds = model.dataSources[id];
      if (ds && ds.type === "WEB_MAP" && ds.itemId) return ds.itemId;
      // A web scene named first is what the widget shows (webSceneOf), and no web map is drawn for it.
      if (ds && ds.type === "WEB_SCENE" && ds.itemId) return null;
    }
    return null;
  }

  /**
   * The web scene a map widget shows (ADR-361 §5.35 step 83): its data source's item when that is a `WEB_SCENE` and no
   * web map comes before it. A map widget may name both, and Portal's widget then switches between them; Studio draws
   * the first it names, `initialMapDataSourceID` first.
   */
  function webSceneOf(model, widget) {
    const ids = mapSourceOrder(model, widget);
    for (const id of ids) {
      const ds = model.dataSources[id];
      if (ds && ds.type === "WEB_MAP" && ds.itemId) return null;
      if (ds && ds.type === "WEB_SCENE" && ds.itemId) return ds.itemId;
    }
    return null;
  }

  /**
   * A 3D Toolbox's tools (ADR-361 §5.35 step 84): those enabled, in its order, each with the settings the SDK's widget
   * takes. The public survey's 35 toolboxes name five tools — daylight, shadowcast, lineofsight, weather and slice — and
   * any other is passed over. `arrangement` is `{ style: icon | list, direction: horizontal | vertical }`.
   */
  const TOOLBOX_TOOLS = ["daylight", "shadowcast", "lineofsight", "weather", "slice"];
  const WEATHER_TYPES = ["sunny", "cloudy", "rainy", "snowy", "foggy"];
  // Each weather's own values, as the toolbox writes them (`<type>Config`, step 94): what the SDK's weather of that type takes.
  const WEATHER_VALUES = { sunny: ["cloudCover"], cloudy: ["cloudCover"], rainy: ["cloudCover", "precipitation"], snowy: ["cloudCover", "precipitation"], foggy: ["fogStrength"] };
  const SEASONS = ["spring", "summer", "fall", "winter"];
  const unit = v => (Number.isFinite(Number(v)) && v !== null && v !== "" ? Math.max(0, Math.min(1, Number(v))) : null);
  function toolboxOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const a = isObject(c.arrangement) ? c.arrangement : {};
    const tools = (Array.isArray(c.tools) ? c.tools : TOOLBOX_TOOLS.map(id => ({ id, enable: true })))
      .filter(t => isObject(t) && TOOLBOX_TOOLS.includes(t.id) && t.enable !== false)
      .map(t => {
        const o = isObject(t.config) ? t.config : {};
        const tool = { id: t.id, open: t.activedOnLoad === true };
        if (t.id === "daylight") Object.assign(tool, { playButtons: o.playButtons !== false, datePicker: o.datePicker !== false, timezone: o.timezone !== false,
          shadows: o.isShowShadows !== false, season: o.dateOrSeason === "season", speed: Number(o.playSpeedMultiplier) > 0 ? Number(o.playSpeedMultiplier) : 1,
          // Step 94: the time slider's steps in minutes (5 in all 131 of the corpus), playing the day as it opens,
          // a season of its own (`syncedWithMap`, all 131, keeps the scene's), and today's date and time to start from.
          steps: Number(o.timeSliderSteps) > 0 ? Number(o.timeSliderSteps) : 5, autoplay: o.dateTimeAutoPlay === true,
          currentSeason: SEASONS.includes(o.currentSeason) ? o.currentSeason : null, now: o.defaultTimeSettingMode === "syncWithCurrentDateAndTime" });
        if (t.id === "weather") {
          tool.weather = WEATHER_TYPES.includes(o.weatherType) ? o.weatherType : "sunny";
          tool.values = {};
          for (const [type, names] of Object.entries(WEATHER_VALUES)) {
            const key = Object.keys(o).find(k => k.toLowerCase() === type + "config");
            const given = isObject(o[key]) ? o[key] : {};
            const v = {};
            for (const n of names) if (unit(given[n]) !== null) v[n] = unit(given[n]);
            if (Object.keys(v).length) tool.values[type] = v;
          }
        }
        if (t.id === "shadowcast") Object.assign(tool, { datePicker: o.datePicker !== false, timezone: o.timezone !== false,
          visualization: ["threshold", "duration", "discrete"].includes(o.visType) ? o.visType : "threshold",
          now: o.defaultTimePeriodSettingMode === "syncWithCurrentDateAndTime" });
        if (t.id === "slice") Object.assign(tool, { tilt: o.tiltEnabled !== false, ground: o.excludeGroundSurface !== true,
          // A slice the author placed (`analyses`): empty in all 129 of the corpus, so its form is the SDK's (INFERRED (zzzzzzz)).
          analyses: Array.isArray(o.analyses) ? o.analyses.filter(isObject) : [] });
        return tool;
      });
    return { tools, icons: a.style === "icon", vertical: a.direction === "vertical" };
  }

  /**
   * A Fly Controller's ways of flying (step 84): `ROTATE` around the view's centre and `PATH` along a line the reader
   * draws, those `isInUse`, in its order; `ROUTE` (none in use in the public survey's 16) is passed over. Speeds are
   * degrees a second for a rotation and a multiplier for a path.
   */
  const FLY_SPEEDS = { slow: 0.5, default: 1, fast: 2 };
  function flyOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const items = Array.isArray(c.itemsList) ? c.itemsList : [{ name: "ROTATE", isInUse: true }, { name: "PATH", isInUse: true }];
    const ways = items.filter(i => isObject(i) && (i.name === "ROTATE" || i.name === "PATH") && i.isInUse !== false).map(i => ({
      name: i.name, speed: FLY_SPEEDS[i.defaultSpeed] || 1,
      ...(i.name === "ROTATE" ? { clockwise: i.direction === "CW", pause: Math.max(0, Number(i.rotationPauseTime) || 0) } : { backward: i.direction === "BACKWARD", curved: i.style === "CURVED" }),
    }));
    return { ways, vertical: c.layout === "VERTICAL" };
  }

  /** The map widgets of an experience a widget follows (`useMapWidgetIds`), the first drawn one first. */
  const mapsOf = widget => (Array.isArray(widget.useMapWidgetIds) ? widget.useMapWidgetIds.filter(id => typeof id === "string") : []);

  /**
   * An experience's data widgets written as a dashboard the dashboard runtime draws (ADR-361 §5.4): each widget keeps its
   * id, so the experience asks for it by the id it already has. Answers `{ raw, drawn: Set, panels: Map }`: the dashboard
   * JSON, which ids it holds, and the widgets drawn as a map's panel (legend, layer list, bookmarks, search).
   */
  // ------------------------------------------------------------------------------------------- messages and actions

  /** What a selection in a widget may do, by the action names the format writes (format §6) and the runtime's names. */
  const SELECTION_ACTIONS = { zoomToFeature: "zoom", panTo: "pan", flash: "flash", filter: "filter" };
  const SELECTION_SOURCES = new Set(["common/table", "common/list", "common/chart"]);

  /** The operational layer id a data source use names in a web map (`<root>-<layer>`), or null. */
  /**
   * The outputs of the widgets that make them (ADR-361 §5.35 step 51, format §6.2): a Query's results
   * (`outputDataSourceId`, 2,661 in the corpus) and a Near Me layer's (5,953), by output id, each with its producer and
   * the layer it searched. Others are read only as the layer they came from: a chart's statistics (5,594), Search's
   * results (4,529), a route, a profile or a track, none of them a set of a layer's records Studio has.
   */
  const OUTPUTS = new WeakMap();
  function outputSources(model) {
    if (!isObject(model) || !isObject(model.widgets)) return new Map();
    if (OUTPUTS.has(model)) return OUTPUTS.get(model);
    const out = new Map();
    OUTPUTS.set(model, out);
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w)) continue;
      const kind = kindOf(w.uri);
      if (kind === "arcgis/query") for (const q of queryItems(w)) { if (q.output && q.use) out.set(q.output, { widgetId: id, kind, use: q.use, name: q.name }); }
      else if (kind === "arcgis/near-me") for (const l of nearMeOptions({ ...w, id }).layers) { if (l.output && l.use) out.set(l.output, { widgetId: id, kind, use: l.use, name: l.label }); }
    }
    return out;
  }

  /**
   * The record sets a widget makes in the page and offers as data (format §6.2, ADR-361 §5.35): a chart's statistics
   * (5,606 outputs in the corpus, read by 10), a Search's result (4,624, read by 11), a route's stops, steps and summary
   * (1,044, read by none), an elevation profile's statistics (462, read by 8 Text widgets) and a track (278, read by
   * none). By output id, each `{ widgetId, kind, part, name, fields, idField, geometryType }`: `part` is what of the
   * producer it holds — a route's `stop`, `route`, `direction_point` or `direction_line`, a track's `track`,
   * `trackline` or `trackline_point`, a Search source's config id, `statistics` for a chart or a profile — and `fields`
   * its schema, as the experience wrote it, `[{ name, alias, type }]` with an Esri field type. The part is read from the
   * schema rather than the id, since the ids are not one pattern: `widget_7_output_stop` beside `dataSource_16`.
   */
  const PAGE_OUTPUT_KINDS = new Set(["common/chart", "common/search", "arcgis/elevation-profile", "arcgis/directions", "arcgis/my-location"]);
  const PAGE_OUTPUTS = new WeakMap();
  function pageOutputs(model) {
    if (!isObject(model) || !isObject(model.widgets)) return new Map();
    if (PAGE_OUTPUTS.has(model)) return PAGE_OUTPUTS.get(model);
    const out = new Map();
    PAGE_OUTPUTS.set(model, out);
    const all = isObject(model.dataSources) ? model.dataSources : {};
    const types = { NUMBER: "esriFieldTypeDouble", STRING: "esriFieldTypeString", DATE: "esriFieldTypeDate", BOOLEAN: "esriFieldTypeSmallInteger" };
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || !PAGE_OUTPUT_KINDS.has(kindOf(w.uri))) continue;
      for (const o of Array.isArray(w.outputDataSources) ? w.outputDataSources : []) {
        const ds = typeof o === "string" ? all[o] : null;
        if (!isObject(ds)) continue;
        const schema = isObject(ds.schema) ? ds.schema : {};
        const fields = Object.values(isObject(schema.fields) ? schema.fields : {}).filter(f => isObject(f) && typeof (f.name || f.jimuName) === "string")
          .map(f => ({ name: f.name || f.jimuName, alias: typeof f.alias === "string" ? f.alias : f.name || f.jimuName,
            type: (f.name || f.jimuName) === schema.idField ? "esriFieldTypeOID" : typeof f.esriType === "string" && f.esriType !== "esriFieldTypeOID" ? f.esriType : types[f.type] || "esriFieldTypeString" }));
        const has = n => fields.some(f => f.name.toLowerCase() === n.toLowerCase());
        const line = /Polyline/i.test(String(ds.geometryType || ""));
        const kind = kindOf(w.uri);
        // A Search names its outputs in each source's settings, wherever they are kept: `datasourceConfig`, or per map
        // under `dataSourceConfigWithMapCentric` (1,735 of the corpus' outputs are found only there).
        const configOf = (x, depth) => {
          if (depth > 6 || x === null || typeof x !== "object") return null;
          if (!Array.isArray(x) && x.outputDataSourceId === o && x.configId) return x;
          for (const v of Object.values(x)) { const got = configOf(v, depth + 1); if (got) return got; }
          return null;
        };
        const searchConfig = kind === "common/search" ? configOf(w.config, 0) : null;
        const part = kind === "common/chart" || kind === "arcgis/elevation-profile" ? "statistics"
          : kind === "arcgis/directions" ? (line ? (has(/TotalMeters/.source) ? "route" : "direction_line") : (has(/DisplayText/.source) ? "direction_point" : "stop"))
          : kind === "arcgis/my-location" ? (line ? "trackline" : has(/LineID/.source) ? "trackline_point" : "track")
          : searchConfig ? String(searchConfig.configId || "") : (/_(config_[^_]+)$/.exec(o) || [])[1] || "";
        out.set(o, { widgetId: id, kind: kindOf(w.uri), part, name: typeof ds.label === "string" ? ds.label : "", fields,
          idField: typeof schema.idField === "string" ? schema.idField : "OBJECTID", geometryType: typeof ds.geometryType === "string" ? ds.geometryType : null });
      }
    }
    return out;
  }

  /**
   * Attributes written under the names a page output's schema gives them, matched without regard to case, so a profile
   * whose schema says `AVGElevation` and one that says `avgElevation` both read `avgElevation`; the id field numbered.
   */
  function pageAttributes(output, attributes, n) {
    const out = {};
    const by = new Map((output && output.fields || []).map(f => [f.name.toLowerCase(), f.name]));
    for (const [k, v] of Object.entries(attributes || {})) out[by.get(k.toLowerCase()) || k] = v;
    if (output && output.idField) out[output.idField] = n;
    return out;
  }

  /** The widgets that read an output (step 51): what its records are, as their own. */
  function outputReaders(model, outputId) {
    const out = [];
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || !SELECTION_SOURCES.has(kindOf(w.uri))) continue;
      const u = useOf(w);
      if (u && String(u.mainDataSourceId || u.dataSourceId) === String(outputId)) out.push(id);
    }
    return out;
  }

  /** The output a data source use reads, if it reads one (step 51). */
  function outputOf(model, use) {
    const id = String((use && (use.mainDataSourceId || use.dataSourceId)) || "");
    return id && outputSources(model).has(id) ? id : "";
  }

  /** One key for a layer however it is reached: a web map's layer, an item's, or an output of either. */
  function sourceKey(src) { return src ? `${src.type}:${src.itemId}:${src.layerId}` : ""; }

  /**
   * The tables, lists and Feature Infos reading a layer, however they reach it (step 51): what a Select widget with no
   * map shares its selection with.
   */
  function useReaders(model, use) {
    const key = sourceKey(layerSource(model, use));
    const out = [];
    if (!key) return out;
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w)) continue;
      const kind = kindOf(w.uri);
      if (kind !== "common/table" && kind !== "common/list" && kind !== "arcgis/feature-info") continue;
      if (sourceKey(layerSource(model, useOf(w))) === key) out.push(id);
    }
    return out;
  }

  /**
   * A Select widget with no map (`useMap: false`, 35 of 962 in the corpus; format §5.4): its layers are the data sources
   * its `dataAttributeInfo` names, each a source key, with the use it names. Null where it follows a map.
   */
  function selectData(model, widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    if (c.useMap !== false) return null;
    const d = isObject(c.dataAttributeInfo) ? c.dataAttributeInfo : {};
    const items = [];
    for (const item of Array.isArray(d.dataSourceItems) ? d.dataSourceItems : []) {
      if (!isObject(item) || !isObject(item.useDataSource)) continue;
      const key = sourceKey(layerSource(model, item.useDataSource));
      if (key && !items.some(x => x.key === key)) items.push({ key, use: item.useDataSource });
    }
    return { items, generated: d.allowGenerated === true };
  }

  /** The key a Select widget knows a layer by: the map's layer id, or with no map the layer's source key. */
  function selectKey(model, widget, use) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    return c.useMap === false ? sourceKey(layerSource(model, use)) || null : opLayerOf(model, use);
  }

  function opLayerOf(model, use) {
    const s = layerSource(model, use);
    return s && s.type === "layerDataSource" ? String(s.layerId) : null;
  }

  /** The layer a data widget reads, as a data source use: a table's first layer, another's first use. */
  function useOf(widget) {
    if (!isObject(widget)) return null;
    const c = isObject(widget.config) ? widget.config : {};
    if (kindOf(widget.uri) === "common/table") return ((Array.isArray(c.layersConfig) ? c.layersConfig : []).find(isObject) || {}).useDataSource || null;
    return (Array.isArray(widget.useDataSources) ? widget.useDataSources : []).find(isObject) || null;
  }

  /**
   * What each widget's selection does, from the experience's `messageConfigs` (format §6): for a source widget's id, a
   * list of `{ action: "zoom"|"pan"|"flash"|"filter", target, layer }`. `layer` is, for a filter on a map, the
   * operational layer it filters — the action's own data source, else the layer the source widget reads. Messages and
   * actions not read here are left in the configuration as they are.
   */
  function selectionActions(model) {
    const out = new Map();
    const configs = isObject(model.messageConfigs) ? model.messageConfigs : {};
    for (const m of Object.values(configs)) {
      if (!isObject(m) || m.messageType !== "DATA_RECORDS_SELECTION_CHANGE") continue;
      const source = model.widgets[m.widgetId];
      if (!source || !SELECTION_SOURCES.has(kindOf(source.uri))) continue;
      for (const a of Array.isArray(m.actions) ? m.actions : []) {
        const action = isObject(a) && SELECTION_ACTIONS[a.actionName];
        const target = action && model.widgets[a.widgetId];
        if (!target || conditionOf(a.config)) continue; // one with a condition of its own is messageDataActions'
        const toMap = kindOf(target.uri) === "arcgis/arcgis-map";
        if (!toMap && action !== "filter") continue;
        const own = isObject(a.config) ? a.config.actionUseDataSource : null;
        const layer = toMap && action === "filter" ? (opLayerOf(model, own) || opLayerOf(model, useOf(source))) : null;
        if (toMap && action === "filter" && !layer) continue;
        if (!out.has(m.widgetId)) out.set(m.widgetId, []);
        out.get(m.widgetId).push({ action, target: a.widgetId, layer });
      }
    }
    return out;
  }

  /**
   * What a click on a map's feature does besides selecting it (ADR-361 §5.35 step 6): the map's own
   * `DATA_RECORDS_SELECTION_CHANGE` message (format §6; 1,128 in the public survey), its actions on maps — zoom, pan,
   * flash, and a filter on one of a map's layers — as `selectionActions` reads a table's. Actions on data sources
   * rather than widgets (*select data record*, *filter data record*) are `messageDataActions`'; opening a sidebar or
   * a widget is `messageWidgetActions`'.
   */
  function mapClickActions(model, mapId) {
    const out = [];
    for (const m of Object.values(isObject(model.messageConfigs) ? model.messageConfigs : {})) {
      if (!isObject(m) || m.messageType !== "DATA_RECORDS_SELECTION_CHANGE" || m.widgetId !== mapId) continue;
      for (const a of Array.isArray(m.actions) ? m.actions : []) {
        const action = isObject(a) && SELECTION_ACTIONS[a.actionName];
        const target = action && model.widgets[a.widgetId];
        if (!target || kindOf(target.uri) !== "arcgis/arcgis-map" || conditionOf(a.config)) continue;
        const layer = action === "filter" ? opLayerOf(model, isObject(a.config) ? a.config.actionUseDataSource : null) : null;
        if (action === "filter" && !layer) continue;
        out.push({ action, target: a.widgetId, layer });
      }
    }
    return out;
  }

  /**
   * A map's `EXTENT_CHANGE` message (format §6; 2,722 in the public survey) as the dashboard runtime's `extentChanged`
   * events (dashboards-item-format.md §5.5): `zoomToFeature` and `panTo` on another map keep it on this map's place
   * (`setExtent`; 27,049 of the actions), and a *filter data record* entry whose `enableQueryWithCurrentExtent` is on
   * filters every widget reading its data source to this map's visible area (`filter`; its `config` is one entry or a
   * list of them, one a data source). An entry that filters by an expression of its own instead is not read yet.
   */
  function mapExtentEvents(model, mapId) {
    const follow = [];
    const filters = new Map();
    for (const m of Object.values(isObject(model.messageConfigs) ? model.messageConfigs : {})) {
      if (!isObject(m) || m.messageType !== "EXTENT_CHANGE" || m.widgetId !== mapId) continue;
      for (const a of Array.isArray(m.actions) ? m.actions : []) {
        if (!isObject(a)) continue;
        if (a.actionName === "zoomToFeature" || a.actionName === "panTo") {
          const target = model.widgets[a.widgetId];
          if (target && a.widgetId !== mapId && kindOf(target.uri) === "arcgis/arcgis-map" && !follow.includes(a.widgetId)) follow.push(a.widgetId);
        } else if (/^filter data record action$/.test(a.actionName)) { // a regular expression: tools/i18n.py reads no name of code
          for (const c of Array.isArray(a.config) ? a.config : [a.config]) {
            if (!isObject(c) || !c.actionUseDataSource || c.enableQueryWithCurrentExtent === false) continue;
            for (const t of layerTargets(model, c.actionUseDataSource)) if (!t.targetId.startsWith(`${mapId}#`)) filters.set(t.targetId, t);
          }
        }
      }
    }
    const actions = [];
    if (follow.length) actions.push({ type: "setExtent", targets: follow.map(id => ({ targetId: id })) });
    if (filters.size) actions.push({ type: "filter", targets: [...filters.values()] });
    return actions.length ? [{ type: "extentChanged", actions }] : [];
  }

  /** An action's own condition (`sqlExprObj.sql`, *More conditions* in the builder), or "" where it has none. */
  function conditionOf(config) {
    for (const c of Array.isArray(config) ? config : [config]) {
      const e = isObject(c) && isObject(c.sqlExprObj) ? c.sqlExprObj : null;
      if (e && typeof e.sql === "string" && e.sql.trim()) return e.sql.trim();
    }
    return "";
  }

  // The data-source actions' names, as the format writes them. Patterns' sources, so the catalogue does not take them
  // for words to translate.
  const DATA_MESSAGE_ACTIONS = Object.freeze({ [/select data record action/.source]: "select", [/filter data record action/.source]: "filter" });

  /**
   * What a widget's selection, or a change to its filter, does to other data (format §6, ADR-361 §5.35): the
   * *select data record* and *filter data record* actions — 7,209 and 2,744 of the public survey's selection actions,
   * 194 and 1,000 of its filter-change ones — and a map's zoom, pan, flash or filter with a condition of its own
   * (`sqlExprObj`, 49). Each as `{ id, trigger, on, action, map, from, to, link, fromField, toField, sql }`:
   * `on` is `select` (`DATA_RECORDS_SELECTION_CHANGE`) or `filter` (`DATA_SOURCE_FILTER_CHANGE`); `action` is `select`,
   * `filter`, `zoom`, `pan` or `flash`; `link` how the trigger's records name the target's — `same` (the same layer:
   * the same records), `fields` (a field of each, `SET_CUSTOM_FIELDS`), or `relationship` (the layers' relationship
   * class, `USE_LAYERS_RELATIONSHIP`). An action whose target data is not named, or whose link cannot be made, is
   * left in the configuration as it came. `id` is the filter's own source, `xbm:<message>:<action>:<entry>`.
   */
  function messageDataActions(model) {
    const out = [];
    const configs = isObject(model.messageConfigs) ? model.messageConfigs : {};
    for (const [mid, m] of Object.entries(configs)) {
      if (!isObject(m) || !model.widgets[m.widgetId]) continue;
      const on = m.messageType === "DATA_RECORDS_SELECTION_CHANGE" ? "select" : m.messageType === "DATA_SOURCE_FILTER_CHANGE" ? "filter" : null;
      if (!on) continue;
      const trigger = model.widgets[m.widgetId];
      (Array.isArray(m.actions) ? m.actions : []).forEach((a, i) => {
        if (!isObject(a)) return;
        const data = DATA_MESSAGE_ACTIONS[a.actionName];
        const mapAct = !data && on === "select" ? SELECTION_ACTIONS[a.actionName] : null;
        if (!data && !(mapAct && conditionOf(a.config))) return;
        const target = mapAct ? model.widgets[a.widgetId] : null;
        if (mapAct && (!target || kindOf(target.uri) !== "arcgis/arcgis-map")) return;
        (Array.isArray(a.config) ? a.config : [a.config]).forEach((c, j) => {
          if (!isObject(c)) return;
          const sql = conditionOf(c);
          const from = isObject(c.messageUseDataSource) ? c.messageUseDataSource
            : (Array.isArray(c.useDataSources) ? c.useDataSources.find(isObject) : null) || (isObject(c.useDataSource) ? c.useDataSource : null) || useOf(trigger);
          const to = isObject(c.actionUseDataSource) ? c.actionUseDataSource : mapAct ? from : null;
          const ts = to ? layerSource(model, to) : null;
          if (!ts) return;
          const fs = from ? layerSource(model, from) : null;
          const ds = u => u && (u.mainDataSourceId || u.dataSourceId);
          const sameLayer = (fs && fs.type === ts.type && String(fs.itemId) === String(ts.itemId) && String(fs.layerId) === String(ts.layerId)) || (from && ds(from) === ds(to));
          const fromField = from && Array.isArray(from.fields) && typeof from.fields[0] === "string" ? from.fields[0] : "";
          const toField = Array.isArray(to.fields) && typeof to.fields[0] === "string" ? to.fields[0] : "";
          const link = c.connectionType === "USE_LAYERS_RELATIONSHIP" ? (fs ? "relationship" : null)
            : fromField && toField && !(sameLayer && fromField === toField) ? (fs ? "fields" : null) : sameLayer ? "same" : null;
          if (!link) return;
          out.push({ id: `xbm:${mid}:${i}:${j}`, trigger: m.widgetId, on, action: data || mapAct, map: mapAct ? a.widgetId : null,
            from: from || null, to, link, fromField, toField, sql });
        });
      });
    }
    return out;
  }

  // The widget actions' names, as the format writes them (patterns' sources: names of code, not words).
  const WIDGET_MESSAGE_ACTIONS = Object.freeze({ openSidebar: "sidebar-open", toggleSidebar: "sidebar-toggle", openWidget: "widget-open",
    toggleWidget: "widget-toggle", [/clear data selection action/.source]: "clear-selection", [/clear data filter action/.source]: "clear-filter",
    [/change view action/.source]: "view", locate: "locate" });

  /**
   * What a widget's messages do to other widgets (format §6, ADR-361 §5.35): a button's click (`BUTTON_CLICK`, 3,242
   * in the public survey), a navigator's view (`VIEW_CHANGE`, 645), a selection (`DATA_RECORDS_SELECTION_CHANGE`) and
   * the reader's location (`LOCATION_CHANGE`, 116) open or toggle a sidebar's panel, open or toggle a widget in its
   * controller, clear every selection or every filter, show a section's view, or search a Near Me around what was
   * selected. Each as `{ trigger, on, action, target, widgets, controller, section, view, reset, home }`, `on` one of
   * `click`, `view`, `select` and `location`. An action whose target is not in the experience is left as it came.
   */
  function messageWidgetActions(model) {
    const out = [];
    const ons = { BUTTON_CLICK: "click", VIEW_CHANGE: "view", DATA_RECORDS_SELECTION_CHANGE: "select", LOCATION_CHANGE: "location" };
    for (const m of Object.values(isObject(model.messageConfigs) ? model.messageConfigs : {})) {
      const on = isObject(m) ? ons[m.messageType] : null;
      if (!on || !model.widgets[m.widgetId]) continue;
      for (const a of Array.isArray(m.actions) ? m.actions : []) {
        const action = isObject(a) ? WIDGET_MESSAGE_ACTIONS[a.actionName] : null;
        if (!action) continue;
        const c = isObject(a.config) ? a.config : {};
        const target = typeof a.widgetId === "string" && model.widgets[a.widgetId] ? a.widgetId : null;
        const kind = target ? kindOf(model.widgets[target].uri) : "";
        const e = { trigger: m.widgetId, on, action, target };
        if (/^sidebar-/.test(action) && kind !== "layout/sidebar") continue;
        if (action === "locate" && kind !== "arcgis/near-me") continue;
        if (/^widget-/.test(action)) {
          e.widgets = (Array.isArray(c.widgetIds) ? c.widgetIds : target ? [target] : []).filter(id => typeof id === "string" && model.widgets[id]);
          e.controller = typeof c.controllerId === "string" && model.widgets[c.controllerId] ? c.controllerId : null;
          if (!e.widgets.length) continue;
        }
        if (action === "view") {
          const views = typeof c.sectionId === "string" && isObject(model.sections) && isObject(model.sections[c.sectionId]) ? sectionViews(model, c.sectionId) : [];
          if (!views.includes(c.viewId)) continue;
          Object.assign(e, { section: c.sectionId, view: c.viewId, reset: c.resetToDefaultView === true, home: views.includes(c.defaultView) ? c.defaultView : views[0] });
        }
        out.push(e);
      }
    }
    return out;
  }

  /**
   * A map's selection highlight (`selectionHighlightColor`) as `{ colour, fill }`, or null for none or a transparent
   * one — 326 of the public survey's 1,227 are `rgba(0,255,255,0)`, which would outline nothing (INFERRED (ooo)).
   */
  function highlightOf(value) {
    const v = typeof value === "string" ? value.trim() : "";
    let r, g, b, alpha = 1;
    const hex = /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.exec(v);
    const fn = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+)\s*)?\)$/i.exec(v);
    if (hex) {
      const x = hex[1].length === 3 ? hex[1].split("").map(c => c + c).join("") : hex[1];
      [r, g, b] = [0, 2, 4].map(i => parseInt(x.slice(i, i + 2), 16));
    } else if (fn) {
      [r, g, b] = [fn[1], fn[2], fn[3]].map(Number);
      if (fn[4] !== undefined) alpha = Number(fn[4]);
    } else return null;
    if (![r, g, b].every(n => n >= 0 && n <= 255) || !(alpha > 0)) return null;
    return { colour: `rgb(${r},${g},${b})`, fill: `rgba(${r},${g},${b},0.15)` };
  }

  /** The dashboard runtime's events for one source widget's actions (dashboards-item-format.md §5.5). */
  function dashboardEvents(actions) {
    const by = new Map();
    for (const a of actions || []) {
      const targetId = a.layer ? `${a.target}#${a.layer}` : a.action === "filter" ? `${a.target}#main` : a.target;
      if (!by.has(a.action)) by.set(a.action, []);
      by.get(a.action).push({ targetId, by: "whereClause" });
    }
    return by.size ? [{ type: "selectionChanged", actions: [...by].map(([type, targets]) => ({ type, targets })) }] : [];
  }

  /**
   * The builder's choice for one source widget written as the format writes it (format §6): one
   * `DATA_RECORDS_SELECTION_CHANGE` message of that widget, whose actions are `choices` — `{ action, target }` with
   * the runtime's action names. The message's other actions, those of names the builder does not offer, are kept;
   * a message left with no action is removed.
   */
  function setSelectionActions(raw, sourceId, choices, version = "1.17.0", now = Date.now()) {
    raw.messageConfigs = isObject(raw.messageConfigs) ? raw.messageConfigs : {};
    const names = Object.fromEntries(Object.entries(SELECTION_ACTIONS).map(([k, v]) => [v, k]));
    let m = Object.values(raw.messageConfigs).find(x => isObject(x) && x.widgetId === sourceId && x.messageType === "DATA_RECORDS_SELECTION_CHANGE");
    const kept = m && Array.isArray(m.actions) ? m.actions.filter(a => isObject(a) && !SELECTION_ACTIONS[a.actionName]) : [];
    const source = raw.widgets && raw.widgets[sourceId];
    const sourceUse = useOf(source);
    const written = (choices || []).filter(c => names[c.action] && raw.widgets && raw.widgets[c.target]).map((c, i) => {
      const name = names[c.action];
      const target = raw.widgets[c.target];
      const config = name === "filter"
        ? { messageUseDataSource: sourceUse || null, actionUseDataSource: kindOf(target.uri) === "arcgis/arcgis-map" ? sourceUse || null : useOf(target), sqlExprObj: null, enabledDataRelationShip: true }
        : name === "zoomToFeature" ? { useDataSource: null, useDataSources: [], goToInitialMapExtentWhenSelectionCleared: false, useAnyTriggerData: true }
        : { useDataSource: null, useDataSources: [], useAnyTriggerData: true };
      const action = { actionId: `${c.target}-${name}-${now + i}`, widgetId: c.target, messageWidgetId: sourceId, actionName: name, description: null, config, version };
      if (name === "filter" && sourceUse) action.useDataSources = [sourceUse];
      return action;
    });
    const actions = [...kept, ...written];
    if (!actions.length) {
      if (m) delete raw.messageConfigs[m.id];
      return raw;
    }
    if (!m) {
      const id = nextId(raw.messageConfigs, "messageConfig");
      m = raw.messageConfigs[id] = { id, widgetId: sourceId, messageType: "DATA_RECORDS_SELECTION_CHANGE", actions: [] };
    }
    m.actions = actions;
    return raw;
  }

  /** A widget's selection actions as the builder shows them: `{ action, target }`, from the model's reading. */
  function choicesOf(model, sourceId) {
    return (selectionActions(model).get(sourceId) || []).map(a => ({ action: a.action, target: a.target }));
  }

  // ------------------------------------------------------------------------------------------- the Filter widget

  /**
   * A Filter widget's filters (format §5.3): `{ index, name, use, sql, auto, part }`. A filter's layer is its
   * `useDataSource` (or the first of `useDataSources`), its condition the SQL of its `sqlExprObj`; `auto` is whether it
   * is on when the experience opens; `part` the first clause, when it is one Studio's builder can show. The item's shape
   * is INFERRED (ADR-361 (n)): no item or template read had a filter in it.
   */
  function filterItems(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    return (Array.isArray(c.filterItems) ? c.filterItems : []).map((f, index) => {
      if (!isObject(f)) return null;
      const uses = [isObject(f.useDataSource) ? f.useDataSource : null, ...(Array.isArray(f.useDataSources) ? f.useDataSources : [])]
        .filter((u, i, all) => isObject(u) && (u.mainDataSourceId || u.dataSourceId)
          && all.findIndex(o => isObject(o) && (o.mainDataSourceId || o.dataSourceId) === (u.mainDataSourceId || u.dataSourceId)) === i);
      const expr = isObject(f.sqlExprObj) ? f.sqlExprObj : {};
      const parts = Array.isArray(expr.parts) ? expr.parts : [];
      const part = parts.length === 1 && isObject(parts[0]) && CLAUSES[parts[0].operator] ? parts[0] : null;
      // A group (2,740 of the survey's 21,723 filters, format §5.3) is one clause on several layers: the clause is on its
      // first layer's entry, and each other entry names the field it is asked of there.
      const groups = Array.isArray(f.sqlExprObjForGroup) ? f.sqlExprObjForGroup.filter(isObject) : [];
      const clause = (groups.find(g => isObject(g.clause)) || {}).clause || null;
      const group = f.type === "GROUP" || groups.length > 0
        ? { clause, fields: Object.fromEntries(groups.filter(g => g.dataSourceId).map(g => [String(g.dataSourceId),
          String((Array.isArray(g.fieldList) ? g.fieldList[0] : "") || (isObject(g.clause) ? g.clause.jimuFieldName : "") || (clause && clause.jimuFieldName) || "")])) }
        : null;
      const asks = askingClauses(group ? (clause ? [clause] : []) : parts);
      // Its clauses where every one is a field, a condition and a value the author gave — what the builder edits, one
      // row each, joined by `logicalOperator`; null where one asks the reader, or is a group or a set of its own.
      const fixed = p => isObject(p) && (p.type === undefined || p.type === "SINGLE") && CLAUSES[p.operator] && typeof p.jimuFieldName === "string"
        && p.displayType !== "USE_ASK_FOR_VALUE" && isObject(p.valueOptions) && Array.isArray(p.valueOptions.value) && isObject(p.valueOptions.value[0]);
      const clauses = !group && parts.length && parts.every(fixed)
        ? parts.map(p => ({ field: p.jimuFieldName, operator: p.operator, value: p.valueOptions.value[0].value })) : null;
      const join = expr.logicalOperator === "OR" ? "OR" : "AND";
      // Its icon (6,657 of the survey's 10,327 filters carry one): an SVG, drawn in the author's colour or the text's.
      const ic = isObject(f.icon) && typeof f.icon.svg === "string" && /^\s*<svg[\s/>]/i.test(f.icon.svg) ? f.icon : null;
      const props = ic && isObject(ic.properties) ? ic.properties : {};
      const icon = ic ? { svg: ic.svg, color: /^(#[0-9a-f]{3,8}|rgba?\([\d\s.,%]+\))$/i.test(String(props.color || "")) ? String(props.color) : "",
        size: Math.max(8, Math.min(48, Number(props.size) || 16)) } : null;
      return { index, name: typeof f.name === "string" ? f.name : "", use: uses[0] || null, uses,
        sql: typeof expr.sql === "string" ? expr.sql.trim() : "", expr: group ? null : expr, group, asks,
        auto: f.autoApplyWhenWidgetOpen === true, part, clauses, join, icon,
        // Its questions folded away under its name until the reader opens them (`collapseFilterExprs`, 739 that ask).
        collapse: f.collapseFilterExprs === true };
    }).filter(Boolean);
  }

  /**
   * The clauses of an expression that ask the reader (`displayType: USE_ASK_FOR_VALUE`), each with its key — `a0`,
   * `a1`, … in the order they are written, sets included — its field, operator, editor, label and hint, and the values
   * the author listed for it. A Query and a Filter ask in the same shape (format §5.3, §5.14).
   */
  function askingClauses(parts) {
    const str = v => (typeof v === "string" ? v : "");
    const asks = [];
    const walk = list => {
      for (const p of Array.isArray(list) ? list : []) {
        if (!isObject(p)) continue;
        if (p.type === "SET") { walk(p.parts); continue; }
        if (p.displayType !== "USE_ASK_FOR_VALUE" || !p.jimuFieldName) continue;
        const vo = isObject(p.valueOptions) ? p.valueOptions : {};
        const ao = isObject(p.askForValueOptions) ? p.askForValueOptions : {};
        const source = str(vo.sourceType) || "USER_INPUT";
        const predefined = /PREDEFINED$/.test(source);
        asks.push({ key: `a${asks.length}`, field: String(p.jimuFieldName), operator: str(p.operator), editor: str(vo.inputEditor) || "TEXT_BOX", source,
          label: str(ao.label), hint: str(ao.hint), caseSensitive: p.caseSensitive === true,
          // `cascade` (ALL 498, PREVIOUS 413 of the survey's asking filter clauses): its list of the layer's values is
          // narrowed by the other clauses' answers, or by those before it.
          cascade: /^(ALL|PREVIOUS)$/.test(str(ao.cascade)) ? str(ao.cascade) : "",
          // What the author put in the clause is the answer it opens with (a day relative to today, a number of days).
          stored: predefined ? null : storedAnswer(p),
          values: predefined && Array.isArray(vo.value) ? vo.value.filter(isObject).map(v => ({ value: v.value, label: v.label === undefined ? String(v.value) : String(v.label) })) : [] });
      }
    };
    walk(parts);
    return asks;
  }

  /** A clause's stored values (`valueOptions.value`) as the answer `queryClause` takes. */
  function storedAnswer(part) {
    const v = isObject(part.valueOptions) && Array.isArray(part.valueOptions.value) ? part.valueOptions.value.filter(isObject) : [];
    const op = String(part.operator || "");
    if (/_IS_(NOT_)?BETWEEN$/.test(op)) return { from: v[0] ? v[0].value : null, to: v[1] ? v[1].value : null };
    if (/_IN_THE_(LAST|NEXT)$/.test(op)) return v[0] ? { amount: v[0].value, unit: v[0].label } : null;
    if (!v.length) return null;
    return v.map(x => x.value);
  }

  /** Whether an expression's stored SQL can stand: it asks nothing and names no day relative to the reader's today. */
  function storedSqlStands(parts) {
    const relative = p => /_IN_THE_(LAST|NEXT)$|_OPERATOR_IS_IN$/.test(String(p.operator || ""))
      || (isObject(p.valueOptions) && Array.isArray(p.valueOptions.value) && p.valueOptions.value.some(v => isObject(v) && /^(TODAY|YESTERDAY|TOMORROW|THIS_\w+)$/.test(String(v.value))));
    const walk = list => (Array.isArray(list) ? list : []).every(p => !isObject(p) || (p.type === "SET" ? walk(p.parts) : p.displayType !== "USE_ASK_FOR_VALUE" && !relative(p)));
    return walk(parts);
  }

  /**
   * An expression's SQL from its parts: a stored clause with its stored values, an asking one with the reader's answer
   * (by key, as `askingClauses` numbers them; a blank answer leaves the clause out), sets joined as each says. `field`
   * puts another field in a clause's place, for a group's other layers. Throws when a clause names an operator Studio
   * does not read, so the caller can fall back to the stored SQL.
   */
  function exprSql(parts, join, answers = {}, now = new Date(), field = "") {
    let n = 0;
    const walk = (list, how) => {
      const out = [];
      for (const p of Array.isArray(list) ? list : []) {
        if (!isObject(p)) continue;
        if (p.type === "SET") {
          const inner = walk(p.parts, String(p.logicalOperator).toUpperCase() === "OR" ? "OR" : "AND");
          if (inner) out.push(inner);
          continue;
        }
        const ask = p.displayType === "USE_ASK_FOR_VALUE" && p.jimuFieldName;
        const sql = queryClause({ field: field || p.jimuFieldName, operator: String(p.operator || ""), caseSensitive: p.caseSensitive === true },
          ask ? answers[`a${n++}`] : storedAnswer(p), now);
        if (sql) out.push(sql);
      }
      return out.length === 1 ? out[0] : out.map(x => `(${x})`).join(` ${how} `);
    };
    return walk(parts, String(join).toUpperCase() === "OR" ? "OR" : "AND");
  }

  /**
   * One filter's SQL on one of its layers, with the reader's answers: the stored SQL where it stands, else the SQL of
   * its parts as of `now`. A filter that asks and is not answered filters nothing; a stored clause Studio cannot read
   * keeps the stored SQL, and its asking clauses are added to it. "" when there is nothing to filter by.
   */
  function filterItemSql(item, ds, answers = {}, now = new Date()) {
    if (item.group) {
      if (!item.group.clause) return "";
      const field = item.group.fields[String(ds)] || item.group.clause.jimuFieldName;
      try { return exprSql([item.group.clause], "AND", answers, now, field); } catch { return ""; }
    }
    const parts = Array.isArray(item.expr && item.expr.parts) ? item.expr.parts : [];
    const join = item.expr && item.expr.logicalOperator;
    if (item.sql && storedSqlStands(parts)) return item.sql;
    try { return exprSql(parts, join, answers, now); }
    catch {
      const asked = item.asks.map(a => { try { return queryClause(a, answers[a.key], now); } catch { return ""; } }).filter(Boolean);
      const all = [item.sql, ...asked].filter(Boolean);
      return all.length <= 1 ? all[0] || "" : all.map(x => `(${x})`).join(` ${String(join).toUpperCase() === "OR" ? "OR" : "AND"} `);
    }
  }

  /** How filters on the same layer join: the widget's `logicalOperator`, AND unless it says OR. */
  const filterJoin = widget => (isObject(widget && widget.config) && String(widget.config.logicalOperator).toUpperCase() === "OR" ? "OR" : "AND");

  /**
   * The clauses Studio's builder writes, by the format's operator names (ArcGIS's public `ClauseOperator` names, INFERRED
   * (n)): the SQL each makes of a field and one value.
   */
  const CLAUSES = {
    STRING_OPERATOR_IS: "=", STRING_OPERATOR_IS_NOT: "<>", STRING_OPERATOR_CONTAINS: "LIKE",
    NUMBER_OPERATOR_IS: "=", NUMBER_OPERATOR_IS_NOT: "<>", NUMBER_OPERATOR_IS_AT_LEAST: ">=", NUMBER_OPERATOR_IS_AT_MOST: "<=",
  };

  /**
   * One clause as SQL: a field, an operator of `CLAUSES` and a value. A number field takes a number; text is quoted with
   * its quotes doubled, and *contains* matches anywhere in it. Throws on a field name or a number that is not one.
   */
  function clauseSql(fieldName, operator, value) {
    const f = String(fieldName || "");
    if (!/^[\p{L}_][\p{L}\p{N}_.]*$/u.test(f)) throw new Error(`"${f}" is not a field name.`);
    const op = CLAUSES[operator];
    if (!op) throw new Error(`"${operator}" is not a condition Studio writes.`);
    const v = String(value ?? "");
    if (operator.startsWith("NUMBER_")) {
      if (v.trim() === "" || !Number.isFinite(Number(v))) throw new Error(`"${v}" is not a number.`);
      return `${f} ${op} ${Number(v)}`;
    }
    const q = s => "'" + s.replace(/'/g, "''") + "'";
    return op === "LIKE" ? `${f} LIKE ${q("%" + v + "%")}` : `${f} ${op} ${q(v)}`;
  }

  /**
   * A filter item as the builder writes it (format §5.3, observed in the public survey since 2026-12-22): its name, its
   * layer in `useDataSources`, one clause, and whether it is on when the experience opens. `sql` and `displaySQL` are the
   * same text; the runtime reads `sql`, and the clause's parts where the SQL cannot stand.
   */
  function filterItem({ name, use, fieldName, operator, value, auto = false, clauses = null, join = "AND" }) {
    // One clause, or several (`clauses`, each `{ fieldName, operator, value }`) joined by AND or OR (ADR-361 §5.35).
    const list = Array.isArray(clauses) && clauses.length ? clauses : [{ fieldName, operator, value }];
    const how = join === "OR" ? "OR" : "AND";
    const sqls = list.map(x => clauseSql(x.fieldName, x.operator, x.value));
    const sql = sqls.length === 1 ? sqls[0] : sqls.map(x => `(${x})`).join(` ${how} `);
    return {
      type: "SINGLE", name: String(name || ""), useDataSources: use ? [use] : [],
      sqlExprObj: { logicalOperator: how, parts: list.map(x => ({ type: "SINGLE", jimuFieldName: x.fieldName, operator: x.operator,
        valueOptions: { sourceType: "USER_INPUT", inputEditor: "TEXT_BOX", value: [{ value: x.operator.startsWith("NUMBER_") ? Number(x.value) : String(x.value), label: String(x.value) }] } })),
        sql, displaySQL: sql },
      autoApplyWhenWidgetOpen: !!auto, collapseFilterExprs: false,
    };
  }

  /** The widgets that read a layer, as filter targets of the dashboard runtime: a map's layer, a data widget's `main`. */
  /**
   * The map widgets that show the web scene a layer data source is a layer of (step 93 part three): where a Query
   * outlines what it found and an Analysis takes its inputs on a scene. A scene is drawn by the SDK, not by the
   * dashboard runtime, so it is not one of `layerTargets`, which the runtime filters.
   */
  function sceneTargets(model, use) {
    const src = layerSource(model, use);
    if (!src || src.type !== "layerDataSource") return [];
    return Object.entries(model.widgets).filter(([, w]) => isObject(w) && kindOf(w.uri) === "arcgis/arcgis-map" && webSceneOf(model, w) === src.itemId).map(([id]) => id);
  }

  /**
   * What a page filter on a layer filters (step 93 part three): `layerTargets`, and the layer of the same id on each
   * scene that shows it, as `<map>#<layer>`. The dashboard runtime passes the scene's by, as it draws no such map; the
   * page applies them to the scene's layers.
   */
  function filterTargets(model, use) {
    const src = layerSource(model, use);
    const own = layerTargets(model, use);
    return !src ? own : own.concat(sceneTargets(model, use).map(id => ({ targetId: `${id}#${src.layerId}`, by: "whereClause" })));
  }

  function layerTargets(model, use) {
    const src = layerSource(model, use);
    if (!src) return [];
    const same = s => s && s.type === src.type && String(s.itemId) === String(src.itemId) && String(s.layerId) === String(src.layerId);
    const out = [];
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w)) continue;
      const kind = kindOf(w.uri);
      if (kind === "arcgis/arcgis-map" && src.type === "layerDataSource" && webMapOf(model, w) === src.itemId) out.push({ targetId: `${id}#${src.layerId}`, by: "whereClause" });
      else if (SELECTION_SOURCES.has(kind) && same(layerSource(model, useOf(w)))) out.push({ targetId: `${id}#main`, by: "whereClause" });
    }
    return out;
  }

  /**
   * A Filter widget's sources for the dashboard runtime: one per layer its filters name, `xbf:<widget>:<data source>`,
   * each with the filters on that layer. A source's selection is `{ where }`, the SQL of the filters that are on.
   */
  function filterSources(model, widget) {
    const out = new Map();
    for (const f of filterItems(widget)) {
      for (const use of f.uses) {
        const ds = use.mainDataSourceId || use.dataSourceId;
        const id = `xbf:${widget.id}:${ds}`;
        if (!out.has(id)) out.set(id, { id, use, ds: String(ds), items: [] });
        out.get(id).items.push(f);
      }
    }
    return out;
  }

  /**
   * The SQL of the filters of one source that are on (`on` holds item indexes), joined as the widget says, or "".
   * `answers` holds each asking filter's answers by its index; `now` is the reader's today for a relative day.
   */
  function filterWhere(widget, source, on, answers = {}, now = new Date()) {
    const parts = source.items.filter(f => on.has(f.index)).map(f => filterItemSql(f, source.ds || (f.use && (f.use.mainDataSourceId || f.use.dataSourceId)), answers[f.index] || {}, now)).filter(Boolean);
    if (!parts.length) return "";
    return parts.length === 1 ? parts[0] : parts.map(p => `(${p})`).join(` ${filterJoin(widget)} `);
  }

  // ------------------------------------------------------------------------------------------- the Query widget

  /**
   * A Query widget's queries (format §5.14): each its name, its layer, the author's sentence and note, the SQL it always
   * carries (`sqlExprObj.sql`, which holds only the clauses that ask nothing), how its clauses join, and the clauses
   * that ask the reader — `displayType: USE_ASK_FOR_VALUE` — each with its field, operator, editor and label. A set's
   * asking clauses are read as the query's own; how a set joins inside itself is not kept (18 sets in the survey).
   */
  function queryItems(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const str = v => (typeof v === "string" ? v : "");
    return (Array.isArray(c.queryItems) ? c.queryItems : []).map((q, index) => {
      if (!isObject(q)) return null;
      const expr = isObject(q.sqlExprObj) ? q.sqlExprObj : {};
      const asks = askingClauses(expr.parts);
      return { index, id: String(q.configId ?? index), name: str(q.name), use: isObject(q.useDataSource) ? q.useDataSource : null,
        label: str(q.attributeFilterLabel), desc: str(q.attributeFilterDesc), fixed: str(expr.sql).trim(),
        join: String(expr.logicalOperator).toUpperCase() === "OR" ? "OR" : "AND", asks,
        title: str(q.resultTitleExpression), fields: Array.isArray(q.resultDisplayFields) ? q.resultDisplayFields.filter(f => typeof f === "string") : [],
        sort: querySort(q.sortOptions), spatial: querySpatial(q),
        // How its results are shown (format §5.14): each with every field open (`resultExpandByDefault` true, 429), or
        // closed until asked (false, 72), or as before with three (unset, 1,426); the fields chosen or the pop-up's
        // (`resultFieldsType: PopupSetting`, 95); one chosen at a time or several (`resultSelectMode: Multiple`, 116);
        // and whether they may be downloaded (`allowExport`).
        expand: q.resultExpandByDefault === true ? true : q.resultExpandByDefault === false ? false : null,
        popupFields: /^PopupSetting$/.test(String(q.resultFieldsType || "")), multiple: /^Multiple$/.test(String(q.resultSelectMode || "")),
        exportable: q.allowExport === true,
        // The data source its results are, for other widgets to read (`outputDataSourceId`, step 51).
        output: str(q.outputDataSourceId) };
    }).filter(Boolean);
  }

  /** A query's `sortOptions` (790 of the public survey's 2,879 queries) as `{ field, order }`, in its order. */
  function querySort(list) {
    return (Array.isArray(list) ? list : []).filter(s => isObject(s) && typeof (s.jimuFieldName || s.fieldName) === "string" && /^[\w.$]+$/.test(s.jimuFieldName || s.fieldName))
      .map(s => ({ field: s.jimuFieldName || s.fieldName, order: String(s.order).toUpperCase() === "DESC" ? "DESC" : "ASC" }));
  }

  /** The shapes a query's spatial filter may be drawn with, in the order Portal's builder lists them. */
  const QUERY_SHAPES = ["Point", "Polyline", "Polygon", "Rectangle", "Circle"];
  /** A buffer's unit as the query REST call names it; a yard is sent as metres. */
  const BUFFER_UNITS = { Meters: ["esriSRUnit_Meter", 1], Kilometers: ["esriSRUnit_Kilometer", 1], Feet: ["esriSRUnit_Foot", 1],
    Miles: ["esriSRUnit_StatuteMile", 1], NauticalMiles: ["esriSRUnit_NauticalMile", 1], Yards: ["esriSRUnit_Meter", 0.9144] };

  /**
   * A query's spatial filter (format §5.14; `useSpatialFilter` true in 79 of 2,879): whether the reader may limit it to
   * the map's current area (`CurrentMapExtent`) or to a shape they draw (`InteractiveDrawMode`, with the shapes
   * `spatialInteractiveCreateToolTypes` names, all five where it names none), the buffer around a drawn shape, how a
   * feature must lie against it (`spatialRelations`: within, else intersects), and the maps it is drawn on. Null when
   * there is no filter, or nothing to choose.
   */
  function querySpatial(q) {
    // Off only where it says so: 339 queries of the survey name their filter types and write no `useSpatialFilter` at
    // all, as Experience Builder's later versions do (INFERRED (tttt)).
    if (!isObject(q) || q.useSpatialFilter === false) return null;
    const types = Array.isArray(q.spatialFilterTypes) ? q.spatialFilterTypes : [];
    const named = (Array.isArray(q.spatialInteractiveCreateToolTypes) ? q.spatialInteractiveCreateToolTypes : []).filter(x => QUERY_SHAPES.includes(x));
    const shapes = types.some(x => /^InteractiveDrawMode$/.test(x)) ? (named.length ? QUERY_SHAPES.filter(x => named.includes(x)) : QUERY_SHAPES.slice()) : [];
    const extent = types.some(x => /^CurrentMapExtent$/.test(x)); // regular expressions: tools/i18n.py reads no name of code
    const relation = queryRelation(q);
    if (!extent && !shapes.length && !relation) return null;
    const unit = BUFFER_UNITS[q.spatialInteractiveBufferUnit] ? q.spatialInteractiveBufferUnit : "Meters";
    const distance = Number(q.spatialInteractiveBufferDistance);
    const relations = (Array.isArray(q.spatialRelations) ? q.spatialRelations : []).map(r => String(r).toLowerCase());
    return { extent, shapes, within: relations.length > 0 && relations.every(r => r === "within"), relation,
      buffer: q.spatialInteractiveEnableBuffer === true ? { distance: Number.isFinite(distance) && distance > 0 ? distance : 0, unit } : null,
      maps: Array.isArray(q.spatialMapWidgetIds) ? q.spatialMapWidgetIds.filter(x => typeof x === "string") : [] };
  }


  /**
   * A query's filter by what is selected in other layers (`spatialRelationUseDataSources`, 127 of the survey's 1,927
   * queries): the layers whose selection is the shapes (their data sources, without the `selection` view), the
   * relationships offered (`spatialRelations`; intersects where it names none), and a distance around the shapes
   * (`spatialRelationEnableBuffer`). Null where it names no layer.
   */
  function queryRelation(q) {
    const uses = (Array.isArray(q && q.spatialRelationUseDataSources) ? q.spatialRelationUseDataSources : []).filter(isObject)
      .map(u => ({ dataSourceId: String(u.mainDataSourceId || String(u.dataSourceId || "").replace(/-selection$/, "")), mainDataSourceId: String(u.mainDataSourceId || ""),
        rootDataSourceId: u.rootDataSourceId ? String(u.rootDataSourceId) : undefined }))
      .filter(u => u.dataSourceId);
    if (!uses.length) return null;
    // A relationship as the query writes it (`envelope-intersects`) by the Select widget's name for it
    // (`EnvelopeIntersects`), in the order Portal's builder lists them, which is SELECT_RELS's.
    const order = Object.keys(SELECT_RELS);
    const byName = Object.fromEntries(order.map(k => [k.replace(/([a-z])([A-Z])/g, "$1-$2").toLowerCase(), k]));
    const named = (Array.isArray(q.spatialRelations) ? q.spatialRelations : []).map(r => byName[String(r).toLowerCase()]).filter(Boolean);
    const rels = (named.length ? order.filter(r => named.includes(r)) : order.slice(0, 1)).map(key => ({ key, rel: SELECT_RELS[key] }));
    const unit = BUFFER_UNITS[q.spatialRelationBufferUnit] ? q.spatialRelationBufferUnit : "Meters";
    const distance = Number(q.spatialRelationBufferDistance);
    return { uses, rels, buffer: q.spatialRelationEnableBuffer === true ? { distance: Number.isFinite(distance) && distance > 0 ? distance : 0, unit } : null };
  }

  /** A buffer distance in a unit, as the query REST call's `distance` and `units`. */
  function bufferParams(distance, unit) {
    const [units, factor] = BUFFER_UNITS[unit] || BUFFER_UNITS.Meters;
    return { distance: Number(distance) * factor, units };
  }

  /**
   * What a Query widget's messages do on maps (format §6): `set` for its results (`DATA_RECORD_SET_CHANGE`: zoom to
   * them, 541 in the public survey; pan, 213; show them, 595) and `pick` for a result chosen
   * (`DATA_RECORDS_SELECTION_CHANGE`: zoom 711, flash 442, pan 288). Each is null where the widget sends no such
   * message, and the runtime keeps its own default.
   */
  function queryMessages(model, widgetId) {
    const out = { set: null, pick: null };
    for (const m of Object.values(isObject(model.messageConfigs) ? model.messageConfigs : {})) {
      if (!isObject(m) || m.widgetId !== widgetId) continue;
      const key = m.messageType === "DATA_RECORD_SET_CHANGE" ? "set" : m.messageType === "DATA_RECORDS_SELECTION_CHANGE" ? "pick" : null;
      if (!key) continue;
      const did = out[key] || (out[key] = { zoom: false, pan: false, flash: false, show: false });
      for (const a of Array.isArray(m.actions) ? m.actions : []) {
        if (!isObject(a)) continue;
        const target = model.widgets[a.widgetId];
        if (!target || kindOf(target.uri) !== "arcgis/arcgis-map") continue;
        if (a.actionName === "zoomToFeature") did.zoom = true;
        else if (a.actionName === "panTo") did.pan = true;
        else if (a.actionName === "flash") did.flash = true;
        else if (a.actionName === "showOnMap") did.show = true;
      }
    }
    return out;
  }

  // ----------------------------------------------------------------------------------------------- time

  const TIME_UNIT_MS = { second: 1e3, minute: 6e4, hour: 36e5, day: 864e5, week: 6048e5 };
  const ESRI_TIME_UNITS = { esriTimeUnitsSeconds: "second", esriTimeUnitsMinutes: "minute", esriTimeUnitsHours: "hour", esriTimeUnitsDays: "day",
    esriTimeUnitsWeeks: "week", esriTimeUnitsMonths: "month", esriTimeUnitsYears: "year", esriTimeUnitsDecades: "decade", esriTimeUnitsCenturies: "century" };
  const okAccuracy = a => !!TIME_UNIT_MS[a] || a === "month" || a === "year";
  /** Milliseconds between two of a Timeline's frames, by `speed` (format §5.28); the survey's commonest when absent. */
  const TIME_SPEEDS = Object.freeze({ SLOWEST: 4000, SLOW: 2500, MEDIUM: 1500, FAST: 1000, FASTEST: 500 });

  /** A time moved by a number of units, months and years as the calendar counts them (UTC). */
  function timeAdd(ms, val, unit) {
    const n = Number(val) || 0;
    const u = ESRI_TIME_UNITS[unit] || unit;
    if (u === "month" || u === "year" || u === "decade" || u === "century") {
      const months = n * ({ month: 1, year: 12, decade: 120, century: 1200 })[u];
      const d = new Date(ms);
      d.setUTCMonth(d.getUTCMonth() + months);
      return d.getTime();
    }
    return ms + n * (TIME_UNIT_MS[u] || TIME_UNIT_MS.day);
  }

  /**
   * A Timeline's settings (format §5.28): its own `timeSettings`, unless it honours the web map's time slider or has
   * none, when the web map's `widgets.timeSlider.properties` give them. Values the survey writes are kept as written.
   */
  function timelineOptions(widget, webMap = null) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const own = isObject(c.timeSettings) ? c.timeSettings : null;
    const slider = isObject(webMap) && isObject(webMap.widgets) && isObject(webMap.widgets.timeSlider) && isObject(webMap.widgets.timeSlider.properties)
      ? webMap.widgets.timeSlider.properties : null;
    const out = {
      source: String(c.dataSourceType || "WEB_MAP").toUpperCase() === "FEATURE_LAYER" ? "FEATURE_LAYER" : "WEB_MAP",
      play: c.enablePlayControl !== false, autoPlay: c.autoPlay === true, loop: c.LoopContinuously === true,
      // Filtering is on unless the widget says it is not (90 of 107 say nothing; INFERRED (ddd)).
      filter: c.applyFilteringByDefault !== false,
      accuracy: c.enableDisplayAccuracy !== false && okAccuracy(c.displayAccuracy) ? c.displayAccuracy : "",
      start: { value: "MIN" }, end: { value: "MAX" }, step: null, count: null, strategy: "CURRENT", speed: TIME_SPEEDS.MEDIUM, at: null,
    };
    if (own && !(c.honorTimeSettings === true && slider)) {
      if (isObject(own.startTime)) out.start = own.startTime;
      if (isObject(own.endTime)) out.end = own.endTime;
      if (isObject(own.stepLength) && Number(own.stepLength.val) > 0) out.step = { val: Number(own.stepLength.val), unit: String(own.stepLength.unit || "day") };
      if (Number(own.dividedCount) > 0) out.count = Math.min(1000, Math.round(Number(own.dividedCount)));
      out.strategy = own.timeDisplayStrategy === "CUMULATIVE" ? "CUMULATIVE" : own.timeDisplayStrategy === "INSTANT" ? "INSTANT" : "CURRENT";
      out.speed = TIME_SPEEDS[own.speed] || TIME_SPEEDS.MEDIUM;
      if (!out.accuracy && okAccuracy(own.accuracy)) out.accuracy = own.accuracy;
    } else if (slider) {
      if (Number.isFinite(Number(slider.startTime))) out.start = { value: Number(slider.startTime) };
      if (Number.isFinite(Number(slider.endTime))) out.end = { value: Number(slider.endTime) };
      const iv = isObject(slider.timeStopInterval) ? slider.timeStopInterval : null;
      if (iv && Number(iv.interval) > 0 && ESRI_TIME_UNITS[iv.units]) out.step = { val: Number(iv.interval), unit: ESRI_TIME_UNITS[iv.units] };
      else if (Number(slider.numberOfStops) > 1) out.count = Math.min(1000, Math.round(Number(slider.numberOfStops)) - 1);
      out.strategy = Number(slider.thumbCount) === 1 ? "INSTANT" : "CURRENT";
      if (Number(slider.thumbMovingRate) >= 100) out.speed = Math.min(10000, Number(slider.thumbMovingRate));
      if (Array.isArray(slider.currentTimeExtent) && Number.isFinite(Number(slider.currentTimeExtent[0]))) out.at = Number(slider.currentTimeExtent[0]);
    }
    if (!out.step && !out.count) out.count = 10;
    return out;
  }

  /**
   * One end of a Timeline's span as a time (format §5.28): a number is itself; `MIN` and `MAX` the layers' own extent;
   * `NOW` this moment and `TODAY` the start of this day (UTC), each moved by its `offset`.
   */
  function timeBound(spec, extent, now = Date.now()) {
    const v = isObject(spec) ? spec.value : spec;
    let ms;
    if (Number.isFinite(Number(v)) && v !== null && v !== "") ms = Number(v);
    else if (v === "MIN") ms = extent ? extent[0] : null;
    else if (v === "MAX") ms = extent ? extent[1] : null;
    else if (v === "NOW") ms = now;
    else if (v === "TODAY") { const d = new Date(now); ms = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()); }
    else ms = null;
    const off = isObject(spec) && isObject(spec.offset) ? spec.offset : null;
    return ms !== null && off ? timeAdd(ms, off.val, off.unit) : ms;
  }

  /** The instants a Timeline stops at, from its start to its end: by its step, else in `count` equal parts. At most 1,001. */
  function timeStops(start, end, o) {
    if (!Number.isFinite(start) || !Number.isFinite(end) || end <= start) return Number.isFinite(start) ? [start] : [];
    const out = [start];
    if (o.step) {
      let t = start;
      while (out.length <= 1000) { t = timeAdd(t, o.step.val, o.step.unit); if (t >= end) break; out.push(t); }
    } else {
      const n = Math.max(1, o.count || 10);
      for (let i = 1; i < n; i++) out.push(start + ((end - start) * i) / n);
    }
    out.push(end);
    return out;
  }

  /** The time shown at stop `i`: `CURRENT` the step from it to the next, `CUMULATIVE` from the start to the next, `INSTANT` the stop alone. */
  function timeWindow(stops, i, strategy) {
    const k = clampTo(Math.round(Number(i) || 0), 0, Math.max(0, stops.length - 2));
    if (strategy === "INSTANT") return [stops[k], stops[k]];
    return [strategy === "CUMULATIVE" ? stops[0] : stops[k], stops[Math.min(k + 1, stops.length - 1)]];
  }

  const sqlTime = ms => `TIMESTAMP '${new Date(ms).toISOString().slice(0, 19).replace("T", " ")}'`;

  /**
   * The SQL keeping a layer's features in a time (format §5.28): with a start and an end field, those whose span meets
   * it; with a start alone, those inside it. "" when the layer has no time field. A field name that is not one throws.
   */
  function timeWhere(timeInfo, lo, hi, closedEnd = true) {
    const ti = isObject(timeInfo) ? timeInfo : {};
    const name = f => { if (!/^[\p{L}_][\p{L}\p{N}_]*$/u.test(String(f))) throw new Error(`"${f}" is not a field name.`); return String(f); };
    if (!ti.startTimeField || !Number.isFinite(lo) || !Number.isFinite(hi)) return "";
    const s = name(ti.startTimeField);
    if (ti.endTimeField) {
      const e = name(ti.endTimeField);
      return `${s} ${closedEnd ? "<=" : "<"} ${sqlTime(hi)} AND (${e} >= ${sqlTime(lo)} OR ${e} IS NULL)`;
    }
    // A step's end is the next one's start: open, so a feature at it is in one step only, unless it is the last.
    return lo === hi ? `${s} = ${sqlTime(lo)}` : `${s} >= ${sqlTime(lo)} AND ${s} ${closedEnd ? "<=" : "<"} ${sqlTime(hi)}`;
  }

  /**
   * A Date Filter's settings (format §5.29): one day or a range of days, whether a choice filters at once or waits for
   * Apply, and the day or days it opens on — `defaultDay` is `"TODAY"`, a `YYYY-MM-DD` day, or for a range a pair of
   * them, `""` leaving that end open. Today is the reader's own day.
   */
  function dateFilterOptions(widget, now = Date.now()) {
    const c = isObject(widget) && isObject(widget.config) ? widget.config : {};
    const range = c.selectionMode === "RANGE";
    const d = new Date(now);
    const today = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
    const day = v => (v === "TODAY" ? today : typeof v === "string" && /^\d{4}-\d{2}-\d{2}$/.test(v) ? v : "");
    const dd = c.defaultDay;
    return { range, inline: c.filterStyle === "INLINE", auto: c.autoApply !== false,
      from: day(range ? (Array.isArray(dd) ? dd[0] : "") : dd), to: range ? day(Array.isArray(dd) ? dd[1] : "") : "" };
  }

  /**
   * The first day of the week in a language, 0 for Sunday to 6 for Saturday: the browser's week data where it has it
   * (Saturday in Arabic, Monday in Turkish, Sunday in American English), Monday where it has none.
   */
  function weekStart(lang) {
    try {
      const l = new Intl.Locale(lang || "en-US");
      const info = typeof l.getWeekInfo === "function" ? l.getWeekInfo() : l.weekInfo;
      if (info && Number.isInteger(info.firstDay)) return info.firstDay % 7;
    } catch { /* an unknown language falls through */ }
    return /^en(-US)?$/i.test(String(lang || "")) ? 0 : 1;
  }

  /**
   * A month as a calendar shows it (ADR-361 §5.35, a Date Filter's `INLINE` style): six weeks of seven days from the
   * week holding its first day, each day `{ iso, day, inMonth }`, in UTC as a Date Filter's days are (INFERRED (eee)).
   * Six always, so the calendar does not change height from month to month.
   */
  function calendarWeeks(year, month, firstDay = 1) {
    const first = Date.UTC(year, month, 1);
    const back = (new Date(first).getUTCDay() - firstDay + 7) % 7;
    let at = first - back * 864e5;
    const weeks = [];
    for (let w = 0; w < 6; w++) {
      const row = [];
      for (let d = 0; d < 7; d++, at += 864e5) {
        const x = new Date(at);
        row.push({ iso: x.toISOString().slice(0, 10), day: x.getUTCDate(), inMonth: x.getUTCMonth() === month });
      }
      weeks.push(row);
    }
    return weeks;
  }

  /** A `YYYY-MM-DD` day moved by whole months, its day of the month kept where the month has it, else its last. */
  function addMonths(iso, n) {
    const d = new Date(Date.parse(`${iso}T00:00:00Z`));
    const y = d.getUTCFullYear(), m = d.getUTCMonth() + n;
    const last = new Date(Date.UTC(y, m + 1, 0)).getUTCDate();
    return new Date(Date.UTC(y, m, Math.min(d.getUTCDate(), last))).toISOString().slice(0, 10);
  }

  /**
   * A Date Filter's layers (format §5.29): each its data source and its start and end fields — from the widget's own
   * `layerConfigList` when it was given its layers, or from each map's in `mapViewConfigList` when it follows maps.
   */
  function dateFilterLayers(widget) {
    const c = isObject(widget) && isObject(widget.config) ? widget.config : {};
    const lists = c.addSourceByData === false && isObject(c.mapViewConfigList)
      ? Object.values(c.mapViewConfigList).map(v => (isObject(v) && Array.isArray(v.layerConfigList) ? v.layerConfigList : []))
      : [Array.isArray(c.layerConfigList) ? c.layerConfigList : []];
    const out = [];
    for (const l of lists.flat()) {
      if (!isObject(l) || !isObject(l.useDataSource) || typeof l.startField !== "string" || !l.startField) continue;
      const ds = l.useDataSource.mainDataSourceId || l.useDataSource.dataSourceId;
      if (!ds || out.some(x => x.ds === ds)) continue;
      out.push({ ds, use: l.useDataSource, start: l.startField, end: typeof l.endField === "string" && l.endField ? l.endField : null });
    }
    return out;
  }

  /**
   * The SQL keeping a layer's features on the days chosen (format §5.29): a day is from its midnight to the next, in
   * UTC as the layers' times are (INFERRED (eee)); `from` or `to` may be "" for an open end. With an end field, the
   * features whose span meets the days; "" when no day is chosen. A field name that is not one throws.
   */
  function dateWhere(layer, from, to) {
    const name = f => { if (!/^[\p{L}_][\p{L}\p{N}_]*$/u.test(String(f))) throw new Error(`"${f}" is not a field name.`); return String(f); };
    const at = v => (typeof v === "string" && /^\d{4}-\d{2}-\d{2}$/.test(v) ? Date.parse(`${v}T00:00:00Z`) : NaN);
    const lo = at(from), hi = at(to || "") + 864e5;
    const hiDay = Number.isFinite(hi) ? hi : (to === undefined || to === null) && Number.isFinite(lo) ? lo + 864e5 : NaN;
    if (!isObject(layer) || !layer.start || (!Number.isFinite(lo) && !Number.isFinite(hiDay))) return "";
    const s = name(layer.start), parts = [];
    if (layer.end) {
      const e = name(layer.end);
      if (Number.isFinite(hiDay)) parts.push(`${s} < ${sqlTime(hiDay)}`);
      if (Number.isFinite(lo)) parts.push(`(${e} >= ${sqlTime(lo)} OR ${e} IS NULL)`);
    } else {
      if (Number.isFinite(lo)) parts.push(`${s} >= ${sqlTime(lo)}`);
      if (Number.isFinite(hiDay)) parts.push(`${s} < ${sqlTime(hiDay)}`);
    }
    return parts.join(" AND ");
  }

  /** A time put back to the start of its unit in UTC: the day's midnight, the month's first, the week's Monday. */
  function timeFloor(ms, unit) {
    const d = new Date(ms);
    const u = String(unit || "").replace(/^esriTimeUnits/, "").toLowerCase().replace(/s$/, "");
    if (u === "year") return Date.UTC(d.getUTCFullYear(), 0, 1);
    if (u === "month") return Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), 1);
    const day = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate());
    if (u === "day") return day;
    if (u === "week") return day - ((d.getUTCDay() + 6) % 7) * 864e5;
    if (u === "hour") return Math.floor(ms / 36e5) * 36e5;
    if (u === "minute") return Math.floor(ms / 6e4) * 6e4;
    return ms;
  }

  /** The union of layers' `timeInfo.timeExtent`s, or null. */
  function timeExtentOf(infos) {
    let lo = Infinity, hi = -Infinity;
    for (const ti of infos) {
      const x = isObject(ti) && Array.isArray(ti.timeExtent) ? ti.timeExtent.map(Number) : [];
      if (x.length === 2 && x.every(Number.isFinite)) { lo = Math.min(lo, x[0]); hi = Math.max(hi, x[1]); }
    }
    return lo <= hi ? [lo, hi] : null;
  }

  /** A time as a reader reads it, to the accuracy the widget asks (`year` … `second`), in a language; UTC, as the data is. */
  function timeText(ms, accuracy, lang) {
    try { return new Intl.DateTimeFormat(lang || undefined, timeFormat(accuracy)).format(new Date(ms)); } catch { return new Date(ms).toISOString(); }
  }

  function timeFormat(accuracy) {
    const o = { timeZone: "UTC", year: "numeric" };
    const a = accuracy || "minute";
    if (a !== "year") o.month = "short";
    if (!["year", "month"].includes(a)) o.day = "numeric";
    if (["hour", "minute", "second"].includes(a)) { o.hour = "2-digit"; o.minute = "2-digit"; }
    if (a === "second") o.second = "2-digit";
    return o;
  }

  /**
   * A span as a reader reads it: both ends in the language's own range ("12–13 Aug 2025"), one time when both fall on
   * the same one at that accuracy. Not "{0} to {1}": a word between two dates is English in every other language, and
   * turns an Arabic line's direction around it (ux review of §5.35 step 3).
   */
  function timeRangeText(lo, hi, accuracy, lang) {
    try {
      const f = new Intl.DateTimeFormat(lang || undefined, timeFormat(accuracy));
      if (typeof f.formatRange === "function") return f.formatRange(new Date(lo), new Date(hi));
      const a = f.format(new Date(lo)), b = f.format(new Date(hi));
      return a === b ? a : `${a} – ${b}`;
    } catch { return `${new Date(lo).toISOString()} – ${new Date(hi).toISOString()}`; }
  }

  // ----------------------------------------------------------------------------------------- translations

  /** A locale as Experience Builder names one (`en`, `es`, `zh-CN`, `pt-BR`); anything else is not a locale. */
  const LOCALE = /^[a-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$/;

  /**
   * The languages an experience is written in (format §5.26): `mainLocale`, the one its configuration is written in,
   * and `translations`, the list a Language Switcher offers (`{ value, label }`), the main one among them. A list
   * without the main language gets it first; entries that name no locale are dropped.
   */
  function languagesOf(raw) {
    const main = LOCALE.test(String(raw && raw.mainLocale || "")) ? String(raw.mainLocale) : "en";
    const seen = new Set(), list = [];
    for (const t of Array.isArray(raw && raw.translations) ? raw.translations : []) {
      const v = isObject(t) ? String(t.value || "") : "";
      if (!LOCALE.test(v) || seen.has(v)) continue;
      seen.add(v); list.push({ value: v, label: String(t.label || v) });
    }
    if (!seen.has(main)) {
      let own = main;
      try { own = new Intl.DisplayNames([main], { type: "language" }).of(main) || main; } catch { /* an old runtime */ }
      list.unshift({ value: main, label: own.charAt(0).toLocaleUpperCase(main) + own.slice(1) });
    }
    return { main, list };
  }

  /**
   * A translation key as path steps: `widgets.widget_71.config.dataSourceConfigWithMapCentric['widget_23-dataSource_1'].dataSourceConfig[0].label`
   * → `["widgets", "widget_71", "config", "dataSourceConfigWithMapCentric", "widget_23-dataSource_1", "dataSourceConfig", 0, "label"]`.
   * Null for a key that is not one, or that would reach an object's prototype.
   */
  function translationPath(key) {
    const steps = [];
    const re = /([^.[\]]+)|\[(\d+)\]|\['([^']*)'\]|\["([^"]*)"\]|(\.)/gy;
    const text = String(key || "");
    let m, dot = true;
    re.lastIndex = 0;
    while (re.lastIndex < text.length && (m = re.exec(text))) {
      if (m[5]) { if (dot) return null; dot = true; continue; }
      if (m[1] !== undefined) { if (!dot) return null; steps.push(m[1]); }
      else if (m[2] !== undefined) steps.push(Number(m[2]));
      else steps.push(m[3] !== undefined ? m[3] : m[4]);
      dot = false;
    }
    if (re.lastIndex !== text.length || dot || !steps.length) return null;
    if (steps.some(x => x === "__proto__" || x === "constructor" || x === "prototype")) return null;
    return steps;
  }

  /**
   * A configuration in another language (format §5.26): a copy with each translated text put at its key. Only a
   * string already there is replaced, and only by a string that is not empty — an empty one is "not translated",
   * as the main language's own file writes every key empty. Returns the copy and how many texts it took.
   */
  function translated(raw, words) {
    const copy = JSON.parse(JSON.stringify(raw || {}));
    let n = 0;
    if (!isObject(words)) return { raw: copy, count: 0 };
    for (const [key, value] of Object.entries(words)) {
      if (typeof value !== "string" || !value) continue;
      const steps = translationPath(key);
      if (!steps) continue;
      let at = copy;
      for (let i = 0; i < steps.length - 1 && at !== undefined; i++) at = at !== null && typeof at === "object" && Object.prototype.hasOwnProperty.call(at, steps[i]) ? at[steps[i]] : undefined;
      const last = steps[steps.length - 1];
      if (at !== null && typeof at === "object" && Object.prototype.hasOwnProperty.call(at, last) && typeof at[last] === "string") { at[last] = value; n++; }
    }
    return { raw: copy, count: n };
  }

  /**
   * The texts an author translates in Studio's builder (ADR-361 §5.35 step 2): each widget's label, and a Text's,
   * Button's and Query's words, as the keys Experience Builder writes for them (format §5.26), in the widgets' order.
   */
  function translatableTexts(raw) {
    const out = [];
    const widgets = isObject(raw && raw.widgets) ? raw.widgets : {};
    for (const [id, w] of Object.entries(widgets)) {
      if (!isObject(w)) continue;
      const k = `widgets.${id}`;
      if (typeof w.label === "string" && w.label) out.push({ key: `${k}.label`, text: w.label, widget: id, what: "label" });
      const c = isObject(w.config) ? w.config : {};
      if (typeof c.text === "string" && c.text) out.push({ key: `${k}.config.text`, text: c.text, widget: id, what: "text" });
      if (isObject(c.functionConfig) && typeof c.functionConfig.text === "string" && c.functionConfig.text)
        out.push({ key: `${k}.config.functionConfig.text`, text: c.functionConfig.text, widget: id, what: "text" });
      if (Array.isArray(c.queryItems)) c.queryItems.forEach((q, i) => {
        if (isObject(q) && typeof q.name === "string" && q.name) out.push({ key: `${k}.config.queryItems[${i}].name`, text: q.name, widget: id, what: "query" });
      });
    }
    const pages = isObject(raw && raw.pages) ? raw.pages : {};
    for (const [id, p] of Object.entries(pages)) if (isObject(p) && typeof p.label === "string" && p.label) out.push({ key: `pages.${id}.label`, text: p.label, page: id, what: "page" });
    return out;
  }

  /** The locale a reader asked for: `?locale=` when the experience is written in it, else the one they chose before, else none. */
  function readerLocale(raw, asked, kept) {
    const { main, list } = languagesOf(raw);
    const has = v => typeof v === "string" && list.some(l => l.value === v);
    return has(asked) ? asked : has(kept) ? kept : main;
  }

  /**
   * The conditions the builder offers a Query's asking clause, by the field's kind (ADR-361 §5.35 step 1): the
   * survey's commonest for each (format §5.14), each with the editor Experience Builder writes for it.
   */
  const QUERY_ASKS = Object.freeze({
    STRING: ["IS", "CONTAINS", "STARTS_WITH", "IS_ANY_OF"],
    NUMBER: ["IS", "IS_AT_LEAST", "IS_AT_MOST", "IS_BETWEEN"],
    DATE: ["IS_BETWEEN", "IS_ON", "IS_BEFORE", "IS_AFTER"],
  });

  /** What a condition reads as in `displaySQL`, the asked value written `?` (format §5.14). */
  const QUERY_WORDS = Object.freeze({ IS: "=", CONTAINS: "contains", STARTS_WITH: "starts with", IS_ANY_OF: "is any of",
    IS_AT_LEAST: ">=", IS_AT_MOST: "<=", IS_BETWEEN: "is between", IS_ON: "is on", IS_BEFORE: "is before", IS_AFTER: "is after" });

  /**
   * One query as the builder writes it (format §5.14): a name, a layer, one clause that asks the reader — its field,
   * condition, label and hint — the editor its condition takes (a list of the layer's own values when `list`), and a
   * result title of one field. `sql` is empty, as it is in 233 of the survey's 245 expressions: the clause asks.
   */
  function queryItem({ widgetId, configId, name, use, fieldName, kind, condition, list = false, label = "", hint = "", titleField = "" }) {
    const f = String(fieldName || "");
    if (!/^[\p{L}_][\p{L}\p{N}_.]*$/u.test(f)) throw new Error(`"${f}" is not a field name.`);
    const k = QUERY_ASKS[kind] ? kind : "STRING";
    if (!QUERY_ASKS[k].includes(condition)) throw new Error(`"${condition}" is not a condition Studio writes for this field.`);
    const operator = `${k}_OPERATOR_${condition}`;
    const between = condition === "IS_BETWEEN", many = condition === "IS_ANY_OF";
    const editor = between ? (k === "DATE" ? "DOUBLE_DATE_PICKER" : "DOUBLE_NUMBER_SELECTOR")
      : many ? "MULTIPLE_SELECT" : k === "DATE" ? "DATE_PICKER" : list ? "SIMPLE_SELECT" : "TEXT_BOX";
    const source = many ? "MULTIPLE" : editor === "SIMPLE_SELECT" ? "UNIQUE" : "USER_INPUT";
    const id = String(configId);
    const out = {
      configId: id, name: String(name || ""), useDataSource: use || null,
      outputDataSourceId: `${widgetId}_output_${id}`, spatialRelationUseDataSources: [],
      sqlExprObj: { logicalOperator: "AND", parts: [{ type: "SINGLE", jimuFieldName: f, operator,
        valueOptions: { sourceType: source, inputEditor: editor, value: null }, displayType: "USE_ASK_FOR_VALUE",
        askForValueOptions: { label: String(label || ""), hint: String(hint || "") }, caseSensitive: false }],
        sql: "", displaySQL: `(${f} ${QUERY_WORDS[condition]} ?)` },
    };
    if (label) out.attributeFilterLabel = String(label);
    if (titleField && /^[\p{L}_][\p{L}\p{N}_.]*$/u.test(titleField)) out.resultTitleExpression = `{${titleField}}`;
    return out;
  }

  /** A query's one asking clause as the builder's fields read it back, or null when it has none or more than one. */
  function queryAsk(item) {
    const parts = isObject(item && item.sqlExprObj) && Array.isArray(item.sqlExprObj.parts) ? item.sqlExprObj.parts : [];
    if (parts.length !== 1 || !isObject(parts[0]) || parts[0].type !== "SINGLE" || parts[0].displayType !== "USE_ASK_FOR_VALUE") return null;
    const p = parts[0];
    const m = /^(STRING|NUMBER|DATE)_OPERATOR_(.+)$/.exec(String(p.operator || ""));
    const vo = isObject(p.valueOptions) ? p.valueOptions : {}, ao = isObject(p.askForValueOptions) ? p.askForValueOptions : {};
    return m ? { field: String(p.jimuFieldName || ""), kind: m[1], condition: m[2], list: vo.inputEditor === "SIMPLE_SELECT",
      label: String(ao.label || ""), hint: String(ao.hint || "") } : null;
  }

  /** The operators a Query's asking clause is read with, by kind of value (format §5.14). */
  const QUERY_OPERATORS = new Set([
    "STRING_OPERATOR_IS", "STRING_OPERATOR_IS_NOT", "STRING_OPERATOR_CONTAINS", "STRING_OPERATOR_DOES_NOT_CONTAIN",
    "STRING_OPERATOR_STARTS_WITH", "STRING_OPERATOR_ENDS_WITH", "STRING_OPERATOR_IS_ANY_OF", "STRING_OPERATOR_IS_NONE_OF",
    "STRING_OPERATOR_DOES_NOT_START_WITH", "STRING_OPERATOR_DOES_NOT_END_WITH", "STRING_OPERATOR_IS_BLANK", "STRING_OPERATOR_IS_NOT_BLANK",
    "NUMBER_OPERATOR_IS", "NUMBER_OPERATOR_IS_NOT", "NUMBER_OPERATOR_IS_AT_LEAST", "NUMBER_OPERATOR_IS_AT_MOST",
    "NUMBER_OPERATOR_IS_LESS_THAN", "NUMBER_OPERATOR_IS_GREATER_THAN", "NUMBER_OPERATOR_IS_BETWEEN", "NUMBER_OPERATOR_IS_ANY_OF",
    "NUMBER_OPERATOR_IS_NONE_OF", "NUMBER_OPERATOR_IS_NOT_BETWEEN", "NUMBER_OPERATOR_IS_BLANK", "NUMBER_OPERATOR_IS_NOT_BLANK",
    "DATE_OPERATOR_IS_BETWEEN", "DATE_OPERATOR_IS_ON", "DATE_OPERATOR_IS_BEFORE", "DATE_OPERATOR_IS_AFTER",
    "DATE_OPERATOR_IS_NOT_BETWEEN", "DATE_OPERATOR_IS_NOT_ON", "DATE_OPERATOR_IS_ON_OR_AFTER", "DATE_OPERATOR_IS_ON_OR_BEFORE",
    "DATE_OPERATOR_IS_IN_THE_LAST", "DATE_OPERATOR_IS_NOT_IN_THE_LAST", "DATE_OPERATOR_IS_IN_THE_NEXT", "DATE_OPERATOR_IS_NOT_IN_THE_NEXT",
    "DATE_OPERATOR_IS_IN", "DATE_OPERATOR_IS_BLANK", "DATE_OPERATOR_IS_NOT_BLANK",
  ]);

  /**
   * One asking clause with the reader's answer, as SQL; "" when it is left blank, so a query asking three things runs
   * with the one the reader gave. An answer is a string, a list (any of), or `{ from, to }` (between). Text is compared
   * without case unless the clause says `caseSensitive`; a date is a day. Throws on a field name or number that is not
   * one, and on an operator Studio does not read.
   */
  function queryClause(ask, answer, now = new Date()) {
    const f = String(ask.field || "");
    if (!/^[\p{L}_][\p{L}\p{N}_.]*$/u.test(f)) throw new Error(`"${f}" is not a field name.`);
    // A date-only field (`DATE_ONLY_OPERATOR_*`, 120 in the survey) is a date at midnight on this server (ADR-362), so
    // its clauses are a date's, a day at a time.
    const op = String(ask.operator || "").replace(/^DATE_ONLY_OPERATOR_/, "DATE_OPERATOR_");
    if (!QUERY_OPERATORS.has(op)) throw new Error(`"${op}" is not a condition Studio reads.`);
    // Blank or not asks for no value (format §5.3: 193, 120, 73 … in the survey's filters).
    if (/_IS_BLANK$/.test(op)) return op.startsWith("STRING_") ? `(${f} IS NULL OR ${f} = '')` : `${f} IS NULL`;
    if (/_IS_NOT_BLANK$/.test(op)) return op.startsWith("STRING_") ? `(${f} IS NOT NULL AND ${f} <> '')` : `${f} IS NOT NULL`;
    const blank = v => v === null || v === undefined || String(v).trim() === "";
    const q = s => "'" + String(s).replace(/'/g, "''") + "'";
    const list = (Array.isArray(answer) ? answer : [answer]).filter(v => !blank(v));
    if (op.startsWith("STRING_")) {
      const fold = ask.caseSensitive !== true;
      const col = fold ? `UPPER(${f})` : f;
      const val = s => q(fold ? String(s).trim().toUpperCase() : String(s).trim());
      if (op === "STRING_OPERATOR_IS_ANY_OF" || op === "STRING_OPERATOR_IS_NONE_OF") {
        return list.length ? `${col} ${op.endsWith("NONE_OF") ? "NOT " : ""}IN (${list.map(val).join(", ")})` : "";
      }
      if (!list.length) return "";
      const v = list[0];
      const like = (pre, post) => q(`${pre}${fold ? String(v).trim().toUpperCase() : String(v).trim()}${post}`);
      switch (op) {
        case "STRING_OPERATOR_IS": return `${col} = ${val(v)}`;
        case "STRING_OPERATOR_IS_NOT": return `${col} <> ${val(v)}`;
        case "STRING_OPERATOR_CONTAINS": return `${col} LIKE ${like("%", "%")}`;
        case "STRING_OPERATOR_DOES_NOT_CONTAIN": return `${col} NOT LIKE ${like("%", "%")}`;
        case "STRING_OPERATOR_STARTS_WITH": return `${col} LIKE ${like("", "%")}`;
        case "STRING_OPERATOR_DOES_NOT_START_WITH": return `${col} NOT LIKE ${like("", "%")}`;
        case "STRING_OPERATOR_DOES_NOT_END_WITH": return `${col} NOT LIKE ${like("%", "")}`;
        default: return `${col} LIKE ${like("%", "")}`;
      }
    }
    const num = v => { const n = Number(String(v).trim()); if (!Number.isFinite(n)) throw new Error(`"${v}" is not a number.`); return String(n); };
    const range = isObject(answer) && !Array.isArray(answer) ? answer : null;
    if (op.startsWith("NUMBER_")) {
      if (op === "NUMBER_OPERATOR_IS_ANY_OF") return list.length ? `${f} IN (${list.map(num).join(", ")})` : "";
      if (op === "NUMBER_OPERATOR_IS_NONE_OF") return list.length ? `${f} NOT IN (${list.map(num).join(", ")})` : "";
      if (op === "NUMBER_OPERATOR_IS_BETWEEN") {
        const a = range && !blank(range.from) ? num(range.from) : null, b = range && !blank(range.to) ? num(range.to) : null;
        return a !== null && b !== null ? `${f} BETWEEN ${a} AND ${b}` : a !== null ? `${f} >= ${a}` : b !== null ? `${f} <= ${b}` : "";
      }
      if (op === "NUMBER_OPERATOR_IS_NOT_BETWEEN") {
        const a = range && !blank(range.from) ? num(range.from) : null, b = range && !blank(range.to) ? num(range.to) : null;
        return a !== null && b !== null ? `${f} NOT BETWEEN ${a} AND ${b}` : a !== null ? `${f} < ${a}` : b !== null ? `${f} > ${b}` : "";
      }
      if (!list.length) return "";
      const sign = { NUMBER_OPERATOR_IS: "=", NUMBER_OPERATOR_IS_NOT: "<>", NUMBER_OPERATOR_IS_AT_LEAST: ">=", NUMBER_OPERATOR_IS_AT_MOST: "<=",
        NUMBER_OPERATOR_IS_LESS_THAN: "<", NUMBER_OPERATOR_IS_GREATER_THAN: ">" }[op];
      return `${f} ${sign} ${num(list[0])}`;
    }
    const two = n => String(n).padStart(2, "0");
    // A year is four digits, as a timestamp literal needs, and a moment the database cannot hold is held at the edge of
    // its calendar: "in the last 100000 years" once sent '-97974-…', which the server refused (ux review 21).
    // (Date.UTC reads a two-digit year as 19xx, so the first day of year 1 is written as its milliseconds.)
    const LOW = -62135596800000, HIGH = Date.UTC(9999, 11, 31, 23, 59, 59);
    const held = (d, back) => { const t = d.getTime(); return new Date(Number.isNaN(t) ? (back < 0 ? LOW : HIGH) : Math.min(HIGH, Math.max(LOW, t))); };
    const iso = d => `${String(d.getUTCFullYear()).padStart(4, "0")}-${two(d.getUTCMonth() + 1)}-${two(d.getUTCDate())}`;
    // The reader's own day, for Today, Yesterday and Tomorrow.
    const today = new Date(Date.UTC(now.getFullYear(), now.getMonth(), now.getDate()));
    const shift = days => new Date(today.getTime() + days * 864e5);
    // A day: as written, Today/Yesterday/Tomorrow, or a time in milliseconds as Experience Builder stores a picked day —
    // the author's midnight, which is within twelve hours of the day's own UTC midnight whatever their zone.
    const dayOf = v => {
      const t = String(v).trim();
      const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(t);
      if (m) return `${m[1]}-${m[2]}-${m[3]}`;
      if (t === "TODAY") return iso(today);
      if (t === "YESTERDAY") return iso(shift(-1));
      if (t === "TOMORROW") return iso(shift(1));
      if (/^-?\d+(\.\d+)?$/.test(t)) return iso(new Date(Number(t) + 432e5));
      throw new Error(`"${v}" is not a date.`);
    };
    const stamp = d => `TIMESTAMP '${iso(d)} ${two(d.getUTCHours())}:${two(d.getUTCMinutes())}:${two(d.getUTCSeconds())}'`;
    // A moment a date and time picker gives (`YYYY-MM-DDTHH:MM`, the reader's own time) is compared to the minute, sent
    // as UTC; a day is a whole day.
    const moment = v => {
      const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(String(v ?? "").trim());
      if (!m) return null;
      const d = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]), Number(m[4]), Number(m[5]));
      return Number.isNaN(d.getTime()) ? null : d;
    };
    const day = (v, end) => {
      const at = moment(v);
      if (at) return stamp(end ? new Date(at.getTime() + 59e3) : at);
      return `TIMESTAMP '${dayOf(v)} ${end ? "23:59:59" : "00:00:00"}'`;
    };
    if (op === "DATE_OPERATOR_IS_BETWEEN" || op === "DATE_OPERATOR_IS_NOT_BETWEEN") {
      const a = range && !blank(range.from) ? day(range.from, false) : null, b = range && !blank(range.to) ? day(range.to, true) : null;
      if (op === "DATE_OPERATOR_IS_NOT_BETWEEN") return a && b ? `${f} NOT BETWEEN ${a} AND ${b}` : a ? `${f} < ${a}` : b ? `${f} > ${b}` : "";
      return a && b ? `${f} BETWEEN ${a} AND ${b}` : a ? `${f} >= ${a}` : b ? `${f} <= ${b}` : "";
    }
    // In the last or next so many units, from the reader's now (format §5.3: days, weeks, months, years, hours, minutes).
    if (/_IN_THE_(LAST|NEXT)$/.test(op)) {
      const a = isObject(answer) && !Array.isArray(answer) ? answer : null;
      // An empty amount is no answer, as an empty answer is elsewhere, and so is 0: "in the last 0 days" would match
      // nothing, which no reader who has not typed a number means (ux review 20).
      const amount = a && a.amount !== null && a.amount !== undefined && String(a.amount).trim() !== "" ? Number(a.amount) : NaN;
      if (!Number.isFinite(amount) || amount <= 0) return "";
      const unit = String(a.unit || "DAY").toUpperCase();
      const back = op.includes("_LAST") ? -1 : 1;
      const at = new Date(now.getTime());
      if (unit === "MONTH") at.setUTCMonth(at.getUTCMonth() + back * amount);
      else if (unit === "YEAR") at.setUTCFullYear(at.getUTCFullYear() + back * amount);
      else {
        const ms = { SECOND: 1e3, MINUTE: 6e4, HOUR: 36e5, DAY: 864e5, WEEK: 6048e5 }[unit];
        if (!ms) throw new Error(`"${unit}" is not a unit of time Studio reads.`);
        at.setTime(at.getTime() + back * amount * ms);
      }
      const edge = held(at, back);
      const [lo, hi] = back < 0 ? [edge, now] : [now, edge];
      return `${f} ${op.includes("_NOT_") ? "NOT " : ""}BETWEEN ${stamp(lo)} AND ${stamp(hi)}`;
    }
    if (!list.length) return "";
    if (op === "DATE_OPERATOR_IS_IN") {
      const y = today.getUTCFullYear(), mo = today.getUTCMonth();
      const span = { THIS_YEAR: [new Date(Date.UTC(y, 0, 1)), new Date(Date.UTC(y + 1, 0, 1))],
        THIS_MONTH: [new Date(Date.UTC(y, mo, 1)), new Date(Date.UTC(y, mo + 1, 1))] }[String(list[0])];
      if (!span) throw new Error(`"${list[0]}" is not a span Studio reads.`);
      return `${f} >= ${stamp(span[0])} AND ${f} < ${stamp(span[1])}`;
    }
    switch (op) {
      case "DATE_OPERATOR_IS_ON": return `${f} BETWEEN ${day(list[0], false)} AND ${day(list[0], true)}`;
      case "DATE_OPERATOR_IS_NOT_ON": return `${f} NOT BETWEEN ${day(list[0], false)} AND ${day(list[0], true)}`;
      case "DATE_OPERATOR_IS_BEFORE": return `${f} < ${day(list[0], false)}`;
      case "DATE_OPERATOR_IS_ON_OR_BEFORE": return `${f} <= ${day(list[0], true)}`;
      case "DATE_OPERATOR_IS_ON_OR_AFTER": return `${f} >= ${day(list[0], false)}`;
      default: return `${f} > ${day(list[0], true)}`;
    }
  }

  /** Units a clause on the last or next so many of them is asked in (format §5.3), in the order they are offered. */
  const TIME_UNITS = ["MINUTE", "HOUR", "DAY", "WEEK", "MONTH", "YEAR"];

  /**
   * What an asking clause's control opens with, from what the author put in it (`stored`): a day relative to the
   * reader's today as that day (`YYYY-MM-DD`), a picked moment for a date and time picker in the reader's own time
   * (`YYYY-MM-DDTHH:MM`), `{ from, to }` for a range, `{ amount, unit }` for the last or next so many units, a list for
   * several values; "" or an empty answer where it holds nothing.
   */
  function askOpening(ask, now = new Date()) {
    const op = String(ask.operator || "");
    const s = ask.stored;
    const withTime = /DATE_TIME/.test(String(ask.editor || ""));
    const two = n => String(n).padStart(2, "0");
    const local = d => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;
    const date = v => {
      if (v === null || v === undefined || v === "") return "";
      const t = String(v).trim();
      const rel = { TODAY: 0, YESTERDAY: -1, TOMORROW: 1 }[t];
      if (rel !== undefined) {
        const d = new Date(now.getFullYear(), now.getMonth(), now.getDate() + rel);
        return local(d) + (withTime ? "T00:00" : "");
      }
      if (/^\d{4}-\d{2}-\d{2}/.test(t)) return withTime && /T\d{2}:\d{2}/.test(t) ? t.slice(0, 16) : t.slice(0, 10) + (withTime ? "T00:00" : "");
      if (/^-?\d+(\.\d+)?$/.test(t)) {
        const d = new Date(Number(t));
        if (Number.isNaN(d.getTime())) return "";
        return withTime ? `${local(d)}T${two(d.getHours())}:${two(d.getMinutes())}` : local(new Date(Number(t) + 432e5));
      }
      return "";
    };
    if (/_IN_THE_(LAST|NEXT)$/.test(op)) {
      const unit = isObject(s) && TIME_UNITS.includes(String(s.unit).toUpperCase()) ? String(s.unit).toUpperCase() : "DAY";
      const n = isObject(s) ? Number(s.amount) : NaN;
      return { amount: isObject(s) && s.amount !== null && s.amount !== "" && Number.isFinite(n) && n >= 0 ? String(n) : "", unit };
    }
    if (/_IS_(NOT_)?BETWEEN$/.test(op)) {
      const r = isObject(s) && !Array.isArray(s) ? s : {};
      return op.startsWith("NUMBER_") ? { from: r.from ?? "", to: r.to ?? "" } : { from: date(r.from), to: date(r.to) };
    }
    const list = Array.isArray(s) ? s.filter(v => v !== null && v !== undefined && v !== "") : [];
    if (/_IS_(ANY|NONE)_OF$/.test(op) || /MULTIPLE/.test(String(ask.editor || ""))) return list.map(String);
    if (!list.length) return "";
    return /^DATE_/.test(op) ? date(list[0]) : String(list[0]);
  }

  /**
   * The SQL that narrows an asking clause's list of values (`cascade`): the other clauses' answers (`ALL`) or those of
   * the clauses before it (`PREVIOUS`), joined with AND; "" where it is not narrowed or nothing is answered.
   */
  function cascadeWhere(asks, key, answers = {}, now = new Date()) {
    const at = asks.findIndex(a => a.key === key);
    if (at < 0 || !asks[at].cascade) return "";
    const others = asks.filter((a, i) => i !== at && (asks[at].cascade === "ALL" || i < at));
    const parts = others.map(a => { try { return queryClause(a, answers[a.key], now); } catch { return ""; } }).filter(Boolean);
    return parts.length <= 1 ? parts[0] || "" : parts.map(p => `(${p})`).join(" AND ");
  }

  /**
   * A query's SQL with the reader's answers (by ask key): the clauses it always carries and the ones answered, joined
   * as it says; `1=1` when it carries none and nothing is answered, as an empty form asks for everything.
   */
  function querySql(item, answers = {}) {
    const parts = [item.fixed, ...item.asks.map(a => queryClause(a, answers[a.key]))].filter(Boolean);
    if (!parts.length) return "1=1";
    return parts.length === 1 ? parts[0] : parts.map(p => `(${p})`).join(` ${item.join} `);
  }

  /** A result's title by the query's `resultTitleExpression` — its `{field}` names filled from the record — or "". */
  /**
   * A Swipe's layers on one map (format §5.18): those drawn left of the divider and those right of it, as the ids of
   * the web map's layers. Portal names a layer by its map widget, its data source and its id, joined by dashes; the
   * map's own part is taken off, so what is left is the web map's layer id. Only a swipe between layers of one map
   * is read; the divider starts where the widget says, in per cent.
   */
  function swipeOptions(widget, mapId, mapSourceId) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const lists = isObject(c.swipeMapViewList) ? c.swipeMapViewList : {};
    const view = lists[`${mapId}-${mapSourceId}`] || Object.entries(lists).find(([k]) => k.startsWith(`${mapId}-`))?.[1] || {};
    const strip = id => {
      const t = String(id);
      for (const pre of [`${mapId}-${mapSourceId}-`, `${mapSourceId}-`, `${mapId}-`]) if (t.startsWith(pre)) return t.slice(pre.length);
      return t;
    };
    const style = isObject(c.styleConfig) ? c.styleConfig : {};
    const at = isObject(style.sliderPosition) ? Number(style.sliderPosition.distance) : NaN;
    // §5.35 step 36: the divider across or along the map (`SIMPLE_VERTICAL`, 13 of 661); the advanced style's scroll
    // through a list of layers (`scrollMapViewList`, 12); the names the author gives each side (91 and 79); whether
    // the lists of layers are open (`detailsVisibility`), whether the layers swiped are turned on while it is
    // (`toggleLayerVisibility`), and whether the reader may turn one off (`isAllowDeactivateLayers`); and, between
    // two web maps (100), which is on the left (`mapUseDataSourcesOrderList`).
    const scrolls = isObject(c.scrollMapViewList) ? c.scrollMapViewList : {};
    const scrollList = scrolls[`${mapId}-${mapSourceId}`] || Object.entries(scrolls).find(([k]) => k.startsWith(`${mapId}-`))?.[1];
    const alias = v => (typeof v === "string" ? v.trim().slice(0, 120) : "");
    return { oneMap: (c.swipeMode || "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP") === "SWIPE_BETWEEN_LAYERS_OF_ONE_MAP",
      leading: (Array.isArray(view.leadingLayersId) ? view.leadingLayersId : []).map(strip),
      trailing: (Array.isArray(view.trailingLayersId) ? view.trailingLayersId : []).map(strip),
      position: Number.isFinite(at) ? Math.max(0, Math.min(100, at)) : 50, on: style.defaultActivation !== false,
      divider: colourOf(style.dividerColor), handle: colourOf(style.handleColor),
      vertical: /VERTICAL$/.test(String(c.swipeStyle || "")), scroll: /^ADVANCED/.test(String(c.swipeStyle || "")) ? (Array.isArray(scrollList) ? scrollList.map(strip) : []) : null,
      leadingName: alias(c.leadingLayersAlias), trailingName: alias(c.trailingLayersAlias), details: style.detailsVisibility !== false,
      showLayers: style.toggleLayerVisibility === true, allowOff: style.isAllowDeactivateLayers === true,
      order: (Array.isArray(c.mapUseDataSourcesOrderList) ? c.mapUseDataSourcesOrderList : []).filter(x => typeof x === "string" && x) };
  }

  /**
   * Which layers of a scroll swipe are drawn at a place on its slider, which runs from 0 to 100 for each layer: those
   * before the one being swiped whole, that one up to the divider, the rest not at all.
   */
  function scrollAt(position, count) {
    if (!(count > 0)) return { index: -1, at: 0 };
    const p = Math.max(0, Math.min(100 * count, Number(position) || 0));
    const index = Math.min(count - 1, Math.floor(p / 100));
    return { index, at: p - index * 100 };
  }

  /** An author's colour where it is one: a hex colour or a theme variable, `""` otherwise. */
  function colourOf(v) {
    return typeof v === "string" && /^(#[0-9a-f]{3,8}|var\(--[\w-]+\))$/i.test(v.trim()) ? v.trim() : "";
  }

  /*
   * Coordinate Conversion (format §5.20). UTM is the transverse Mercator on WGS 84 by Krüger's series to the third
   * order, as Karney (2011, "Transverse Mercator with an accuracy of a few nanometers") sets it out — well under a
   * millimetre within a zone. MGRS and USNG name UTM's 100 km squares by the published lettering (NGA TM 8358.1);
   * the polar caps, north of 84° and south of 80° S, are UPS (§5.35 step 34), lettered by the same standard.
   */
  const UTM = (() => {
    const a = 6378137, f = 1 / 298.257223563, n = f / (2 - f), k0 = 0.9996;
    const A = a / (1 + n) * (1 + n * n / 4 + n ** 4 / 64);
    const alpha = [n / 2 - 2 * n * n / 3 + 5 * n ** 3 / 16, 13 * n * n / 48 - 3 * n ** 3 / 5, 61 * n ** 3 / 240];
    const beta = [n / 2 - 2 * n * n / 3 + 37 * n ** 3 / 96, n * n / 48 + n ** 3 / 15, 17 * n ** 3 / 480];
    const delta = [2 * n - 2 * n * n / 3 - 2 * n ** 3, 7 * n * n / 3 - 8 * n ** 3 / 5, 56 * n ** 3 / 15];
    const e2n = 2 * Math.sqrt(n) / (1 + n);
    return { A, alpha, beta, delta, e2n, k0 };
  })();
  const BANDS = "CDEFGHJKLMNPQRSTUVWX";
  const rad = d => d * Math.PI / 180, deg = r => r * 180 / Math.PI;

  /** The UTM zone of a place, with Norway's and Svalbard's exceptions. */
  function utmZone(lat, lon) {
    const x = ((lon + 180) % 360 + 360) % 360 - 180;
    let z = Math.min(60, Math.floor((x + 180) / 6) + 1);
    if (lat >= 56 && lat < 64 && x >= 3 && x < 12) z = 32;
    if (lat >= 72 && lat < 84 && x >= 0 && x < 42) z = x < 9 ? 31 : x < 21 ? 33 : x < 33 ? 35 : 37;
    return z;
  }

  /** WGS 84 latitude and longitude to UTM in a zone: `{ zone, band, north, easting, northing }`, or null at the poles. */
  function toUtm(lat, lon, zone) {
    if (!Number.isFinite(lat) || !Number.isFinite(lon) || lat < -80 || lat > 84) return null;
    const z = zone || utmZone(lat, lon);
    const lon0 = rad((z - 1) * 6 - 180 + 3);
    const phi = rad(lat), lam = rad(lon) - lon0;
    const t = Math.sinh(Math.atanh(Math.sin(phi)) - UTM.e2n * Math.atanh(UTM.e2n * Math.sin(phi)));
    const xi = Math.atan2(t, Math.cos(lam)), eta = Math.atanh(Math.sin(lam) / Math.sqrt(1 + t * t));
    let e = eta, nn = xi;
    UTM.alpha.forEach((al, i) => { const j = 2 * (i + 1); e += al * Math.cos(j * xi) * Math.sinh(j * eta); nn += al * Math.sin(j * xi) * Math.cosh(j * eta); });
    const north = lat >= 0;
    return { zone: z, band: BANDS[Math.min(19, Math.floor((lat + 80) / 8))], north,
      easting: 500000 + UTM.k0 * UTM.A * e, northing: (north ? 0 : 10000000) + UTM.k0 * UTM.A * nn };
  }

  /** UTM back to WGS 84 `[lat, lon]`. */
  function fromUtm(zone, north, easting, northing) {
    const xi = (northing - (north ? 0 : 10000000)) / (UTM.k0 * UTM.A), eta = (easting - 500000) / (UTM.k0 * UTM.A);
    let x = xi, y = eta;
    UTM.beta.forEach((b, i) => { const j = 2 * (i + 1); x -= b * Math.sin(j * xi) * Math.cosh(j * eta); y -= b * Math.cos(j * xi) * Math.sinh(j * eta); });
    const chi = Math.asin(Math.sin(x) / Math.cosh(y));
    let phi = chi;
    UTM.delta.forEach((d, i) => { phi += d * Math.sin(2 * (i + 1) * chi); });
    const lon = deg(Math.atan2(Math.sinh(y), Math.cos(x))) + (zone - 1) * 6 - 180 + 3;
    return [deg(phi), ((lon + 540) % 360) - 180];
  }

  /** Universal Polar Stereographic on WGS 84 (scale 0.994 at the pole, false origin 2,000 km each way). */
  const UPS = (() => {
    const a = 6378137, f = 1 / 298.257223563, e = Math.sqrt(f * (2 - f));
    return { a, e, k0: 0.994, c: Math.sqrt((1 + e) ** (1 + e) * (1 - e) ** (1 - e)) };
  })();

  /** WGS 84 to UPS: `{ letter, north, easting, northing }` — A or B in the south, Y or Z in the north — or null where UTM is. */
  function toUps(lat, lon) {
    if (!Number.isFinite(lat) || !Number.isFinite(lon) || Math.abs(lat) > 90 || (lat >= -80 && lat <= 84)) return null;
    const north = lat > 0, phi = rad(Math.abs(lat)), lam = rad(lon);
    const es = UPS.e * Math.sin(phi);
    const t = Math.tan(Math.PI / 4 - phi / 2) / ((1 - es) / (1 + es)) ** (UPS.e / 2);
    const rho = 2 * UPS.a * UPS.k0 * t / UPS.c;
    const easting = 2000000 + rho * Math.sin(lam), northing = 2000000 + (north ? -1 : 1) * rho * Math.cos(lam);
    const east = easting >= 2000000;
    return { letter: north ? (east ? "Z" : "Y") : (east ? "B" : "A"), north, easting, northing };
  }

  /** UPS back to WGS 84 `[lat, lon]`. */
  function fromUps(north, easting, northing) {
    const dx = easting - 2000000, dy = northing - 2000000, rho = Math.hypot(dx, dy);
    const t = rho * UPS.c / (2 * UPS.a * UPS.k0);
    let phi = Math.PI / 2 - 2 * Math.atan(t);
    for (let i = 0; i < 12; i++) { const es = UPS.e * Math.sin(phi); phi = Math.PI / 2 - 2 * Math.atan(t * ((1 - es) / (1 + es)) ** (UPS.e / 2)); }
    const lon = rho === 0 ? 0 : deg(north ? Math.atan2(dx, -dy) : Math.atan2(dx, dy));
    return [north ? deg(phi) : -deg(phi), lon];
  }

  /**
   * The polar 100 km squares (NGA TM 8358.1): for each UPS letter, the first column letter, the false easting and
   * northing the lettering starts from, and the last column and row letters it uses.
   */
  const UPS_SQUARES = { A: ["J", 800000, 800000, "Z", "Z"], B: ["A", 2000000, 800000, "R", "Z"], Y: ["J", 800000, 1300000, "Z", "P"], Z: ["A", 2000000, 1300000, "J", "P"] };
  const letterAt = c => c.charCodeAt(0) - 65;

  /** A polar place's MGRS parts: no zone, the UPS letter as its band. */
  function polarMgrs(lat, lon) {
    const p = toUps(lat, lon);
    if (!p) return null;
    const [low, fe, fn] = UPS_SQUARES[p.letter];
    let row = Math.floor((p.northing - fn) / 100000);
    if (row > 7) row += 1;     // no I
    if (row > 13) row += 1;    // no O
    let col = letterAt(low) + Math.floor((p.easting - fe) / 100000);
    if (p.easting < 2000000) { if (col > 11) col += 3; if (col > 20) col += 2; }    // no M, N, O; no V, W
    else { if (col > 2) col += 2; if (col > 7) col += 1; if (col > 11) col += 3; }  // no D, E; no I; no M, N, O
    return { zone: "", band: p.letter, square: String.fromCharCode(65 + col, 65 + row), easting: Math.floor(p.easting % 100000), northing: Math.floor(p.northing % 100000) };
  }

  /** A polar MGRS reference back to `[lat, lon]`, the middle of its square at the precision given; null if not one. */
  function fromPolarMgrs(text) {
    const m = /^\s*([ABYZ])\s*([A-HJ-NP-Z])([A-HJ-NP-Z])\s*(\d*)\s*(\d*)\s*$/i.exec(String(text || ""));
    if (!m) return null;
    const letter = m[1].toUpperCase(), c2 = m[2].toUpperCase(), c3 = m[3].toUpperCase();
    const [low, fe, fn, high, top] = UPS_SQUARES[letter];
    const col = letterAt(c2), row = letterAt(c3);
    if (col < letterAt(low) || col > letterAt(high) || "DEMNVW".includes(c2) || row > letterAt(top)) return null;
    const digits = m[4] + m[5];
    if (digits.length % 2 || digits.length > 10) return null;
    const half = digits.length / 2, scale = 10 ** (5 - half), mid = (half ? scale : 100000) / 2;
    let northing = row * 100000 + fn;
    if (row > 8) northing -= 100000;
    if (row > 14) northing -= 100000;
    let easting = (col - letterAt(low)) * 100000 + fe;
    if (low !== "A") { if (col > 11) easting -= 300000; if (col > 20) easting -= 200000; }
    else { if (col > 2) easting -= 200000; if (col > 8) easting -= 100000; if (col > 11) easting -= 300000; }
    easting += (half ? Number(digits.slice(0, half)) * scale : 0) + mid;
    northing += (half ? Number(digits.slice(half)) * scale : 0) + mid;
    return fromUps(letter === "Y" || letter === "Z", easting, northing);
  }

  const MGRS_COLS = ["ABCDEFGH", "JKLMNPQR", "STUVWXYZ"], MGRS_ROWS = "ABCDEFGHJKLMNPQRSTUV";

  /** WGS 84 to MGRS's parts: `{ zone, band, square, easting, northing }`, the last two within the square, in metres. */
  function toMgrs(lat, lon) {
    const u = toUtm(lat, lon);
    if (!u) return polarMgrs(lat, lon);
    const col = MGRS_COLS[(u.zone - 1) % 3][Math.floor(u.easting / 100000) - 1];
    const row = MGRS_ROWS[(Math.floor(u.northing / 100000) + (u.zone % 2 === 0 ? 5 : 0)) % 20];
    return { zone: u.zone, band: u.band, square: col + row, easting: Math.floor(u.easting % 100000), northing: Math.floor(u.northing % 100000) };
  }

  /**
   * An MGRS or USNG reference back to `[lat, lon]`: the middle of the square it names at the precision given, which is
   * nearer the place than its corner by half a square; null if it is not one.
   */
  function fromMgrs(text) {
    const m = /^\s*(\d{1,2})\s*([C-HJ-NP-X])\s*([A-HJ-NP-Z])([A-HJ-NP-V])\s*(\d*)\s*(\d*)\s*$/i.exec(String(text || ""));
    if (!m) return null;
    const zone = Number(m[1]), band = m[2].toUpperCase();
    if (zone < 1 || zone > 60) return null;
    let digits = m[5] + m[6];
    if (digits.length % 2 || digits.length > 10) return null;
    const half = digits.length / 2, scale = 10 ** (5 - half);
    const ce = MGRS_COLS[(zone - 1) % 3].indexOf(m[3].toUpperCase()), rr = MGRS_ROWS.indexOf(m[4].toUpperCase());
    if (ce < 0 || rr < 0) return null;
    const easting = (ce + 1) * 100000 + (half ? Number(digits.slice(0, half)) * scale : 0) + (half ? scale : 100000) / 2;
    let northing = ((rr - (zone % 2 === 0 ? 5 : 0) + 20) % 20) * 100000 + (half ? Number(digits.slice(half)) * scale : 0) + (half ? scale : 100000) / 2;
    const north = band >= "N";
    // The row letters repeat every 2,000 km: the band says which repetition.
    const bandLat = -80 + BANDS.indexOf(band) * 8;
    const floor = toUtm(bandLat, (zone - 1) * 6 - 180 + 3, zone);
    // The band's lowest northing is on the zone's central meridian; a square's corner may sit up to a square below it.
    const least = floor ? floor.northing : 0;
    while (northing < least - 100000) northing += 2000000;
    return fromUtm(zone, north, easting, northing);
  }

  /**
   * A place written in each of Coordinate Conversion's notations (format §5.20): `dd`, `ddm`, `dms` with hemispheres,
   * `utm` as zone and band, `mgrs` run together and `usng` spaced; `xy` is the map's own, given apart.
   */
  function coordinateFormats(lat, lon, lang = "en", patterns = {}) {
    const out = {};
    const num = (v, d) => new Intl.NumberFormat(lang, { minimumFractionDigits: d, maximumFractionDigits: d, useGrouping: false }).format(v);
    const ns = lat < 0 ? "S" : "N", ew = lon < 0 ? "W" : "E";
    const la = Math.abs(lat), lo = Math.abs(lon);
    out.dd = `${num(la, 5)}° ${ns}, ${num(lo, 5)}° ${ew}`;
    const dm = v => { const d = Math.floor(v); let mm = (v - d) * 60; if (Number(mm.toFixed(3)) >= 60) return `${d + 1}° ${num(0, 3)}′`; return `${d}° ${num(mm, 3)}′`; };
    out.ddm = `${dm(la)} ${ns}, ${dm(lo)} ${ew}`;
    const dms = v => {
      let d = Math.floor(v), mm = Math.floor((v - d) * 60), s = ((v - d) * 60 - mm) * 60;
      if (Number(s.toFixed(1)) >= 60) { s = 0; mm += 1; }
      if (mm >= 60) { mm = 0; d += 1; }
      return `${d}° ${mm}′ ${num(s, 1)}″`;
    };
    out.dms = `${dms(la)} ${ns}, ${dms(lo)} ${ew}`;
    const u = toUtm(lat, lon), p = u ? null : toUps(lat, lon);
    out.utm = u ? `${u.zone}${u.band} ${Math.floor(u.easting)} ${Math.floor(u.northing)}` : p ? `${p.letter} ${Math.floor(p.easting)} ${Math.floor(p.northing)}` : "";
    const g = toMgrs(lat, lon);
    const five = v => String(v).padStart(5, "0");
    out.mgrs = g ? `${g.zone}${g.band}${g.square}${five(g.easting)}${five(g.northing)}` : "";
    out.usng = g ? `${g.zone}${g.band} ${g.square} ${five(g.easting)} ${five(g.northing)}` : "";
    // Longitude and latitude, signed, as the format's `xy` is ("Long-Lat" in 318 of 328 widgets, §5.35 step 34).
    out.xy = `${num(lon, 5)}, ${num(lat, 5)}`;
    for (const [name, pattern] of Object.entries(isObject(patterns) ? patterns : {})) {
      const text = coordinatePattern(name, pattern, lat, lon);
      if (text !== null) out[name] = text;
    }
    return out;
  }

  /**
   * The letters an author's pattern puts a place's parts in, for each notation (format §5.20, §5.35 step 34): Y and X
   * the latitude's and longitude's degrees, A and B their minutes (DDM), A B and C D minutes and seconds (DMS), N and E
   * the hemispheres; in UTM Z the zone, B the band, X and Y easting and northing; in MGRS and USNG Z the zone and band,
   * S the square. A run of letters is the place's only when every letter in it is one of these — "Nord" is the
   * author's word, "ZSXY" four parts.
   */
  const PATTERN_LETTERS = Object.freeze({ dd: "YXNE", ddm: "YAXBNE", dms: "YABXCDNE", xy: "XY", utm: "ZBXY", mgrs: "ZSXY", usng: "ZSXY" });

  /** A place written in an author's pattern, or null where the notation has none or the place is outside it. */
  function coordinatePattern(name, pattern, lat, lon) {
    const letters = PATTERN_LETTERS[name];
    const text = typeof pattern === "string" ? pattern.replace(/[\u200e\u200f]/g, "") : "";
    if (!letters || !text.trim() || !Number.isFinite(lat) || !Number.isFinite(lon)) return null;
    const runs = text.split(/([A-Za-z]+)/);
    const used = new Set(runs.filter((r, i) => i % 2 && [...r].every(c => letters.includes(c))).join(""));
    const signed = { lat: !used.has("N"), lon: !used.has("E") };
    const parts = {};
    const angle = (v, axis, d, m, sec) => {
      const neg = v < 0 && signed[axis] ? "-" : "", a = Math.abs(v);
      if (name === "dd" || name === "xy") parts[d] = neg + a.toFixed(5);
      else if (name === "ddm") {
        let dg = Math.floor(a), mm = Number(((a - dg) * 60).toFixed(3));
        if (mm >= 60) { dg += 1; mm = 0; }
        parts[d] = neg + dg; parts[m] = mm.toFixed(3);
      } else {
        let dg = Math.floor(a), mm = Math.floor((a - dg) * 60), ss = Number((((a - dg) * 60 - mm) * 60).toFixed(1));
        if (ss >= 60) { ss = 0; mm += 1; }
        if (mm >= 60) { mm = 0; dg += 1; }
        parts[d] = neg + dg; parts[m] = String(mm); parts[sec] = ss.toFixed(1);
      }
    };
    if (["dd", "ddm", "dms", "xy"].includes(name)) {
      angle(lat, "lat", "Y", "A", "B");
      angle(lon, "lon", "X", name === "ddm" ? "B" : "C", "D");
      parts.N = lat < 0 ? "S" : "N"; parts.E = lon < 0 ? "W" : "E";
    } else if (name === "utm") {
      const u = toUtm(lat, lon), p = u ? null : toUps(lat, lon);
      if (!u && !p) return null;
      Object.assign(parts, u ? { Z: String(u.zone), B: u.band, X: String(Math.floor(u.easting)), Y: String(Math.floor(u.northing)) }
        : { Z: "", B: p.letter, X: String(Math.floor(p.easting)), Y: String(Math.floor(p.northing)) });
    } else {
      const g = toMgrs(lat, lon);
      if (!g) return null;
      Object.assign(parts, { Z: `${g.zone}${g.band}`, S: g.square, X: String(g.easting).padStart(5, "0"), Y: String(g.northing).padStart(5, "0") });
    }
    return runs.map((r, i) => (i % 2 && [...r].every(c => letters.includes(c)) ? [...r].map(c => parts[c] ?? "").join("") : r)).join("");
  }

  /**
   * What a reader typed, as `[lat, lon]`, or null: decimal degrees or degrees, minutes and seconds — latitude first,
   * as the widget's input format has it, a hemisphere letter or a sign for each — UTM as `36S 487814 4418000`, or an
   * MGRS or USNG reference. A comma is a decimal mark only where no other separates the two numbers.
   */
  function parseCoordinate(text, lonFirst = false) {
    const s = String(text || "").trim().replace(/[\u200e\u200f]/g, "");
    if (!s) return null;
    const g = fromMgrs(s) || fromPolarMgrs(s);
    if (g) return g;
    const ups = /^([ABYZ])\s+(\d{6,7}(?:[.,]\d+)?)\s*(?:m?E)?\s+(\d{6,7}(?:[.,]\d+)?)\s*(?:m?N)?$/i.exec(s);
    if (ups) {
      const at = fromUps("YZ".includes(ups[1].toUpperCase()), Number(ups[2].replace(",", ".")), Number(ups[3].replace(",", ".")));
      return Math.abs(at[0]) > 80 ? at : null;
    }
    const u = /^(\d{1,2})\s*([C-HJ-NP-X])\s+(\d{3,7}(?:[.,]\d+)?)\s*(?:m?E)?\s+(\d{1,8}(?:[.,]\d+)?)\s*(?:m?N)?$/i.exec(s);
    if (u) {
      const zone = Number(u[1]);
      if (zone < 1 || zone > 60) return null;
      return fromUtm(zone, u[2].toUpperCase() >= "N", Number(u[3].replace(",", ".")), Number(u[4].replace(",", ".")));
    }
    // Two angles, parted by a semicolon or slash; by a comma and a space; by a hemisphere letter between them; by a
    // lone comma; or, for two plain numbers, by a space.
    const pair = () => {
      for (const re of [/\s*[;/]\s*/, /\s*,\s+/]) { const q = s.split(re); if (q.length === 2) return q; }
      const lead = /^([NSEW][^NSEW]+?)\s*,?\s*([NSEW].+)$/i.exec(s);
      if (lead) return [lead[1], lead[2]];
      const h = /^(.*?\d[^NSEW]*[NSEW])\s*,?\s*(.+)$/i.exec(s);
      if (h && /\d/.test(h[2])) return [h[1], h[2]];
      const c = s.split(",");
      if (c.length === 2) return c;
      if (c.length === 4) return [`${c[0]}.${c[1]}`, `${c[2]}.${c[3]}`];
      const w = s.split(/\s+/);
      return w.length === 2 ? w : null;
    };
    const parts = pair();
    if (!parts) return null;
    const angle = p => {
      const t = p.trim().toUpperCase().replace(/(\d),(\d)/g, "$1.$2");
      const hemi = /([NSEW])\s*$/.exec(t) || /^([NSEW])\s*/.exec(t);
      const nums = (t.match(/[-+]?\d+(?:\.\d+)?/g) || []).map(Number);
      if (!nums.length || nums.length > 3) return null;
      const [d, mm = 0, ss = 0] = nums;
      if (mm < 0 || mm >= 60 || ss < 0 || ss >= 60) return null;
      let v = Math.abs(d) + mm / 60 + ss / 3600;
      if (d < 0 || /^-/.test(t) || (hemi && "SW".includes(hemi[1]))) v = -v;
      return { v, hemi: hemi ? hemi[1] : "" };
    };
    const [a, b] = parts.map(angle);
    if (!a || !b) return null;
    const axis = x => (!x.hemi ? "" : "NS".includes(x.hemi) ? "lat" : "lon");
    if (axis(a) && axis(a) === axis(b)) return null;
    // Latitude first — longitude first where the widget reads `xy` — unless the hemispheres say which is which.
    const swapped = a.hemi || b.hemi ? (a.hemi && "EW".includes(a.hemi)) || (b.hemi && "NS".includes(b.hemi)) : lonFirst;
    const [lat, lon] = swapped ? [b.v, a.v] : [a.v, b.v];
    if (Math.abs(lat) > 90 || Math.abs(lon) > 180) return null;
    return [lat, lon];
  }

  /**
   * A Directions' choices (format §5.22): the route service its experience names (`routeConfig.useUtility`, read
   * from the experience's `utilities`), its units, and the stops it starts with. Where the utility is the
   * organisation's (`source: "org"`) or on another server, the page uses this organisation's own route service
   * instead (INFERRED (ii)), as the utility names a role rather than a server.
   */
  function directionsOptions(widget, experience) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const route = isObject(c.routeConfig) ? c.routeConfig : {};
    const id = isObject(route.useUtility) ? route.useUtility.utilityId : null;
    const all = isObject(experience && experience.utilities) ? experience.utilities : {};
    const utility = id && isObject(all[id]) ? all[id] : null;
    // A preset stop as the survey writes it: `{ name, geometry: { x, y, spatialReference } }`, in Web Mercator in every
    // one of its 11 (§5.35 step 31) — or `{ x, y }` in degrees, as this page wrote it before. Answered in degrees.
    const point = p => {
      if (!isObject(p)) return null;
      const g = isObject(p.geometry) ? p.geometry : p;
      let x = Number(g.x), y = Number(g.y);
      if (!Number.isFinite(x) || !Number.isFinite(y) || g.x === null || g.y === null) return null;
      const sr = isObject(g.spatialReference) ? Number(g.spatialReference.latestWkid || g.spatialReference.wkid) : 4326;
      if (sr === 3857 || sr === 102100 || sr === 900913) {
        x = x / 6378137 * 180 / Math.PI;
        y = (2 * Math.atan(Math.exp(y / 6378137)) - Math.PI / 2) * 180 / Math.PI;
      } else if (sr !== 4326) return null;
      if (Math.abs(x) > 180 || Math.abs(y) > 90) return null;
      return { x, y, name: typeof p.name === "string" ? p.name : "" };
    };
    // The layers whose points the route goes round (`routeConfig.barrierLayers`, 15 of 222): data source ids by the
    // map's, each a layer's; a point layer's features are sent as barriers (§5.35 step 31).
    const barriers = [];
    if (isObject(route.barrierLayers)) for (const list of Object.values(route.barrierLayers)) for (const id of Array.isArray(list) ? list : []) if (typeof id === "string" && id && !barriers.includes(id)) barriers.push(id);
    return { utility: utility ? { id, url: typeof utility.url === "string" ? utility.url : "", org: utility.source === "org" } : null,
      // The route and its stops listed among the map's layers (`showRuntimeLayers`, true in 3 of 28; §5.35 step 57).
      runtime: c.showRuntimeLayers === true,
      imperial: c.unit === "imperial", start: point(route.presetStart), end: point(route.presetEnd), barriers, ...directionsSearch(c) };
  }

  /**
   * Where a Directions looks a typed stop up (`searchConfig`, format §5.22): its sources in order — a layer of the
   * experience (`FeatureService`, 113 in the survey of 2026-12-22) with the fields searched and shown, whether a value
   * must match whole and whether only the map's extent is searched, or a geocoder (`GeocodeService`, 243), which this
   * page answers with the organisation's own (INFERRED (iiii)) — and how many places a source suggests at most
   * (`maxSuggestions`, 6 in 86 of 105), the author's hint, and whether the reader's own location is offered
   * (`isUseCurrentLoation`, spelled so, true in 88 of 96).
   */
  function directionsSearch(c) {
    const sc = isObject(c.searchConfig) ? c.searchConfig : {};
    const text = v => (typeof v === "string" ? v.trim() : "");
    const sources = searchSources(sc.dataConfig);
    const sg = isObject(sc.suggestionConfig) ? sc.suggestionConfig : {};
    const max = Number(sg.maxSuggestions);
    return { sources, suggestions: Number.isInteger(max) && max >= 1 ? Math.min(max, 20) : 6,
      hint: text(isObject(sc.generalConfig) ? sc.generalConfig.hint : ""), myLocation: sg.isUseCurrentLoation === true };
  }

  /**
   * The places a search looks, as Directions' `searchConfig.dataConfig` and Search's `datasourceConfig` write them
   * alike: a layer of the experience (`FeatureService`, its search and display fields) or a geocoder
   * (`GeocodeService`, answered by the organisation's own, INFERRED (iiii); the first only). Each keeps its label and
   * its own `hint` (§5.35 step 81), and a geocoder its `countryCode` where it names one.
   */
  function searchSources(list) {
    const text = v => (typeof v === "string" ? v.trim() : "");
    // A field is named as a column is, or not used: its name goes into a where clause.
    const named = fl => (Array.isArray(fl) ? fl : []).filter(f => isObject(f) && typeof f.name === "string" && /^[A-Za-z_][A-Za-z0-9_]*$/.test(f.name))
      .map(f => ({ name: f.name, alias: text(f.alias) || f.name, text: f.type === "STRING" || f.esriType === "esriFieldTypeString" || f.esriType === "esriFieldTypeGUID" || f.esriType === "esriFieldTypeGlobalID",
        number: f.type === "NUMBER" || /^esriFieldType(Integer|SmallInteger|BigInteger|Double|Single|OID)$/.test(String(f.esriType || "")) }));
    const sources = [];
    for (const d of Array.isArray(list) ? list : []) {
      if (!isObject(d)) continue;
      if (/^FeatureService$/.test(String(d.searchServiceType)) && isObject(d.useDataSource)) {
        const fields = named(d.searchFields);
        if (!fields.length) continue;
        sources.push({ kind: "layer", id: text(d.configId), use: d.useDataSource, label: text(d.label), hint: text(d.hint), fields, display: named(d.displayFields),
          exact: d.searchExact === true, inExtent: d.searchInCurrentMapExtent === true });
      } else if (/^GeocodeService$/.test(String(d.searchServiceType))) {
        const cc = text(d.countryCode).toUpperCase();
        if (!sources.some(x => x.kind === "geocoder")) sources.push({ kind: "geocoder", id: text(d.configId), label: text(d.label), hint: text(d.hint), inExtent: d.searchInCurrentMapExtent === true,
          countryCode: /^[A-Z]{2,3}(,[A-Z]{2,3})*$/.test(cc) ? cc : "", suggest: d.isSupportSuggest !== false });
      }
    }
    return sources;
  }

  /**
   * A Search widget's choices (format §5.4; ADR-361 §5.35 step 81), read from the production portal's 35: its sources
   * (`datasourceConfig`, 62 — 32 geocoders, 30 layers), the hint (`hint`, 31), how many suggestions while typing
   * (`maxSuggestions`, 6) and results (`resultMaxNumber`, 6) a source gives, the recent searches offered
   * (`isShowRecentSearches`, `recentSearchesMaxNumber`), whether the first result is gone to at once
   * (`isAutoSelectFirstResult`) and whether the reader's location is offered (`isUseCurrentLoation`, spelled so).
   */
  /** The filter source of a Search's layer, `xbs:<widget>:<data source>` (step 86). */
  function searchFilterId(widgetId, use) { return `xbs:${widgetId}:${use && (use.mainDataSourceId || use.dataSourceId)}`; }

  /**
   * The sources a Search's settings list: its own (`datasourceConfig`), or — where it is `MapCentric` — those set for
   * its map, kept per map in `dataSourceConfigWithMapCentric` under `<map widget>-<data source>`. Of the corpus's
   * 8,535 Searches, 4,092 are MapCentric with sources only there, and they were drawn as the map's own search, which
   * ignored every layer the author had chosen. *INFERRED (hhhhhhhh):* the first map the Search names is the one whose
   * sources are used, as the page draws one Search for one map; a key naming none of its maps falls back to the first.
   */
  function searchConfigList(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    if (Array.isArray(c.datasourceConfig) && c.datasourceConfig.length) return c.datasourceConfig;
    if (c.sourceType !== /MapCentric/.source || !isObject(c.dataSourceConfigWithMapCentric)) return [];
    const maps = Array.isArray(widget.useMapWidgetIds) ? widget.useMapWidgetIds.map(String) : [];
    const all = Object.entries(c.dataSourceConfigWithMapCentric).filter(([, v]) => isObject(v) && Array.isArray(v.dataSourceConfig));
    const pick = (maps.length && all.find(([k]) => k.startsWith(`${maps[0]}-`))) || all[0];
    return pick ? pick[1].dataSourceConfig : [];
  }

  function searchOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const count = (v, d) => { const n = Number(v); return Number.isInteger(n) && n >= 1 ? Math.min(n, 20) : d; };
    return { sources: searchSources(searchConfigList(widget)), hint: typeof c.hint === "string" ? c.hint.trim() : "",
      suggestions: count(c.maxSuggestions, 6), results: count(c.resultMaxNumber, 6),
      recent: c.isShowRecentSearches === true ? count(c.recentSearchesMaxNumber, 5) : 0,
      autoSelect: c.isAutoSelectFirstResult === true, myLocation: c.isUseCurrentLoation === true,
      // A result of a layer filters what else reads that layer (`enableFiltering`, 24 of the 35; §5.35 step 86).
      // INFERRED (wwwwwww): left unwritten it is off — a filter nobody asked for hides records.
      filtering: c.enableFiltering === true };
  }

  /**
   * The where clause that finds a typed text in a layer source's fields: a text field holding it, case aside — or equal
   * to it, where the source matches whole (`searchExact`) — and a number field equal to it where the text is a number.
   * The text is upper-cased here, as the server's grammar folds only a column (`UPPER(name) = 'ANKARA'`); quotes are
   * doubled, and a LIKE wildcard typed is dropped, as the grammar has no ESCAPE. "" when no field can hold it.
   */
  function directionsWhere(source, typed) {
    const t = String(typed || "").trim();
    if (!t || !source || !Array.isArray(source.fields)) return "";
    const folded = t.toUpperCase().replace(/'/g, "''");
    const like = folded.replace(/[%_]/g, "");
    const parts = [];
    for (const f of source.fields) {
      if (f.text && (source.exact || like)) parts.push(source.exact ? `UPPER(${f.name}) = '${folded}'` : `UPPER(${f.name}) LIKE '%${like}%'`);
      else if (f.number && /^-?\d+(\.\d+)?$/.test(t)) parts.push(`${f.name} = ${t}`);
    }
    return parts.join(" OR ");
  }

  /**
   * The organisation's geocoder a Directions asks, from the portal's `helperServices.geocode`: the first on this
   * server, so the reader's token goes nowhere else; null where there is none.
   */
  function geocoderUrl(helpers, origin) {
    for (const g of Array.isArray(helpers) ? helpers : []) {
      const u = isObject(g) ? String(g.url || "").trim().replace(/\/+$/, "") : "";
      try { if (u && new URL(u, origin).origin === new URL(origin).origin && /\/GeocodeServer$/i.test(u)) return new URL(u, origin).href; } catch (e) { /* not an address */ }
    }
    return null;
  }

  /**
   * The route service a Directions solves with: its utility's, where that is a route layer of this server and not the
   * organisation's; else the organisation's (`helperServices.route`); else none.
   */
  function routeServiceUrl(utility, helper, origin) {
    const own = u => { try { return new URL(u, origin).origin === new URL(origin).origin; } catch (e) { return false; } };
    const clean = u => String(u || "").trim().replace(/\/+$/, "").replace(/\/solve$/i, "");
    if (utility && !utility.org && utility.url && own(utility.url) && /\/NAServer\/[^/]+$/i.test(clean(utility.url))) return clean(new URL(utility.url, origin).href);
    return helper && own(helper) ? clean(new URL(helper, origin).href) : null;
  }

  /** A route's stops as the solve takes them: points in WGS 84, each named; null with fewer than two. */
  function routeStops(stops) {
    const real = (Array.isArray(stops) ? stops : []).filter(s => isObject(s) && Number.isFinite(s.x) && Number.isFinite(s.y));
    if (real.length < 2) return null;
    return { spatialReference: { wkid: 4326 },
      features: real.map((s, i) => ({ geometry: { x: s.x, y: s.y, spatialReference: { wkid: 4326 } }, attributes: { Name: String(s.name || `Stop ${i + 1}`), RouteName: "Route" } })) };
  }

  /** The sentences the route service writes, in English, each a key the page translates (ADR-322's directions). */
  const ROUTE_SENTENCES = Object.freeze(["Start at {0}", "Finish at {0}", "Arrive at {0}", "Leave {0}", "Continue on {0}", "Make a U-turn on {0}",
    "Bear right on {0}", "Bear left on {0}", "Turn right on {0}", "Turn left on {0}", "Go north on {0}", "Go northeast on {0}",
    "Go east on {0}", "Go southeast on {0}", "Go south on {0}", "Go southwest on {0}", "Go west on {0}", "Go northwest on {0}"]);

  /**
   * A step's sentence as the page shows it: where it is one of ROUTE_SENTENCES, its street or place set apart from
   * the words around it (U+2066…U+2069), so a Latin name stays whole in a right-to-left translation and the page's
   * translator still knows the sentence. Any other sentence is kept as it came.
   */
  function routeSentence(text) {
    const s = String(text || "");
    for (const key of ROUTE_SENTENCES) {
      const [before, after] = key.split("{0}");
      if (s.length > before.length + after.length && s.startsWith(before) && s.endsWith(after)) {
        return before + "\u2066" + s.slice(before.length, s.length - after.length).replace(/[\u2066\u2069]/g, "") + "\u2069" + after;
      }
    }
    return s;
  }

  /**
   * A solved route read for the reader: its length in kilometres and time in minutes, its line, and each step with
   * its text, length, time and line (WGS 84). Null when the answer holds no route.
   */
  function routeSteps(answer) {
    const route = answer && answer.routes && Array.isArray(answer.routes.features) ? answer.routes.features[0] : null;
    if (!isObject(route)) return null;
    const a = isObject(route.attributes) ? route.attributes : {};
    const dir = Array.isArray(answer.directions) && isObject(answer.directions[0]) ? answer.directions[0] : {};
    const summary = isObject(dir.summary) ? dir.summary : {};
    const km = Number.isFinite(Number(a.Total_Kilometers)) ? Number(a.Total_Kilometers) : Number(summary.totalLength) || 0;
    const minutes = Number.isFinite(Number(a.Total_Minutes)) ? Number(a.Total_Minutes) : Number(summary.totalTime) || 0;
    const steps = (Array.isArray(dir.features) ? dir.features : []).filter(isObject).map(f => {
      const s = isObject(f.attributes) ? f.attributes : {};
      return { text: String(s.text || ""), km: Number(s.length) || 0, minutes: Number(s.time) || 0, maneuver: String(s.maneuverType || ""),
        paths: isObject(f.geometry) && Array.isArray(f.geometry.paths) ? f.geometry.paths : [] };
    });
    // A stop between is arrived at and left, not finished at and started from, as the service writes each leg.
    const lead = key => key.split("{0}")[0];
    const [start, finish, arrive, leave] = ROUTE_SENTENCES.slice(0, 4).map(lead);
    steps.forEach((x, i) => {
      if (i < steps.length - 1 && x.text.startsWith(finish)) x.text = arrive + x.text.slice(finish.length);
      else if (i > 0 && x.text.startsWith(start)) x.text = leave + x.text.slice(start.length);
    });
    return { km, minutes, paths: isObject(route.geometry) && Array.isArray(route.geometry.paths) ? route.geometry.paths : [], steps };
  }

  /**
   * An Edit's choices (format §5.23): its mode, its words, and for each layer it lists what may be done there — adding,
   * changing attributes, changing shapes, deleting — and the fields it shows, in its order. A flag the layer does not
   * write is read as Portal's new widget writes it: adding and changing on, deleting off (INFERRED (kk)). A field a
   * group holds is listed in the group's place; one marked `editable: false` is shown and cannot be changed.
   */
  function editOptions(widget, model = null) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const flag = (v, d) => (typeof v === "boolean" ? v : d);
    const flat = (list, out = []) => {
      for (const f of Array.isArray(list) ? list : []) {
        if (isObject(f) && Array.isArray(f.children)) flat(f.children, out);
        else if (isObject(f) && typeof (f.jimuName || f.name) === "string") out.push({ name: f.jimuName || f.name, editable: f.editable !== false });
        else if (typeof f === "string" && f) out.push({ name: f, editable: true });
      }
      return out;
    };
    const layers = (Array.isArray(c.layersConfig) ? c.layersConfig : []).filter(l => isObject(l) && isObject(l.useDataSource)).map(l => {
      const grouped = flat(l.groupedFields), shown = flat(l.showFields);
      const fields = grouped.length ? grouped : shown;
      const attributes = flag(l.updateAttributes, true), geometry = flag(l.updateGeometries, true);
      return { id: typeof l.id === "string" ? l.id : "", name: typeof l.name === "string" ? l.name : "", use: l.useDataSource,
        honor: l.layerHonorMode === "CUSTOM" ? "custom" : "webmap", add: flag(l.addRecords, true), update: flag(l.updateRecords, true) && (attributes || geometry), attributes, geometry,
        delete: flag(l.deleteRecords, false), fields: fields.map(f => f.name), locked: fields.filter(f => !f.editable).map(f => f.name) };
    });
    // Snapping (§5.35 step 30): to the feature being drawn (`selfSnapping`, 67 of 784) and to the map's features
    // (`featureSnapping`, 111 of 782), each a switch on at first where its `default…Enabled` says; `PRESCRIPTIVE`
    // (35) fixes them at those defaults. The measurement while drawing (`tooltip`, 555 of 748) likewise, off at first
    // unless `defaultTooltipEnabled` (29). A search over the templates (`templateFilter`, 551 of 747).
    const fixed = c.snapSettingMode === "PRESCRIPTIVE";
    const offer = (on, start) => c[on] === true ? { on: c[start] === true, fixed } : null;
    return { mode: c.editMode === "ATTRIBUTE" ? "attribute" : "geometry", layers,
      description: typeof c.description === "string" ? c.description : "", noData: typeof c.noDataMessage === "string" ? c.noDataMessage : "",
      snapSelf: offer("selfSnapping", "defaultSelfEnabled"), snapFeatures: offer("featureSnapping", "defaultFeatureEnabled"),
      // Step 56: a grid to snap to (`gridSnapping`, 22 of 48) and each segment's length (`segmentLabel`, 6 of 85).
      grid: offer("gridSnapping", "defaultGridEnabled"), segments: offer("segmentLabel", "defaultSegmentLabelEnabled"),
      tip: c.tooltip === true ? { on: c.defaultTooltipEnabled === true, fixed: false } : null,
      templateFilter: c.templateFilter === true, related: c.relatedRecords === true,
      // Step 52: several selected records edited together (`batchEditing`, true in 138 of 184); layers Add Data brings
      // in, edited too (`liveDataEditing`, true in 37 of 621: Portal's *Runtime data editing*, INFERRED (ffffff)); a
      // chosen feature's points shown to reshape at once (`initialReshapeMode`, true in 69 of 584), else moved whole
      // first (INFERRED (gggggg)); and the layers snapped to (`defaultSnapLayers`, named in 54 of 676), by the map's
      // layer ids.
      batch: c.batchEditing === true, runtime: c.liveDataEditing === true, reshape: c.initialReshapeMode === true,
      // Step 53, Portal's advanced editing tools (`advancedEditingTools`, true in 26 of 136): copy and paste
      // (`copyPaste`, 50), split (`splitButton`, 22) and merge (`mergeButton`, 2; with batch editing only, as the guide
      // says). Each is on by its own key, under the group's switch where it is written (INFERRED (kkkkkk)).
      copyPaste: c.advancedEditingTools !== false && c.copyPaste === true, split: c.advancedEditingTools !== false && c.splitButton === true,
      merge: c.advancedEditingTools !== false && c.mergeButton === true && c.batchEditing === true,
      snapLayers: model ? (Array.isArray(c.defaultSnapLayers) ? c.defaultSnapLayers : []).filter(x => typeof x === "string")
        .map(id => opLayerOf(model, { dataSourceId: id, mainDataSourceId: id })).filter(Boolean).map(String) : [] };
  }

  /**
   * A layer's feature templates (§5.35 step 30; the layer's `templates` and each type's), each a way to add a
   * feature: its name, its description, and the attributes it starts with (`prototype.attributes`). A layer with
   * none, or only its own name's template with no attributes — what this server writes for every layer — answers
   * one template named by the layer, so a layer is always something to add.
   */
  function editTemplates(info, title) {
    const out = [];
    const read = (list, type) => {
      for (const tpl of Array.isArray(list) ? list : []) {
        if (!isObject(tpl)) continue;
        const attrs = isObject(tpl.prototype) && isObject(tpl.prototype.attributes) ? tpl.prototype.attributes : {};
        out.push({ name: typeof tpl.name === "string" && tpl.name.trim() ? tpl.name.trim() : String(title || ""),
          description: typeof tpl.description === "string" ? tpl.description.trim() : "", attributes: { ...attrs }, type: type ?? null });
      }
    };
    const i = isObject(info) ? info : {};
    for (const ty of Array.isArray(i.types) ? i.types : []) if (isObject(ty)) read(ty.templates, ty.id);
    read(i.templates, null);
    const plain = out.length === 1 && !Object.keys(out[0].attributes).length && !out[0].description;
    return !out.length || plain ? [{ name: String(title || (out[0] && out[0].name) || ""), description: "", attributes: {}, type: null, plain: true }] : out;
  }

  /**
   * What a layer lets this reader do (its `capabilities`, as the server answered it for them): `Create`, `Update` and
   * `Delete` each; `Editing` alone, with none of the three, allows all three, as ArcGIS reads it.
   */
  function editCapabilities(info) {
    const caps = new Set(String((isObject(info) && info.capabilities) || "").split(",").map(s => s.trim().toLowerCase()).filter(Boolean));
    const named = caps.has("create") || caps.has("update") || caps.has("delete");
    const all = !named && caps.has("editing");
    return { add: all || caps.has("create"), update: all || caps.has("update"), delete: all || caps.has("delete"),
      geometry: (all || caps.has("update")) && !(isObject(info) && info.allowGeometryUpdates === false) };
  }

  /**
   * The web map's form as an Edit draws it (ADR-361 §5.35 step 9; formInfo in the web map specification): its field,
   * text and group elements in order. Each field is one of `fields` — editableFields' answer for every field the layer
   * lets be edited — under the element's label, with its description as a hint. A field the layer does not let be
   * edited, an attachment element and a related-records element are passed over, and so is a group left with no field
   * (INFERRED (www)). Answers `[{ type: "field", key, field, hint } | { type: "text", key, markdown } |
   * { type: "group", key, label, hint, collapsed, children }]`, keyed as form-info.js keys them ("2", "2.0").
   */
  function editFormLayout(formInfo, fields) {
    const byName = new Map((Array.isArray(fields) ? fields : []).map(f => [String(f.name).toLowerCase(), f]));
    const text = v => (typeof v === "string" ? v.trim() : "");
    const one = (e, key) => {
      if (!isObject(e)) return null;
      if (e.type === "field") {
        const f = byName.get(String(e.fieldName || "").toLowerCase());
        return f ? { type: "field", key, field: { ...f, alias: text(e.label) || f.alias }, hint: text(e.description) } : null;
      }
      if (e.type === "text") return text(e.text) ? { type: "text", key, markdown: e.textFormat === "markdown" } : null;
      return null;
    };
    const out = [];
    (isObject(formInfo) && Array.isArray(formInfo.formElements) ? formInfo.formElements : []).forEach((e, i) => {
      if (isObject(e) && e.type === "group") {
        const children = (Array.isArray(e.formElements) ? e.formElements : []).map((c, j) => one(c, `${i}.${j}`)).filter(Boolean);
        if (children.some(c => c.type === "field")) {
          out.push({ type: "group", key: String(i), label: text(e.label), hint: text(e.description), collapsed: e.initialState === "collapsed", children });
        }
      } else {
        const x = one(e, String(i));
        if (x) out.push(x);
      }
    });
    return out.some(x => x.type === "field" || x.type === "group") ? out : [];
  }

  /** The field types an Edit's form writes, by the kind of control each is typed in. */
  const EDIT_KINDS = Object.freeze({ esriFieldTypeString: "text", esriFieldTypeSmallInteger: "integer", esriFieldTypeInteger: "integer",
    esriFieldTypeBigInteger: "integer", esriFieldTypeDouble: "number", esriFieldTypeSingle: "number", esriFieldTypeDate: "date" });

  /**
   * The fields of a layer an Edit's form shows (format §5.23): those it lists, in its order, else every field the layer
   * lets be edited; never the object id, the global id, the editor-tracking fields or the shape's length and area. Each
   * is `{ name, alias, kind: text|integer|number|date|coded, type, required, length, codes, range, readOnly, initial }`.
   */
  function editableFields(info, wanted, locked) {
    if (!isObject(info)) return [];
    const lower = n => String(n || "").toLowerCase();
    const e = isObject(info.editFieldsInfo) ? info.editFieldsInfo : {};
    const managed = new Set([info.objectIdField, info.globalIdField, e.creationDateField, e.creatorField, e.editDateField, e.editorField].filter(Boolean).map(lower));
    const all = (Array.isArray(info.fields) ? info.fields : []).filter(f => isObject(f) && typeof f.name === "string" && EDIT_KINDS[f.type]
      && f.editable !== false && !managed.has(lower(f.name)) && !/^shape(_|\.)(len|area)|^st_(length|area)\(/i.test(f.name));
    const asked = (Array.isArray(wanted) ? wanted : []).map(lower);
    const fields = asked.length ? asked.map(n => all.find(f => lower(f.name) === n)).filter(Boolean) : all;
    const off = new Set((Array.isArray(locked) ? locked : []).map(lower));
    return fields.map(f => {
      const d = isObject(f.domain) ? f.domain : null;
      const codes = d && d.type === "codedValue" && Array.isArray(d.codedValues)
        ? d.codedValues.filter(isObject).map(v => ({ code: v.code, name: String(v.name ?? v.code) })) : null;
      const range = d && d.type === "range" && Array.isArray(d.range) && d.range.length === 2 && d.range.every(v => Number.isFinite(Number(v))) ? d.range.map(Number) : null;
      const type = EDIT_KINDS[f.type];
      return { name: f.name, alias: typeof f.alias === "string" && f.alias ? f.alias : f.name, kind: codes ? "coded" : type, type,
        required: f.nullable === false && (f.defaultValue === null || f.defaultValue === undefined),
        length: type === "text" && Number(f.length) > 0 ? Number(f.length) : 0, codes, range, readOnly: off.has(lower(f.name)),
        initial: f.defaultValue ?? null };
    });
  }

  /**
   * What an Edit's control holds, read as its field's value: `{ value }`, or `{ error, args }` with the sentence that
   * says why not. Empty is no value, which a required field refuses; a number may be written with a decimal comma.
   */
  function readFieldValue(field, raw, locale) {
    const text = String(raw ?? "");
    const bare = text.trim();
    if (!bare) return field.required ? { error: "Fill this in.", args: [] } : { value: null };
    if (field.kind === "coded") {
      const hit = (field.codes || []).find(c => String(c.code) === bare);
      return hit ? { value: hit.code } : { error: "Choose one of the listed values.", args: [] };
    }
    let value;
    // Numbers are read as the page's language writes them, with its grouping and its digits (ux review 22, E1).
    if (field.type === "integer") {
      const n = typedNumber(bare.replace(/^\+/, ""), locale).value;
      if (!Number.isSafeInteger(n)) return { error: "Enter a whole number.", args: [] };
      value = n;
    } else if (field.type === "number") {
      const n = typedNumber(bare.replace(/^\+/, ""), locale).value;
      if (!Number.isFinite(n)) return { error: "Enter a number.", args: [] };
      value = n;
    } else if (field.type === "date") {
      const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(bare);
      const ms = m ? Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : NaN;
      if (!m || !Number.isFinite(ms) || new Date(ms).getUTCDate() !== Number(m[3])) return { error: "Enter a date.", args: [] };
      return { value: ms };
    } else {
      if (field.length && text.length > field.length) return { error: "Enter at most {0} characters.", args: [field.length] };
      return { value: text };
    }
    if (field.range && (value < field.range[0] || value > field.range[1])) return { error: "Enter a value from {0} to {1}.", args: field.range };
    return { value };
  }

  /** A field's value as its control shows it: a date as its day, nothing as empty. */
  function fieldText(field, value) {
    if (value === null || value === undefined) return "";
    if (field.type === "date") { const d = new Date(Number(value)); return Number.isFinite(d.getTime()) ? d.toISOString().slice(0, 10) : ""; }
    return String(value);
  }

  /** The statistics an Elevation Profile can say, in the order Portal's widget lists them (format §5.24). */
  const PROFILE_STATS = Object.freeze(["maxDistance", "minElevation", "maxElevation", "avgElevation", "elevationGain", "elevationLoss",
    "maxPositiveSlope", "maxNegativeSlope", "avgPositiveSlope", "avgNegativeSlope"]);

  /**
   * An Elevation Profile's choices (format §5.24), read under the map's data source as Near Me's are: the ground it
   * samples (`elevationLayersSettings`, the entry `groundLayerId` names; the older `profileChartSettings` where that is
   * all there is), its units, the statistics it shows and its colour, and the general switches.
   */
  function elevationOptions(widget, mapSourceId) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const infos = isObject(c.configInfo) ? c.configInfo : {};
    const info = isObject(infos[mapSourceId]) ? infos[mapSourceId] : isObject(infos[c.activeDataSource]) ? infos[c.activeDataSource] : Object.values(infos).find(isObject) || {};
    const layers = isObject(info.elevationLayersSettings) ? info.elevationLayersSettings : null;
    const chart = isObject(info.profileChartSettings) ? info.profileChartSettings : {};
    const added = layers && Array.isArray(layers.addedElevationLayers) ? layers.addedElevationLayers.filter(isObject) : [];
    const entry = added.find(l => l.id === layers.groundLayerId) || added[0] || null;
    const url = entry ? entry.elevationLayerUrl : chart.elevationLayerURL;
    const ground = typeof url === "string" && url ? { url, label: entry && typeof entry.label === "string" ? entry.label : "" } : null;
    const chosen = (entry && Array.isArray(entry.selectedStatistics) ? entry.selectedStatistics : Array.isArray(chart.selectedStatistics) ? chart.selectedStatistics : null);
    const stats = chosen ? PROFILE_STATS.filter(n => chosen.some(s => isObject(s) && s.name === n && s.enabled !== false)) : [...PROFILE_STATS];
    const unit = String((layers && layers.linearUnit) || chart.linearUnit || "").toLowerCase();
    const colour = (entry && isObject(entry.style) && entry.style.lineColor) || chart.groundColor;
    const g = isObject(c.generalSettings) ? c.generalSettings : {};
    return { ground, imperial: ["miles", "feet", "yards", "us-feet"].includes(unit), stats,
      showStats: entry ? entry.displayStatistics !== false : chart.displayStatistics !== false,
      colour: typeof colour === "string" && /^#[0-9a-f]{6}$/i.test(colour) ? colour : "#b54900",
      allowExport: g.allowExport !== false, axisTitles: g.showAxisTitles === true, grid: g.showGridAxis !== false,
      // The chart's legend and whether the profile stays when the widget is closed (`showLegend`, `keepResultsWhenClosed`:
      // Portal's defaults, both on, where the widget says nothing).
      legend: g.showLegend !== false, keep: g.keepResultsWhenClosed !== false,
      // §5.35 step 37: the line layers a reader may choose a line from (`profileSettings.layers`, in 400 of 676), one
      // line or several joined end to end (`selectionMode`). Neither tool is made ready when the widget opens
      // (`isDrawToolActive`, `isSelectToolActive`): either would take the map's clicks from every other widget on the
      // page (INFERRED (qq)).
      select: elevationSelect(info, mapSourceId) };
  }

  /** The lines an Elevation Profile lets a reader choose from, with the web map's layer ids its own. */
  function elevationSelect(info, mapSourceId) {
    const ps = isObject(info.profileSettings) ? info.profileSettings : {};
    const strip = id => { const t = String(id); return mapSourceId && t.startsWith(`${mapSourceId}-`) ? t.slice(mapSourceId.length + 1) : t; };
    const mode = isObject(ps.selectionModeOptions) ? ps.selectionModeOptions.selectionMode : "";
    return { layers: (Array.isArray(ps.layers) ? ps.layers : []).filter(l => isObject(l) && typeof l.layerId === "string" && l.layerId).map(l => strip(l.layerId)),
      multiple: mode !== "single" };
  }

  /**
   * Lines chosen one after another, joined end to end into one: each next line turned round where its far end is the
   * one nearer, and the first turned round where that brings the two together. Coordinates are any one projection's.
   */
  function joinLines(lines) {
    const given = (Array.isArray(lines) ? lines : []).filter(l => Array.isArray(l) && l.length > 1);
    const parts = given.map(l => l.map(c => [c[0], c[1]]));
    if (!parts.length) return [];
    const d = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
    // The straight pieces put in where two lines do not meet, each as its two ends, with those of lines already joined
    // (`bridges`), so that a profile can say it crossed them (ux review 22, E4).
    const bridges = given.flatMap(l => Array.isArray(l.bridges) ? l.bridges : []);
    let out = parts[0];
    for (const next of parts.slice(1)) {
      const s = out[0], e = out[out.length - 1], ns = next[0], ne = next[next.length - 1];
      const best = Math.min(d(e, ns), d(e, ne), d(s, ns), d(s, ne));
      if (best === d(s, ns) || best === d(s, ne)) out = out.slice().reverse();
      const end = out[out.length - 1];
      const piece = d(end, next[0]) <= d(end, next[next.length - 1]) ? next : next.slice().reverse();
      if (d(end, piece[0]) !== 0) bridges.push([end.slice(), piece[0].slice()]);
      out = out.concat(d(end, piece[0]) === 0 ? piece.slice(1) : piece);
    }
    if (bridges.length) out.bridges = bridges;
    return out;
  }

  /**
   * The elevation service a profile samples: its ground, where that is an image service of this server; else the
   * organisation's elevation surface found by the page (INFERRED (oo)) — Esri's world elevation, which nearly every
   * surveyed widget names, names a role rather than a server; else none.
   */
  function groundServiceUrl(ground, found, origin) {
    const own = u => { try { return new URL(u, origin).origin === new URL(origin).origin; } catch (e) { return false; } };
    const clean = u => String(u || "").trim().replace(/\/+$/, "");
    if (ground && ground.url && own(ground.url) && /\/ImageServer$/i.test(clean(ground.url))) return clean(new URL(ground.url, origin).href);
    return found && own(found) && /\/ImageServer$/i.test(clean(found)) ? clean(new URL(found, origin).href) : null;
  }

  /** The distance between two longitude/latitude points on the sphere ArcGIS measures geodesics on, in metres. */
  function geodesicMetres(a, b) {
    const R = 6371008.8, rad = Math.PI / 180;
    const dLat = (b[1] - a[1]) * rad, dLon = (b[0] - a[0]) * rad;
    const h = Math.sin(dLat / 2) ** 2 + Math.cos(a[1] * rad) * Math.cos(b[1] * rad) * Math.sin(dLon / 2) ** 2;
    return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
  }

  /**
   * A `getSamples` answer along a line, read as the profile: `[{ x, y, d, z }]` in sample order, `d` the distance from
   * the start in metres and `z` the elevation — null where the sample has none, off the surface, so the profile keeps
   * the whole line's length (twenty-third review).
   */
  function profileOf(answer) {
    const samples = (isObject(answer) && Array.isArray(answer.samples) ? answer.samples : []).filter(s => isObject(s) && isObject(s.location))
      .sort((a, b) => (Number(a.locationId) || 0) - (Number(b.locationId) || 0));
    const out = [];
    let d = 0, prev = null;
    for (const s of samples) {
      const p = [Number(s.location.x), Number(s.location.y)];
      if (!p.every(Number.isFinite)) continue;
      if (prev) d += geodesicMetres(prev, p);
      prev = p;
      const z = Number(String(s.value ?? "").split(/[ ,;]/)[0]);
      const none = s.value === null || s.value === undefined || s.value === "" || !Number.isFinite(z);
      out.push({ x: p[0], y: p[1], d, z: none ? null : z });
    }
    return out;
  }

  /**
   * A profile's statistics (format §5.24), lengths in metres and slopes in degrees: its length, lowest, highest and
   * mean elevation (weighted by distance), the climb and the descent, and the steepest and mean slope up and down.
   * The length is the whole line's; the rest is read from the stretches on the surface, whose length is `covered`.
   */
  function profileStats(points) {
    const all = (Array.isArray(points) ? points : []).filter(x => x && Number.isFinite(x.d));
    const p = all.filter(x => Number.isFinite(x.z));
    if (p.length < 2) return null;
    let gain = 0, loss = 0, area = 0, maxUp = 0, maxDown = 0, up = [], down = [], covered = 0;
    for (let i = 1; i < all.length; i++) {
      if (!Number.isFinite(all[i].z) || !Number.isFinite(all[i - 1].z)) continue;
      const dz = all[i].z - all[i - 1].z, dd = all[i].d - all[i - 1].d;
      covered += dd;
      area += (all[i].z + all[i - 1].z) / 2 * dd;
      if (dz > 0) gain += dz; else loss -= dz;
      if (dd > 0) {
        const slope = Math.atan(dz / dd) * 180 / Math.PI;
        if (slope > 0) { up.push([slope, dd]); maxUp = Math.max(maxUp, slope); }
        if (slope < 0) { down.push([-slope, dd]); maxDown = Math.max(maxDown, -slope); }
      }
    }
    const zs = p.map(x => x.z), length = all[all.length - 1].d - all[0].d;
    const mean = list => { const w = list.reduce((a, [, dd]) => a + dd, 0); return w ? list.reduce((a, [s, dd]) => a + s * dd, 0) / w : 0; };
    return { maxDistance: length, covered, minElevation: Math.min(...zs), maxElevation: Math.max(...zs),
      avgElevation: covered > 0 ? area / covered : zs.reduce((a, b) => a + b, 0) / zs.length, elevationGain: gain, elevationLoss: loss,
      maxPositiveSlope: maxUp, maxNegativeSlope: maxDown, avgPositiveSlope: mean(up), avgNegativeSlope: mean(down) };
  }

  /** Round tick values for a chart's axis between `min` and `max`, about `count` of them. */
  function niceTicks(min, max, count = 5) {
    if (!Number.isFinite(min) || !Number.isFinite(max)) return [];
    if (max === min) { max = min + 1; }
    const raw = (max - min) / Math.max(1, count);
    const mag = 10 ** Math.floor(Math.log10(raw));
    const step = [1, 2, 2.5, 5, 10].map(m => m * mag).find(s => s >= raw) || 10 * mag;
    const out = [];
    for (let v = Math.ceil(min / step) * step; v <= max + step * 1e-9; v += step) out.push(Number(v.toFixed(10)));
    return out;
  }

  /**
   * A profile as CSV: distance and elevation in the units shown, a header the reader's spreadsheet names columns by;
   * a sample off the surface keeps its row with the elevation empty.
   */
  function profileCsv(points, imperial) {
    const dk = imperial ? 1609.344 : 1000, zk = imperial ? 0.3048 : 1;
    const head = imperial ? "distance_mi,elevation_ft,longitude,latitude" : "distance_km,elevation_m,longitude,latitude";
    return [head, ...(points || []).map(p => [(p.d / dk).toFixed(4), Number.isFinite(p.z) ? (p.z / zk).toFixed(2) : "", p.x.toFixed(6), p.y.toFixed(6)].join(","))].join("\r\n") + "\r\n";
  }

  /** A Coordinate Conversion's choices (format §5.20): the notations it shows, in its order, and the scale it zooms to. */
  function conversionOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const known = ["dd", "ddm", "dms", "utm", "mgrs", "usng", "xy", "address"];
    const shown = (Array.isArray(c.outputSettings) ? c.outputSettings : []).filter(x => isObject(x) && known.includes(x.name) && x.enabled !== false);
    const list = shown.map(x => x.name);
    const general = isObject(c.generalSettings) ? c.generalSettings : {};
    const scale = Number(general.zoomScale);
    // An author's own label and pattern (§5.35 step 34): a label other than the builder's English default, and a
    // pattern the author changed — the default patterns keep Studio's own spaced notation (INFERRED (zzzz)).
    const labels = {}, patterns = {};
    for (const x of shown) {
      const label = typeof x.label === "string" ? x.label.trim() : "";
      if (label && label !== CONVERSION_DEFAULT_LABELS[x.name]) labels[x.name] = label;
      const pattern = typeof x.currentPattern === "string" ? x.currentPattern : "";
      if (x.name !== "address" && pattern.trim() && (x.isCustom === true || pattern !== x.defaultPattern)) patterns[x.name] = pattern;
    }
    const input = isObject(c.inputSettings) ? c.inputSettings : {};
    const a = isObject(c.addressSettings) ? c.addressSettings : {};
    const score = Number(a.minCandidateScore), most = Number(a.maxSuggestions);
    return { formats: list.length ? [...new Set(list)] : ["dd", "dms", "utm", "mgrs"], scale: Number.isFinite(scale) && scale > 0 ? scale : 50000,
      labels, patterns, input: known.includes(input.defaultCoordinate) ? input.defaultCoordinate : "dd",
      address: { full: a.displayFullAddress === true, score: Number.isFinite(score) ? Math.min(100, Math.max(0, score)) : 100,
        most: Number.isFinite(most) && most >= 1 ? Math.min(10, Math.floor(most)) : 6 },
      // The mark a place is shown by (`generalSettings.defaultPointSymbol`, in 459 of 459): a picture marker in 447, a
      // circle in 12. Kept only where it is one of the two and its picture is base64 of a raster type, so a page can
      // put it in a data address as it stands; null otherwise, and Studio's own mark is drawn.
      symbol: pointSymbol(general.defaultPointSymbol) };
  }

  /** An ArcGIS point symbol that is safe to draw as it stands — a picture marker or a simple marker — or null. */
  function pointSymbol(s) {
    if (!isObject(s)) return null;
    const n = v => Number.isFinite(Number(v)) ? Number(v) : 0;
    const shape = { xoffset: n(s.xoffset), yoffset: n(s.yoffset), angle: n(s.angle) };
    if (s.type === "esriPMS") {
      const type = s.contentType || "image/png";
      if (!/^image\/(png|jpeg|gif|webp)$/.test(type) || typeof s.imageData !== "string" || !/^[A-Za-z0-9+/=]+$/.test(s.imageData)) return null;
      const w = n(s.width), hh = n(s.height);
      if (!(w > 0 && w <= 200 && hh > 0 && hh <= 200)) return null;
      return { type: "esriPMS", contentType: type, imageData: s.imageData, width: w, height: hh, ...shape };
    }
    if (s.type === "esriSMS" && Array.isArray(s.color) && s.color.length >= 3 && s.color.every(c => Number.isFinite(Number(c)))) {
      const size = n(s.size);
      const o = isObject(s.outline) && Array.isArray(s.outline.color) ? { color: s.outline.color.map(Number), width: n(s.outline.width) || 0.75 } : null;
      return { type: "esriSMS", color: s.color.map(Number), size: size > 0 && size <= 200 ? size : 8, outline: o, ...shape };
    }
    return null;
  }

  /** The labels the builder gives each notation by default, in English, which the page says in the reader's language. */
  const CONVERSION_DEFAULT_LABELS = Object.freeze({ dd: "DD", ddm: "DDM", dms: "DMS", mgrs: "MGRS", usng: "USNG", utm: "UTM", xy: /Long-Lat/.source, address: "Address" });

  /** Add Data's search scopes (format §5.21), named as the builder names them. */
  const ADD_SCOPES = Object.freeze({ MY_CONTENT: "My content", MY_GROUP: "My groups", MY_ORGANIZATION: "My organization",
    PUBLIC: "Public", CURATED: "Curated" });

  /**
   * An Add Data's choices (format §5.21): which ways of adding it offers — a search of the portal, a URL, a file — and,
   * for the search, its scopes in order, a curated one with its filter. Living Atlas is Esri's, so it is not a scope
   * here; `livingAtlas` says the widget asked for it.
   */
  function addDataOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const listed = (Array.isArray(c.itemCategoriesInfo) ? c.itemCategoriesInfo : []).filter(isObject);
    let scopes = listed.filter(x => x.enabled !== false && ADD_SCOPES[x.type] && (x.type !== "CURATED" || typeof x.curatedFilter === "string" && x.curatedFilter.trim()))
      .map(x => ({ id: String(x.id || x.type), type: x.type, label: typeof x.customLabel === "string" ? x.customLabel.trim() : "", filter: x.type === "CURATED" ? x.curatedFilter.trim() : "" }));
    if (!listed.length) scopes = ["MY_CONTENT", "MY_GROUP", "MY_ORGANIZATION", "PUBLIC"].map(type => ({ id: type, type, label: "", filter: "" }));
    return { search: c.disableAddBySearch !== true && scopes.length > 0, url: c.disableAddByUrl !== true, file: c.disableAddByFile !== true,
      scopes, livingAtlas: listed.some(x => x.type === "LIVING_ATLAS" && x.enabled !== false),
      placeholder: typeof c.placeholderText === "string" ? c.placeholderText : "",
      // §5.35 step 38: renaming an added layer unless the widget says not (`disableRenaming`, 131 of 1,279), the formats
      // it may be exported as, and the item types the search shows (`displayedItemTypeCategories`, 16): a feature
      // service only where they name feature layers.
      rename: c.disableRenaming !== true, exports: addExportFormats(widget), toItem: addExportToItem(widget),
      types: Array.isArray(c.displayedItemTypeCategories) && !c.displayedItemTypeCategories.includes("Feature Layer") ? ADD_TYPES.filter(x => x !== "Feature Service") : [...ADD_TYPES] };
  }

  /** The item types Add Data finds and can draw. */
  const ADD_TYPES = Object.freeze(["Feature Service", "GeoJson", "CSV", "KML"]);

  /**
   * The portal search for one of Add Data's scopes and what the reader typed: the layer types it can add, in that
   * scope; null where the scope holds nothing for this reader — no groups, or no one signed in.
   */
  function addDataQuery(scope, text, me = {}, kinds = ADD_TYPES) {
    const words = String(text || "").replace(/[()"\\:]/g, " ").trim().split(/\s+/).filter(Boolean).slice(0, 8).join(" ");
    const types = `(${(kinds.length ? kinds : ADD_TYPES).map(x => `type:"${x}"`).join(" OR ")})`;
    const groups = (Array.isArray(me.groups) ? me.groups : []).map(g => (isObject(g) ? g.id : g)).filter(g => /^[\w-]+$/.test(String(g || "")));
    const where = scope.type === "MY_CONTENT" ? (me.username ? `owner:${me.username}` : null)
      : scope.type === "MY_GROUP" ? (groups.length ? `(${groups.map(g => `group:${g}`).join(" OR ")})` : null)
        : scope.type === "MY_ORGANIZATION" ? (me.orgId ? `orgid:${me.orgId}` : null)
          : scope.type === "PUBLIC" ? "access:public"
            : scope.type === "CURATED" ? `(${scope.filter})` : null;
    return where === null ? null : [types, where, words].filter(Boolean).join(" ");
  }

  /**
   * What an address given to Add Data is (format §5.21): a layer, or a service of layers, of this server, or a GeoJSON,
   * CSV, KML or GPX file on it. Anything on another server is `elsewhere`: the page may only fetch from its own.
   */
  function addDataUrl(text, origin) {
    let u;
    try { u = new URL(String(text || "").trim(), origin); } catch (e) { return { kind: "invalid" }; }
    if (!/^https?:$/.test(u.protocol) || !String(text || "").trim()) return { kind: "invalid" };
    if (u.origin !== new URL(origin).origin) return { kind: "elsewhere", url: u.href };
    const path = u.pathname.replace(/\/+$/, "");
    const clean = u.origin + path;
    if (/\/(FeatureServer|MapServer)\/\d+$/i.test(path)) return { kind: "layer", url: clean };
    if (/\/(FeatureServer|MapServer)$/i.test(path)) return { kind: "service", url: clean };
    const ext = (/\.([a-z]+)$/i.exec(path) || [])[1];
    const kind = { geojson: "geojson", json: "geojson", csv: "csv", kml: "kml", gpx: "gpx" }[String(ext || "").toLowerCase()];
    return kind ? { kind, url: u.href } : { kind: "unknown", url: u.href };
  }

  /**
   * A CSV's points: its fields, the columns that hold latitude and longitude — by their names, in English or Turkish
   * — and its rows with both, numbers read as numbers. The separator is the header's: comma, semicolon or tab. Null
   * when no column names a latitude and a longitude.
   */
  function csvPoints(text) {
    const src = String(text || "").replace(/^\uFEFF/, "");
    const first = src.split(/\r?\n/, 1)[0] || "";
    const sep = [",", ";", "\t"].map(s => [s, first.split(s).length]).sort((a, b) => b[1] - a[1])[0][0];
    const rows = [];
    let row = [], cell = "", quoted = false;
    for (let i = 0; i < src.length; i++) {
      const ch = src[i];
      if (quoted) {
        if (ch === '"' && src[i + 1] === '"') { cell += '"'; i++; }
        else if (ch === '"') quoted = false;
        else cell += ch;
      } else if (ch === '"' && !cell) quoted = true;
      else if (ch === sep) { row.push(cell); cell = ""; }
      else if (ch === "\n" || ch === "\r") {
        if (ch === "\r" && src[i + 1] === "\n") i++;
        row.push(cell); cell = "";
        if (row.some(x => x !== "")) rows.push(row);
        row = [];
      } else cell += ch;
    }
    row.push(cell);
    if (row.some(x => x !== "")) rows.push(row);
    if (rows.length < 1) return null;
    const fields = rows[0].map(f => f.trim());
    const find = re => fields.findIndex(f => re.test(f));
    const lat = find(/^(lat|latitude|y|ycoord|y_coord|point_y|enlem)$/i), lon = find(/^(lon|lng|long|longitude|x|xcoord|x_coord|point_x|boylam)$/i);
    if (lat < 0 || lon < 0) return null;
    const num = v => { const t = String(v).trim(); return /^[-+]?\d+(?:[.,]\d+)?(?:e[-+]?\d+)?$/i.test(t) ? Number(t.replace(",", ".")) : t; };
    const out = [];
    let skipped = 0;
    for (const r of rows.slice(1)) {
      const y = Number(String(r[lat] ?? "").trim().replace(",", ".")), x = Number(String(r[lon] ?? "").trim().replace(",", "."));
      if (!Number.isFinite(x) || !Number.isFinite(y) || Math.abs(y) > 90 || Math.abs(x) > 180 || String(r[lat] ?? "").trim() === "") { skipped += 1; continue; }
      const attrs = {};
      fields.forEach((f, i) => { attrs[f || `field${i + 1}`] = num(r[i] ?? ""); });
      out.push({ lon: x, lat: y, attrs });
    }
    return { fields, lat: fields[lat], lon: fields[lon], rows: out, skipped };
  }

  // ---- A zipped shapefile, read in the browser (§5.35 step 38). Nothing is uploaded: the zip's directory, the
  // geometry (.shp), the attributes (.dbf), the coordinate system (.prj) and the code page (.cpg) are read here.

  /**
   * A zip's files, from its central directory: each one's name, how it is stored (0 stored, 8 deflated), its sizes
   * and where its data begins. Folders and macOS's `__MACOSX/` copies are left out. Null when it is not a zip, or
   * is one this cannot read — encrypted, or ZIP64.
   */
  function zipEntries(bytes) {
    const u8 = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const dv = new DataView(u8.buffer, u8.byteOffset, u8.byteLength);
    let end = -1;
    for (let i = u8.length - 22; i >= Math.max(0, u8.length - 65557); i--) if (dv.getUint32(i, true) === 0x06054b50) { end = i; break; }
    if (end < 0) return null;
    const count = dv.getUint16(end + 10, true);
    let at = dv.getUint32(end + 16, true);
    if (count === 0xffff || at === 0xffffffff) return null;
    const names = new TextDecoder("utf-8");
    const out = [];
    for (let k = 0; k < count; k++) {
      if (at + 46 > u8.length || dv.getUint32(at, true) !== 0x02014b50) return null;
      const flags = dv.getUint16(at + 8, true), method = dv.getUint16(at + 10, true);
      const packed = dv.getUint32(at + 20, true), size = dv.getUint32(at + 24, true);
      const nameLen = dv.getUint16(at + 28, true), extraLen = dv.getUint16(at + 30, true), noteLen = dv.getUint16(at + 32, true);
      const local = dv.getUint32(at + 42, true);
      const name = names.decode(u8.subarray(at + 46, at + 46 + nameLen));
      at += 46 + nameLen + extraLen + noteLen;
      if (flags & 1) return null;
      if (name.endsWith("/") || /(^|\/)__MACOSX\//.test(name)) continue;
      if (local + 30 > u8.length || dv.getUint32(local, true) !== 0x04034b50) return null;
      const start = local + 30 + dv.getUint16(local + 26, true) + dv.getUint16(local + 28, true);
      out.push({ name, method, packed, size, start });
    }
    return out;
  }

  /**
   * The shapefiles in a zip's file list: one for each `.shp`, with the `.dbf`, `.prj` and `.cpg` of the same name
   * beside it, any letter case. Each is named by its file name without the folder or extension.
   */
  function shapefilesIn(entries) {
    const by = new Map();
    for (const e of entries || []) {
      const m = /^(.*)\.(shp|dbf|prj|cpg)$/i.exec(e.name);
      if (!m) continue;
      const key = m[1].toLowerCase();
      if (!by.has(key)) by.set(key, { name: m[1].split("/").pop() });
      by.get(key)[m[2].toLowerCase()] = e;
    }
    return [...by.values()].filter(s => s.shp);
  }

  /** Whether a closed ring runs clockwise, as a shapefile's outer rings do (its holes run the other way). */
  function ringClockwise(ring) {
    let sum = 0;
    for (let i = 0; i < ring.length - 1; i++) sum += (ring[i + 1][0] - ring[i][0]) * (ring[i + 1][1] + ring[i][1]);
    return sum > 0;
  }

  function inRing(p, ring) {
    let inside = false;
    for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
      const [xi, yi] = ring[i], [xj, yj] = ring[j];
      if ((yi > p[1]) !== (yj > p[1]) && p[0] < (xj - xi) * (p[1] - yi) / (yj - yi) + xi) inside = !inside;
    }
    return inside;
  }

  /**
   * A .shp file's geometries, as GeoJSON geometries in its own coordinates, one per record (null for a null shape).
   * Points, multipoints, lines and polygons, with or without Z and M; Z is kept as a third coordinate. A polygon's
   * rings are grouped as the format says: each clockwise ring is an outer one and each hole goes in the outer ring
   * that holds it. Null where the file is not a shapefile.
   */
  function shpGeometries(buffer) {
    const dv = new DataView(buffer instanceof ArrayBuffer ? buffer : buffer.buffer, buffer.byteOffset || 0, buffer.byteLength);
    if (dv.byteLength < 100 || dv.getInt32(0, false) !== 9994) return null;
    const out = [];
    let at = 100;
    while (at + 12 <= dv.byteLength) {
      const length = dv.getInt32(at + 4, false) * 2;
      const c = at + 8;
      at = c + length;
      if (at > dv.byteLength) break;
      const type = dv.getInt32(c, true);
      const base = type % 10, z = type > 10 && type < 20;
      const pt = i => [dv.getFloat64(i, true), dv.getFloat64(i + 8, true)];
      if (type === 0) { out.push(null); continue; }
      if (base === 1) {
        const p = pt(c + 4);
        if (z) p.push(dv.getFloat64(c + 20, true));
        out.push({ type: "Point", coordinates: p });
        continue;
      }
      if (base === 8) {
        const n = dv.getInt32(c + 36, true), pts = [];
        for (let i = 0; i < n; i++) pts.push(pt(c + 40 + i * 16));
        if (z) { const zs = c + 40 + n * 16 + 16; pts.forEach((p, i) => p.push(dv.getFloat64(zs + i * 8, true))); }
        out.push(n === 1 ? { type: "Point", coordinates: pts[0] } : { type: "MultiPoint", coordinates: pts });
        continue;
      }
      if (base !== 3 && base !== 5) { out.push(null); continue; }
      const parts = dv.getInt32(c + 36, true), n = dv.getInt32(c + 40, true);
      const starts = [];
      for (let i = 0; i < parts; i++) starts.push(dv.getInt32(c + 44 + i * 4, true));
      const p0 = c + 44 + parts * 4;
      const pts = [];
      for (let i = 0; i < n; i++) pts.push(pt(p0 + i * 16));
      if (z) { const zs = p0 + n * 16 + 16; pts.forEach((p, i) => p.push(dv.getFloat64(zs + i * 8, true))); }
      const rings = starts.map((s, i) => pts.slice(s, i + 1 < starts.length ? starts[i + 1] : n)).filter(r => r.length > 1);
      if (base === 3) {
        out.push(rings.length === 1 ? { type: "LineString", coordinates: rings[0] } : { type: "MultiLineString", coordinates: rings });
        continue;
      }
      const polys = [], holes = [];
      for (const r of rings) (ringClockwise(r) ? polys.push([r]) : holes.push(r));
      for (const hole of holes) {
        const home = polys.find(p => inRing(hole[0], p[0]));
        if (home) home.push(hole); else polys.push([hole.slice().reverse()]);
      }
      // GeoJSON's outer rings run anticlockwise and its holes clockwise (RFC 7946 §3.1.6): each ring turned round.
      const turned = polys.map(p => p.map(r => r.slice().reverse()));
      out.push(turned.length === 1 ? { type: "Polygon", coordinates: turned[0] } : { type: "MultiPolygon", coordinates: turned });
    }
    return out;
  }

  /**
   * The text decoder a .dbf's code page names, from the `.cpg` beside it — UTF-8, a Windows code page by its number,
   * or an ISO 8859 part — else null, and the caller reads UTF-8 where the bytes are valid UTF-8 and Windows-1252
   * where they are not (INFERRED (ccccc)).
   */
  function dbfEncoding(cpg) {
    const s = String(cpg || "").trim();
    if (!s) return null;
    if (/^utf-?8$/i.test(s)) return "utf-8";
    const iso = /^(?:iso[-_ ]?)?8859[-_ ]?(\d{1,2})$/i.exec(s);
    if (iso) return `iso-8859-${iso[1]}`;
    const win = /(?:^|\D)(125\d)$/.exec(s);
    if (win) return `windows-${win[1]}`;
    if (/^(?:ansi|cp)?\s*874$/i.test(s)) return "windows-874";
    return null;
  }

  /**
   * A .dbf file's fields and rows: text trimmed, numbers as numbers (blank as null), logicals as true, false or null,
   * dates as `YYYY-MM-DD`. Deleted rows are kept as null so a row stays beside its shape. `decode` turns a field's
   * bytes into text. Null where the file is not a dBASE table.
   */
  function dbfTable(buffer, decode) {
    const u8 = buffer instanceof Uint8Array ? buffer : new Uint8Array(buffer);
    const dv = new DataView(u8.buffer, u8.byteOffset, u8.byteLength);
    if (u8.length < 33) return null;
    const count = dv.getUint32(4, true), headLen = dv.getUint16(8, true), rowLen = dv.getUint16(10, true);
    const fields = [];
    let offset = 1;
    for (let at = 32; at + 32 <= headLen && u8[at] !== 0x0d; at += 32) {
      const raw = u8.subarray(at, at + 11);
      const zero = raw.indexOf(0);
      const name = decode(raw.subarray(0, zero < 0 ? 11 : zero)).trim();
      const type = String.fromCharCode(u8[at + 11]), length = u8[at + 16];
      fields.push({ name: name || `field${fields.length + 1}`, type, length, offset });
      offset += length;
    }
    if (!fields.length) return null;
    const rows = [];
    for (let r = 0; r < count; r++) {
      const at = headLen + r * rowLen;
      if (at + rowLen > u8.length) break;
      if (u8[at] === 0x2a) { rows.push(null); continue; }
      const row = {};
      for (const f of fields) {
        const bytes = u8.subarray(at + f.offset, at + f.offset + f.length);
        const text = decode(bytes).replace(/\0+$/, "").trim();
        if (f.type === "N" || f.type === "F") { const n = Number(text); row[f.name] = text === "" || !Number.isFinite(n) ? null : n; }
        else if (f.type === "L") row[f.name] = /^[TtYy]$/.test(text) ? true : /^[FfNn]$/.test(text) ? false : null;
        else if (f.type === "D") row[f.name] = /^\d{8}$/.test(text) ? `${text.slice(0, 4)}-${text.slice(4, 6)}-${text.slice(6, 8)}` : null;
        else row[f.name] = text;
      }
      rows.push(row);
    }
    return { fields: fields.map(f => ({ name: f.name, type: f.type })), rows };
  }

  /**
   * What a .prj says the coordinates are: degrees (`{ degrees: true }`), Web Mercator (`{ mercator: true }`), a UTM
   * zone (`{ utm: zone, south }`) — read here — or another system by its EPSG code (`{ epsg }`) or, with none, by
   * its definition (`{ wkt }`), either of which the server's GeometryServer projects. Null where it is not WKT. The datum of degrees and UTM is taken as WGS 84's:
   * ETRS89, NAD83 and ITRF are within a metre of it (INFERRED (ddddd)).
   */
  function prjSystem(text) {
    const s = String(text || "").trim();
    if (!s) return null;
    const codes = [...s.matchAll(/AUTHORITY\s*\[\s*"EPSG"\s*,\s*"?(\d+)"?\s*\]|ID\s*\[\s*"EPSG"\s*,\s*(\d+)\s*\]/gi)];
    const last = codes.length ? Number(codes[codes.length - 1][1] || codes[codes.length - 1][2]) : null;
    const projected = /^\s*(PROJCS|PROJCRS)\b/i.test(s);
    if (!projected) return /^\s*(GEOGCS|GEOGCRS|GEODCRS)\b/i.test(s) ? { degrees: true } : null;
    if (last === 3857 || last === 102100 || last === 900913 || /Web_Mercator|Pseudo[-_ ]Mercator|Popular[ _]Visuali[sz]ation/i.test(s)) return { mercator: true };
    const name = (/^\s*PROJ\w*\s*\[\s*"([^"]*)"/i.exec(s) || [])[1] || "";
    const utm = /UTM[_ ]zone[_ ](\d{1,2})\s*([NS])?/i.exec(name);
    if (utm && /WGS|ETRS|NAD[_ ]?83|ITRF|GRS/i.test(s)) return { utm: Number(utm[1]), south: (utm[2] || "N").toUpperCase() === "S" };
    return last ? { epsg: last } : { wkt: s };
  }

  /** A geometry with each coordinate pair turned by `fn([x, y]) → [x, y]`, any third value kept. */
  function mapCoordinates(geometry, fn) {
    const walk = c => typeof c[0] === "number" ? [...fn([c[0], c[1]]), ...c.slice(2)] : c.map(walk);
    return geometry ? { type: geometry.type, coordinates: walk(geometry.coordinates) } : null;
  }

  /** Whether every coordinate of some geometries could be degrees. */
  function looksLikeDegrees(geometries) {
    let ok = true;
    for (const g of geometries) if (g) mapCoordinates(g, p => { if (Math.abs(p[0]) > 180 || Math.abs(p[1]) > 90) ok = false; return p; });
    return ok;
  }

  // ---- What Add Data writes when a reader exports a layer it added (§5.35 step 38).

  /** The formats an added layer may be exported as, less those the widget does not allow (`notAllowedExportFormat`). */
  const ADD_EXPORTS = Object.freeze(["CSV", "GeoJSON", "KML", "JSON"]);
  function addExportFormats(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    if (c.disableExport === true) return [];
    const not = new Set((Array.isArray(c.notAllowedExportFormat) ? c.notAllowedExportFormat : []).map(x => String(x).toLowerCase()));
    return ADD_EXPORTS.filter(f => !not.has(f.toLowerCase()));
  }

  /**
   * Whether an added layer may also be saved to the reader's own content (§5.35 step 75): Esri's "Item", which
   * `notAllowedExportFormat` names like the file formats (5 of 1,216 widgets refuse it) and `disableExport` takes away.
   */
  function addExportToItem(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    if (c.disableExport === true) return false;
    return !(Array.isArray(c.notAllowedExportFormat) ? c.notAllowedExportFormat : []).some(x => String(x).toLowerCase() === "item");
  }

  /**
   * Rows as CSV: a header of the fields, then each row, quoted where it must be; points get their longitude and
   * latitude as the first two columns (WGS 84 degrees). A BOM leads, so Excel reads it as UTF-8.
   */
  function featuresCsv(rows) {
    const fields = [];
    for (const r of rows) for (const k of Object.keys(r.attrs || {})) if (!fields.includes(k)) fields.push(k);
    const points = rows.length > 0 && rows.every(r => Array.isArray(r.point));
    const head = (points ? ["longitude", "latitude"] : []).concat(fields);
    const cell = v => {
      const t = v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v);
      return /[",\r\n]/.test(t) || /^[=+\-@]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t;
    };
    const lines = [head.map(cell).join(",")];
    for (const r of rows) lines.push((points ? [r.point[0], r.point[1]] : []).concat(fields.map(f => (r.attrs || {})[f])).map(cell).join(","));
    return "\uFEFF" + lines.join("\r\n") + "\r\n";
  }

  /**
   * A Basemap Gallery's own list (format §5.10; §5.35 step 39): the items `customBasemaps` names where `basemapsType`
   * is `CUSTOM` (1,650 of 2,487 galleries), in its order, each by id and the title the author gave it; null where the
   * gallery is the organisation's.
   */
  function basemapGalleryOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const listed = (Array.isArray(c.customBasemaps) ? c.customBasemaps : []).filter(e => isObject(e) && typeof e.id === "string" && /^[\w-]{1,64}$/.test(e.id));
    return { custom: c.basemapsType === "CUSTOM" && listed.length ? listed.map(e => ({ id: e.id, title: typeof e.title === "string" ? e.title.trim() : "" })) : null };
  }

  /** A My Location's choices (format §5.19): whether it follows the reader as they move, and the scale it zooms to. */
  function myLocationOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const scale = Number(c.zoomScale);
    const info = isObject(c.highlightInfo) ? c.highlightInfo : {};
    const follow = c.watchLocation === true;
    // A track (§5.35 step 35): where the widget follows the reader and names how often to record (20 of 235), a point
    // each so many feet or metres moved, or each so many seconds; the reader starts and stops it where it says
    // `manualPathTracing`, else it records while the location is shown.
    const ws = isObject(c.watchLocationSettings) ? c.watchLocationSettings : null;
    const st = ws && isObject(ws.streaming) ? ws.streaming : {};
    const every = Number(st.interval);
    const track = follow && ws ? { manual: ws.manualPathTracing === true, by: st.type === "TIME" ? "time" : "distance",
      every: Number.isFinite(every) && every > 0 ? (st.type === "TIME" ? every : every * (st.unit === "FT" ? 0.3048 : 1)) : (st.type === "TIME" ? 10 : 5) } : null;
    const timeout = Number(c.timeOut);
    const fields = (Array.isArray(c.selectedFields) ? c.selectedFields : []).filter(f => TRACK_FIELDS.includes(f));
    return { follow, scale: Number.isFinite(scale) && scale > 0 ? scale : 10000,
      accuracy: info.showLocationAccuracy !== false, start: c.defaultActivation === true,
      colour: typeof info.symbolColor === "string" && /^#[0-9a-f]{3,8}$/i.test(info.symbolColor) ? info.symbolColor : "#007ac2",
      compass: info.showCompassOrientation === true, zoom: c.zoomToLocation !== false, mark: c.highlightLocation !== false,
      timeout: Number.isFinite(timeout) && timeout > 0 ? Math.min(120, timeout) : 15, track, fields: fields.length ? fields : [...TRACK_FIELDS],
      // The track listed among the map's layers (`showRuntimeLayers`, true in 4; §5.35 step 61).
      runtime: c.showRuntimeLayers === true,
      // `TOOLBAR` (71 of 102 that name one): the buttons in one row with what they say after them, as a Draw's
      // toolbar is; `PANEL` (31), or none, the column it has had.
      toolbar: String(c.arrangement || "").toUpperCase() === "TOOLBAR" };
  }

  /** The fields a track's points have, as the widget names them (`selectedFields`, in 87 of 235). */
  // Field names, not words: written as patterns' sources so the catalogue does not take them for text to translate.
  const TRACK_FIELDS = Object.freeze(["OBJECTID", "location_timestamp", "Latitude", "Longitude", "altitude", "speed", /Orientation/.source, /Accuracy/.source, /LineID/.source]);

  /**
   * Whether a new fix is a track's next point: the first always; then once the reader has moved the distance, or the
   * time has passed, the widget names. `prev` and `next` are `{ lat, lon, at }`, `at` in milliseconds.
   */
  function trackTakes(track, prev, next) {
    if (!track || !next) return false;
    if (!prev) return true;
    if (track.by === "time") return next.at - prev.at >= track.every * 1000;
    return geodesicMetres([prev.lon, prev.lat], [next.lon, next.lat]) >= track.every;
  }

  /** A compass heading in degrees as the reader's language says the direction: one of eight, and the degrees. */
  const HEADINGS = Object.freeze(["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"]);
  function headingName(deg) {
    if (!Number.isFinite(deg)) return null;
    const d = ((deg % 360) + 360) % 360;
    return { name: HEADINGS[Math.round(d / 45) % 8], degrees: Math.round(d) % 360 };
  }

  /**
   * How much farther than a true distance a query in Web Mercator's metres must reach at these latitudes: the secant of
   * the one farthest from the equator, a little over, and no farther than at 85°, where the map ends.
   */
  function mercatorStretch(lats) {
    const most = Math.max(0, ...(Array.isArray(lats) ? lats : []).filter(Number.isFinite).map(Math.abs));
    return 1.001 / Math.cos(Math.min(most, 85) * Math.PI / 180);
  }

  /** The distance units Near Me offers: ArcGIS's query unit and metres in one (format §5.17). */
  const NEAR_UNITS = Object.freeze({
    meters: ["esriSRUnit_Meter", 1], kilometers: ["esriSRUnit_Kilometer", 1000], feet: ["esriSRUnit_Foot", 0.3048],
    miles: ["esriSRUnit_StatuteMile", 1609.344], yards: ["esriSRUnit_Yard", 0.9144],
  });

  /**
   * A Near Me's choices (format §5.17), for the map it follows: the distance and its unit — none named is kilometres
   * (INFERRED (dd)) — whether it searches the map's area instead of around a location, and each layer it searches,
   * with what it shows of each. `closest` shows only the nearest feature; `proximity` every one within reach.
   */
  /** The statistics a summary analysis may ask for, and the SQL name of each (format §5.17). */
  const NEAR_STATS = { SUM: "sum", COUNT: "count", AVG: "avg", MIN: "min", MAX: "max" };

  /**
   * A summary analysis's fields (`summaryFields`, format §5.17): each a label and an expression of parts. Every one of
   * the survey's 36 is a statistic of one field — `SUM({hectares})` in 22, `COUNT({OBJECTID})` in 14 — and one adds a
   * text after it (`+ " hectares"`). Those are read; an expression of another shape is passed over, and counted.
   */
  function nearSummaryFields(list) {
    const out = [];
    for (const sf of Array.isArray(list) ? list : []) {
      const info = isObject(sf) && isObject(sf.summaryFieldInfo) ? sf.summaryFieldInfo : {};
      const parts = Array.isArray(info.parts) ? info.parts.filter(isObject) : [];
      const [fn, open, field, close, plus, text] = parts;
      const stat = fn && fn.type === "FUNCTION" ? String(fn.exp || "").toUpperCase() : "";
      const name = field && field.type === "FIELD" ? String(field.jimuFieldName || String(field.exp || "").replace(/^\{|\}$/g, "")) : "";
      const shaped = NEAR_STATS[stat] && open && open.exp === "(" && close && close.exp === ")" && /^[A-Za-z_][A-Za-z0-9_]*$/.test(name)
        && (parts.length === 4 || (parts.length === 6 && plus.exp === "+" && text.type === "STRING"));
      if (!shaped) continue;
      const nf = isObject(info.numberFormat) ? info.numberFormat : {};
      const digits = v => (Number.isInteger(v) && v >= 0 && v <= 20 ? v : undefined);
      const format = { useGrouping: nf.useGrouping !== false };
      if (digits(nf.minimumFractionDigits) !== undefined) format.minimumFractionDigits = nf.minimumFractionDigits;
      if (digits(nf.maximumFractionDigits) !== undefined) format.maximumFractionDigits = Math.max(nf.maximumFractionDigits, format.minimumFractionDigits || 0);
      out.push({ label: typeof sf.fieldLabel === "string" && sf.fieldLabel.trim() ? sf.fieldLabel.trim() : `${stat}(${name})`, stat, field: name,
        suffix: parts.length === 6 ? String(text.exp || "").replace(/^"|"$/g, "") : "", format });
    }
    return out;
  }

  /** A summary's values worked out from the features found, where the server's statistics could not be asked for. */
  function nearSummaryOf(rows, fields) {
    return fields.map(f => {
      const values = rows.map(r => (r && isObject(r.attributes) ? r.attributes[f.field] : null)).filter(v => v !== null && v !== undefined && v !== "");
      if (f.stat === "COUNT") return values.length;
      const nums = values.map(Number).filter(Number.isFinite);
      if (!nums.length) return null;
      if (f.stat === "SUM") return nums.reduce((a, b) => a + b, 0);
      if (f.stat === "AVG") return nums.reduce((a, b) => a + b, 0) / nums.length;
      return f.stat === "MIN" ? Math.min(...nums) : Math.max(...nums);
    });
  }

  /** The `outStatistics` a summary asks the server for: one value a field, named s0, s1… */
  const nearSummaryStatistics = fields => fields.map((f, i) => ({ statisticType: NEAR_STATS[f.stat], onStatisticField: f.field, outStatisticFieldName: `s${i}` }));

  /** A summary field as the format writes it: a label, and the statistic of one field of a data source. */
  function nearSummaryEntry(stat, field, label, dataSourceId) {
    const name = `${stat}({${field}})`;
    return { fieldLabel: label || name, fieldColor: "#FFFFFF00", summaryFieldInfo: { name, parts: [{ type: "FUNCTION", exp: stat }, { type: "OPERATOR", exp: "(" },
      { type: "FIELD", exp: `{${field}}`, dataSourceId, jimuFieldName: field }, { type: "OPERATOR", exp: ")" }] } };
  }

  function nearMeOptions(widget, mapSourceId) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const infos = isObject(c.configInfo) ? c.configInfo : {};
    const info = isObject(infos[mapSourceId]) ? infos[mapSourceId] : Object.values(infos).find(isObject) || {};
    const search = isObject(info.searchSettings) ? info.searchSettings : {};
    const analysis = isObject(info.analysisSettings) ? info.analysisSettings : {};
    const general = isObject(c.generalSettings) ? c.generalSettings : {};
    const unit = NEAR_UNITS[search.distanceUnits] ? search.distanceUnits : "kilometers";
    const distance = Number(search.bufferDistance);
    const fieldName = v => (typeof v === "string" && /^[A-Za-z_][A-Za-z0-9_]*$/.test(v) ? v : "");
    const order = v => (v === "DESC" ? "DESC" : "ASC");
    const layers = (Array.isArray(analysis.layersInfo) ? analysis.layersInfo : []).filter(l => isObject(l) && isObject(l.useDataSource)).map(l => {
      const a = isObject(l.analysisInfo) ? l.analysisInfo : {};
      const sort = isObject(a.sortFeatures) ? a.sortFeatures : {};
      const group = isObject(a.groupFeatures) ? a.groupFeatures : {};
      const sub = isObject(a.subGroupFeatures) ? a.subGroupFeatures : {};
      // Sorted by a field where the layer does not sort by distance (624 of 4,812, a field named in all of them);
      // grouped by a field where grouping is on (320), and each group by a second field where one is named (31).
      const sortField = a.sortFeaturesByDistance === false ? fieldName(sort.sortFeaturesByField) : "";
      const groupField = a.groupFeaturesEnabled === true ? fieldName(group.groupFeaturesByField) : "";
      const subField = groupField && a.subGroupFeaturesEnabled === true ? fieldName(sub.subGroupFeaturesByField) : "";
      const type = a.analysisType === "closest" ? "closest" : a.analysisType === "summary" ? "summary" : "proximity";
      // The data source a layer's results are, for other widgets to read (step 51): named after the widget, the
      // analysis' kind and its id, as every one of the corpus' 5,953 Near Me outputs is.
      const output = typeof a.analysisId === "string" && /^[\w-]+$/.test(a.analysisId) && widget && widget.id
        ? `${widget.id}_output_${/^(closest|summary|proximity)$/.test(a.analysisType) ? a.analysisType : "proximity"}_${a.analysisId}` : "";
      return { output, label: String(l.label || ""), use: l.useDataSource, type, summary: type === "summary" ? nearSummaryFields(a.summaryFields) : [],
        displayField: typeof a.displayField === "string" ? a.displayField : "", count: a.displayFeatureCount !== false,
        approx: a.includeApproxDistance === true || a.analysisType === "closest", open: a.expandOnOpen === true,
        byDistance: a.sortFeaturesByDistance !== false, highlight: a.highlightResultsOnMap !== false,
        // The fields a layer's results are downloaded with (`fieldsToExport`, named in 5,931 of 6,336), the distance
        // among them as Esri's `esriCTApproxDistance` (1,536) — §5.35 step 33.
        exportFields: (Array.isArray(a.fieldsToExport) ? a.fieldsToExport : []).filter(f => typeof f === "string" && f.trim()).map(f => f.trim()),
        colour: typeof a.highlightColorOnMap === "string" && /^#[0-9a-f]{3,8}$|^rgba?\(/i.test(a.highlightColorOnMap) ? a.highlightColorOnMap : "#f507f5",
        sort: sortField ? { field: sortField, order: order(sort.sortFeaturesOrder) } : null,
        group: groupField ? { field: groupField, order: order(group.groupFeaturesOrder), byCount: group.sortGroupsByCount === true,
          none: typeof group.noValueGroupLabel === "string" ? group.noValueGroupLabel.trim() : "",
          sub: subField ? { field: subField, order: order(sub.subGroupFeaturesOrder), byCount: sub.sortSubGroupsByCount === true,
            none: typeof sub.noValueSubGroupLabel === "string" ? sub.noValueSubGroupLabel.trim() : "" } : null } : null };
    });
    // The location's tools (`sketchTools`, format §5.17): a point unless the widget turns it off, a line and an area
    // where it turns them on (906 and 975 of 1,787); and the one chosen when the widget opens (`point` in 322).
    const sketch = isObject(search.sketchTools) ? search.sketchTools : {};
    const tools = [["point", sketch.showPoint !== false], ["polyline", sketch.showPolyline === true], ["polygon", sketch.showPolygon === true]]
      .filter(([, on]) => on).map(([k]) => k);
    const opening = typeof search.activeToolWhenWidgetOpens === "string" && tools.includes(search.activeToolWhenWidgetOpens) ? search.activeToolWhenWidgetOpens : "";
    return { heading: typeof search.headingLabel === "string" ? search.headingLabel : "", unit,
      distance: Number.isFinite(distance) && distance > 0 ? distance : 0, area: search.searchByActiveMapArea === true,
      changeDistance: search.showDistanceSettings !== false, layers, tools, opening,
      // An address typed to search from (`showInputAddress`, 1,468 of 1,827), answered by the organisation's geocoder.
      address: search.showInputAddress === true,
      // Run from the records the page's address selects (`urlParametersEnabled`, §5.35 step 76): on in 911 of the
      // survey's 1,626, off in 337, unnamed in 378 — unnamed is off (INFERRED (kkkkkkk)).
      fromUrl: general.urlParametersEnabled === true,
      // The results stay when the widget is closed, and are searched again when it opens (`keepResultsWhenClosed`,
      // Portal's default on where the widget says nothing).
      keep: general.keepResultsWhenClosed !== false,
      noResults: typeof general.noResultsFoundText === "string" ? general.noResultsFoundText : "",
      prompt: typeof general.promptTextMessage === "string" ? general.promptTextMessage : "",
      // The search area's symbol (`searchAreaSymbol`, 1,060 of 1,212), the colour of what the reader draws as the
      // location (`highlightColor`, Portal's *Sketch color*, all 1,212; INFERRED (ccccccc)), and the author's text
      // styles for the prompt and the no-results message (§5.35 step 64).
      areaStyle: nearAreaStyle(general.searchAreaSymbol), sketch: nearSketchColour(general.highlightColor),
      promptStyle: nearTextStyle(general.promptTextMsgStyleSettings), noneStyle: nearTextStyle(general.noResultMsgStyleSettings) };
  }

  /**
   * The records a page's address selects (Portal's `data_s` URL parameter, §5.35 step 76): after the hash mark,
   * `data_s=<id|where|geometry>:<data source>:<condition>`, several separated by commas — ids joined by `+`, a where
   * clause, or a geometry's JSON. Those not understood are left out.
   */
  function urlSelections(hash) {
    const m = /(?:^|[#&?])data_s=([^&]*)/.exec(String(hash || ""));
    if (!m) return [];
    let text;
    try { text = decodeURIComponent(m[1].replace(/\+/g, "%2B")); } catch { return []; }
    const out = [];
    for (const part of text.split(/,(?=(?:id|where|geometry):)/)) {
      const p = /^(id|where|geometry):([\w-]+):([\s\S]+)$/.exec(part.trim());
      if (!p) continue;
      const [, type, ds, rest] = p;
      if (type === "id") {
        const ids = rest.split("+").map(x => x.trim()).filter(x => /^-?\d+$/.test(x)).map(Number);
        if (ids.length) out.push({ type, ds, ids });
      } else if (type === "where") out.push({ type, ds, where: rest });
      else {
        let g = null;
        try { g = JSON.parse(rest); } catch { g = null; }
        const kind = !isObject(g) ? "" : "x" in g ? "esriGeometryPoint" : Array.isArray(g.points) ? "esriGeometryMultipoint"
          : Array.isArray(g.paths) ? "esriGeometryPolyline" : Array.isArray(g.rings) ? "esriGeometryPolygon" : "xmin" in g ? "esriGeometryEnvelope" : "";
        if (kind) out.push({ type, ds, geometry: g, geometryType: kind });
      }
    }
    return out;
  }

  /**
   * The layer a `data_s` data source names: its id as the page's own, or as a map's view of it — Portal puts the map
   * widget's id first (`widget_1-dataSource_1-…-layer-2`). Null where it is no layer of the page's.
   */
  function urlSelectionUse(model, ds) {
    for (const id of [ds, String(ds).replace(/^widget_[A-Za-z0-9]+-/, "")]) {
      const use = { dataSourceId: id, mainDataSourceId: id };
      const s = layerSource(model, use);
      if (s && !outputSources(model).has(id)) return use;
    }
    return null;
  }

  /**
   * Portal's other address parameters (Esri's "Use URL parameters" page, read 2026-12-24; ADR-361 §5.35 step 82),
   * from the query string `search` and the fragment `hash`: `views` (a section's view by id), `dlg` (a window to open)
   * with `disable_window_focus`, `data_filter` (`ds:where`, several by commas; a where clause written whole),
   * `zoom_to_selection` (true zooms to what `data_s` selects, false pans), and each widget's own after `#`
   * (`#widget_1=center:x,y,wkid,scale:n` — a map's `center`, `scale`, `level`, `rotation` and `marker`, a Search's
   * `text`). Each value is checked against what it is for and left out otherwise.
   */
  function urlParameters(search, hash) {
    const q = new URLSearchParams(String(search || "").replace(/^\?/, ""));
    const num = v => { const n = Number(v); return Number.isFinite(n) ? n : null; };
    const out = { views: [], dialog: "", dialogFocus: true, filters: [], zoomToSelection: null, widgets: {}, printPreview: false, block: "" };
    out.printPreview = /^(true|1)$/i.test((q.get("print_preview") || "").trim());
    // `block_id`: a block of a layout, `<layout>_<its item>`, opened — scrolled to — when the page opens (step 87).
    const blk = (q.get("block_id") || "").trim();
    out.block = /^[\w-]{3,160}$/.test(blk) ? blk : "";
    const json = v => { try { return JSON.parse(v); } catch { return undefined; } };
    const wkidOf = sr => (isObject(sr) && Number.isFinite(Number(sr.latestWkid || sr.wkid)) ? Math.round(Number(sr.latestWkid || sr.wkid)) : 4326);
    const ident = v => typeof v === "string" && /^[\w.-]{1,200}$/.test(v);
    for (const v of (q.get("views") || "").split(",")) if (/^[\w-]{1,80}$/.test(v.trim())) out.views.push(v.trim());
    const dlg = (q.get("dlg") || "").trim();
    if (/^[\w-]{1,80}$/.test(dlg)) out.dialog = dlg;
    out.dialogFocus = !/^(true|1)$/i.test((q.get("disable_window_focus") || "").trim());
    // `ds:where` parts, split at a comma that starts the next `ds:` — a where clause may hold commas of its own.
    const df = q.get("data_filter") || "";
    for (const part of df.replace(/^\[|\]$/g, "").split(/,(?=[\w-]+:)/)) {
      const m = /^([\w-]+):([\s\S]+)$/.exec(part.trim());
      if (m && m[2].trim()) out.filters.push({ ds: m[1], where: m[2].trim() });
    }
    const hashParts = String(hash || "").replace(/^#/, "").split("&");
    const zt = [q.get("zoom_to_selection"), ...hashParts.filter(x => /^zoom_to_selection=/.test(x)).map(x => x.split("=")[1])].find(v => v !== null && v !== undefined);
    if (/^(true|1)$/i.test(String(zt || ""))) out.zoomToSelection = true; else if (/^(false|0)$/i.test(String(zt || ""))) out.zoomToSelection = false;
    const own = new Set(["page", "view", "mode", "data_s", "zoom_to_selection", "draft", "locale"]);
    for (const part of hashParts) {
      const m = /^([\w-]+)=(.*)$/.exec(part);
      if (!m || own.has(m[1])) continue;
      const w = {};
      // The widget's parameters are joined by commas; a value's own commas are written %2C, so the split comes first.
      for (const kv of m[2].split(",")) {
        const p = /^(\w+):(.*)$/.exec(kv);
        if (!p) continue;
        let v;
        try { v = decodeURIComponent(p[2]); } catch { continue; }
        if (p[1] === "center") {
          const c = v.split(",").map(num);
          if (c.length >= 2 && c[0] !== null && c[1] !== null) w.center = { x: c[0], y: c[1], wkid: c[2] ? Math.round(c[2]) : 4326 };
        } else if (p[1] === "scale" && num(v) > 0) w.scale = num(v);
        else if (p[1] === "level" && num(v) !== null && num(v) >= 0 && num(v) <= 24) w.level = num(v);
        else if (p[1] === "rotation" && num(v) !== null) w.rotation = num(v);
        else if (p[1] === "marker") {
          const [xy, wkid, title, label] = v.split(";");
          const c = String(xy || "").split(",").map(num);
          if (c.length >= 2 && c[0] !== null && c[1] !== null) w.marker = { x: c[0], y: c[1], wkid: num(wkid) ? Math.round(num(wkid)) : 4326, title: title || "", label: label || "" };
        } else if (p[1] === "text" && v.trim()) w.text = v.trim().slice(0, 200);
        // Step 87: a map's whole `viewpoint`, which its center, scale and rotation override; `layer_visibility`, data
        // source -> layer -> shown; `active_datasource_id`, the web map or scene it opens on.
        else if (p[1] === "viewpoint") {
          const vp = json(v);
          if (!isObject(vp)) continue;
          const g = isObject(vp.targetGeometry) ? vp.targetGeometry : {};
          const at = {};
          if ([g.x, g.y].every(Number.isFinite)) at.center = { x: g.x, y: g.y, wkid: wkidOf(g.spatialReference) };
          else if ([g.xmin, g.ymin, g.xmax, g.ymax].every(Number.isFinite)) at.extent = { xmin: g.xmin, ymin: g.ymin, xmax: g.xmax, ymax: g.ymax, wkid: wkidOf(g.spatialReference) };
          if (num(vp.scale) > 0) at.scale = num(vp.scale);
          if (num(vp.rotation) !== null) at.rotation = num(vp.rotation);
          if (Object.keys(at).length) w.viewpoint = at;
          // On a scene the whole viewpoint is taken, its camera with it (step 90).
          if (isObject(vp.camera) || Object.keys(at).length) w.sceneViewpoint = vp;
        } else if (p[1] === "layer_visibility") {
          const lv = json(v);
          if (!isObject(lv)) continue;
          const shown = {};
          for (const [ds, layers] of Object.entries(lv)) {
            if (!ident(ds) || !isObject(layers)) continue;
            for (const [layer, on] of Object.entries(layers)) if (ident(layer) && typeof on === "boolean") (shown[ds] = shown[ds] || {})[layer] = on;
          }
          if (Object.keys(shown).length) w.layerVisibility = shown;
        } else if (p[1] === "active_datasource_id" && ident(v.trim())) w.activeDataSource = v.trim();
        // A Filter widget's `filters`: each item by its name, its clauses' answers by index.
        else if (p[1] === "filters") {
          const items = json(v);
          if (!Array.isArray(items)) continue;
          const got = items.filter(x => isObject(x) && typeof x.name === "string" && x.name.trim()).slice(0, 50).map(x => ({ name: x.name.trim(),
            clauses: (Array.isArray(x.clauses) ? x.clauses : []).filter(c => isObject(c) && Number.isInteger(c.index) && c.index >= 0)
              .map(c => ({ index: c.index, values: Array.isArray(c.values) ? c.values : [c.values] })) }));
          if (got.length) w.filters = got;
        // A Search's `search_status`: the sources ticked, or the text searched and its source.
        } else if (p[1] === "search_status") {
          const st = json(v);
          if (!isObject(st)) continue;
          const status = {};
          if (Array.isArray(st.enabledList)) status.sources = st.enabledList.filter(ident);
          if (typeof st.text === "string" && st.text.trim()) status.text = st.text.trim().slice(0, 200);
          if (isObject(st.status) && ident(st.status.configId)) status.source = st.status.configId;
          if (Object.keys(status).length) w.searchStatus = status;
        }
      }
      if (Object.keys(w).length) out.widgets[m[1]] = w;
    }
    return out;
  }

  /**
   * The output an address's selection names (`data_s` on a Query's or a Near Me's results, step 78), with or without
   * the `widget_X-` its reader puts before it; "" where it names no output.
   */
  function urlSelectionOutput(model, ds) {
    for (const id of [ds, String(ds).replace(/^widget_[A-Za-z0-9]+-/, "")]) if (outputSources(model).has(String(id))) return String(id);
    return "";
  }

  /** An esriSFS as a fill and a border: its colours with their alpha, its border's width and dashes. */
  function nearAreaStyle(sym) {
    if (!isObject(sym) || sym.type !== "esriSFS") return null;
    const rgba = c => isObject(c) && [c.r, c.g, c.b].every(Number.isFinite)
      ? `rgba(${c.r},${c.g},${c.b},${Number.isFinite(c.a) ? Math.max(0, Math.min(1, c.a)) : 1})`
      : Array.isArray(c) && c.length >= 3 ? `rgba(${c[0]},${c[1]},${c[2]},${c.length > 3 ? Math.max(0, Math.min(1, c[3] / 255)) : 1})` : null;
    const line = isObject(sym.outline) ? sym.outline : {};
    const width = Number(line.width);
    return { fill: rgba(sym.color), stroke: rgba(line.color), width: Number.isFinite(width) ? Math.max(0, Math.min(8, width * 4 / 3)) : 2,
      dash: /Dash|Dot/.test(String(line.style || "")) ? [6, 4] : null };
  }

  /** The sketch colour, where it can be seen: a transparent one (73 widgets) leaves the page's own. */
  function nearSketchColour(c) {
    if (typeof c !== "string" || !/^#[0-9a-f]{3}([0-9a-f]{3})?$|^rgba?\(/i.test(c.trim())) return null;
    const m = c.replace(/\s/g, "").match(/^rgba\([^,]+,[^,]+,[^,]+,([\d.]+)\)$/i);
    return m && Number(m[1]) === 0 ? null : c.trim();
  }

  /**
   * An author's text style, where it says something of its own: bold, italic, underline, strike, a size other than
   * the builder's 12 px, a colour that is not the theme's. The face is the page's (INFERRED (ddddddd)).
   */
  function nearTextStyle(s) {
    if (!isObject(s)) return "";
    const css = [];
    if (s.fontBold === true) css.push("font-weight:700");
    if (s.fontItalic === true) css.push("font-style:italic");
    const deco = [s.fontUnderline === true ? "underline" : "", s.fontStrike === true ? "line-through" : ""].filter(Boolean).join(" ");
    if (deco) css.push(`text-decoration:${deco}`);
    const size = /^(\d{1,2})px$/.exec(String(s.fontSize || ""));
    if (size && size[1] !== "12" && Number(size[1]) >= 10 && Number(size[1]) <= 40) css.push(`font-size:${size[1]}px`);
    // A theme colour by its name (`var(--black)`, the builder's own default) is the page's colour of that name, as
    // the experience draws its theme (minor finding, review 29): before, it was refused and the prompt drew in grey.
    if (typeof s.fontColor === "string" && /^#[0-9a-f]{3,8}$|^rgba?\([\d\s.,%]+\)$|^var\(--[a-z][a-z0-9-]{0,40}\)$/i.test(s.fontColor.trim())) css.push(`color:${s.fontColor.trim()}`);
    return css.join(";");
  }

  /** Two values of a field in order: numbers as numbers, the rest as text in the reader's collation; none last. */
  function nearCompare(a, b, order) {
    const none = v => v === null || v === undefined || v === "";
    if (none(a) || none(b)) return none(a) && none(b) ? 0 : none(a) ? 1 : -1;
    const by = typeof a === "number" && typeof b === "number" ? a - b : String(a).localeCompare(String(b), undefined, { numeric: true, sensitivity: "base" });
    return order === "DESC" ? -by : by;
  }

  /**
   * What a Near Me found on one layer, nearest first where it sorts by distance, else by the field it names
   * (`sortFeatures`), else as the server answered; `closest` keeps only the nearest. Each row's `attributes` hold the
   * fields sorted by.
   */
  function nearSorted(found, layer) {
    const list = (Array.isArray(found) ? found : []).filter(f => isObject(f) && Number.isFinite(f.distance));
    let sorted = list;
    if (!layer || layer.byDistance !== false) sorted = [...list].sort((a, b) => a.distance - b.distance);
    else if (layer.sort) sorted = [...list].sort((a, b) => nearCompare((a.attributes || {})[layer.sort.field], (b.attributes || {})[layer.sort.field], layer.sort.order));
    return layer && layer.type === "closest" ? sorted.slice(0, 1) : sorted;
  }

  /**
   * A layer's rows in the groups it names (`groupFeatures`): each `{ value, label, rows, groups }`, by the field's
   * value in its order, or the largest first where it sorts groups by count; a row with no value in the group the
   * author names for none, else in one labelled null for the page to name. A second field groups each group again.
   * Null where the layer does not group.
   */
  function nearGroups(rows, group) {
    if (!group || !group.field) return null;
    const out = new Map();
    for (const r of Array.isArray(rows) ? rows : []) {
      const v = ((r && r.attributes) || {})[group.field];
      const key = v === null || v === undefined || v === "" ? null : v;
      if (!out.has(key)) out.set(key, []);
      out.get(key).push(r);
    }
    const list = [...out.entries()].map(([value, rs]) => ({ value, label: value === null ? (group.none || null) : String(value), rows: rs }));
    // By count, the largest first whatever the order says (INFERRED (jjjj)); else by value in the order.
    list.sort((a, b) => (group.byCount ? b.rows.length - a.rows.length || nearCompare(a.value, b.value, "ASC") : nearCompare(a.value, b.value, group.order)));
    for (const g of list) g.groups = group.sub ? nearGroups(g.rows, group.sub) : null;
    return list;
  }

  /**
   * The drawing tools Studio draws with, in the order Portal lists them (format §5.16). The first five are what a
   * widget listing none of them offers, as before freehand and text were drawn.
   */
  const DRAW_TOOLS = Object.freeze(["point", "polyline", "polygon", "rectangle", "circle", "freehandPolyline", "freehandPolygon", "text"]);
  const DRAW_FIRST = Object.freeze(DRAW_TOOLS.slice(0, 5));
  // A Draw's `arrangement` values. Capitalised here rather than written so, because the page's word list would take a
  // written "Toolbar" for a word to translate, and these are values compared, never shown.
  const DRAW_ARRANGE = Object.freeze(Object.fromEntries(["panel", "toolbar"].map(k => [k, k.charAt(0).toUpperCase() + k.slice(1)])));

  /**
   * The units a drawing's measurement may be given in, by its kind, in the order offered (`measurementsUnitsInfos`'
   * `value`s, format §5.16): a point's place in decimal degrees or degrees, minutes and seconds, a line's length, an
   * area's size. The names are the ones dashboard-core's LENGTH_UNITS and AREA_UNITS take.
   */
  const DRAW_UNITS = Object.freeze({
    Point: ["dd", "dms"],
    Polyline: ["meters", "kilometers", "feet", "yards", "miles", "nautical-miles"],
    Polygon: ["square-meters", "square-kilometers", "hectares", "acres", "square-feet", "square-yards", "square-miles"],
  });

  /** An Experience Builder colour, [r, g, b, a] with a from 0 to 1, as CSS; `fallback` where it is not one. */
  function rgbaCss(v, fallback) {
    if (!Array.isArray(v) || v.length < 3 || !v.slice(0, 3).every(n => Number.isFinite(Number(n)))) return fallback;
    const [r, g, b] = v.slice(0, 3).map(n => Math.max(0, Math.min(255, Math.round(Number(n)))));
    const a = Number.isFinite(Number(v[3])) ? Math.max(0, Math.min(1, Number(v[3]))) : 1;
    return `rgba(${r},${g},${b},${a})`;
  }

  /**
   * A number as a reader typed it, in the page's language (`locale`): where both marks are, the last is the decimal
   * one; a mark written more than once between threes of digits is grouping ("1,000,000" in either language); one mark
   * is the language's decimal mark, or grouping where it is the other mark before three digits ("1,250" in English,
   * "1.250" in Turkish), else a decimal mark still, as a reader who types "12,5" means. Arabic-Indic and Persian
   * digits are digits, and their decimal and grouping signs are marks. Digits with at most one decimal point and
   * nothing else: Number() would also take "0x10" as 16 and "1e3" as 1000, which no reader means. `value` is NaN for
   * what is not a number; `reread` says whether a mark that could have been read the other way was (ux reviews 16–20;
   * moved here from the builder so a Query, a Filter and a Select read numbers as the builder does).
   */
  function typedNumber(text, locale) {
    let v = String(text == null ? "" : text).trim().replace(/[\u2212]/g, "-").replace(/\s/g, "")
      .replace(/[\u0660-\u0669]/g, ch => String(ch.charCodeAt(0) - 0x0660)).replace(/[\u06F0-\u06F9]/g, ch => String(ch.charCodeAt(0) - 0x06F0));
    let dec = null;
    try { dec = /[,.]/.exec((1.5).toLocaleString(locale || undefined)); } catch { dec = null; }
    const mark = dec ? dec[0] : ".", other = mark === "." ? "," : ".";
    v = v.replace(/\u066B/g, mark).replace(/\u066C/g, "");
    const c = v.lastIndexOf(","), d = v.lastIndexOf(".");
    const grouped = m => new RegExp(`^-?\\d{1,3}(\\${m}\\d{3}){2,}$`).test(v);
    let reread = true;
    if (c >= 0 && d >= 0) v = c > d ? v.replace(/\./g, "").replace(",", ".") : v.replace(/,/g, "");
    else if (grouped(",") || grouped(".")) v = v.replace(/[,.]/g, "");
    else if (v.includes(other) && new RegExp(`^-?\\d{1,3}(\\${other}\\d{3})+$`).test(v)) v = v.split(other).join("");
    else { reread = v.includes(other); v = v.replace(/,/g, "."); }
    return { value: /^-?(\d+\.?\d*|\.\d+)$/.test(v) ? Number(v) : NaN, reread };
  }

  /** A Draw's choices (format §5.16): the tools it lists that Studio has, the first five when it lists none of them;
   * whether a tool stays on after a drawing — `continuous`, the only mode the survey showed, and any other read as one
   * drawing at a time (INFERRED (cc)); whether each drawing is measured, in which units and to how many decimals, and
   * how its label is drawn on the map (`measurementsInfo`); and whether the tools are a `Toolbar` rather than a panel.
   * A kind's units are the ones the widget switches on (`activated`, or `actived` as 4,452 entries spell it), the
   * first of them chosen; none switched on, a length or an area takes the metric unit its size suits, and a point its
   * degrees. The decimals not given are 5 for a point and 3 for a line and an area, as 1,806 of 2,156 widgets set them.
   */
  function drawOptions(widget, model = null) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const listed = (Array.isArray(c.drawingTools) ? c.drawingTools : []).map(String).filter(x => DRAW_TOOLS.includes(x));
    const mi = isObject(c.measurementsInfo) ? c.measurementsInfo : {};
    const dp = isObject(mi.decimalPlaces) ? mi.decimalPlaces : {};
    const places = (v, dflt) => { const n = Number(v); return Number.isInteger(n) && n >= 0 && n <= 10 ? n : dflt; };
    const units = { Point: [], Polyline: [], Polygon: [] };
    for (const u of Array.isArray(c.measurementsUnitsInfos) ? c.measurementsUnitsInfos : []) {
      if (!isObject(u) || !DRAW_UNITS[u.type]) continue;
      const on = u.activated !== undefined ? u.activated === true : u.actived === true;
      const value = String(u.value || "");
      if (on && DRAW_UNITS[u.type].includes(value) && !units[u.type].includes(value)) units[u.type].push(value);
    }
    const size = Number(mi.fontsSize), halo = Number(mi.haloSize);
    // `drawOptions` (§5.35 step 29): snapping to the map's features and the measurement shown while drawing are offered
    // where the widget switches them on, on at first where its `default…` says so; `Prescriptive` snapping fixes both
    // at those defaults rather than letting the reader change them (80 of 1,058). A widget writing no `drawOptions`
    // (1,152 of 2,229, all older) offers neither, nor a file in or out (INFERRED (vvvv)).
    const d = isObject(c.drawOptions) ? c.drawOptions : {};
    const fixed = /^prescriptive$/i.test(String(d.snappingMode || ""));
    const offer = (on, start) => d[on] === true ? { on: d[start] === true, fixed } : null;
    return { tools: listed.length ? DRAW_TOOLS.filter(x => listed.includes(x)) : [...DRAW_FIRST],
      snap: offer("featureToFeatureEnabled", "defaultFeatureToFeatureEnabled"),
      tip: offer("tooltipEnabled", "defaultTooltipEnabled"),
      // Step 54: each segment's length on a line or an area (`segmentLabelEnabled`, 6 of 218 writing it); the layers
      // snapped to, named one by one (`defaultSnappingLayers`, a list in 125 of 375) — the map's layers they name, as
      // Edit's `defaultSnapLayers` are read; the reader's own drawings are snapped to whatever the list says
      // (INFERRED (oooooo)); and whether the drawings are listed among the map's layers (`layerListMode`, `show` in 180
      // of 535).
      segments: offer("segmentLabelEnabled", "defaultSegmentLabelEnabled"),
      // Step 55: a grid to draw on and snap to (`gridEnabled`, 279 of 372), and guides straight on from the last side
      // and at right angles to it (`geometryGuidesEnabled`, 292 of 372).
      grid: offer("gridEnabled", "defaultGridEnabled"),
      guides: offer("geometryGuidesEnabled", "defaultGeometryGuidesEnabled"),
      snapLayers: model ? (Array.isArray(d.defaultSnappingLayers) ? d.defaultSnappingLayers : []).filter(x => typeof x === "string" && !/jimu-draw/.test(x))
        .map(id => opLayerOf(model, { dataSourceId: id, mainDataSourceId: id })).filter(Boolean).map(String) : [],
      listed: c.layerListMode === "show",
      importing: d.enableImport === true, exporting: d.enableExport === true,
      continuous: c.drawMode === undefined || c.drawMode === "continuous",
      measure: mi.enableMeasurements === true,
      units,
      decimals: { point: places(dp.point, 5), line: places(dp.line, 3), area: places(dp.area, 3) },
      label: { size: Number.isFinite(size) && size >= 6 && size <= 48 ? size : 12, colour: rgbaCss(mi.fontsColor, "rgba(0,0,0,1)"),
        halo: rgbaCss(mi.haloColor, "rgba(255,255,255,1)"), haloSize: Number.isFinite(halo) && halo >= 0 && halo <= 10 ? halo : 2 },
      toolbar: c.arrangement === DRAW_ARRANGE.toolbar };
  }

  /**
   * The segments of a line, or of an area's outer ring, each as `{ mid, a, b }` — its two ends and its middle — for a
   * Draw's segment labels (§5.35 step 54). A ring's closing segment is one of them; a segment of no length is not.
   */
  function drawSegments(coords, ring) {
    const pts = Array.isArray(coords) ? coords.filter(p => Array.isArray(p) && p.length >= 2 && p.every(Number.isFinite)) : [];
    const out = [];
    const last = ring && pts.length > 1 && pts[0][0] === pts[pts.length - 1][0] && pts[0][1] === pts[pts.length - 1][1] ? pts.length - 1 : pts.length;
    for (let i = 0; i + 1 < pts.length && i < last; i++) {
      const a = pts[i], b = pts[i + 1];
      if (a[0] === b[0] && a[1] === b[1]) continue;
      out.push({ a, b, mid: [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2] });
    }
    return out;
  }

  /**
   * A grid's step for a map at `resolution` map units a pixel (§5.35 step 55): 1, 2 or 5 times a power of ten, the
   * smallest at least `minPixels` apart on the screen.
   */
  function gridStep(resolution, minPixels = 32) {
    if (!(resolution > 0)) return 0;
    const want = resolution * minPixels, p = Math.pow(10, Math.floor(Math.log10(want)));
    return [1, 2, 5, 10].map(m => m * p).find(v => v >= want * (1 - 1e-9));
  }

  /**
   * Where a guide takes the pointer (§5.35 step 55): the nearest point on a line through the last corner `last` —
   * straight on from the side before it (`prev` to `last`), or at a right angle to that side — when the pointer `at`
   * is within `tolerance` of it, as `{ at, from, dir }`; null where none is near or there is no side yet.
   */
  function guidePoint(prev, last, at, tolerance) {
    if (!prev || !last || !at) return null;
    const dx = last[0] - prev[0], dy = last[1] - prev[1], len = Math.hypot(dx, dy);
    if (!(len > 0)) return null;
    let best = null;
    for (const dir of [[dx / len, dy / len], [-dy / len, dx / len]]) {
      const t = (at[0] - last[0]) * dir[0] + (at[1] - last[1]) * dir[1];
      const p = [last[0] + t * dir[0], last[1] + t * dir[1]];
      const d = Math.hypot(at[0] - p[0], at[1] - p[1]);
      if (d <= tolerance && (!best || d < best.d) && Math.abs(t) > tolerance) best = { at: p, from: last, dir, d };
    }
    return best && { at: best.at, from: best.from, dir: best.dir };
  }

  /**
   * A Draw's measurement settings as the builder writes them (§5.35 step 54): the units switched on for each kind,
   * in the order the widget already lists them and then `DRAW_UNITS`' order, each written `actived` as Experience
   * Builder writes it now (`activated`, the older spelling, is dropped so the two cannot disagree).
   */
  function drawUnitInfos(existing, on) {
    const list = (Array.isArray(existing) ? existing : []).filter(u => isObject(u) && DRAW_UNITS[u.type] && DRAW_UNITS[u.type].includes(String(u.value)));
    const out = [];
    for (const type of Object.keys(DRAW_UNITS)) {
      const mine = list.filter(u => u.type === type).map(u => String(u.value));
      for (const v of [...mine, ...DRAW_UNITS[type].filter(v => !mine.includes(v))]) {
        if (out.some(u => u.type === type && u.value === v)) continue;
        const old = list.find(u => u.type === type && String(u.value) === v) || {};
        const { activated, ...rest } = old;
        out.push({ ...rest, type, value: v, actived: !!(on[type] && on[type].includes(v)) });
      }
    }
    return out;
  }

  /** The widths a drawing's outline may take, in pixels, and the fills an area may take, as opacities (§5.35 step 29). */
  const DRAW_WIDTHS = Object.freeze([1, 2, 4, 6]);
  const DRAW_FILLS = Object.freeze([0, 0.15, 0.45]);
  const DRAW_SHAPES = Object.freeze(["circle", "square", "triangle"]);

  /**
   * What a drawing read from a file keeps (§5.35 step 29): its kind, from its own `kind` where that names a tool that
   * draws its geometry, else from the geometry; a colour written `#rrggbb`; a width, a fill and a point's shape from
   * the ones offered, the nearest width where another is written; and a text's words, at most 200 of its characters.
   * `null` for a geometry Draw does not draw, or a text with no words.
   */
  function drawingFromFile(props, type) {
    const p = isObject(props) ? props : {};
    const base = { Point: "point", LineString: "polyline", Polygon: "polygon" }[type];
    if (!base) return null;
    const fits = { point: "Point", text: "Point", polyline: "LineString", freehandPolyline: "LineString",
      polygon: "Polygon", rectangle: "Polygon", circle: "Polygon", freehandPolygon: "Polygon" };
    const kind = fits[p.kind] === type ? p.kind : base;
    const text = kind === "text" ? String(p.text == null ? "" : p.text).trim().slice(0, 200) : "";
    if (kind === "text" && !text) return null;
    const w = p.width == null ? NaN : Number(p.width);
    const width = Number.isFinite(w) ? DRAW_WIDTHS.reduce((a, b) => Math.abs(b - w) < Math.abs(a - w) ? b : a) : 2;
    const f = p.fill == null ? NaN : Number(p.fill);
    return { kind, colour: /^#[0-9a-f]{6}$/i.test(String(p.colour || "")) ? String(p.colour).toLowerCase() : "#00796b",
      width, fill: DRAW_FILLS.includes(f) ? f : 0.15, shape: DRAW_SHAPES.includes(p.shape) ? p.shape : "circle", ...(text ? { text } : {}) };
  }

  /**
   * A point's place in the unit a Draw measures it in: decimal degrees as `41.01234° N, 28.97654° E`, or degrees,
   * minutes and seconds as `41° 0′ 44.4″ N, 28° 58′ 35.5″ E` with at most two decimals of a second. The hemisphere
   * letters are left for the page to translate as words are.
   */
  function drawPointText(lonLat, unit, decimals, locale) {
    const [lon, lat] = Array.isArray(lonLat) ? lonLat.map(Number) : [NaN, NaN];
    if (!Number.isFinite(lon) || !Number.isFinite(lat)) return "";
    const d = Number.isInteger(decimals) && decimals >= 0 && decimals <= 10 ? decimals : 5;
    const side = (v, pos, neg) => (v < 0 ? neg : pos);
    if (unit === "dms") {
      const digits = Math.min(2, d);
      const dms = v => {
        const a = Math.abs(v);
        let deg = Math.floor(a), min = Math.floor((a - deg) * 60);
        let sec = Number(((a - deg - min / 60) * 3600).toFixed(digits));
        if (sec >= 60) { sec = 0; min += 1; }
        if (min >= 60) { min = 0; deg += 1; }
        return `${deg.toLocaleString(locale)}° ${min.toLocaleString(locale)}′ ${sec.toLocaleString(locale, { maximumFractionDigits: digits })}″`;
      };
      return `${dms(lat)} ${side(lat, "N", "S")}, ${dms(lon)} ${side(lon, "E", "W")}`;
    }
    const f = v => Math.abs(v).toLocaleString(locale, { minimumFractionDigits: d, maximumFractionDigits: d });
    return `${f(lat)}° ${side(lat, "N", "S")}, ${f(lon)}° ${side(lon, "E", "W")}`;
  }

  /** The page layouts and file formats this server's print service writes (PrintEndpoints, ADR-265). */
  const PRINT_LAYOUTS = Object.freeze(["A3 Landscape", "A3 Portrait", "A4 Landscape", "A4 Portrait", "Letter ANSI A Landscape",
    "Letter ANSI A Portrait", "Tabloid ANSI B Landscape", "Tabloid ANSI B Portrait", "MAP_ONLY"]);
  const PRINT_FORMATS = Object.freeze(["pdf", "png32", "png8", "jpg"]);

  // ------------------------------------------------------------------------------------------- Analysis

  /** The units a distance parameter is given in, in the order offered, and their names. */
  const GP_UNITS = ["esriMeters", "esriKilometers", "esriFeet", "esriYards", "esriMiles", "esriNauticalMiles"];
  const GP_UNIT_NAMES = { esriMeters: "Meters", esriKilometers: "Kilometers", esriFeet: "Feet", esriYards: "Yards", esriMiles: "Miles", esriNauticalMiles: "Nautical miles" };

  /** A parameter's label: its display name, or its name made into words when the author gave none. */
  function gpLabel(p) {
    const name = String((p && p.name) || "");
    const shown = p && typeof p.displayName === "string" ? p.displayName.trim() : "";
    return shown && shown !== name ? shown : name.replace(/_/g, " ").replace(/^./, c => c.toUpperCase());
  }

  /**
   * An input parameter as the form asks it: the kind of field, whether it is required, and what it starts with.
   * A kind this page has no field for is asked as text and sent as typed.
   */
  function gpInput(p) {
    const type = String(p.dataType || "GPString");
    const choices = Array.isArray(p.choiceList) ? p.choiceList.map(String) : [];
    const kind = choices.length && type.startsWith("GPMultiValue") ? "multi"
      : choices.length ? "choice"
      : type === "GPBoolean" ? "boolean"
      : type === "GPLong" ? "integer"
      : type === "GPDouble" ? "number"
      : type === "GPLinearUnit" ? "distance"
      : type === "GPFeatureRecordSetLayer" || type === "GPRecordSet" ? "layer"
      : type === "GPDataFile" || type === "GPRasterDataLayer" || type === "GPRasterData" ? "address"
      : type === "GPDate" ? "date"
      : "text";
    const d = p.defaultValue;
    const start = kind === "distance"
      ? { distance: isObject(d) && Number.isFinite(Number(d.distance)) ? Number(d.distance) : "", units: isObject(d) && GP_UNITS.includes(d.units) ? d.units : "esriMeters" }
      : kind === "multi" ? (Array.isArray(d) ? d.map(String) : [])
      : kind === "boolean" ? d === true || d === "true"
      : kind === "layer" || kind === "address" ? ""
      : kind === "date" ? (Number.isFinite(Number(d)) && d !== null && d !== "" ? new Date(Number(d)).toISOString().slice(0, 10) : "")
      : d === null || d === undefined || isObject(d) || Array.isArray(d) ? "" : String(d);
    return { name: String(p.name || ""), label: gpLabel(p), type, kind, choices, start,
      required: p.parameterType !== "esriGPParameterTypeOptional" && p.parameterType !== "esriGPParameterTypeDerived" };
  }

  /**
   * An Analysis widget's tools (format §5.32): each custom tool by its task address and the copy of the task's
   * description the widget keeps, its name as the author gave it, the inputs a reader fills in and the outputs it
   * gives back. A tool on another server is listed as one, because this page may not reach it; a tool of ArcGIS's
   * own analysis engine is listed as not offered (INFERRED (iii)).
   */
  function analysisTools(widget, origin) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    return (Array.isArray(c.toolList) ? c.toolList : []).filter(isObject).map(tool => {
      const cfg = isObject(tool.config) ? tool.config : {};
      const info = isObject(cfg.toolInfo) ? cfg.toolInfo : {};
      const option = isObject(cfg.option) ? cfg.option : {};
      const output = isObject(cfg.output) ? cfg.output : {};
      const auto = isObject(output.addResultLayersToMapAuto) ? output.addResultLayersToMapAuto : {};
      const url = typeof cfg.toolUrl === "string" ? cfg.toolUrl.trim() : "";
      let here = false;
      try { here = !!url && new URL(url, origin).origin === origin; } catch { here = false; }
      const params = (Array.isArray(info.parameters) ? info.parameters : []).filter(isObject);
      const name = String(tool.toolName || info.name || "");
      const link = typeof option.link === "string" && option.link ? option.link : typeof info.helpUrl === "string" ? info.helpUrl : "";
      return {
        id: String(tool.id || name), custom: tool.type === "custom", name,
        label: String(option.toolDisplayName || info.displayName || name || "").trim(),
        description: typeof info.description === "string" && info.description !== info.displayName ? info.description.trim() : "",
        url, here, sync: info.executionType === "esriExecutionTypeSynchronous",
        inputs: params.filter(p => p.direction !== "esriGPParameterDirectionOutput").map(gpInput),
        outputs: params.filter(p => p.direction === "esriGPParameterDirectionOutput").map(p => ({
          name: String(p.name || ""), label: gpLabel(p), type: String(p.dataType || ""),
          // A layer result goes on the map unless the author said not (INFERRED (jjj)).
          toMap: auto[p.name] !== false })),
        help: option.showHelpLink === true && /^https?:\/\//i.test(link) ? link : "",
      };
    });
  }

  /**
   * What one field sends for its parameter, or why it cannot: `{ value }` (a string, as the task takes it; empty
   * when nothing is given) or `{ error }`, a sentence key for the field's message.
   */
  function gpValue(input, raw) {
    const blank = raw === "" || raw === null || raw === undefined || (Array.isArray(raw) && !raw.length);
    if (input.kind === "boolean") return { value: raw ? "true" : "false" };
    if (input.kind === "distance") {
      const text = String(raw && raw.distance !== undefined ? raw.distance : "").trim();
      if (!text) return input.required ? { error: "required" } : { value: "" };
      const n = Number(text.replace(",", "."));
      if (!Number.isFinite(n) || n < 0) return { error: "number" };
      return { value: JSON.stringify({ distance: n, units: GP_UNITS.includes(raw.units) ? raw.units : "esriMeters" }) };
    }
    if (blank) return input.required ? { error: "required" } : { value: "" };
    if (input.kind === "multi") return { value: JSON.stringify(raw.map(String)) };
    if (input.kind === "layer" && isObject(raw) && raw.url) {
      // A layer another widget set as the input (Set as analysis input): its address, and the records' condition.
      return { value: JSON.stringify(raw.filter && raw.filter !== "1=1" ? { url: String(raw.url), filter: String(raw.filter) } : { url: String(raw.url) }) };
    }
    if (input.kind === "layer" || input.kind === "address") {
      const text = String(raw).trim();
      if (input.kind === "address" && !/^https:\/\//i.test(text)) return { error: "address" };
      return { value: JSON.stringify({ url: text }) };
    }
    if (input.kind === "integer" || input.kind === "number") {
      const n = Number(String(raw).trim().replace(",", "."));
      if (!Number.isFinite(n)) return { error: "number" };
      if (input.kind === "integer" && !Number.isInteger(n)) return { error: "integer" };
      return { value: String(n) };
    }
    if (input.kind === "date") {
      const ms = Date.parse(`${raw}T00:00:00Z`);
      return Number.isFinite(ms) ? { value: String(ms) } : { error: "date" };
    }
    return { value: String(raw).trim() };
  }

  /**
   * A tool entry as the widget keeps it (format §5.32), made from a task's description read from this server.
   * The address is kept whole, as ArcGIS keeps it.
   */
  function analysisEntry(taskUrl, info, id) {
    const name = String((info && info.name) || "");
    return { id, type: "custom", toolName: name, analysisEngine: "standard",
      config: { toolInfo: info, toolUrl: taskUrl, output: { ignored: {}, allowExport: {}, addResultLayersToMapAuto: {} },
        option: { showHelpLink: false, link: "", toolDisplayName: String((info && info.displayName) || name) } } };
  }

  /**
   * A Print's choices (format §5.15): its own templates where it lists them, else every layout the print service has;
   * the formats it allows of those the service writes; the title it starts with. A template naming a layout this
   * server does not compose is left out rather than sent to be refused. The print service is always this server's
   * own, whatever utility the experience names (INFERRED (bb)).
   */
  function printOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const common = isObject(c.commonSetting) ? c.commonSetting : {};
    const own = (Array.isArray(c.printCustomTemplate) ? c.printCustomTemplate : []).filter(isObject)
      .map(t => ({ label: String(t.label || t.layout || ""), layout: String(t.layout || t.layoutTemplate || ""), title: isObject(t.layoutOptions) ? t.layoutOptions.titleText : undefined, format: t.format,
        options: printTemplateOptions(t, common) }))
      // A server layout's own name, as the builder writes it, is said in the reader's language; any other is the author's.
      .map(t => ({ ...t, label: t.label === "MAP_ONLY" ? "Map only" : t.label, own: !(PRINT_LAYOUTS.includes(t.label) || t.label === "MAP_ONLY" || t.label === "Map only") }))
      .filter(t => PRINT_LAYOUTS.includes(t.layout));
    const templates = own.length ? own : PRINT_LAYOUTS.map(l => ({ label: l === "MAP_ONLY" ? "Map only" : l, layout: l, own: false, options: printTemplateOptions({}, common) }));
    const listed = (Array.isArray(c.formatList) ? c.formatList : []).map(f => String(f).toLowerCase()).filter(f => PRINT_FORMATS.includes(f));
    const formats = listed.length ? listed : [...PRINT_FORMATS];
    const wanted = [c.defaultFormat, own[0] && own[0].format].map(f => String(f || "").toLowerCase()).find(f => formats.includes(f));
    const titleOf = v => (typeof v === "string" ? v : "");
    // `modeType` `COMPACT` (471 of 3,857 surveyed widgets) offers one print at a time from what the author set, and Reset;
    // `enablePreview` (true in 3,605, false in 96) offers *Show print area*, a rectangle on the map in
    // `previewBackgroundColor` with `previewOutLine` (format §5.15; Portal's guide).
    const outline = isObject(c.previewOutLine) ? c.previewOutLine : {};
    const size = Number(String(outline.size || "").replace(/px$/, ""));
    return { templates, formats, format: wanted || formats[0], compact: c.modeType === "COMPACT",
      preview: c.enablePreview !== false ? { fill: typeof c.previewBackgroundColor === "string" && c.previewBackgroundColor ? c.previewBackgroundColor : "rgba(0,216,237,1)",
        line: typeof outline.color === "string" && outline.color ? outline.color : "#000", width: Number.isFinite(size) && size > 0 && size <= 12 ? size : 4 } : null,
      title: titleOf(isObject(common.layoutOptions) ? common.layoutOptions.titleText : undefined) || titleOf(own[0] && own[0].title),
      dpi: Math.max(48, Math.min(300, Number(isObject(common.exportOptions) ? common.exportOptions.dpi : 0) || 96)) };
  }

  /**
   * The ground a print covers, as this server's print service frames it (PrintEndpoints.Frame): the frame's shape about
   * the extent's centre — the extent widened to it, or, at a scale, the frame at that scale (ground units per screen
   * inch at 96 dpi, as the web map writes a scale). `frame` is the map frame's width and height in inches, or in
   * pixels with `pixels`. Returns [minX, minY, maxX, maxY].
   */
  function printFrame(extent, frame, scale = 0, pixels = false) {
    const [x0, y0, x1, y1] = extent;
    const cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
    const fw = Number(frame && frame[0]), fh = Number(frame && frame[1]);
    if (!(fw > 0 && fh > 0)) return extent.slice();
    let w, hgt;
    if (scale > 0) {
      const px = pixels ? 1 : 96;
      w = fw * px * scale * 0.0254 / 96; hgt = fh * px * scale * 0.0254 / 96;
    } else {
      const aspect = fw / fh, W = x1 - x0, H = y1 - y0;
      w = Math.max(W, H * aspect); hgt = w / aspect;
    }
    return [cx - w / 2, cy - hgt / 2, cx + w / 2, cy + hgt / 2];
  }

  /** The settings `commonSetting` holds for every template, unless a template overrides them (format §5.15). */
  const PRINT_COMMON = ["enableTitle", "enableMapPrintExtents", "enableQuality", "enableOutputSpatialReference", "enableFeatureAttribution",
    "printExtentType", "outScale", "scalePreserved", "exportOptions", "wkid", "wkidLabel", "forceFeatureAttributes"];
  /** A scale bar's unit as the widget names it, and the two bars the print service draws for it. */
  const PRINT_UNITS = Object.freeze({ Miles: ["esriKilometers", "esriMiles"], Kilometers: ["esriKilometers", "esriMiles"],
    Meters: ["esriMeters", "esriFeet"], Feet: ["esriMeters", "esriFeet"] });
  const PRINT_EXTENTS = Object.freeze(["CURRENT MAP EXTENT", "CURRENT MAP SCALE", "SET MAP SCALE"]);

  /**
   * What one Print template lets the reader change, and what it starts with (format §5.15): each `enable…` flag offers
   * a setting, and its value comes from the template, or from `commonSetting` where the template does not override it
   * (`overrideCommonSetting`, false in 24,443 of 25,728). The names are the public API's `TemplateOptions`
   * (`legendEnabled`, `authorText`, `copyrightText`, `dpi`, `scale`). The north arrow (`enableNorthArrow`, true in 19,901 of
   * 22,650 templates) is on unless the template's `layoutOptions.elementOverrides` turns its `CIMMarkerNorthArrow` off
   * (2,910), alone or in a group — the public Export Web Map specification's own member, which this server's print
   * service now reads (§5.35 step 32).
   */
  /** The element name ArcGIS's own layouts give their arrow: data sent to the print service, not words for the reader. */
  const ARROW_ELEMENT = /North Arrow/.source;

  /** Whether an `elementOverrides` object turns a north arrow off, on its own or in a group's `elements`. */
  function arrowOff(overrides) {
    const off = list => list.some(el => isObject(el) && ((el.type === "CIMMarkerNorthArrow" && el.visible === false) || (Array.isArray(el.elements) && off(el.elements))));
    return isObject(overrides) && off(Object.values(overrides));
  }

  /**
   * A template's `elementOverrides` as the print is sent them (§5.35 step 59): as the template wrote them, with each
   * north arrow — alone or in a group — shown or not as the reader chose; an arrow the template does not name, turned
   * off, is added under ArcGIS's own name for it.
   */
  function printOverrides(overrides, north) {
    const has = { arrow: false };
    const set = el => {
      if (!isObject(el)) return el;
      const out = { ...el };
      if (out.type === "CIMMarkerNorthArrow") { has.arrow = true; if (typeof north === "boolean") out.visible = north; }
      if (Array.isArray(out.elements)) out.elements = out.elements.map(set);
      return out;
    };
    const all = isObject(overrides) ? Object.fromEntries(Object.entries(overrides).map(([k, v]) => [k, set(v)])) : {};
    if (north === false && !has.arrow) all[ARROW_ELEMENT] = { name: ARROW_ELEMENT, type: "CIMMarkerNorthArrow", visible: false };
    return Object.keys(all).length ? all : null;
  }

  function printTemplateOptions(template, common = {}) {
    const t = isObject(template) ? template : {};
    const pick = isObject(common) && t.overrideCommonSetting !== true ? Object.fromEntries(PRINT_COMMON.filter(k => k in common).map(k => [k, common[k]])) : {};
    const e = { ...t, ...pick };
    const lo = { ...(isObject(t.layoutOptions) ? t.layoutOptions : {}), ...(isObject(pick.layoutOptions) ? pick.layoutOptions : {}) };
    // Merged as the layout's options are: a common DPI leaves the template's own map size standing.
    const ex = { ...(isObject(t.exportOptions) ? t.exportOptions : {}), ...(isObject(pick.exportOptions) ? pick.exportOptions : {}) };
    const text = v => (typeof v === "string" ? v : "");
    const num = (v, lo2, hi, dflt) => { const n = Number(v); return Number.isFinite(n) && n >= lo2 && n <= hi ? n : dflt; };
    const extent = PRINT_EXTENTS.includes(e.printExtentType) ? e.printExtentType : "CURRENT MAP EXTENT";
    return {
      title: e.enableTitle !== false,
      author: e.enableAuthor === true, authorText: text(lo.authorText),
      copyright: e.enableCopyright === true, copyrightText: text(lo.copyrightText),
      legend: e.enableLegend === true, legendOn: e.legendEnabled !== false,
      north: e.enableNorthArrow === true, northOn: !arrowOff(lo.elementOverrides),
      overrides: isObject(lo.elementOverrides) ? lo.elementOverrides : null,
      // The layout's named text elements and what they start with (`customTextElements`, named in about 70 of the
      // survey's templates), offered where the template says (`enableCustomTextElements`, true in all 25,831).
      texts: e.enableCustomTextElements === false ? [] : (Array.isArray(lo.customTextElements) ? lo.customTextElements : [])
        .flatMap(x => (isObject(x) ? Object.entries(x) : [])).filter(([k]) => String(k).trim())
        .map(([name, value]) => ({ name: String(name), value: typeof value === "string" ? value : value === null || value === undefined ? "" : String(value) })).slice(0, 6),
      unit: e.enableScalebarUnit === true, unitValue: PRINT_UNITS[lo.scalebarUnit] ? lo.scalebarUnit : "Miles",
      quality: e.enableQuality === true, dpi: num(ex.dpi, 48, 300, 96),
      size: e.enableMapSize === true, width: num(ex.width, 50, 4000, 800), height: num(ex.height, 50, 4000, 1100),
      sr: e.enableOutputSpatialReference === true, wkid: num(e.wkid, 1, 999999, 102100),
      extent: e.enableMapPrintExtents === true, extentType: extent, scale: num(e.outScale, 1, 1e9, 0),
    };
  }

  /**
   * What a print is asked to draw, as ArcGIS's Export Web Map task takes it (`Web_Map_as_JSON`): the view's extent,
   * the layers shown — bottom first, each with the condition its map draws it with — and the basemap in use.
   */
  function printWebMap(view) {
    const v = isObject(view) ? view : {};
    const sr = { wkid: Number(v.wkid) || 102100 };
    const e = Array.isArray(v.extent) ? v.extent : [0, 0, 0, 0];
    // The reader's settings (§5.35, group 2): the reference the map is drawn in, a scale to print at, who made it, the
    // scale bar's units and whether the legend is there.
    const out = Number(v.outWkid) > 0 ? { wkid: Number(v.outWkid) } : sr;
    const units = PRINT_UNITS[v.unit];
    return {
      mapOptions: { extent: { xmin: e[0], ymin: e[1], xmax: e[2], ymax: e[3], spatialReference: sr }, spatialReference: out,
        ...(Number(v.scale) > 0 ? { scale: Number(v.scale) } : {}) },
      operationalLayers: (Array.isArray(v.layers) ? v.layers : []).filter(l => isObject(l) && l.url).map(l => ({
        id: String(l.id || ""), title: String(l.title || ""), url: String(l.url), opacity: Number.isFinite(l.opacity) ? l.opacity : 1, visibility: true,
        // An image service layer's kind and rules (ADR-361 step 98).
        ...(l.layerType ? { layerType: String(l.layerType) } : {}),
        ...(isObject(l.renderingRule) ? { renderingRule: l.renderingRule } : {}), ...(isObject(l.mosaicRule) ? { mosaicRule: l.mosaicRule } : {}),
        ...(l.where || l.drawingInfo ? { layerDefinition: { ...(l.where ? { definitionExpression: l.where } : {}), ...(l.drawingInfo ? { drawingInfo: l.drawingInfo } : {}) } } : {}),
      })),
      ...(isObject(v.baseMap) ? { baseMap: v.baseMap } : {}),
      exportOptions: { dpi: Number(v.dpi) || 96, ...(v.width && v.height ? { outputSize: [Math.round(v.width), Math.round(v.height)] } : {}) },
      layoutOptions: { titleText: String(v.title || ""),
        ...(v.author ? { authorText: String(v.author) } : {}), ...(v.copyright ? { copyrightText: String(v.copyright) } : {}),
        ...(units ? { scaleBarOptions: { metricUnit: units[0], nonMetricUnit: units[1] } } : {}),
        ...(v.legend === false ? { legendOptions: { operationalLayers: [] } } : {}),
        // The template's element overrides, with the arrow as the reader chose (`elementOverrides`, §5.35 steps 32 and 59).
        ...(printOverrides(v.overrides, v.north) ? { elementOverrides: printOverrides(v.overrides, v.north) } : {}),
        // The layout's named texts, each as the reader wrote it (§5.35 step 59).
        ...(Array.isArray(v.texts) && v.texts.length ? { customTextElements: v.texts.map(x => ({ [String(x.name)]: String(x.value || "") })) } : {}) },
    };
  }

  function queryTitle(template, attributes) {
    const a = isObject(attributes) ? attributes : {};
    const value = name => { const k = Object.keys(a).find(x => x.toLowerCase() === String(name).trim().toLowerCase()); const v = k === undefined ? null : a[k]; return v === null || v === undefined ? "" : String(v); };
    return String(template || "").replace(/\{([^{}]+)\}/g, (_, n) => value(n)).trim();
  }

  // ------------------------------------------------------------------------------------------- survey123

  /**
   * The parts of a form's page a Survey123 widget may hide (format §5.25): the five Experience Builder writes in `hides`,
   * and the fill page's own `offline` — the same list the page reads from `hide=` (forms/fill.js, ADR-362 §5.3).
   */
  const SURVEY_HIDES = Object.freeze(["navbar", "header", "description", "footer", "theme", "offline"]);
  const SURVEY_MODES = Object.freeze(["new", "edit", "view"]);
  const ITEM_ID = /^[0-9a-f]{32}$/i;

  /** The parts of a Feature Report widget its `hides` can take away here (format §5.30). */
  const REPORT_HIDES = Object.freeze(["selectTemplate", "reportName", "outputFormat", "fileOptions"]);

  /**
   * A Feature Report widget's choices (format §5.30): the form (`surveyItemId`), the templates it names, the report's
   * file name with its `${field}` values, the line each chosen record is listed by (`{field}`), the parts it hides, the
   * author's own words for its headings and button, and the layer whose selected records it reports on.
   */
  function reportOptions(widget) {
    const c = isObject(widget) && isObject(widget.config) ? widget.config : {};
    const s = v => (typeof v === "string" ? v : "");
    const uses = isObject(widget) && Array.isArray(widget.useDataSources) ? widget.useDataSources : [];
    return {
      formId: s(c.surveyItemId).trim(),
      templates: (Array.isArray(c.reportTemplateIds) ? c.reportTemplateIds : []).filter(x => typeof x === "string" && x.trim()),
      name: s(c.reportName).trim(),
      line: s(c.inputFeatureTemplate).trim(),
      hide: (Array.isArray(c.hides) ? c.hides : []).filter(x => typeof x === "string"),
      labels: { records: s(c.inputFeaturesLabel).trim(), template: s(c.selectTemplateLabel).trim(), make: s(c.generateReportLabel).trim(), recent: s(c.recentReportsLabel).trim() },
      use: isObject(uses[0]) && (uses[0].mainDataSourceId || uses[0].dataSourceId) ? uses[0] : null,
    };
  }

  /**
   * The templates a Feature Report widget offers of those its form has: the ones it names, by file name and in any
   * case; when it names none the form has — Survey123's names its templates by item id, which name nothing here — all
   * of them (INFERRED (mmm)).
   */
  function reportTemplatesOffered(named, have) {
    const all = (Array.isArray(have) ? have : []).filter(x => typeof x === "string" && x);
    const lower = new Map(all.map(n => [n.toLowerCase(), n]));
    const picked = (Array.isArray(named) ? named : []).map(n => lower.get(String(n).toLowerCase())).filter(Boolean);
    return picked.length ? [...new Set(picked)] : all;
  }

  /** A record's line in a Feature Report's list: each `{field}` its value, in any case; a field it lacks is nothing. */
  function reportLine(template, attributes) {
    const a = isObject(attributes) ? attributes : {};
    const keys = Object.keys(a);
    return String(template || "").replace(/\{([^{}]+)\}/g, (_, n) => {
      const k = keys.find(x => x.toLowerCase() === n.trim().toLowerCase());
      const v = k === undefined ? null : a[k];
      return v === null || v === undefined ? "" : String(v);
    }).replace(/\s+/g, " ").trim();
  }

  /**
   * A Survey123 widget's choices (format §5.25): the form (`surveyItemId`, else the older `selectedSurvey`'s id), the
   * portal named, the mode (`new` where it names none or one this page does not know), the parts hidden, the field to
   * question mapping and whether it is on (`activeLinkData`, off only where it says `false`), and the layer whose
   * selected record it reads — its data source, else the map layer `layerViewInfo` names.
   */
  function surveyOptions(widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const s = isObject(c.selectedSurvey) ? c.selectedSurvey : {};
    const formId = [c.surveyItemId, s.id, s.value].find(v => typeof v === "string" && v.trim()) || "";
    const mode = typeof c.mode === "string" && SURVEY_MODES.includes(c.mode.trim().toLowerCase()) ? c.mode.trim().toLowerCase() : "new";
    const hide = [];
    for (const p of Array.isArray(c.hides) ? c.hides : []) {
      const part = typeof p === "string" ? p.trim().toLowerCase() : "";
      if (SURVEY_HIDES.includes(part) && !hide.includes(part)) hide.push(part);
    }
    const mapping = [];
    for (const m of Array.isArray(c.fieldQuestionMapping) ? c.fieldQuestionMapping : []) {
      if (!isObject(m) || typeof m.field !== "string" || typeof m.question !== "string" || !m.field.trim() || !m.question.trim()) continue;
      if (!mapping.some(x => x.question === m.question.trim())) mapping.push({ field: m.field.trim(), question: m.question.trim() });
    }
    const lvi = isObject(c.layerViewInfo) ? c.layerViewInfo : null;
    const use = (Array.isArray(widget && widget.useDataSources) ? widget.useDataSources : []).find(u => isObject(u) && u.dataSourceId)
      || (lvi && typeof lvi.datasourceId === "string" && lvi.datasourceId
        ? { dataSourceId: lvi.datasourceId, mainDataSourceId: lvi.datasourceId, ...(typeof lvi.rootDatasourceId === "string" ? { rootDataSourceId: lvi.rootDatasourceId } : {}) } : null);
    // `embeds` (all twenty surveyed: `fullScreen` and `onSubmitted`; §5.35 step 82): a full-screen button over the form,
    // and the experience told when an answer is sent, so its widgets reading the form's layer are drawn again. A widget
    // with no `embeds` is older than it and gets both (INFERRED (qqqqqqq)); one that names a list gets what it names.
    const embeds = Array.isArray(c.embeds) ? c.embeds.map(x => String(x).trim().toLowerCase()) : null;
    return { formId: formId.trim(), portalUrl: typeof c.portalUrl === "string" ? c.portalUrl.trim() : "", mode, hide, mapping,
      fullScreen: !embeds || embeds.includes("fullscreen"), onSubmitted: !embeds || embeds.includes("onsubmitted"),
      linked: mapping.length > 0 && c.activeLinkData !== false, use: use || null,
      title: typeof s.title === "string" ? s.title : typeof s.label === "string" ? s.label : "" };
  }

  /**
   * Where a widget's form is: `none` when it names none; `elsewhere` when its portal is another site's or its id is not
   * an item id of the kind this server gives (an ArcGIS Online survey copied in keeps its portal's id); else `ask`, and
   * this server is asked for it — a 404 there is the same answer, as it does not say whether the form exists.
   */
  function surveyWhere(options, origin) {
    const o = isObject(options) ? options : {};
    if (!o.formId) return "none";
    if (o.portalUrl) {
      try { if (new URL(o.portalUrl, origin).origin !== new URL(origin).origin) return "elsewhere"; } catch (e) { return "elsewhere"; }
    }
    return ITEM_ID.test(o.formId) ? "ask" : "elsewhere";
  }

  /** An attribute by name, as a layer's answer spells it or in another case. */
  function attributeOf(attributes, name) {
    const a = isObject(attributes) ? attributes : {};
    if (Object.prototype.hasOwnProperty.call(a, name)) return a[name];
    const k = Object.keys(a).find(x => x.toLowerCase() === String(name).toLowerCase());
    return k === undefined ? undefined : a[k];
  }

  /**
   * The address of a form's page for a widget and the record it has, `{ objectId, globalId, attributes }` or null
   * (ADR-362 §5.11): `mode=edit` or `mode=view` with the record's GlobalID, else its object id — null when there is no
   * record, as the page would open an empty form; for `new`, the mapped fields' values as `field:<question>=` where the
   * mapping is on and a record is selected (INFERRED (rr)); `scheme=light|dark`, the experience's own, where it is given
   * (ADR-362 §5.3, UX review 48); and `hide=`. Values are the layer's, written as text; a value that is empty or not a
   * plain value fills nothing.
   */
  function surveyUrl(options, record = null, page = {}) {
    const o = isObject(options) ? options : {};
    if (!ITEM_ID.test(String(o.formId || ""))) return null;
    const r = isObject(record) ? record : null;
    const parts = [];
    const put = (k, v) => parts.push(`${k}=${encodeURIComponent(v)}`);
    if (o.mode === "edit" || o.mode === "view") {
      const g = r && typeof r.globalId === "string" ? /^\s*\{?([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\}?\s*$/i.exec(r.globalId) : null;
      const n = r && r.objectId !== null && r.objectId !== undefined && /^\s*\d{1,15}\s*$/.test(String(r.objectId)) ? Number(r.objectId) : null;
      if (!g && n === null) return null;
      put("mode", o.mode);
      if (g) put("globalId", `{${g[1].toUpperCase()}}`); else put("objectId", String(n));
    } else if (o.linked && r) {
      for (const m of Array.isArray(o.mapping) ? o.mapping : []) {
        const v = attributeOf(r.attributes, m.field);
        if (v === null || v === undefined || typeof v === "object" || String(v) === "") continue;
        parts.push(`field:${encodeURIComponent(m.question)}=${encodeURIComponent(String(v))}`);
      }
    }
    const scheme = isObject(page) ? page.scheme : null;
    if (scheme === "light" || scheme === "dark") put("scheme", scheme);
    const hide = (Array.isArray(o.hide) ? o.hide : []).filter(p => SURVEY_HIDES.includes(p));
    if (hide.length) parts.push(`hide=${hide.join(",")}`);
    return `/forms/${String(o.formId).toLowerCase()}${parts.length ? `?${parts.join("&")}` : ""}`;
  }

  /**
   * The questions of a form a mapping may fill, from its `form.json` (`{ title, form }`), in the form's order: every
   * question outside a repeat — a `field:` parameter fills the form's own questions, not a repeat's rows — but a note,
   * which holds no answer. Each as `{ name, label, type }`, the label in the form's default language.
   */
  function surveyQuestions(client) {
    const form = isObject(client) && isObject(client.form) ? client.form : {};
    const lang = typeof form.defaultLanguage === "string" ? form.defaultLanguage : "";
    const text = labels => {
      if (!isObject(labels)) return "";
      const v = labels[lang] ?? labels[""] ?? labels.default ?? Object.values(labels).find(x => typeof x === "string" && x.trim());
      return typeof v === "string" ? v.replace(/<[^>]+>/g, "").trim() : "";
    };
    const out = [];
    const walk = body => {
      for (const n of Array.isArray(body) ? body : []) {
        if (!isObject(n)) continue;
        if (n.kind === "group") walk(n.body);
        else if (n.kind === "question" && typeof n.name === "string" && n.name && n.type !== "note") out.push({ name: n.name, label: text(n.labels) || n.name, type: String(n.type || "") });
      }
    };
    walk(isObject(form.root) ? form.root.body : null);
    return out;
  }

  /** An address as a layer is compared: absolute, without a query or a closing slash, in lower case. */
  function bareLayerUrl(url, origin) {
    try { const u = new URL(String(url || ""), origin); return `${u.origin}${u.pathname}`.replace(/\/+$/, "").toLowerCase(); } catch (e) { return ""; }
  }

  /**
   * Whether a layer is the one a form's submissions are in, so that a record selected there may be opened in it: the
   * publication's top layer (`url`), the Inbox's view of it (`inboxUrl`) or the layer it submits through (`submitUrl`).
   */
  function surveyLayerMatches(publication, url, origin) {
    const want = bareLayerUrl(url, origin);
    if (!want || !isObject(publication)) return false;
    const top = (Array.isArray(publication.layers) ? publication.layers : []).find(l => isObject(l) && !l.repeat);
    return !!top && ["url", "inboxUrl", "submitUrl"].some(k => typeof top[k] === "string" && bareLayerUrl(top[k], origin) === want);
  }

  /**
   * The record a selection names, `{ objectId, count, label }`, or null: its first object id, where it names them, how
   * many it names, and the name the selection gave it (a row picked alone is named by its display field; several are not).
   */
  function surveySelected(selection) {
    const ids = isObject(selection) && Array.isArray(selection.objectIds) ? selection.objectIds.filter(v => v !== null && v !== undefined && v !== "") : [];
    if (!ids.length) return null;
    const label = ids.length === 1 && typeof selection.label === "string" ? selection.label.trim() : "";
    return { objectId: ids[0], count: ids.length, label };
  }

  /**
   * "light" or "dark" for a background colour as a browser computes it — `rgb()`, `rgba()` or `color(srgb …)` — by its
   * relative luminance against 0.179, where black and white text contrast with it equally; null for one that is
   * transparent or cannot be read, so that the caller looks at what is behind it. The Survey123 widget's frame is told
   * the experience's scheme with it (ADR-362 §5.3, UX review 48).
   */
  function schemeOf(colour) {
    const text = String(colour || "").trim().toLowerCase();
    let rgb = null, alpha = 1;
    let m = /^rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:\s*[,/]\s*([\d.]+)(%?))?\s*\)$/.exec(text);
    if (m) { rgb = [m[1], m[2], m[3]].map(Number).map(v => v / 255); if (m[4] !== undefined) alpha = Number(m[4]) / (m[5] ? 100 : 1); }
    m = rgb ? null : /^color\(srgb\s+([\d.]+)\s+([\d.]+)\s+([\d.]+)(?:\s*\/\s*([\d.]+)(%?))?\s*\)$/.exec(text);
    if (m) { rgb = [m[1], m[2], m[3]].map(Number); if (m[4] !== undefined) alpha = Number(m[4]) / (m[5] ? 100 : 1); }
    if (!rgb || rgb.some(v => !Number.isFinite(v)) || !(alpha > 0)) return null;
    const lin = c => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
    const y = 0.2126 * lin(rgb[0]) + 0.7152 * lin(rgb[1]) + 0.0722 * lin(rgb[2]);
    return y < 0.179 ? "dark" : "light";
  }

  /** Field names a mapping never offers: the layer's own bookkeeping, which no answer fills (UX review 48). */
  const SURVEY_SYSTEM_FIELDS = new Set(["objectid", "oid", "fid", "globalid", "created_user", "created_date", "last_edited_user", "last_edited_date"]);
  const SURVEY_FIELD_FITS = {
    integer: ["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeBigInteger"],
    decimal: ["esriFieldTypeDouble", "esriFieldTypeSingle", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeBigInteger"],
    range: ["esriFieldTypeDouble", "esriFieldTypeSingle", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeBigInteger"],
    date: ["esriFieldTypeDate", "esriFieldTypeDateOnly", "esriFieldTypeTimestampOffset"],
    datetime: ["esriFieldTypeDate", "esriFieldTypeTimestampOffset"],
    time: ["esriFieldTypeTimeOnly", "esriFieldTypeString"],
    text: ["esriFieldTypeString", "esriFieldTypeGUID"],
    select_one: ["esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger"],
    select_multiple: ["esriFieldTypeString"],
    barcode: ["esriFieldTypeString"], hidden: ["esriFieldTypeString"], email: ["esriFieldTypeString"],
  };

  /**
   * The fields of a layer a mapping offers for one question, `{ name, alias, type }` from the layer's JSON: never the
   * object id, the GlobalID, the editor tracking fields (by name, and as the layer's `editFieldsInfo` names them) or a
   * shape; the fields whose type holds the question's answer first, each group in the layer's order (UX review 48).
   */
  function surveyMapFields(info, questionType) {
    const i = isObject(info) ? info : {};
    const skip = new Set(SURVEY_SYSTEM_FIELDS);
    for (const v of [i.objectIdField, i.globalIdField, ...(isObject(i.editFieldsInfo) ? Object.values(i.editFieldsInfo) : [])]) {
      if (typeof v === "string" && v) skip.add(v.toLowerCase());
    }
    const never = ["esriFieldTypeGeometry", "esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeBlob", "esriFieldTypeRaster", "esriFieldTypeXML"];
    const all = (Array.isArray(i.fields) ? i.fields : []).filter(f => isObject(f) && typeof f.name === "string" && f.name
      && !never.includes(f.type) && !skip.has(f.name.toLowerCase()));
    const fits = SURVEY_FIELD_FITS[String(questionType || "").toLowerCase()] || null;
    if (!fits) return all.map(f => ({ name: f.name, alias: typeof f.alias === "string" && f.alias ? f.alias : f.name, type: f.type }));
    const first = all.filter(f => fits.includes(f.type)), rest = all.filter(f => !fits.includes(f.type));
    return [...first, ...rest].map(f => ({ name: f.name, alias: typeof f.alias === "string" && f.alias ? f.alias : f.name, type: f.type }));
  }

  /** The configuration written back for a mapping chosen in the builder: the pairs, and the link on when there are any. */
  function setSurveyMapping(config, pairs) {
    const list = (Array.isArray(pairs) ? pairs : []).filter(p => isObject(p) && p.field && p.question).map(p => ({ field: String(p.field), question: String(p.question) }));
    config.fieldQuestionMapping = list;
    config.activeLinkData = list.length > 0;
    return config;
  }

  /** The drawing tools a Select widget offers, in the order Portal's builder lists them (format §5.4). */
  const SELECT_TOOLS = ["rectangle", "polygon", "circle", "polyline", "point"];

  /**
   * A Select widget's options (format §5.4, read again 2026-12-22 from 530 public widgets): its drawing tools
   * (`interactiveTools.tools`; all five in 269, the rectangle alone in 141), whether a feature partly inside a shape is
   * selected (`partiallyWithin`, true in 525), and the layers it selects in. `mapInfo` (filled in 410) holds, for the
   * map's data source, `dataSourceItems` naming each selectable layer; with `syncWithMap` (25) or none named, every
   * layer of the map is selectable (INFERRED (o)). `layers` is null for every layer, else the operational layers' ids.
   */
  function selectOptions(model, widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const it = isObject(c.interactiveTools) ? c.interactiveTools : {};
    const named = (Array.isArray(it.tools) ? it.tools : []).filter(x => SELECT_TOOLS.includes(x));
    const tools = named.length ? SELECT_TOOLS.filter(x => named.includes(x)) : ["rectangle"];
    let layers = null;
    for (const v of Object.values(isObject(c.mapInfo) ? c.mapInfo : {})) {
      if (!isObject(v) || v.syncWithMap === true) continue;
      for (const item of Array.isArray(v.dataSourceItems) ? v.dataSourceItems : []) {
        const id = isObject(item) ? opLayerOf(model, item.useDataSource) : null;
        if (id) (layers = layers || []).push(id);
      }
    }
    return { tools, partly: it.partiallyWithin !== false, layers };
  }

  /**
   * A Select widget's selection by attributes (format §5.4): the layers whose entry in `mapInfo` turns it on
   * (`enableAttributeSelection`, true in 37) and carries an expression (`sqlExpression`), each with the author's hint
   * (`sqlHint`), the expression's parts and how they join, and the clauses that ask the reader. A layer with no
   * expression cannot be selected by its attributes: there is nothing to ask. In the order the widget lists them.
   */
  function selectAttributes(model, widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const out = [];
    const read = items => {
      for (const item of Array.isArray(items) ? items : []) {
        if (!isObject(item) || !isObject(item.sqlExpression)) continue;
        const e = item.sqlExpression;
        const parts = Array.isArray(e.parts) ? e.parts : [];
        if (!parts.length && !(typeof e.sql === "string" && e.sql.trim())) continue;
        const layer = selectKey(model, widget, item.useDataSource);
        if (!layer) continue;
        out.push({ layer: String(layer), hint: typeof item.sqlHint === "string" ? item.sqlHint : "", parts,
          join: String(e.logicalOperator).toUpperCase() === "OR" ? "OR" : "AND", sql: typeof e.sql === "string" ? e.sql.trim() : "",
          display: typeof e.displaySQL === "string" && e.displaySQL.trim() ? e.displaySQL.trim() : typeof e.sql === "string" ? e.sql.trim() : "", asks: askingClauses(parts) });
      }
    };
    // With no map (step 51), every layer the widget names is selected by its attributes: there is nothing else.
    if (c.useMap === false) read(isObject(c.dataAttributeInfo) ? c.dataAttributeInfo.dataSourceItems : []);
    else for (const v of Object.values(isObject(c.mapInfo) ? c.mapInfo : {})) if (isObject(v) && v.enableAttributeSelection === true) read(v.dataSourceItems);
    return out;
  }

  /** A selection by attributes as SQL, with the reader's answers: its stored SQL where it stands, else its parts'. */
  function selectAttributeWhere(entry, answers = {}, now = new Date()) {
    if (entry.sql && storedSqlStands(entry.parts)) return entry.sql;
    return exprSql(entry.parts, entry.join, answers, now);
  }

  /**
   * The relationships a selection by another layer's shapes offers, in the order Portal's builder lists them, each
   * with the query's `spatialRel`. The relationship is said of the features being selected: *contain* selects the
   * features that contain the shapes, which the query asks as the shapes being within them (INFERRED (qqqq)).
   */
  const SELECT_RELS = { Intersects: "esriSpatialRelIntersects", Contains: "esriSpatialRelWithin", Crosses: "esriSpatialRelCrosses",
    EnvelopeIntersects: "esriSpatialRelEnvelopeIntersects", IndexIntersects: "esriSpatialRelIndexIntersects", Overlaps: "esriSpatialRelOverlaps",
    Touches: "esriSpatialRelTouches", Within: "esriSpatialRelContains" };
  const SELECT_UNITS = { Meters: "esriSRUnit_Meter", Kilometers: "esriSRUnit_Kilometer", Feet: "esriSRUnit_Foot", Miles: "esriSRUnit_StatuteMile",
    NauticalMiles: "esriSRUnit_NauticalMile", Yards: "esriSRUnit_Foot" };

  /**
   * A Select widget's selection by another layer's shapes (`spatialSelection`, format §5.4; on in 119 of 530, 75
   * different): the layers whose selected features are the shapes (`useDataSources`, their `selection` view; none
   * named in 7, read as any layer of the map), the relationships offered (`Intersects` in 70 of the 75), and a distance
   * around the shapes (`buffer`, on in 59, in feet in 41). Null where it is off.
   */
  function selectSpatial(model, widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const sp = isObject(c.spatialSelection) ? c.spatialSelection : null;
    if (!sp || sp.enable !== true) return null;
    const sources = (Array.isArray(sp.useDataSources) ? sp.useDataSources : []).map(u => (isObject(u) ? selectKey(model, widget, { ...u, dataSourceId: u.mainDataSourceId || u.dataSourceId }) : null)).filter(Boolean);
    const named = (Array.isArray(sp.relationships) ? sp.relationships : []).filter(r => SELECT_RELS[r]);
    const rels = (named.length ? Object.keys(SELECT_RELS).filter(r => named.includes(r)) : ["Intersects"]).map(key => ({ key, rel: SELECT_RELS[key] }));
    const b = isObject(sp.buffer) ? sp.buffer : {};
    const distance = Number(b.distance);
    const unit = SELECT_UNITS[b.unit] ? b.unit : "Meters";
    return { sources: [...new Set(sources.map(String))], rels,
      buffer: b.enable === true ? { distance: Number.isFinite(distance) && distance >= 0 ? distance : 0, unit,
        units: SELECT_UNITS[unit], factor: unit === "Yards" ? 3 : 1 } : null };
  }

  /**
   * The tables and lists that read one layer of a web map, by id: what a Select widget's selection on that layer is
   * shared with (ADR-361 §5.12), as Experience Builder shares a selection with every widget of the same data source.
   */
  function layerReaders(model, itemId, layerId) {
    const out = [];
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w)) continue;
      const kind = kindOf(w.uri);
      if (kind !== "common/table" && kind !== "common/list" && kind !== "arcgis/feature-info") continue;
      const s = layerSource(model, useOf(w));
      if (s && s.type === "layerDataSource" && String(s.itemId) === String(itemId) && String(s.layerId) === String(layerId)) out.push(id);
    }
    return out;
  }

  function toDashboard(model, urlFilters = []) {
    const widgets = [];
    const drawn = new Set();
    const panels = new Map();
    const main = (source, extra = {}) => ({ type: "serviceDataset", name: "main", dataSource: source, ...extra });
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w)) continue;
      const kind = kindOf(w.uri);
      const c = isObject(w.config) ? w.config : {};
      const name = typeof w.label === "string" ? w.label : "";
      if (kind === "arcgis/arcgis-map") {
        const itemId = webMapOf(model, w);
        if (!itemId) continue;
        const tools = isObject(c.toolConfig) ? c.toolConfig : {};
        const mapTools = [];
        if (tools.canSearch) mapTools.push({ type: "searchTool" });
        if (tools.canBaseMap) mapTools.push({ type: "basemapGalleryTool" });
        if (tools.canLayers || tools.canMapLayers) mapTools.push({ type: "mapContentsTool" });
        if (tools.canLegend) mapTools.push({ type: "legendTool" });
        // Select on the map (step 91): the Select widget's own tools, in a panel of the map's tool bar.
        if (tools.canSelect) mapTools.push({ type: "pageTool", tool: "select", name: "Select" });
        // `disablePopUp` (2,472 of the public survey's 10,138 maps carry it, 1,586 true) turns the map's pop-ups off.
        // A click on a feature selects it in its layer, as in Portal's Experience Builder (ADR-361 §5.35 step 6).
        widgets.push({ type: "mapWidget", id, name, caption: "", itemId, mapTools, showNavigation: tools.canZoom !== false,
          showMeasureTool: tools.canMeasure === true, showLocate: tools.canLocate === true,
          showPopup: c.disablePopUp !== true, selectLayers: { events: dashboardEvents(mapClickActions(model, id)), follow: {}, ...(highlightOf(c.selectionHighlightColor) || {}) } });
        drawn.add(id);
      } else if (kind === "arcgis/feature-info") {
        // The dashboard runtime's details widget: one record at a time with Previous and Next (format §5.12).
        const source = layerSource(model, useOf(w));
        if (!source) continue;
        // What is shown is the web map's pop-up for the layer, every field where it has none; `title`, `fields`, `media`
        // and `attachments` turn its parts off, and `lastEditInfo` adds who edited the record last and when, where the
        // layer tracks edits. `styleType` is the text's style, not what is shown (INFERRED (dddddddd), from Portal's
        // guide: text follows the theme, *Custom* sets its size and colour, and a custom pop-up may keep its own):
        // `custom` is drawn in `style`'s colour, size and background. `limitGraphics` with `maxGraphics` above none
        // keeps that many records (ADR-361 §5.12).
        const st = isObject(c.style) ? c.style : {};
        const px = isObject(st.fontSize) && Number(st.fontSize.distance) > 1 ? `${Number(st.fontSize.distance)}${st.fontSize.unit === "rem" || st.fontSize.unit === "em" ? st.fontSize.unit : "px"}` : "";
        const textStyle = c.styleType === "custom" ? {
          color: typeof st.textColor === "string" ? st.textColor : "", background: typeof st.backgroundColor === "string" ? st.backgroundColor : "",
          fontSize: st.fontSizeType === "custom" ? px : "" } : null;
        const most = c.limitGraphics === true && Number.isInteger(Number(c.maxGraphics)) && Number(c.maxGraphics) > 0 ? Number(c.maxGraphics) : 0;
        widgets.push({ type: "detailsWidget", id, name, caption: "", showTitle: c.title !== false,
          usePopup: true, parts: { fields: c.fields !== false, media: c.media !== false, attachments: c.attachments !== false },
          lastEdit: c.lastEditInfo !== false,
          ...(textStyle && (textStyle.color || textStyle.background || textStyle.fontSize) ? { textStyle } : {}),
          ...(most ? { maxRecords: most } : {}),
          ...(typeof c.noDataMessage === "string" && c.noDataMessage.trim() ? { noDataState: { text: c.noDataMessage.trim() } } : {}),
          datasets: [main(source, { outFields: ["*"], maxFeatures: 2000 })] });
        drawn.add(id);
      } else if (kind === "common/table") {
        const layers = Array.isArray(c.layersConfig) ? c.layersConfig.filter(isObject) : [];
        const first = layers[0];
        const source = first ? layerSource(model, first.useDataSource) : null;
        if (!source) continue;
        const fields = Array.isArray(first.tableFields) ? first.tableFields.filter(f => isObject(f) && typeof f.name === "string") : [];
        widgets.push({ type: "tableWidget", id, name, caption: "", datasets: [main(source, { outFields: ["*"], maxFeatures: 2000 })],
          columnSettings: fields.map(f => ({ fieldName: f.name, title: f.alias || f.name, visible: f.visible !== false })) });
        drawn.add(id);
      } else if (kind === "common/list") {
        const uses = Array.isArray(w.useDataSources) ? w.useDataSources : [];
        const source = layerSource(model, uses[0]);
        if (!source) continue;
        const order = Array.isArray(c.sorts) ? c.sorts : [];
        // Its rows as the Text widgets it holds write them (step 79); the layer's display field where it holds none.
        const row = listRowTemplate(model, w);
        widgets.push({ type: "listWidget", id, name, caption: "", text: row ? row.text : "", ...(row && row.script ? { arcadeEnabled: true, expression: row.script } : {}), ...(row && row.rows ? { rowScripts: row.rows } : {}), ...(row && row.layout ? { rowLayout: row.layout } : {}),
          datasets: [main(source, { outFields: ["*"], maxFeatures: Number(c.maxItems) || 100,
            orderByFields: order.filter(isObject).map(s => `${s.fieldName || s.field || ""} ${String(s.order || "ASC").toUpperCase()}`).filter(s => s.trim().length > 4) })] });
        drawn.add(id);
      } else if (kind === "common/chart") {
        const chart = isObject(c.webChart) ? c.webChart : null;
        const uses = Array.isArray(w.useDataSources) ? w.useDataSources : [];
        const source = layerSource(model, uses[0]);
        if (!chart || !source) continue;
        const q = isObject(chart.dataSource) && isObject(chart.dataSource.query) ? chart.dataSource.query : {};
        const series = Array.isArray(chart.series) ? chart.series.filter(isObject) : [];
        const pie = series.length && series[0].type === "pieSeries";
        widgets.push({ type: pie ? "pieChartWidget" : "serialChartWidget", id, name, caption: "", categoryType: "groupByValues",
          category: { fieldName: (q.groupByFieldsForStatistics || [])[0] || (series[0] && series[0].x) || "" },
          chartConfig: chart,
          datasets: [main(source, {
            groupByFields: Array.isArray(q.groupByFieldsForStatistics) ? q.groupByFieldsForStatistics : [],
            statisticDefinitions: Array.isArray(q.outStatistics) ? q.outStatistics : [],
            orderByFields: Array.isArray(q.orderByFields) ? q.orderByFields : [],
          })] });
        drawn.add(id);
      } else if (kind === "arcgis/legend" || kind === "arcgis/map-layers" || kind === "arcgis/bookmark" || kind === "common/search"
        || kind === "arcgis/basemap-gallery" || kind === "arcgis/coordinates" || kind === "arcgis/measurement") {
        const map = mapsOf(w)[0] || null;
        const panel = { legend: "legend", "map-layers": "layers", bookmark: "bookmarks", search: "search", "basemap-gallery": "basemap", coordinates: "coordinates", measurement: "measure" }[kind.split("/")[1]];
        // A Search with no map searches its layers alone, and its result filters what reads them (step 86).
        if (!map && kind === "common/search" && searchOptions(w).sources.some(s => s.kind === "layer")) panels.set(id, { kind: "search", mapId: null });
        if (map) panels.set(id, { kind: panel, mapId: map, bookmarks: kind === "arcgis/bookmark" && Array.isArray(c.bookmarks) && c.bookmarks.length ? c.bookmarks : null,
          ...(kind === "arcgis/measurement" ? { measure: measureOptions(w) } : {}),
          ...(kind === "arcgis/basemap-gallery" ? { basemaps: basemapGalleryOptions(w) } : {}) });
      }
    }
    // A selection's actions (format §6), as the dashboard's events on the widget the selection is made in.
    const acts = selectionActions(model);
    // A table or a list reading a Feature Info's layer narrows it to the rows picked there: in Portal a selection is
    // the data source's, and every widget using it shows it (INFERRED (x)). Written as the filter a dashboard uses.
    for (const [fid, fw] of Object.entries(model.widgets)) {
      if (!isObject(fw) || kindOf(fw.uri) !== "arcgis/feature-info" || !drawn.has(fid)) continue;
      const s = JSON.stringify(layerSource(model, useOf(fw)));
      for (const [sid, sw] of Object.entries(model.widgets)) {
        if (!isObject(sw) || !drawn.has(sid) || !["common/table", "common/list"].includes(kindOf(sw.uri))) continue;
        if (JSON.stringify(layerSource(model, useOf(sw))) !== s) continue;
        const list = acts.get(sid) || [];
        if (!list.some(a => a.target === fid)) list.push({ action: "filter", target: fid, layer: null });
        acts.set(sid, list);
      }
    }
    // A Feature Info reading one of a map's layers shows the feature clicked there: in Portal a selection is the data
    // source's, and every widget reading it shows it (INFERRED (x), and (ppp) for the map's own).
    for (const mw of widgets) {
      if (mw.type !== "mapWidget") continue;
      for (const [fid, fw] of Object.entries(model.widgets)) {
        if (!isObject(fw) || kindOf(fw.uri) !== "arcgis/feature-info" || !drawn.has(fid)) continue;
        const s = layerSource(model, useOf(fw));
        if (!s || s.type !== "layerDataSource" || String(s.itemId) !== String(mw.itemId)) continue;
        (mw.selectLayers.follow[s.layerId] = mw.selectLayers.follow[s.layerId] || []).push(fid);
      }
      // `showPopupUponSelection`: a record picked in a table or a list of one of this map's layers opens its pop-up.
      const mc = isObject(model.widgets[mw.id] && model.widgets[mw.id].config) ? model.widgets[mw.id].config : {};
      if (mc.showPopupUponSelection !== true || !mw.showPopup) continue;
      for (const [sid, sw] of Object.entries(model.widgets)) {
        if (!isObject(sw) || !drawn.has(sid) || !["common/table", "common/list"].includes(kindOf(sw.uri))) continue;
        const s = layerSource(model, useOf(sw));
        if (!s || s.type !== "layerDataSource" || String(s.itemId) !== String(mw.itemId)) continue;
        const list = acts.get(sid) || [];
        if (!list.some(a => a.action === "identify" && a.target === mw.id)) list.push({ action: "identify", target: mw.id, layer: null });
        acts.set(sid, list);
      }
    }
    for (const w of widgets) { const events = dashboardEvents(acts.get(w.id)); if (events.length) w.events = events; }
    // A map's own extent: other maps kept on its place, and widgets filtered to its area (§5.35 step 7).
    for (const w of widgets) {
      if (w.type !== "mapWidget") continue;
      const moved = mapExtentEvents(model, w.id);
      if (moved.length) w.events = [...(w.events || []), ...moved];
    }
    // A table or a list reading the layer a Survey123 widget opens records of, or fills a new response from, lets its
    // rows be picked even with no action of its own: picking one is how a record reaches the form (UX review 48). The
    // runtime makes a widget's rows pickable where it is the source of an action, or where it says `selectable`.
    const followed = new Set();
    // A Feature Report reports on the records selected in its layer, so a table or a list reading it lets them be picked too.
    for (const rw of Object.values(model.widgets)) {
      if (!isObject(rw) || kindOf(rw.uri) !== "common/feature-report") continue;
      const o = reportOptions(rw);
      const s = o.use ? layerSource(model, o.use) : null;
      if (s) followed.add(JSON.stringify(s));
    }
    for (const sw of Object.values(model.widgets)) {
      if (!isObject(sw) || kindOf(sw.uri) !== "survey123") continue;
      const o = surveyOptions(sw);
      if (!o.use || !(o.mode === "edit" || o.mode === "view" || o.linked)) continue;
      const s = layerSource(model, o.use);
      if (s) followed.add(JSON.stringify(s));
    }
    if (followed.size) {
      for (const w of widgets) {
        if (w.type !== "tableWidget" && w.type !== "listWidget") continue;
        const mw = model.widgets[w.id];
        const s = mw ? layerSource(model, useOf(mw)) : null;
        if (s && followed.has(JSON.stringify(s))) w.selectable = true;
      }
    }
    // A table or a list with data actions lets its rows be picked: an action works on the records selected (ADR-361 §5.35
    // step 49, INFERRED).
    for (const w of widgets) {
      if (w.type !== "tableWidget" && w.type !== "listWidget") continue;
      const mw = model.widgets[w.id];
      if (mw && dataActionsOf(model, mw)) w.selectable = true;
    }
    // A Filter widget's layers, each a source that nothing draws, filtering every widget reading that layer (format §5.3).
    const filters = new Map();
    // Set filter (ADR-361 §5.35 step 50): a source of its own for each widget that offers it, `xbs:<widget>:<data source>`,
    // filtering every widget and map layer reading the same layer, as a Filter widget's does.
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || !dataActionsOf(model, w)) continue;
      const acts = dataActionsOf(model, w);
      if (!acts.setFilter) continue;
      const kind = kindOf(w.uri);
      const uses = kind === "arcgis/query" ? queryItems(w).map(q => q.use).filter(Boolean)
        : kind === "common/table" ? tableSheets(model, w).map(sh => sh.use) : [useOf(w)].filter(Boolean);
      for (const use of uses) {
        const ds = use && (use.mainDataSourceId || use.dataSourceId);
        if (!ds) continue;
        const sid = `xbs:${id}:${ds}`;
        if (filters.has(sid)) continue;
        const targets = filterTargets(model, use);
        filters.set(sid, { widgetId: id, targets });
        if (targets.length) widgets.push({ type: "xbFilter", id: sid, name: typeof w.label === "string" ? w.label : "",
          events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
      }
    }
    // A widget's output (step 51): a source of its own, `xbo:<output>`, filtering what reads the output to the
    // producer's last result. Nothing until it has one (presetFilters).
    for (const [out, o] of outputSources(model)) {
      const targets = outputReaders(model, out).map(r => ({ targetId: `${r}#main`, by: "whereClause" }));
      const sid = `xbo:${out}`;
      filters.set(sid, { widgetId: o.widgetId, targets });
      if (targets.length) widgets.push({ type: "xbFilter", id: sid, name: o.name || "", events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
    }
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || kindOf(w.uri) !== "common/filter") continue;
      for (const s of filterSources(model, w).values()) {
        const targets = filterTargets(model, s.use);
        filters.set(s.id, { widgetId: id, targets });
        if (targets.length) widgets.push({ type: "xbFilter", id: s.id, name: typeof w.label === "string" ? w.label : "",
          events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
      }
    }
    // A chart's statistics offered as data (ADR-361 §5.35): the runtime hands the rows it drew to the page.
    for (const w of widgets) {
      const mw = model.widgets[w.id];
      if (!mw || kindOf(mw.uri) !== "common/chart") continue;
      const out = [...pageOutputs(model)].find(([, o]) => o.widgetId === w.id);
      if (out) { w.xbOutput = out[0]; w.xbOutputId = out[1].idField; }
    }
    // A message's *filter data record*, or a map's filter with a condition of its own (format §6): a source of its
    // own, `xbm:<message>:<action>:<entry>`, filtering what reads the target data to the records the trigger names.
    for (const a of messageDataActions(model)) {
      if (a.action !== "filter" || filters.has(a.id)) continue;
      const targets = filterTargets(model, a.to);
      filters.set(a.id, { widgetId: a.trigger, targets });
      if (targets.length) widgets.push({ type: "xbFilter", id: a.id, name: "", events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
    }
    // A Search whose results filter (`enableFiltering`), or that has no map to go to: one source a layer it searches,
    // filtering what reads that layer to the result chosen (§5.35 step 86).
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || kindOf(w.uri) !== "common/search") continue;
      const o = searchOptions(w);
      if (!o.filtering && mapsOf(w).length) continue;
      for (const s of o.sources) {
        const ds = s.kind === "layer" && s.use && (s.use.mainDataSourceId || s.use.dataSourceId);
        if (!ds) continue;
        const sid = searchFilterId(id, s.use);
        if (filters.has(sid)) continue;
        const targets = filterTargets(model, s.use);
        filters.set(sid, { widgetId: id, targets });
        if (targets.length) widgets.push({ type: "xbFilter", id: sid, name: typeof w.label === "string" ? w.label : "",
          events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
      }
    }
    // A Timeline on its own layers (not a web map's): one source a layer, filtering what reads it (ADR-361 §5.35 step 3).
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || kindOf(w.uri) !== "common/timeline") continue;
      if (timelineOptions(w).source !== "FEATURE_LAYER") continue;
      for (const use of Array.isArray(w.useDataSources) ? w.useDataSources : []) {
        const ds = use && (use.mainDataSourceId || use.dataSourceId);
        if (!ds) continue;
        const targets = filterTargets(model, use);
        const sid = `xbt:${id}:${ds}`;
        filters.set(sid, { widgetId: id, targets });
        if (targets.length) widgets.push({ type: "xbFilter", id: sid, name: typeof w.label === "string" ? w.label : "",
          events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
      }
    }
    // A Date Filter: one source a layer, as a Filter widget's, filtering every map layer and widget reading it (§5.29).
    for (const [id, w] of Object.entries(model.widgets)) {
      if (!isObject(w) || kindOf(w.uri) !== "common/date-filter") continue;
      for (const l of dateFilterLayers(w)) {
        const targets = filterTargets(model, l.use);
        const sid = `xbd:${id}:${l.ds}`;
        filters.set(sid, { widgetId: id, targets });
        if (targets.length) widgets.push({ type: "xbFilter", id: sid, name: typeof w.label === "string" ? w.label : "",
          events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
      }
    }
    // The page's address filters (`data_filter`, step 82): one source a layer it names, filtering what reads it.
    for (const f of Array.isArray(urlFilters) ? urlFilters : []) {
      const use = urlSelectionUse(model, f.ds);
      if (!use) continue;
      const targets = filterTargets(model, use);
      const sid = `xbu:${f.ds}`;
      if (filters.has(sid) || !targets.length) continue;
      filters.set(sid, { widgetId: "", targets, where: f.where });
      widgets.push({ type: "xbFilter", id: sid, name: "", events: [{ type: "selectionChanged", actions: [{ type: "filter", targets }] }] });
    }
    const raw = {
      version: "4.30.0", authoringApp: "graticula-experience", timeZone: "system",
      desktopView: { type: "desktop", widgets,
        layout: { type: "dockingLayout", rootElement: { type: "stackLayoutElement", id: "xb-root", orientation: "col", width: 1, height: 1,
          elements: widgets.filter(w => w.type !== "xbFilter").map(w => ({ type: "itemLayoutElement", id: `xb-${w.id}`, widgetId: w.id, width: 1, height: 1 })) } } },
    };
    return { raw, drawn, panels, filters };
  }

  /**
   * A new experience: one page, an empty FIXED layout, nothing else — Studio's own blank, not a template of Esri's.
   * The keys every observed configuration carries are present and empty (format §2).
   */
  function blank(version = "1.17.0") {
    return {
      pages: { page_0: { id: "page_0", label: "Page", mode: "FIT_WINDOW", type: "NORMAL", layout: { LARGE: "layout_0" }, isDefault: true, isVisible: true } },
      layouts: { layout_0: { type: "FIXED", content: {}, order: [] } },
      exbVersion: version, mainSizeMode: "LARGE", theme: "themes/default/", forBuilderAttributes: { lockLayout: false },
      template: "blankfullscreen", widgets: {}, widgetsManifest: {}, views: {}, sections: {}, dialogs: {}, messageConfigs: {},
      dataSources: {}, pageStructure: [{ page_0: [] }],
    };
  }

  /**
   * A new page (format §3): its own empty FIXED layout, listed last in `pageStructure`, shown in a menu. Returns its id.
   */
  function addPage(raw, label) {
    raw.pages = isObject(raw.pages) ? raw.pages : {};
    raw.layouts = isObject(raw.layouts) ? raw.layouts : {};
    const id = nextId(raw.pages, "page");
    const layout = nextId(raw.layouts, "layout");
    raw.layouts[layout] = { type: "FIXED", content: {}, order: [] };
    raw.pages[id] = { id, label: String(label || id), mode: "FIT_WINDOW", type: "NORMAL", layout: { LARGE: layout }, isDefault: false, isVisible: true };
    raw.pageStructure = Array.isArray(raw.pageStructure) ? raw.pageStructure : [];
    raw.pageStructure.push({ [id]: [] });
    return id;
  }

  /**
   * A new folder (ADR-361 §5.35 step 41): a heading in a menu for the pages put under it, with no layout — the keys the
   * corpus's 122 folders carry. Listed last. Returns its id.
   */
  function addFolder(raw, label) {
    raw.pages = isObject(raw.pages) ? raw.pages : {};
    const id = nextId(raw.pages, "page");
    raw.pages[id] = { id, label: String(label || id), type: "FOLDER", isVisible: true, isDefault: false };
    raw.pageStructure = Array.isArray(raw.pageStructure) ? raw.pageStructure : [];
    raw.pageStructure.push({ [id]: [] });
    return id;
  }

  /** A new link in a menu (step 41): an address, empty until the author writes one, opening in a new tab. Returns its id. */
  function addLinkPage(raw, label) {
    raw.pages = isObject(raw.pages) ? raw.pages : {};
    const id = nextId(raw.pages, "page");
    raw.pages[id] = { id, label: String(label || id), type: "LINK", linkUrl: "", openTarget: "_blank", isVisible: true, isDefault: false };
    raw.pageStructure = Array.isArray(raw.pageStructure) ? raw.pageStructure : [];
    raw.pageStructure.push({ [id]: [] });
    return id;
  }

  /** `pageStructure` written from a tree of `{ id, under }`, in the shape Portal writes: ids under each entry. */
  const writeTree = (raw, tree) => { raw.pageStructure = tree.map(n => ({ [n.id]: n.under.slice() })); };

  /**
   * Puts a page at the top level or under a top-level page or folder, last there (step 41). A page with pages under it
   * stays at the top: the menu has two levels. Returns false when the place is not one it may go.
   */
  function placePage(raw, id, parent) {
    const tree = read(raw).pageTree.map(n => ({ id: n.id, under: n.under.slice() }));
    const own = tree.find(n => n.id === id);
    if (parent) {
      const to = tree.find(n => n.id === parent);
      if (!to || parent === id || (own && own.under.length) || pageKind(raw.pages[parent]) === "LINK") return false;
    }
    const rest = tree.filter(n => n.id !== id).map(n => ({ id: n.id, under: n.under.filter(u => u !== id) }));
    if (parent) rest.find(n => n.id === parent).under.push(id);
    else rest.push({ id, under: own ? own.under : [] });
    writeTree(raw, rest);
    return true;
  }

  /** Moves a page one place earlier (-1) or later (1) among those beside it (step 41). Returns false at an end. */
  function movePage(raw, id, by) {
    const tree = read(raw).pageTree.map(n => ({ id: n.id, under: n.under.slice() }));
    const list = tree.some(n => n.id === id) ? tree : (tree.find(n => n.under.includes(id)) || {}).under;
    if (!list) return false;
    const at = list.findIndex(x => (typeof x === "string" ? x : x.id) === id);
    const to = at + by;
    if (at < 0 || to < 0 || to >= list.length) return false;
    [list[at], list[to]] = [list[to], list[at]];
    writeTree(raw, tree);
    return true;
  }

  /**
   * Takes a page out of the menu's structure; the pages under it move up to where it was, so removing a folder or a page
   * loses no other page (INFERRED (iiiii): Portal's builder was not watched removing one).
   */
  function unlistPage(raw, id) {
    const tree = read(raw).pageTree.map(n => ({ id: n.id, under: n.under.slice() }));
    const out = [];
    for (const n of tree) {
      if (n.id === id) { for (const u of n.under) out.push({ id: u, under: [] }); continue; }
      out.push({ id: n.id, under: n.under.filter(u => u !== id) });
    }
    writeTree(raw, out.filter(n => raw.pages && raw.pages[n.id]));
  }

  /**
   * A new window (format §3.1): in the middle of the page, covering it until closed, its own empty FIXED layout. The keys
   * are the ones every observed window carries; `label` is Studio's, for its name (INFERRED (q)). Returns its id.
   */
  function addDialog(raw, label) {
    raw.dialogs = isObject(raw.dialogs) ? raw.dialogs : {};
    raw.layouts = isObject(raw.layouts) ? raw.layouts : {};
    const id = nextId(raw.dialogs, "dialog");
    const layout = nextId(raw.layouts, "layout");
    raw.layouts[layout] = { type: "FIXED", content: {}, order: [] };
    raw.dialogs[id] = JSON.parse('{"mode":"FIXED","blockPage":true,"sizeMode":{"LARGE":{"position":"MIDDLE_CENTER","width":"480px","height":"360px",'
      + '"offsetX":0,"offsetY":0,"widthMode":"CUSTOM","heightMode":"CUSTOM"}},"dialogBackground":{"color":"var(--light)","fillType":"fill",'
      + '"image":{"url":""}},"overlayColor":"var(--dark-900)","isSplash":false,"closeWhenClickOverlay":true,"interactionType":null,'
      + '"interactionStyles":null,"confirmBeforeClose":false,"alwaysShowConfirmation":false,"border":{"color":"var(--light-300)","type":"solid","width":"1px"}}');
    Object.assign(raw.dialogs[id], { id, label: String(label || id), layout: { LARGE: layout }, index: Object.keys(raw.dialogs).length - 1 });
    return id;
  }

  /**
   * A page's own layout for a screen size (ADR-361 §5.14): a copy of the layout the size follows now, the same widgets
   * where they were, which the author then places for that size. Returns its id, or the one it already had.
   */
  function ownLayout(raw, pageId, size) {
    const p = raw.pages && raw.pages[pageId];
    if (!isObject(p)) return null;
    p.layout = isObject(p.layout) ? p.layout : {};
    return ownIn(raw, p.layout, size);
  }

  /**
   * A layout of its own at a size, for whatever holds a `{ LARGE, MEDIUM, SMALL }` map of layout ids — a page, a
   * window, a container's slot (ADR-361 §5.35 step 19): a copy of the layout the size follows now. Returns its id, or
   * the one it already had.
   */
  function ownIn(raw, sizes, size) {
    if (!isObject(sizes) || !SIZES.includes(size)) return null;
    if (sizes[size]) return sizes[size];
    const from = layoutFor(sizes, size);
    const source = from && raw.layouts[from];
    const id = nextId(raw.layouts, "layout");
    raw.layouts[id] = source ? JSON.parse(JSON.stringify(source)) : { type: "FIXED", content: {}, order: [] };
    sizes[size] = id;
    return id;
  }

  /**
   * `ownIn`'s undoing: the size's layout gone, and every widget that was placed only there with it. The large layout is
   * never removed. Returns the ids of the widgets removed.
   */
  function followIn(raw, sizes, size) {
    if (!isObject(sizes) || size === "LARGE" || !sizes[size]) return [];
    const id = sizes[size];
    const held = elements(raw.layouts[id]).map(el => el.widgetId).filter(Boolean);
    delete sizes[size];
    delete raw.layouts[id];
    const placed = new Set();
    for (const l of Object.values(raw.layouts)) for (const el of elements(l)) if (el.widgetId) placed.add(el.widgetId);
    const gone = held.filter(w => !placed.has(w));
    for (const w of gone) delete raw.widgets[w];
    return gone;
  }

  /** A view's own layout at a size (step 43): 11,830 of the corpus's 35,785 views have all three. */
  function ownViewLayout(raw, viewId, size) {
    const v = raw.views && raw.views[viewId];
    if (!isObject(v)) return null;
    v.layout = isObject(v.layout) ? v.layout : {};
    return ownIn(raw, v.layout, size);
  }

  /** A view's layout at a size made to follow the larger one again; the widgets placed only there go with it. */
  function followViewLayout(raw, viewId, size) {
    const v = raw.views && raw.views[viewId];
    return isObject(v) ? followIn(raw, v.layout, size) : [];
  }

  /** Whether a view's layout at a size is the larger one's it follows. */
  const viewLayoutFollows = (view, size) => size !== "LARGE" && !(isObject(view) && isObject(view.layout) && view.layout[size]);

  /** A window's own layout at a size (step 19): 1,655 of the survey's 5,033 windows have a phone one. */
  function ownDialogLayout(raw, dialogId, size) {
    const d = raw.dialogs && raw.dialogs[dialogId];
    if (!isObject(d)) return null;
    d.layout = isObject(d.layout) ? d.layout : {};
    return ownIn(raw, d.layout, size);
  }

  /** A window's layout at a size made to follow the larger one again; the widgets placed only there go with it. */
  function followDialogLayout(raw, dialogId, size) {
    const d = raw.dialogs && raw.dialogs[dialogId];
    return isObject(d) ? followIn(raw, d.layout, size) : [];
  }

  /** Whether a window's layout at a size is the larger one's it follows. */
  const dialogLayoutFollows = (dialog, size) => size !== "LARGE" && !(isObject(dialog) && isObject(dialog.layout) && dialog.layout[size]);

  /**
   * A size made to follow the larger one again: its own layout gone, and every widget that was placed only there with
   * it. The large layout is never removed. Returns the ids of the widgets removed.
   */
  function followLayout(raw, pageId, size) {
    const p = raw.pages && raw.pages[pageId];
    return isObject(p) ? followIn(raw, p.layout, size) : [];
  }

  /**
   * What a container holds, given a layout of its own at a screen size (ADR-361 §5.35 step 17): a copy of the layout
   * that size follows now. 51,559 of the survey's 139,600 container layouts have a phone layout of their own. Returns
   * its id, or the one it already had.
   */
  function ownWidgetLayout(raw, widgetId, slot, size) {
    const w = raw.widgets && raw.widgets[widgetId];
    if (!isObject(w) || !isObject(w.layouts) || !isObject(w.layouts[slot])) return null;
    return ownIn(raw, w.layouts[slot], size);
  }

  /**
   * A container's layout at a size made to follow the larger one again: the size's layout gone, and every widget that
   * was placed only there with it, as `followLayout` does for a page. Returns the ids of the widgets removed.
   */
  function followWidgetLayout(raw, widgetId, slot, size) {
    const w = raw.widgets && raw.widgets[widgetId];
    return isObject(w) && isObject(w.layouts) ? followIn(raw, w.layouts[slot], size) : [];
  }

  /**
   * A widget or a section taken out of one layout only (ADR-361 §5.35 step 16): a page's phone layout without what
   * its large one shows, as 4,296 of the survey's 5,107 phone layouts are. A grid keeps the place, empty, as Remove
   * does. Returns whether anything was taken out.
   */
  function removeFromLayout(layout, id) {
    if (!isObject(layout) || !isObject(layout.content)) return false;
    let taken = false;
    for (const [k, el] of Object.entries(layout.content)) {
      if (!isObject(el) || (el.widgetId !== id && el.sectionId !== id)) continue;
      taken = true;
      if (layout.type === "GRID") { delete el.widgetId; delete el.sectionId; delete el.type; el.isPending = true; continue; }
      delete layout.content[k];
      if (Array.isArray(layout.order)) layout.order = layout.order.filter(x => x !== k);
    }
    return taken;
  }

  /** Whether a widget or a section is placed in any layout of the experience. */
  function isPlaced(raw, id) {
    return Object.values(isObject(raw.layouts) ? raw.layouts : {}).some(l => elements(l).some(el => el.widgetId === id || el.sectionId === id));
  }

  /**
   * What a page shows at another of its sizes and not at this one, where this one has a layout of its own: what *Put
   * back* offers. Each once, from the first size that shows it, large first; empty where the size follows another.
   */
  function missingAt(raw, pageId, size) {
    const p = raw.pages && raw.pages[pageId];
    return isObject(p) ? missingIn(raw, p.layout, size) : [];
  }

  /** `missingAt` for any holder's `{ LARGE, MEDIUM, SMALL }` map: a page's, a window's, a container slot's. */
  function missingIn(raw, sizes, size) {
    const p = { layout: sizes };
    const own = isObject(sizes) ? sizes[size] : null;
    if (!own || !isObject(raw.layouts[own])) return [];
    const here = new Set(elements(raw.layouts[own]).map(el => el.widgetId || el.sectionId).filter(Boolean));
    const out = [];
    for (const s of SIZES) {
      const lid = p.layout[s];
      if (!lid || lid === own) continue;
      for (const el of elements(raw.layouts[lid])) {
        const id = el.widgetId || el.sectionId;
        if (!id || here.has(id) || out.some(x => x.id === id)) continue;
        if (!(raw.widgets && raw.widgets[id]) && !(raw.sections && raw.sections[id])) continue;
        out.push({ id, from: lid });
      }
    }
    return out;
  }

  /**
   * One of `missingAt`'s put back at this size: where it is at the size it came from when both layouts are FIXED,
   * otherwise where this layout puts what is added. Returns the element's key, or null.
   */
  function putBack(raw, pageId, size, id) {
    const p = raw.pages && raw.pages[pageId];
    return isObject(p) ? putBackIn(raw, p.layout, size, id) : null;
  }

  /** `putBack` for any holder's `{ LARGE, MEDIUM, SMALL }` map. */
  function putBackIn(raw, sizes, size, id) {
    const hit = missingIn(raw, sizes, size).find(x => x.id === id);
    if (!hit) return null;
    const layout = raw.layouts[sizes[size]];
    const source = raw.layouts[hit.from];
    const was = Object.values(source.content || {}).find(el => isObject(el) && (el.widgetId === id || el.sectionId === id));
    const ref = { type: was && was.type ? was.type : raw.sections && raw.sections[id] ? "SECTION" : "WIDGET", ...(raw.sections && raw.sections[id] ? { sectionId: id } : { widgetId: id }) };
    if (layout.type && layout.type !== "FIXED") return placeIn(layout, ref);
    layout.content = isObject(layout.content) ? layout.content : {};
    layout.order = Array.isArray(layout.order) ? layout.order : [];
    const key = nextKey(layout);
    let el;
    if ((!source.type || source.type === "FIXED") && was && isObject(was.bbox)) el = JSON.parse(JSON.stringify(was));
    else { el = ref; const spot = freeSpot(layout, 30, 20); placeAt(el, { l: Math.min(spot.l, 70), t: Math.min(spot.t, 80), w: 30, h: 20 }); }
    layout.content[key] = el;
    layout.order.push(key);
    return key;
  }

  // ------------------------------------------------------------------------------------------- sections and views

  /** A section's views in their order, the ones the experience holds (format §3.2). */
  function sectionViews(model, sectionId) {
    const s = isObject(model.sections) ? model.sections[sectionId] : null;
    const views = isObject(model.views) ? model.views : {};
    return isObject(s) && Array.isArray(s.views) ? s.views.map(String).filter(v => isObject(views[v])) : [];
  }

  /**
   * The view a section opens on (ADR-361 §5.35 step 43): its `defaultView` where it still holds that view (1,435 of the
   * corpus's 10,403 sections name one), else its first.
   */
  function sectionStart(model, sectionId) {
    const views = sectionViews(model, sectionId);
    const s = isObject(model.sections) ? model.sections[sectionId] : null;
    const named = isObject(s) && s.defaultView != null ? String(s.defaultView) : "";
    return views.includes(named) ? named : views[0] || null;
  }

  /**
   * How a section goes from one view to the next (step 43): `FADE`, `PUSH`, `COVER`, `CUBE` or `BOX`, across (`H`, the
   * default) or down (`V`); `null` for none — `None`, a missing transition, or a type not known.
   */
  function sectionTransition(section) {
    const tr = isObject(section) && isObject(section.transition) ? section.transition : {};
    const type = String(tr.type || "").toUpperCase();
    if (!["FADE", "PUSH", "COVER", "CUBE", "BOX"].includes(type)) return null;
    return { type, down: String(tr.direction || "").toUpperCase() === "V" };
  }

  /**
   * Whether a section plays its views by itself (step 43), and how: every `interval` seconds — 5 where it names none or
   * one below a second, the commonest the corpus names (INFERRED (kkkkk)) — round to the first after the last only when
   * `loop` says so. `null` when it does not play or has fewer than two views.
   */
  function sectionPlay(model, sectionId) {
    const s = isObject(model.sections) ? model.sections[sectionId] : null;
    if (!isObject(s) || s.autoPlay !== true || sectionViews(model, sectionId).length < 2) return null;
    const n = Number(s.interval);
    return { seconds: Number.isFinite(n) && n >= 1 ? Math.min(n, 3600) : 5, loop: s.loop === true };
  }

  /**
   * A view's own look (step 43): its colour, its text's colour and its picture — `backgroundIMage`, so spelled in the
   * format — placed as `backgroundPosition` says (`fit` 6,728, `fill`, `center`, `stretch`). `null` parts are absent.
   */
  function viewLook(view, itemId) {
    const v = isObject(view) ? view : {};
    const im = isObject(v.backgroundIMage) ? v.backgroundIMage : {};
    const url = String(im.url || im.originalUrl || "").trim();
    const size = { fit: "contain", center: "auto", stretch: "100% 100%" }[v.backgroundPosition] || "cover";
    return {
      color: typeof v.backgroundColor === "string" && v.backgroundColor.trim() ? v.backgroundColor.trim() : null,
      ink: typeof v.textColor === "string" && v.textColor.trim() ? v.textColor.trim() : null,
      picture: url ? { url: resourceUrl(url, itemId), size } : null,
    };
  }

  /** A view's icon as the format carries it, an SVG string (3,521 views), or "". It is drawn as an image, never run. */
  const viewIcon = view => (isObject(view) && isObject(view.icon) && typeof view.icon.svg === "string" && /^\s*<svg[\s>]/i.test(view.icon.svg) ? view.icon.svg : "");

  /**
   * A Menu's or a Navigator's own look, where its `advanced` switch is on (§5.35 step 65): each state of an item —
   * `default`, `hover`, `active`, `disabled` — as CSS declarations from its text colour, fill, bold, italic,
   * underline, strike, size, corners, border and icon; the sizes and gap of `variant.size` and `gutter`; the corners
   * of `variant.root`; and a menu's `paper`, the box round it. Only values that are colours, lengths or the theme's
   * variables are kept, so nothing an author wrote can run or break out of its rule.
   */
  /**
   * An icon as the format stores it on a menu, a page and a navigator (`{ svg, properties: { size, color } }`, step 65):
   * its SVG, drawn as a mask and never run, or "", and its size and colour as CSS, only where they are a length and a
   * colour.
   */
  function svgIcon(icon) {
    const svg = isObject(icon) && typeof icon.svg === "string" && /^\s*<svg[\s>]/i.test(icon.svg) && icon.svg.length < 20000 ? icon.svg : "";
    const pr = svg && isObject(icon.properties) ? icon.properties : {};
    const size = Number(pr.size);
    const colour = String(pr.color || "").trim();
    const css = [
      Number.isFinite(size) && size >= 8 && size <= 64 ? `inline-size:${size}px;block-size:${size}px` : "",
      /^#[0-9a-f]{3,8}$/i.test(colour) || /^(rgb|hsl)a?\([\d\s.,%/]+\)$/i.test(colour) || /^var\(--[a-z0-9-]+\)$/i.test(colour) ? `color:${colour}` : "",
    ].filter(Boolean).join(";");
    return { svg, css };
  }

  /**
   * A Widget Controller's own look (§5.35 step 67): the space between its buttons (`appearance.space`), their size and
   * shape (`card.avatar`: `sm`, `default`, `lg` or a `custom` button and icon size; `circle`, `rectangle`, `square`),
   * whether an open widget's button carries a dot (`showIndicator`) and a name when pointed at (`showTooltip`), and,
   * where `advanced` is on, each state's fill, text and icon colour, bold, border and shadow (`card.variant`) in the
   * shape `navVariant` gives, so the same scoped rule draws it.
   */
  function controllerLook(appearance) {
    const a = isObject(appearance) ? appearance : {};
    const card = isObject(a.card) ? a.card : {};
    const av = isObject(card.avatar) ? card.avatar : {};
    const num = (v, lo, hi) => (Number.isFinite(Number(v)) && v !== null && v !== "" ? Math.max(lo, Math.min(hi, Number(v))) : null);
    const sized = { sm: [32, 16], default: [36, 20], lg: [48, 24] };
    let [size, icon] = sized[av.size] || sized.default;
    if (av.size === "custom") { size = num(av.buttonSize, 24, 96) || size; icon = num(av.iconSize, 12, 64) || icon; icon = Math.min(icon, size); }
    const out = {
      space: num(a.space, 0, 48) || 0,
      size, icon,
      shape: ["circle", "rectangle", "square"].includes(av.shape) ? av.shape : "circle",
      indicator: card.showIndicator === true,
      tooltip: card.showTooltip !== false,
      variant: navVariant(false),
    };
    if (a.advanced !== true || !isObject(card.variant)) return out;
    const ink = c => {
      const s = String(c === undefined || c === null ? "" : c).trim();
      return /^var\(--[a-z0-9-]+\)$/i.test(s) || /^#[0-9a-f]{3,8}$/i.test(s) || /^(rgb|hsl)a?\([\d\s.,%/]+\)$/i.test(s) ? s : "";
    };
    const px = v => (/^-?\d{1,3}(\.\d+)?px$/.test(String(v || "").trim()) ? String(v).trim() : "");
    const item = {};
    const v = card.variant;
    for (const k of ["default", "hover", "active", "disabled"]) {
      const o = isObject(v[k]) ? v[k] : null;
      if (!o) continue;
      item[k] = { color: o.color, bg: o.bg, bold: o.bold, border: o.border, icon: undefined };
    }
    const nv = navVariant(true, { item });
    for (const k of ["default", "hover", "active"]) {
      const o = isObject(v[k]) ? v[k] : null;
      if (!o) continue;
      nv.icon[k] = ink(o.iconColor) ? `color:${ink(o.iconColor)}` : "";
      const sh = isObject(o.boxShadow) ? o.boxShadow : null;
      if (sh && ink(sh.color)) {
        const parts = [px(sh.offsetX) || "0px", px(sh.offsetY) || "0px", px(sh.blur) || "0px", px(sh.spread) || "0px", ink(sh.color)];
        nv.item[k] = [nv.item[k], `box-shadow:${parts.join(" ")}`].filter(Boolean).join(";");
      }
    }
    out.variant = nv;
    return out;
  }

  function navVariant(advanced, variant, paper) {
    const out = { item: { default: "", hover: "", active: "", disabled: "" }, icon: { default: "", hover: "", active: "" }, list: "", root: "", paper: "" };
    if (advanced !== true) return out;
    const ink = c => {
      const s = String(c === undefined || c === null ? "" : c).trim();
      return /^var\(--[a-z0-9-]+\)$/i.test(s) || /^#[0-9a-f]{3,8}$/i.test(s) || /^(rgb|hsl)a?\([\d\s.,%/]+\)$/i.test(s) || /^(transparent|inherit|currentcolor|[a-z]{3,20})$/i.test(s) ? s : "";
    };
    const len = v => {
      if (typeof v === "number" && Number.isFinite(v)) return `${Math.max(0, Math.min(200, v))}px`;
      const s = String(v === undefined || v === null ? "" : v).trim();
      return /^\d{1,4}(\.\d+)?(px|rem|em|%)$/.test(s) ? s : "";
    };
    const decl = (o, size) => {
      if (!isObject(o)) return "";
      const d = [];
      if (ink(o.color)) d.push(`color:${ink(o.color)}`);
      if (ink(o.bg)) d.push(`background:${ink(o.bg)}`);
      if (typeof o.bold === "boolean") d.push(`font-weight:${o.bold ? 700 : 400}`);
      if (typeof o.italic === "boolean") d.push(`font-style:${o.italic ? "italic" : "normal"}`);
      if (typeof o.underline === "boolean" || typeof o.strike === "boolean") {
        const deco = [o.underline === true ? "underline" : "", o.strike === true ? "line-through" : ""].filter(Boolean).join(" ");
        d.push(`text-decoration:${deco || "none"}`);
      }
      if (len(o.size)) d.push(`font-size:${len(o.size)}`);
      if (len(o.borderRadius)) d.push(`border-radius:${len(o.borderRadius)}`);
      if (isObject(o.border)) {
        const w = len(o.border.width), type = /^(solid|dashed|dotted|double|none)$/.test(String(o.border.type || "")) ? o.border.type : "solid";
        if (w) d.push(`border:${[w, type, ink(o.border.color) || "currentColor"].join(" ")}`);
      }
      if (o.shadow === "none") d.push("box-shadow:none");
      if (size) {
        if (len(size.paddingX) || len(size.paddingY)) d.push(`padding:${[len(size.paddingY) || "6px", len(size.paddingX) || "12px"].join(" ")}`);
        if (len(size.fontSize) && !len(o.size)) d.push(`font-size:${len(size.fontSize)}`);
        if (Number.isFinite(Number(size.lineHeight)) && Number(size.lineHeight) > 0 && Number(size.lineHeight) < 4) d.push(`line-height:${Number(size.lineHeight)}`);
        if (len(size.borderRadius) && !len(o.borderRadius)) d.push(`border-radius:${len(size.borderRadius)}`);
      }
      return d.join(";");
    };
    const iconDecl = o => {
      const i = isObject(o) && isObject(o.icon) ? o.icon : null;
      if (!i) return "";
      return [len(i.size) ? `width:${len(i.size)};height:${len(i.size)}` : "", ink(i.color) ? `color:${ink(i.color)};background-color:${ink(i.color)}` : ""].filter(Boolean).join(";");
    };
    const v = isObject(variant) ? variant : {};
    const item = isObject(v.item) ? v.item : {};
    for (const k of ["default", "hover", "active", "disabled"]) out.item[k] = decl(item[k], k === "default" && isObject(v.size) ? v.size : null);
    for (const k of ["default", "hover", "active"]) out.icon[k] = iconDecl(item[k]);
    if (len(v.gutter)) out.list = `gap:${len(v.gutter)}`;
    if (isObject(v.root) && len(v.root.borderRadius)) out.root = `border-radius:${len(v.root.borderRadius)}`;
    if (isObject(paper)) {
      const p = [];
      if (ink(paper.bg)) p.push(`background:${ink(paper.bg)}`);
      if (ink(paper.color)) p.push(`color:${ink(paper.color)}`);
      if (Number.isFinite(Number(paper.paddingX)) || Number.isFinite(Number(paper.paddingY))) p.push(`padding:${[len(Number(paper.paddingY) || 0), len(Number(paper.paddingX) || 0)].join(" ")}`);
      if (isObject(paper.border) && len(paper.border.width) && len(paper.border.width) !== "0px") p.push(`border:${[len(paper.border.width), "solid", ink(paper.border.color) || "currentColor"].join(" ")}`);
      out.paper = p.join(";");
    }
    return out;
  }

  /**
   * The views a Navigator steps through (format §5.6): every view of its section when `data.type` is `AUTO`, as all
   * forty observed are; otherwise the ones `data.views` lists that the section still holds (INFERRED (t)).
   */
  function navigatorViews(model, widget) {
    const data = isObject(widget && widget.config) && isObject(widget.config.data) ? widget.config.data : {};
    const all = sectionViews(model, data.section);
    if (!all.length) return { section: null, views: [] };
    if (data.type !== "AUTO" && Array.isArray(data.views)) {
      const listed = data.views.map(String).filter(v => all.includes(v));
      if (listed.length) return { section: String(data.section), views: listed };
    }
    return { section: String(data.section), views: all };
  }

  /** A link to a view, `"<page>,<view>"` (format §3.2): the page, the view and its section, or null. */
  function viewLink(model, value) {
    const [pageId, viewId] = String(value || "").split(",");
    if (!pageId || !viewId || !isObject(model.pages[pageId]) || !isObject(model.views[viewId])) return null;
    const section = Object.keys(model.sections).find(s => sectionViews(model, s).includes(viewId));
    return section ? { page: pageId, section, view: viewId } : null;
  }

  /** A new view at the end of a section: its own empty FIXED layout and Studio's `label` (INFERRED (s)). Returns its id. */
  function addView(raw, sectionId, label) {
    const s = isObject(raw.sections) ? raw.sections[sectionId] : null;
    if (!isObject(s)) return null;
    raw.views = isObject(raw.views) ? raw.views : {};
    raw.layouts = isObject(raw.layouts) ? raw.layouts : {};
    const id = nextId(raw.views, "view");
    const layout = nextId(raw.layouts, "layout");
    raw.layouts[layout] = { type: "FIXED", content: {}, order: [] };
    raw.views[id] = { id, label: String(label || id), layout: { LARGE: layout } };
    s.views = Array.isArray(s.views) ? [...s.views, id] : [id];
    return id;
  }

  /**
   * A new section on a layout (format §3.2): a `SECTION` element placed at `r` (percent) on a FIXED layout, holding one
   * empty view. Returns its id.
   */
  function addSection(raw, layoutId, r, label, viewLabel) {
    const layout = isObject(raw.layouts) ? raw.layouts[layoutId] : null;
    if (!isObject(layout)) return null;
    raw.sections = isObject(raw.sections) ? raw.sections : {};
    const id = nextId(raw.sections, "section");
    raw.sections[id] = { id, label: String(label || id), views: [] };
    addView(raw, id, viewLabel);
    // Any layout that is not FIXED places it as it places a widget (placeIn); a FIXED one at `r`.
    if (layout.type && layout.type !== "FIXED") { placeIn(layout, { type: "SECTION", sectionId: id }); return id; }
    layout.content = isObject(layout.content) ? layout.content : {};
    layout.order = Array.isArray(layout.order) ? layout.order : [];
    const key = nextKey(layout);
    const el = { type: "SECTION", sectionId: id };
    placeAt(el, r);
    layout.content[key] = el;
    layout.order.push(key);
    return id;
  }

  /** The sections no layout places any more: what removing their element, page or view left behind. */
  function unplacedSections(raw) {
    const placed = new Set();
    for (const l of Object.values(isObject(raw.layouts) ? raw.layouts : {})) {
      for (const el of Object.values((isObject(l) && l.content) || {})) if (isObject(el) && el.sectionId) placed.add(String(el.sectionId));
    }
    return Object.keys(isObject(raw.sections) ? raw.sections : {}).filter(s => !placed.has(s));
  }

  /** A window's size at a screen size, in CSS lengths, from its `sizeMode` (format §3.1); 480 × 360 px when it says none. */
  /**
   * A window given a size of its own at a screen size (ADR-361 §5.35 step 18): a copy of the size it takes there now.
   * 1,658 of the survey's 5,033 windows have a phone size. Returns the entry.
   */
  function ownDialogSize(dialog, size) {
    if (!isObject(dialog) || !SIZES.includes(size)) return null;
    dialog.sizeMode = isObject(dialog.sizeMode) ? dialog.sizeMode : {};
    if (isObject(dialog.sizeMode[size])) return dialog.sizeMode[size];
    const from = SIZES.slice(0, SIZES.indexOf(size)).reverse().map(s => dialog.sizeMode[s]).find(isObject);
    const now = dialogSize(dialog, size);
    dialog.sizeMode[size] = from ? JSON.parse(JSON.stringify(from))
      : { position: now.position, width: now.width, height: now.height, offsetX: 0, offsetY: 0, widthMode: "CUSTOM", heightMode: "CUSTOM" };
    return dialog.sizeMode[size];
  }

  /** A window's size at a screen size made to follow the larger one again; the large size is never removed. */
  function followDialogSize(dialog, size) {
    if (!isObject(dialog) || !isObject(dialog.sizeMode) || size === "LARGE" || !dialog.sizeMode[size]) return false;
    delete dialog.sizeMode[size];
    return true;
  }

  /** Whether a window takes a larger screen size's size at this one, having none of its own. */
  function dialogFollows(dialog, size) {
    return size !== "LARGE" && !(isObject(dialog) && isObject(dialog.sizeMode) && isObject(dialog.sizeMode[size]));
  }

  function dialogSize(dialog, size, mainSize = "LARGE") {
    const modes = isObject(dialog && dialog.sizeMode) ? dialog.sizeMode : {};
    const m = modes[size] || modes[mainSize] || Object.values(modes).find(isObject) || {};
    return { width: length(m.width) || "480px", height: length(m.height) || "360px", position: m.position || "MIDDLE_CENTER" };
  }

  /** The nine places a fixed window may sit (format §3.1), and the older five names some carry, read as the nine's. */
  const DIALOG_PLACES = ["TOP_LEFT", "TOP_CENTER", "TOP_RIGHT", "MIDDLE_LEFT", "MIDDLE_CENTER", "MIDDLE_RIGHT", "BOTTOM_LEFT", "BOTTOM_CENTER", "BOTTOM_RIGHT"];
  const OLD_PLACES = { CENTER: "MIDDLE_CENTER", LEFT: "MIDDLE_LEFT", RIGHT: "MIDDLE_RIGHT", TOP: "TOP_CENTER", BOTTOM: "BOTTOM_CENTER" };
  const dialogPlace = v => (DIALOG_PLACES.includes(v) ? v : OLD_PLACES[v] || "MIDDLE_CENTER");

  /**
   * Where a fixed window sits on the screen at a size (ADR-361 §5.35 step 42): one of nine places, moved by `offsetX`
   * and `offsetY` (a negative x to the left, a negative y up, as Portal's builder says), or stretched across between two
   * margins where its width or height mode is `STRETCH` (345 of the corpus's windows). The sides are the screen's: a
   * window the author put at the right is at the right in Arabic too. Returns CSS: the edges, the size and a transform.
   */
  function dialogPlacement(dialog, size, mainSize = "LARGE") {
    const modes = isObject(dialog && dialog.sizeMode) ? dialog.sizeMode : {};
    const m = modes[size] || modes[mainSize] || Object.values(modes).find(isObject) || {};
    const s = dialogSize(dialog, size, mainSize);
    const [v, h] = dialogPlace(m.position).split("_");
    const num = x => (Number.isFinite(Number(x)) ? Number(x) : 0);
    const ox = num(m.offsetX), oy = num(m.offsetY);
    const out = { top: "auto", bottom: "auto", left: "auto", right: "auto", width: s.width, height: s.height, transform: "" };
    const shift = [];
    if (m.widthMode === "STRETCH") {
      out.left = length(m.left) || "0px";
      out.right = length(m.right) || "0px";
      out.width = "auto";
    } else if (h === "LEFT") out.left = `${ox}px`;
    else if (h === "RIGHT") out.right = `${-ox}px`;
    else { out.left = `calc(50% + ${ox}px)`; shift.push("translateX(-50%)"); }
    if (m.heightMode === "STRETCH") {
      out.top = length(m.top) || "0px";
      out.bottom = length(m.bottom) || "0px";
      out.height = "auto";
    } else if (v === "TOP") out.top = `${oy}px`;
    else if (v === "BOTTOM") out.bottom = `${-oy}px`;
    else { out.top = `calc(50% + ${oy}px)`; shift.push("translateY(-50%)"); }
    out.transform = shift.join(" ");
    return out;
  }

  /**
   * What a window asks of the reader before it closes (step 42, format §3.1), or null when it asks nothing: a box to
   * tick and a button. `confirm` — Portal's *Confirmation* — means the box must be ticked before any way of closing it
   * works; otherwise the box is *Don't show this again*, and ticked it keeps a window that opens with the experience
   * from opening again in this browser. `always` is *Always show this window*: a confirmed window opens again on the
   * next visit. `layout` is the box and the button's arrangement — beside each other, one above the other, or no button.
   */
  function dialogAsks(dialog) {
    if (!isObject(dialog) || !["BUTTON_INLINE", "BUTTON_BLOCK", "NO_BUTTON"].includes(dialog.interactionType) || dialog.mode === "ANCHORED") return null;
    const st = isObject(dialog.interactionStyles) ? dialog.interactionStyles : {};
    return {
      confirm: dialog.confirmBeforeClose === true,
      always: dialog.alwaysShowConfirmation === true,
      layout: dialog.interactionType,
      text: String(st.text || "").trim(),
      button: String(st.buttonText || "").trim(),
    };
  }

  /** A window's background picture, its address on this server, and how it fills the window; null when it has none. */
  function dialogPicture(dialog, itemId) {
    const bg = isObject(dialog && dialog.dialogBackground) ? dialog.dialogBackground : {};
    const im = isObject(bg.image) ? bg.image : {};
    const url = String(im.url || im.originalUrl || "").trim();
    if (!url) return null;
    const size = { fit: "contain", center: "auto", tile: "auto", stretch: "100% 100%" }[bg.fillType] || "cover";
    return { url: resourceUrl(url, itemId), size, repeat: bg.fillType === "tile" ? "repeat" : "no-repeat" };
  }

  /** The next free id of a keyed collection, `prefix_N` (`widget_7`, `layout_3`, `dataSource_2`), as the format numbers them. */
  function nextId(collection, prefix) {
    let n = 0;
    for (const k of Object.keys(collection || {})) {
      const m = new RegExp(`^${prefix}_(\\d+)$`).exec(k);
      if (m) n = Math.max(n, Number(m[1]) + 1);
    }
    while (collection && collection[`${prefix}_${n}`]) n++;
    return `${prefix}_${n}`;
  }

  /** The next free content key of a layout: the format's are short numbers, local to the layout (format §4). */
  function nextKey(layout) {
    const keys = Object.keys((layout && layout.content) || {}).map(Number).filter(Number.isFinite);
    return String(keys.length ? Math.max(...keys) + 1 : 0);
  }

  // ------------------------------------------------------------------------------------------- layout widgets

  /** The layout each layout widget holds (format §4, §5); a sidebar holds two FIXED panes. */
  const LAYOUT_KINDS = Object.freeze({
    "layout/fixed": "FIXED", "layout/row": "ROW", "layout/column": "COLUMN", "layout/sidebar": "FIXED",
    "layout/grid": "GRID", "layout/flowrow": "FLEX_ROW", "layout/accordion": "ACCORDION",
  });

  /**
   * A new grid: two empty places side by side, half each (format §4.1, `gridType` 0 as INFERRED (y) reads it). Places
   * are filled in tree order as widgets are added, and a third is a new place beside them.
   */
  function blankGrid() {
    return { type: "GRID", content: {
      0: { gridType: 0, bbox: { width: 100 }, children: ["1", "2"] },
      1: { gridType: 3, isPending: true, parent: "0", bbox: { width: 50 } },
      2: { gridType: 3, isPending: true, parent: "0", bbox: { width: 50 } },
    }, setting: { rootItem: "0", splitSize: 1, splitColor: "rgba(0,0,0,0)", resizable: false } };
  }

  /** The layouts a new layout widget holds, created empty in `raw.layouts`: `{ DEFAULT: { LARGE: id } }`, or null. */
  function newHeldLayouts(raw, kind) {
    const type = LAYOUT_KINDS[kind];
    if (!type) return null;
    raw.layouts = isObject(raw.layouts) ? raw.layouts : {};
    const make = t => {
      const id = nextId(raw.layouts, "layout");
      raw.layouts[id] = t === "GRID" ? blankGrid() : { type: t, content: {}, order: [] };
      return id;
    };
    if (kind === "layout/sidebar") return { FIRST: { LARGE: make("FIXED") }, SECOND: { LARGE: make("FIXED") } };
    return { DEFAULT: { LARGE: make(type) } };
  }

  /** A grid's leaves in tree order from its root: each place a reader sees, left to right and top to bottom. */
  function gridLeaves(layout) {
    const content = isObject(layout && layout.content) ? layout.content : {};
    const root = layout && isObject(layout.setting) ? String(layout.setting.rootItem ?? "") : "";
    const out = [], seen = new Set();
    const walk = k => {
      const n = content[k];
      if (!isObject(n) || seen.has(k)) return;
      seen.add(k);
      if (Array.isArray(n.children) && n.children.length) n.children.forEach(c => walk(String(c)));
      else out.push(k);
    };
    walk(root);
    return out;
  }

  /** Shares that add to 100, one decimal each, the last taking what rounding left. */
  function evenShares(n) {
    const each = Math.round((100 / n) * 10) / 10;
    return Array.from({ length: n }, (_, i) => (i === n - 1 ? Math.round((100 - each * (n - 1)) * 10) / 10 : each));
  }

  /**
   * Puts `ref` — `{ type: "WIDGET", widgetId }` or `{ type: "SECTION", sectionId }` — into a layout that is not FIXED,
   * as Experience Builder writes each (format §4): a grid's first empty place, or a new place beside the others at its
   * root, the shares made equal; a flow row's box 240 × 160 px; an accordion's panel 300 px high; a row's columns after
   * the last element, or a new line of twelve, filling the row's height; a column's 300 px. Returns the element's key.
   */
  function placeIn(layout, ref) {
    layout.content = isObject(layout.content) ? layout.content : {};
    const content = layout.content;
    if (layout.type === "GRID") {
      const empty = gridLeaves(layout).find(k => content[k].isPending && !content[k].widgetId && !content[k].sectionId);
      if (empty) {
        const n = content[empty];
        delete n.isPending;
        Object.assign(n, ref, { gridType: 3 });
        return empty;
      }
      const set = layout.setting = isObject(layout.setting) ? layout.setting : {};
      let root = content[set.rootItem];
      if (!isObject(root) || !Array.isArray(root.children)) {
        // A grid whose root is one place, or nothing: a split now holds it.
        const rk = nextKey(layout);
        content[rk] = { gridType: 0, bbox: { width: 100 }, children: isObject(root) ? [String(set.rootItem)] : [] };
        if (isObject(root)) root.parent = rk;
        set.rootItem = rk;
        root = content[rk];
      }
      const k = nextKey(layout);
      content[k] = { ...ref, gridType: 3, parent: String(set.rootItem), bbox: { width: 0 } };
      root.children.push(k);
      const shares = evenShares(root.children.length);
      root.children.forEach((c, i) => {
        const n = content[c];
        if (isObject(n)) n.bbox = { ...(isObject(n.bbox) ? n.bbox : {}), width: shares[i] };
      });
      return k;
    }
    layout.order = Array.isArray(layout.order) ? layout.order : [];
    const key = nextKey(layout);
    const el = { ...ref };
    if (layout.type === "FLEX_ROW") {
      el.bbox = { width: "240px", height: "160px" };
      el.setting = { autoProps: { width: "CUSTOM", height: "CUSTOM" } };
    } else if (layout.type === "ACCORDION") {
      el.bbox = { height: "300px" };
      el.setting = { autoProps: { height: "AUTO" } };
    } else if (layout.type === "ROW") {
      const used = elements(layout).reduce((m, e) => {
        const b = isObject(e.bbox) ? e.bbox : {};
        return Math.max(m, (Number(b.left) || 0) + (Number(b.width) || 12));
      }, 0);
      // It fills the row's height (`heightMode: "fit"`, format §4), so a widget is never taller than the row it is in.
      el.bbox = used > 0 && used < 12 ? { left: used, width: 12 - used, height: "auto" } : { left: 0, width: 12, height: "auto" };
      el.setting = { heightMode: "fit" };
    } else {
      el.bbox = { height: "300px" };
    }
    content[key] = el;
    layout.order.push(key);
    return key;
  }

  /**
   * Moves an element one place earlier (-1) or later (+1) where it sits: in `order` for a row, a column, a flow row and
   * an accordion, among its siblings for a grid. A row is laid out again from its first column in the new order, each
   * element keeping its span, a new line when one would pass the twelfth column. Returns whether it moved.
   */
  function moveIn(layout, key, step) {
    if (!isObject(layout) || !isObject(layout.content) || !isObject(layout.content[key])) return false;
    if (layout.type === "GRID") {
      const parent = layout.content[layout.content[key].parent];
      if (!isObject(parent) || !Array.isArray(parent.children)) return false;
      const kids = parent.children.map(String);
      const i = kids.indexOf(String(key));
      if (i < 0 || i + step < 0 || i + step >= kids.length) return false;
      [kids[i], kids[i + step]] = [kids[i + step], kids[i]];
      parent.children = kids;
      return true;
    }
    const keys = elements(layout).map(e => e.key);
    const i = keys.indexOf(String(key));
    if (i < 0 || i + step < 0 || i + step >= keys.length) return false;
    [keys[i], keys[i + step]] = [keys[i + step], keys[i]];
    layout.order = keys;
    if (layout.type === "ROW") relayRow(layout);
    return true;
  }

  /**
   * A row laid out in its order (format §4): each element after the one before it, on a new line of twelve when it
   * does not fit. `fixed` keeps the start asked of it when nothing before it reaches there (ux review 1 of §5.35: a
   * start that overlapped its neighbour was saved). Returns the other elements that moved, with their new start.
   */
  function relayRow(layout, fixed = null, askedLeft = 0, askedSpan = 12) {
    const moved = [];
    let at = 0;
    for (const e of elements(layout)) {
      const b = layout.content[e.key].bbox = isObject(layout.content[e.key].bbox) ? layout.content[e.key].bbox : {};
      const mine = e.key === String(fixed);
      const span = mine ? askedSpan : clampTo(Math.round(Number(b.width) || 12), 1, 12);
      let left = mine ? Math.max(askedLeft, at) : at;
      if (left + span > 12) left = mine ? askedLeft : 0;
      if (!mine && Math.round(Number(b.left) || 0) !== left) moved.push({ key: e.key, left });
      b.left = left;
      b.width = span;
      at = left + span;
    }
    return moved;
  }

  /**
   * Where an element starts in a row and how many of the twelve columns it spans, kept inside the row; the elements
   * after it move along so none overlaps it. Returns its start and span, and the others that moved.
   */
  function rowSpan(layout, key, left, width) {
    const el = isObject(layout) && isObject(layout.content) ? layout.content[key] : null;
    if (!isObject(el)) return null;
    const l = clampTo(Math.round(Number(left) || 0), 0, 11);
    const w = clampTo(Math.round(Number(width) || 12), 1, 12 - l);
    const moved = relayRow(layout, key, l, w);
    return { left: el.bbox.left, width: el.bbox.width, moved };
  }

  /** The place an element has where it sits, counted from 1, and how many there are: "2 of 3". */
  function placeAmong(layout, key) {
    if (!isObject(layout) || !isObject(layout.content)) return null;
    if (layout.type === "GRID") {
      const parent = layout.content[(layout.content[key] || {}).parent];
      const kids = isObject(parent) && Array.isArray(parent.children) ? parent.children.map(String) : [];
      return kids.includes(String(key)) ? { at: kids.indexOf(String(key)) + 1, of: kids.length } : null;
    }
    const keys = elements(layout).map(e => e.key);
    return keys.includes(String(key)) ? { at: keys.indexOf(String(key)) + 1, of: keys.length } : null;
  }

  /** The way a grid's root splits: "across" (0), "down" (1) or "tabs" (2) (format §4.1, INFERRED (y)). */
  function gridSplit(layout) {
    const root = isObject(layout && layout.content) && layout.setting ? layout.content[layout.setting.rootItem] : null;
    const g = isObject(root) ? Number(root.gridType) : 0;
    return g === 2 ? "tabs" : g === 1 ? "down" : "across";
  }

  function setGridSplit(layout, how) {
    const root = isObject(layout && layout.content) && layout.setting ? layout.content[layout.setting.rootItem] : null;
    if (!isObject(root) || !Array.isArray(root.children)) return false;
    root.gridType = how === "tabs" ? 2 : how === "down" ? 1 : 0;
    if (root.gridType === 2 && !Number.isInteger(root.activeTab)) root.activeTab = 0;
    return true;
  }

  // ------------------------------------------------------------------------------------------- what the builder writes

  const round1 = v => Math.round(v * 10) / 10;
  const clampTo = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

  /**
   * A FIXED element placed at `r` ({ l, t, w, h } in percent of its layout), written as the format writes a placed
   * element: all six of its bbox lengths in percent, held by its start and top edges (format §4). Kept on the page and
   * at least 1% in each direction.
   */
  function placeAt(el, r) {
    const l = round1(clampTo(r.l, 0, 99)), tp = round1(clampTo(r.t, 0, 99));
    const w = round1(clampTo(r.w, 1, 100 - l)), hg = round1(clampTo(r.h, 1, 100 - tp));
    el.bbox = { left: `${l}%`, right: `${round1(100 - l - w)}%`, top: `${tp}%`, bottom: `${round1(100 - tp - hg)}%`, width: `${w}%`, height: `${hg}%` };
    el.setting = { ...(isObject(el.setting) ? el.setting : {}), autoProps: { left: true, right: false, top: true, bottom: false }, hCenter: false, vCenter: false };
    return el;
  }

  /**
   * Where a widget added by a click goes on a FIXED layout: the first place, read in 5% steps from the top, that overlaps
   * nothing placed in percent; with none free, a little below and to the end of the last one, never under it exactly.
   */
  function freeSpot(layout, w, hg) {
    const pct = v => { const m = /^(-?[\d.]+)%$/.exec(String(v ?? "")); return m ? Number(m[1]) : null; };
    const taken = Object.values((layout && layout.content) || {}).map(el => {
      const b = isObject(el) && isObject(el.bbox) ? el.bbox : {};
      const r = { l: pct(b.left), t: pct(b.top), w: pct(b.width), h: pct(b.height) };
      return Object.values(r).some(v => v === null) ? null : r;
    }).filter(Boolean);
    const free = (l, tp) => taken.every(r => l + w <= r.l || r.l + r.w <= l || tp + hg <= r.t || r.t + r.h <= tp);
    for (let tp = 2; tp + hg <= 100; tp += 5) for (let l = 2; l + w <= 100; l += 5) if (free(l, tp)) return { l, t: tp };
    if (!taken.length) return { l: 5, t: 5 };
    // No place is free: the one it covers least of, and said so, rather than over the last one placed (ux round 91, A14).
    const cover = (l, tp) => taken.reduce((sum, r) => sum + Math.max(0, Math.min(l + w, r.l + r.w) - Math.max(l, r.l)) * Math.max(0, Math.min(tp + hg, r.t + r.h) - Math.max(tp, r.t)), 0);
    let best = { l: 2, t: 2, covers: Infinity };
    for (let tp = 2; tp + hg <= 100; tp += 5) for (let l = 2; l + w <= 100; l += 5) { const c = cover(l, tp); if (c < best.covers) best = { l, t: tp, covers: c }; }
    if (best.covers === Infinity) { const last = taken[taken.length - 1]; return { l: last.l + 3, t: last.t + 3, overlaps: true }; }
    return { l: best.l, t: best.t, overlaps: true };
  }

  const CATEGORY_TYPES = new Set(["esriFieldTypeString", "esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeDate"]);
  const NUMBER_TYPES = new Set(["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeDouble", "esriFieldTypeSingle"]);

  /**
   * A chart widget's `webChart` (format §5.1): one statistic of one field grouped by another, as one bar or pie series.
   * `fields` are the layer's; `choice` is { kind, x, stat, on } or null for the first sensible one — the first text
   * field, counted. A count counts the object id field.
   */
  function chartOf(fields, choice, objectIdField = null) {
    const list = Array.isArray(fields) ? fields.filter(f => f && f.name) : [];
    const oid = (list.find(f => f.type === "esriFieldTypeOID") || {}).name || objectIdField || "OBJECTID";
    const x = (choice && choice.x) || (list.find(f => f.type === "esriFieldTypeString") || list.find(f => CATEGORY_TYPES.has(f.type)) || {}).name || "";
    const stat = (choice && ["count", "sum", "avg", "min", "max"].includes(choice.stat)) ? choice.stat : "count";
    const on = stat === "count" ? oid : (choice && choice.on) || (list.find(f => NUMBER_TYPES.has(f.type)) || {}).name || oid;
    const out = `${stat}_of_${on}`;
    const pie = !!(choice && choice.kind === "pie");
    return {
      template: pie ? "pie" : "bar",
      // The fields the chart reads, as Portal's builder lists them on the widget's data source use (format §5.1).
      fields: [...new Set([x, on].filter(Boolean))],
      webChart: {
        version: "9.4.0", id: pie ? "pie" : "bar", type: "chart",
        dataSource: { query: { groupByFieldsForStatistics: x ? [x] : [], outStatistics: [{ statisticType: stat, onStatisticField: on, outStatisticFieldName: out }], orderByFields: x ? [`${x} ASC`] : [], where: "" } },
        series: [pie ? { type: "pieSeries", id: on, name: on, x, y: out, innerRadius: 0 } : { type: "barSeries", id: on, name: on, x, y: out }],
        legend: { type: "chartLegend", visible: pie },
      },
    };
  }

  // ------------------------------------------------------------------------------------------------ data actions

  /**
   * The data actions each source widget offers, in Portal's matrix (ADR-361 §5.35 steps 49 and 50, format §6.1): the
   * actions a widget's Actions button holds where nothing turns them off. `zoomToFeature`, `panTo`, `showOnMap`,
   * `addMarker` and `showPopup` act on maps; `setFilter`, `dataStatistics`, `relatedData` and `export` are the page's
   * own; `viewInTable` and `addToTable` send records to a Table; `locate` sets a Near Me's location.
   */
  const DATA_ACTION_MATRIX = {
    "common/table": ["export", "relatedData", "setFilter", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate", "addToTable", "viewInTable"],
    "common/list": ["export", "relatedData", "setFilter", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate", "addToTable", "viewInTable"],
    "arcgis/feature-info": ["export", "relatedData", "setFilter", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "locate", "addToTable", "viewInTable"],
    "arcgis/query": ["export", "relatedData", "setFilter", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate", "addToTable", "viewInTable"],
    "common/select": ["export", "relatedData", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate", "viewInTable"],
    "arcgis/near-me": ["export", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate"],
    "arcgis/my-location": ["export", "dataStatistics", "zoomToFeature", "panTo", "showOnMap", "addMarker", "showPopup", "locate", "addToTable", "viewInTable"],
    "common/add-data": ["export", "dataStatistics", "zoomToFeature", "panTo", "locate", "addToTable"],
    "arcgis/map-layers": ["export", "setFilter", "dataStatistics", "locate", "addToTable"],
    "common/chart": ["export", "dataStatistics", "addToTable", "viewInTable"],
    "arcgis/arcgis-map": ["export", "relatedData", "zoomToFeature", "panTo", "showOnMap", "addMarker", "locate", "viewInTable"],
  };
  /**
   * The actions another widget takes records with — a target's own, offered on every source above where a widget of its
   * kind is on the page (format §6.1): its key in a source's `dataActions` (the corpus's: 21 DirectionsFrom, 19
   * DirectionsTo, 17 PlanRoute, 22 edit, 11 setAsAnalysisInput, and `view`, INFERRED (tttttt) Elevation Profile's), its
   * name in the menu, and the target's kind.
   */
  const TARGET_ACTIONS = [
    ["DirectionsFrom", "Directions from", "arcgis/directions"], ["DirectionsTo", "Directions to", "arcgis/directions"],
    ["PlanRoute", "Plan route", "arcgis/directions"], ["edit", "Edit", "common/edit"],
    ["view", "View elevation profile", "arcgis/elevation-profile"], ["setAsAnalysisInput", "Set as analysis input", "arcgis/analysis"],
  ];
  /** The names of the source actions, as the builder's Actions settings list them. */
  const DATA_ACTION_NAMES = {
    zoomToFeature: "Zoom to", panTo: "Pan to", showOnMap: "Show on map", addMarker: "Add marker", showPopup: "Show pop-up",
    setFilter: "Set filter", dataStatistics: "Statistics", relatedData: "Related records", viewInTable: "View in table",
    addToTable: "Add to table", locate: "Set location", export: "Export",
  };
  /** The widgets whose Actions button runs data actions here: every one of Portal's but Analysis, which has no records here. */
  const DATA_ACTION_KINDS = new Set(Object.keys(DATA_ACTION_MATRIX));
  /**
   * The export formats this page writes, in Portal's names and order; KML is written in the browser from the records'
   * GeoJSON, as Add Data writes it. Shapefile and FGDB are not written: each needs a writer of Esri's format, and this
   * server's `createReplica` makes a sync replica, not an export.
   */
  const EXPORT_FORMATS = ["CSV", "JSON", "GeoJSON", "KML"];
  /** The formats an export to an item writes, and the item type each becomes in the portal. */
  const ITEM_FORMATS = { CSV: "CSV", GeoJSON: "GeoJson" };
  /** The statistics the Statistics action gives a number field, in this order; a text or date field has the count only. */
  const STATISTICS = ["count", "sum", "min", "max", "avg", "stddev"];

  /**
   * The data source's own settings for a use: the source itself, or a web map's or service's child as the root keeps it
   * in `childDataSourceJsons` (format §5.2).
   */
  function dataSourceSettings(model, use) {
    const id = String((use && (use.mainDataSourceId || use.dataSourceId)) || "");
    if (!id) return {};
    const all = isObject(model.dataSources) ? model.dataSources : {};
    if (isObject(all[id])) return all[id];
    const rootId = (use && use.rootDataSourceId && all[use.rootDataSourceId]) ? use.rootDataSourceId
      : Object.keys(all).filter(k => id.startsWith(k + "-")).sort((a, b) => b.length - a.length)[0];
    const root = rootId ? all[rootId] : null;
    const children = root && isObject(root.childDataSourceJsons) ? root.childDataSourceJsons : {};
    const child = children[id] || children[id.slice(String(rootId).length + 1)];
    return isObject(child) ? child : {};
  }

  /** The export formats a data source allows: none where `disableExport` is set, else those `exportOptions` names. */
  function exportFormatsOf(model, use) {
    const source = use ? dataSourceSettings(model, use) : {};
    const named = isObject(source.exportOptions) && Array.isArray(source.exportOptions.formats)
      ? source.exportOptions.formats.map(f => String(f).toLowerCase()) : null;
    if (source.disableExport === true) return [];
    return EXPORT_FORMATS.filter(f => !named || named.includes(f.toLowerCase()));
  }

  /**
   * The data actions a widget's Actions button offers, or null where it has none (format §6.1). Portal turns them on
   * for a new widget, and `enableDataAction: false` turns the button off (8,446 maps, 3,735 lists and 455 tables of the
   * public survey say so). A widget's `dataActions` keeps each action's settings, and `{ enabled: false }` takes one
   * away. Export is the data source's: `disableExport` takes it away and `exportOptions.formats` names the formats.
   * Answers `{ zoomTo, panTo, showOnMap, addMarker, showPopup, setFilter, statistics, related, viewInTable,
   * addToTable, locate, symbol, exports: [format], toItem: [format] }`; `use` is the data source the exports are of,
   * where the widget's own is not the one (a Query's query, a map's layer).
   */
  function dataActionsOf(model, widget, use) {
    if (!isObject(widget) || widget.enableDataAction === false) return null;
    const kind = kindOf(widget.uri);
    const offered = DATA_ACTION_MATRIX[kind];
    if (!offered) return null;
    const c = isObject(widget.config) ? widget.config : {};
    const set = isObject(widget.dataActions) ? widget.dataActions : isObject(c.dataActions) ? c.dataActions : {};
    const on = name => offered.includes(name) && !(isObject(set[name]) && set[name].enabled === false);
    const show = isObject(set.showOnMap) && isObject(set.showOnMap.config) ? set.showOnMap.config : {};
    const option = show.isUseCustomSymbol && isObject(show.symbolOption) ? show.symbolOption : null;
    // A local layer — Add Data's, My Location's — is the page's own: nothing in the data sources limits its export.
    const local = kind === "common/add-data" || kind === "arcgis/my-location";
    const exports = !on("export") ? [] : local ? EXPORT_FORMATS.slice() : exportFormatsOf(model, use || useOf(widget));
    const out = {
      zoomTo: on("zoomToFeature"), panTo: on("panTo"), showOnMap: on("showOnMap"), addMarker: on("addMarker"), showPopup: on("showPopup"),
      setFilter: on("setFilter") && !local, statistics: on("dataStatistics"), related: on("relatedData") && !local,
      viewInTable: on("viewInTable"), addToTable: on("addToTable"), locate: on("locate"),
      symbol: option ? { point: option.pointSymbol || null, line: option.polylineSymbol || null, polygon: option.polygonSymbol || null } : null,
      exports,
      // An item is written where the reader may keep one: the formats a portal reads back, of those the source allows.
      toItem: exports.filter(f => ITEM_FORMATS[f]),
      // The targets' actions, each the source's to turn off; a local layer is not a layer another widget can edit or analyse.
      targets: Object.fromEntries(TARGET_ACTIONS.map(([key]) => [key, !(isObject(set[key]) && set[key].enabled === false)
        && !(local && (key === "edit" || key === "setAsAnalysisInput"))])),
      // How many records all the data holds, beside its group (`showAllDataCount`, 330 of 730 widgets of the corpus that say).
      countAll: widget.showAllDataCount === true,
    };
    const any = Object.entries(out).some(([k, v]) => (k === "exports" || k === "toItem" ? v.length : k === "targets" ? Object.values(v).some(Boolean)
      : k !== "symbol" && k !== "countAll" && v === true));
    return any ? out : null;
  }

  /**
   * A summary of numbers, as the Statistics action gives it: the count of values that are not empty, and for numbers
   * their sum, least, greatest, mean and standard deviation — the sample's, as SQL's STDDEV and a layer's `stddev`
   * statistic give it, so a figure the page computes agrees with one the layer is asked for.
   */
  function statisticsOf(values) {
    const all = values.filter(v => v !== null && v !== undefined && v !== "");
    const nums = all.filter(v => typeof v === "number" && Number.isFinite(v));
    const out = { count: all.length };
    if (!nums.length || nums.length !== all.length) return out;
    const sum = nums.reduce((a, b) => a + b, 0);
    const avg = sum / nums.length;
    const variance = nums.length > 1 ? nums.reduce((a, b) => a + (b - avg) * (b - avg), 0) / (nums.length - 1) : 0;
    return { count: all.length, sum, min: Math.min(...nums), max: Math.max(...nums), avg, stddev: Math.sqrt(variance) };
  }

  /** The fields the Statistics action offers: not the object id, nor a shape, nor a global id, nor a blob or raster. */
  function statisticFields(fields) {
    return (Array.isArray(fields) ? fields : []).filter(f => isObject(f) && f.name
      && !/^esriFieldType(OID|Geometry|GlobalID|Blob|Raster|XML)$/.test(String(f.type)));
  }

  /** Whether a field holds numbers, for the statistics beyond the count. */
  const numberField = f => isObject(f) && /^esriFieldType(SmallInteger|Integer|BigInteger|Single|Double)$/.test(String(f.type));

  /**
   * Where a marker stands for a record (Portal's Add marker, format §6.1): a point at itself, a line at the middle of
   * its first path, an area at the middle of its first ring's box. Esri JSON in, `[x, y]` out, or null.
   */
  function markerPoint(g) {
    if (!isObject(g)) return null;
    if (Number.isFinite(g.x) && Number.isFinite(g.y)) return [g.x, g.y];
    if (Array.isArray(g.points) && g.points.length) return g.points[0].slice(0, 2);
    if (Array.isArray(g.paths) && g.paths.length && g.paths[0].length) {
      const p = g.paths[0];
      let total = 0;
      const seg = [];
      for (let i = 1; i < p.length; i++) { const d = Math.hypot(p[i][0] - p[i - 1][0], p[i][1] - p[i - 1][1]); seg.push(d); total += d; }
      let left = total / 2;
      for (let i = 1; i < p.length; i++) {
        if (left <= seg[i - 1] || i === p.length - 1) {
          const f = seg[i - 1] ? Math.min(1, left / seg[i - 1]) : 0;
          return [p[i - 1][0] + (p[i][0] - p[i - 1][0]) * f, p[i - 1][1] + (p[i][1] - p[i - 1][1]) * f];
        }
        left -= seg[i - 1];
      }
      return p[0].slice(0, 2);
    }
    if (Array.isArray(g.rings) && g.rings.length && g.rings[0].length) {
      const r = g.rings[0];
      const xs = r.map(c => c[0]), ys = r.map(c => c[1]);
      return [(Math.min(...xs) + Math.max(...xs)) / 2, (Math.min(...ys) + Math.max(...ys)) / 2];
    }
    if (Number.isFinite(g.xmin)) return [(g.xmin + g.xmax) / 2, (g.ymin + g.ymax) / 2];
    return null;
  }

  /** A Table widget's sheets: one a layer of `layersConfig`, its name and its fields, as Portal's table lists them. */
  function tableSheets(model, widget) {
    const c = isObject(widget && widget.config) ? widget.config : {};
    const layers = Array.isArray(c.layersConfig) ? c.layersConfig.filter(l => isObject(l) && isObject(l.useDataSource)) : [];
    return layers.map((l, i) => ({
      index: i, id: String(l.id || `sheet-${i}`), name: typeof l.name === "string" && l.name ? l.name : "",
      use: l.useDataSource,
      fields: Array.isArray(l.tableFields) ? l.tableFields.filter(f => isObject(f) && typeof f.name === "string").map(f => ({ name: f.name, label: f.alias || f.name, visible: f.visible !== false })) : [],
    }));
  }

  /** One CSV field, quoted where it holds a comma, a quote or a line break, as RFC 4180 says. */
  const csvField = v => {
    const s = v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v);
    return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };

  /**
   * Records as CSV: a header of the field names, then a line per record, CRLF between, with a byte order mark so a
   * spreadsheet reads the text as UTF-8. A point's longitude and latitude are added as `x` and `y` where the records
   * have them and no field of those names.
   */
  function recordsCsv(fields, features) {
    const names = fields.map(f => String(isObject(f) ? f.name : f));
    // A date is written as an ISO 8601 time in UTC rather than the milliseconds the layer answers with.
    const dates = new Set(fields.filter(f => isObject(f) && f.type === "esriFieldTypeDate").map(f => String(f.name)));
    const cell = (n, v) => csvField(dates.has(n) && Number.isFinite(v) ? new Date(v).toISOString() : v);
    const points = features.some(f => f && f.geometry && Number.isFinite(f.geometry.x));
    const xy = points && !names.some(n => /^(x|y)$/i.test(n));
    const head = [...names, ...(xy ? ["x", "y"] : [])].map(csvField).join(",");
    const lines = features.map(f => {
      const a = (f && f.attributes) || {};
      const g = f && f.geometry;
      return [...names.map(n => cell(n, a[n])), ...(xy ? [csvField(g && g.x), csvField(g && g.y)] : [])].join(",");
    });
    return "\uFEFF" + [head, ...lines].join("\r\n") + "\r\n";
  }

  /** A file name from a widget's label: letters, digits, spaces and dashes kept, the rest dropped. */
  function exportName(label, format) {
    const base = String(label || "").normalize("NFKC").replace(/[^\p{L}\p{N} _-]+/gu, "").trim().replace(/\s+/g, "_").slice(0, 60) || "records";
    const ext = { CSV: "csv", JSON: "json", GeoJSON: "geojson", KML: "kml" }[format] || "txt";
    return `${base}.${ext}`;
  }

  const escapeText = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

  /** A text widget's HTML as plain lines, one per paragraph or break, for a textarea. */
  function textLines(html) {
    return String(html || "").replace(/<\/p>\s*<p[^>]*>/gi, "\n").replace(/<br\s*\/?>/gi, "\n").replace(/<[^>]+>/g, "")
      .replace(/&nbsp;/g, " ").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, "&");
  }

  /** Plain lines back as the text widget's paragraphs, escaped, with a size in pixels and an alignment if given. */
  function textHtml(text, size, align) {
    const style = [align && align !== "start" ? ["text-align", align].join(": ") : "", size ? ["font-size", `${Number(size)}px`].join(": ") : ""].filter(Boolean).join("; ");
    return String(text).split("\n").map(line => `<p${style ? ` style="${style}"` : ""}>${escapeText(line) || "<br>"}</p>`).join("");
  }

  const api = {
    languagesOf, translationPath, translated, translatableTexts, readerLocale, LOCALE,
    timeAdd, timelineOptions, timeBound, timeStops, timeWindow, timeWhere, timeExtentOf, timeText, TIME_SPEEDS,
    dateFilterOptions, dateFilterLayers, dateWhere, weekStart, calendarWeeks, addMonths, reportOptions, reportTemplatesOffered, reportLine, REPORT_HIDES, timeRangeText, timeFloor,
    SIZES, sizeFor, layoutFor, kindOf, read, visiblePages, pageKind, isDrawnPage, shownPage, linkAddress, opensNewTab, menuTree, parentPage, addFolder, addLinkPage, placePage, movePage, unlistPage, elements, length, fixedStyle, rowStyle, columnStyle, padding,
    space, THEME_NAMES, FIRST_SET, coordinateSystems, coordinateLine, utmOfWkid, gridTree, printFrame, PRINT_COMMON, flowStyle, accordionOpen, measureOptions, printOptions, printWebMap, analysisTools, analysisEntry, gpValue, GP_UNITS, GP_UNIT_NAMES, PRINT_LAYOUTS, PRINT_FORMATS, typedNumber, drawOptions, drawSegments, drawUnitInfos, gridStep, guidePoint, DRAW_TOOLS, DRAW_FIRST, DRAW_ARRANGE, DRAW_UNITS, DRAW_WIDTHS, DRAW_FILLS, DRAW_SHAPES, drawingFromFile, drawPointText, rgbaCss, nearMeOptions, urlSelections, urlSelectionUse, urlSelectionOutput, nearAreaStyle, nearSketchColour, nearTextStyle, mercatorStretch, TRACK_FIELDS, trackTakes, headingName, nearSorted, nearGroups, nearCompare, NEAR_UNITS, swipeOptions, scrollAt, myLocationOptions, utmZone, toUtm, fromUtm, toMgrs, fromMgrs, toUps, fromUps, fromPolarMgrs, coordinatePattern, coordinateFormats, parseCoordinate, conversionOptions, basemapGalleryOptions, addDataOptions, addDataQuery, addDataUrl, csvPoints, ADD_SCOPES, ADD_TYPES, zipEntries, shapefilesIn, ringClockwise, shpGeometries, dbfEncoding, dbfTable, prjSystem, mapCoordinates, looksLikeDegrees, ADD_EXPORTS, addExportFormats, addExportToItem, featuresCsv, elevationOptions, joinLines, groundServiceUrl, geodesicMetres, profileOf, profileStats, niceTicks, profileCsv, PROFILE_STATS, SURVEY_HIDES, SURVEY_MODES, surveyOptions, surveyWhere, surveyUrl, surveyQuestions, surveyLayerMatches, surveySelected, setSurveyMapping, schemeOf, surveyMapFields, editOptions, editTemplates, editCapabilities, editableFields, readFieldValue, fieldText, EDIT_KINDS, directionsOptions, routeServiceUrl, directionsSearch, searchSources, searchOptions, searchConfigList, searchFilterId, urlParameters, directionsWhere, geocoderUrl, routeStops, routeSteps, ROUTE_SENTENCES, routeSentence, kindName, widgetLayout, resourceUrl, layerSource, opLayerOf, webMapOf, webSceneOf, mapSources, setActiveMapSource, toolboxOptions, flyOptions, TOOLBOX_TOOLS, toDashboard, pageOutputs, pageAttributes, messageDataActions, messageWidgetActions, conditionOf, outputSources, outputReaders, outputOf, sourceKey, useReaders, selectData, selectKey, stacked, blank, nextId, nextKey,
    placeAt, freeSpot, chartOf, textLines, textHtml, CATEGORY_TYPES, NUMBER_TYPES,
    selectionActions, mapClickActions, mapExtentEvents, highlightOf, dashboardEvents, setSelectionActions, choicesOf, useOf, SELECTION_SOURCES,
    filterItems, filterJoin, CLAUSES, clauseSql, filterItem, layerTargets, sceneTargets, filterTargets, filterSources, filterWhere, askingClauses, exprSql, filterItemSql, storedSqlStands, layerReaders, selectOptions, SELECT_TOOLS, editFormLayout,
    querySort, querySpatial, queryRelation, QUERY_SHAPES, bufferParams, queryMessages,
    printTemplateOptions, PRINT_UNITS, PRINT_EXTENTS, queryItems, QUERY_OPERATORS, queryClause, askOpening, cascadeWhere, TIME_UNITS, querySql, queryTitle, QUERY_ASKS, queryItem, queryAsk,
    addPage, addDialog, DEVELOPER_EDITION_GUIDE, flowItemStyle, flowFloat, flowScrollIn, screenGroupLook, screenPanel, screenLook, textExpressions, expressionNeeds, expressionValue, expressionNumber, dataViewOf, expField, expSeq, cardLook, listRowLayout, rowImageSource, rowLink, buttonLook, cardTransition, cardOneByOne, listRowTemplate, sectionStart, sectionTransition, sectionPlay, viewLook, viewIcon, navVariant, svgIcon, controllerLook, ownViewLayout, followViewLayout, viewLayoutFollows, dialogSize, dialogPlacement, dialogPlace, dialogAsks, dialogPicture, DIALOG_PLACES, ownDialogSize, followDialogSize, dialogFollows, ownLayout, followLayout, removeFromLayout, isPlaced, missingAt, putBack, ownWidgetLayout, followWidgetLayout, ownIn, followIn, missingIn, putBackIn, ownDialogLayout, followDialogLayout, dialogLayoutFollows,
    sectionViews, navigatorViews, viewLink, addView, addSection, unplacedSections,
    SHARE_ITEMS, shareItems, shareDesign, shareTarget, selectSpatial, selectAttributes, selectAttributeWhere, nearSummaryFields, nearSummaryOf, nearSummaryStatistics, nearSummaryEntry, holdsControls, ICON, iconOf, controllerWidgets,
    CONVERSION_DEFAULT_LABELS, DATA_ACTION_KINDS, DATA_ACTION_MATRIX, TARGET_ACTIONS, DATA_ACTION_NAMES, EXPORT_FORMATS, ITEM_FORMATS, STATISTICS, dataSourceSettings, exportFormatsOf, dataActionsOf, statisticsOf, statisticFields, numberField, markerPoint, tableSheets, recordsCsv, exportName,
    LAYOUT_KINDS, blankGrid, newHeldLayouts, gridLeaves, placeIn, moveIn, rowSpan, placeAmong, gridSplit, setGridSplit,
  };
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GraticulaExperience = api;
})(typeof window !== "undefined" ? window : globalThis);
