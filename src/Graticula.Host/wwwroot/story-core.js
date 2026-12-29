/*
  ArcGIS StoryMaps' document, read and changed — ADR-384. No page state and no fetch, so tests/studio-js runs it headless;
  story.js draws what this reads and story-builder.js changes it through this file.

  The document is `{ root, nodes, resources, actions }`: `nodes` are blocks by id, each `{ type, data, config, children,
  dependents }`; `resources` are what blocks show, by id, each `{ type, data }`. Shapes are those of public items and of
  Esri's released Python library (docs/research/storymap-format.md). A block this file does not know is kept as it came.
*/
(function (root) {
  "use strict";

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);
  const text = v => (typeof v === "string" ? v : v === null || v === undefined ? "" : String(v));
  const copy = v => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));

  /** What a document is, by its root node. `frame` is StoryMaps' upright briefing, told by the same slides. */
  const KINDS = { story: "story", briefing: "briefing", collection: "collection", frame: "frame" };

  // ------------------------------------------------------------------------------------------------------- reading

  const nodeOf = (doc, id) => (doc && isObject(doc.nodes) && isObject(doc.nodes[id]) ? doc.nodes[id] : null);
  const resourceOf = (doc, id) => (doc && isObject(doc.resources) && isObject(doc.resources[id]) ? doc.resources[id] : null);
  const dataOf = n => (n && isObject(n.data) ? n.data : {});
  const configOf = n => (n && isObject(n.config) ? n.config : {});
  const childrenOf = (doc, id) => list((nodeOf(doc, id) || {}).children).filter(c => nodeOf(doc, c));

  /** Whether a document can be drawn: a root that is a node of a kind known here. */
  function kindOf(doc) {
    const n = doc && typeof doc.root === "string" ? nodeOf(doc, doc.root) : null;
    return (n && KINDS[n.type]) || null;
  }

  const firstOf = (doc, id, type) => childrenOf(doc, id).find(c => nodeOf(doc, c).type === type) || null;

  /** Every id under a node, itself first, each once: children, dependents, and the ids its data names. */
  function reach(doc, id, seen = new Set()) {
    const n = nodeOf(doc, id);
    if (!n || seen.has(id)) return seen;
    seen.add(id);
    for (const other of named(n, doc.nodes)) if (other !== doc.root) reach(doc, other, seen);
    return seen;
  }

  /**
   * Every id of `among` that a node names, wherever its kind keeps it: children, dependents, contents, a tour's places, an
   * image's drawn-over copy … Read by looking at every value rather than from a list of fields, so that a field this file
   * has never met still keeps what it names. A navigation's links and a question's right answers point at a block without holding it.
   */
  function named(n, among) {
    const out = [];
    const walk = (v, key) => {
      if (typeof v === "string") { if (Object.prototype.hasOwnProperty.call(among, v)) out.push(v); }
      else if (Array.isArray(v)) { if (key !== "correctOptions") for (const x of v) walk(x, ""); }
      else if (isObject(v)) for (const [k, x] of Object.entries(v)) if (!(k === "links" && n.type === "navigation")) walk(x, k);
    };
    walk({ data: n.data, config: n.config, children: n.children, dependents: n.dependents }, "");
    return out;
  }

  /**
   * The story in reading order: its cover, its blocks, its credits, and the links of its navigation. The cover, the
   * navigation and the credits are blocks of the root as the rest are, and are drawn in places of their own.
   */
  function readStory(doc) {
    const kids = childrenOf(doc, doc.root);
    const of = t => kids.find(k => nodeOf(doc, k).type === t) || null;
    const nav = of("navigation");
    return {
      cover: of("storycover"), navigation: nav, credits: of("credits"),
      blocks: kids.filter(k => !["storycover", "navigation", "credits"].includes(nodeOf(doc, k).type)),
      links: nav && configOf(nodeOf(doc, nav)).isHidden !== true ? headingLinks(doc, nav) : [],
    };
  }

  /** The navigation's links whose blocks are still in the story, with the words of their headings. */
  function headingLinks(doc, nav) {
    const kids = reach(doc, doc.root);   // a sidecar's heading can be named too
    const out = [];
    for (const l of list(dataOf(nodeOf(doc, nav)).links)) {
      const id = isObject(l) ? l.nodeId : null;
      const n = nodeOf(doc, id);
      if (!n || !kids.has(id) || l.isHidden === true) continue;
      const name = plain(l.customText || l.linkText || l.text || dataOf(n).text || (n.type === "credits" ? "Credits" : ""));
      if (name) out.push({ id, name, own: n.type !== "credits" });
    }
    return out;
  }

  /** The story's own headings, for a navigation made here: its h2s, in order. */
  const headingsOf = doc => childrenOf(doc, doc.root).filter(k => nodeOf(doc, k).type === "text" && dataOf(nodeOf(doc, k)).type === "h2" && plain(dataOf(nodeOf(doc, k)).text));

  /** The slides of a briefing or a frame: `{ id, layout, title, subtitle, areas: [{ ids, one }], grid, hidden, name }`. */
  function readSlides(doc) {
    const ui = childrenOf(doc, doc.root).find(k => /-ui$/.test(nodeOf(doc, k).type));
    return childrenOf(doc, ui).filter(k => /-slide$/.test(nodeOf(doc, k).type)).map((id, i) => {
      const n = nodeOf(doc, id), d = dataOf(n);
      const layout = text(d.layout) || "single";
      let areas;
      // A frame's panels are children; a briefing's areas are `contents`, by number, one block or several.
      if (n.type === "frame-slide") areas = childrenOf(doc, id).filter(c => nodeOf(doc, c).type === "frame-panel").map(c => ({ ids: childrenOf(doc, c), one: false }));
      else areas = Object.keys(isObject(d.contents) ? d.contents : {}).sort((a, b) => Number(a) - Number(b)).map(k => {
        const v = d.contents[k];
        return { key: k, ids: (Array.isArray(v) ? v : [v]).filter(c => nodeOf(doc, c)), one: !Array.isArray(v) };
      });
      const cover = childrenOf(doc, id).find(c => nodeOf(doc, c).type === "storycover") || null;
      const title = typeof d.title === "string" && nodeOf(doc, d.title) ? d.title : null;
      const subtitle = typeof d.subtitle === "string" && nodeOf(doc, d.subtitle) ? d.subtitle : null;
      return {
        id, layout, cover, title, subtitle, areas, hidden: configOf(n).isHidden === true,
        grid: slideGrid(layout, d.sublayout, areas.length),
        bare: /^titleless-/.test(layout) || layout === "full" || layout === "cover",
        name: plain(d.displayTitle) || (title ? plain(dataOf(nodeOf(doc, title)).text) : "") || (cover ? plain(dataOf(nodeOf(doc, cover)).title) : "") || "",
        place: i,
      };
    });
  }

  /** Where a slide's areas are: `{ cols, rows, items: [{ c0, c1, r0, r1 }] }`, in the units its layout is written in. */
  function slideGrid(layout, sub, count) {
    if (isObject(sub) && Number(sub.cols) > 0 && Number(sub.rows) > 0) {
      const clamp = (v, most) => Math.max(0, Math.min(most, Math.round(Number(v)) || 0));
      const cols = Math.min(24, Math.round(Number(sub.cols))), rows = Math.min(24, Math.round(Number(sub.rows)));
      return { cols, rows, items: list(sub.items).filter(isObject).map(i => {
        const c0 = clamp(i.colStart, cols - 1), r0 = clamp(i.rowStart, rows - 1);
        return { c0, c1: Math.max(c0 + 1, clamp(i.colEnd, cols)), r0, r1: Math.max(r0 + 1, clamp(i.rowEnd, rows)) };
      }) };
    }
    if (/double$/.test(layout)) {
      const [a, b] = sub === "3-7" ? [3, 7] : sub === "7-3" ? [7, 3] : [1, 1];
      return { cols: a + b, rows: 1, items: [{ c0: 0, c1: a, r0: 0, r1: 1 }, { c0: a, c1: a + b, r0: 0, r1: 1 }] };
    }
    return { cols: 1, rows: Math.max(1, count), items: Array.from({ length: Math.max(1, count) }, (_, i) => ({ c0: 0, c1: 1, r0: i, r1: i + 1 })) };
  }

  /** A collection: its cover, how its entries are listed, and the entries. */
  function readCollection(doc) {
    const ui = childrenOf(doc, doc.root).find(k => nodeOf(doc, k).type === "collection-ui") || null;
    const cover = ui ? firstOf(doc, ui, "collection-cover") : null;
    const nav = ui ? firstOf(doc, ui, "collection-nav") : null;
    const mapId = cover && isObject(nodeOf(doc, cover).dependents) ? nodeOf(doc, cover).dependents["collection-map"] : null;
    const items = list(dataOf(nodeOf(doc, ui)).items).filter(isObject).map(i => {
      // An entry is a resource, or a block of the collection's own: a web page or a picture.
      const node = dataOf(nodeOf(doc, i.nodeId)), held = i.resourceId || node.image || null;
      const r = resourceOf(doc, held);
      const d = r && isObject(r.data) ? r.data : { url: safeHref(node.url) };
      return { resourceId: held, title: plain(i.customTitle || node.title) || (r && r.type === "file-item" ? text(d.name).replace(/\.pdf$/i, "") : ""), summary: plain(i.customSummary || node.description), thumbnail: i.customThumbnail || i.thumbnailResourceId || null,
        type: r ? r.type : "", itemId: d.itemId || "", itemType: d.itemType || "", itemSubtype: d.itemSubtype || "", url: d.src || d.url || "",
        featureId: isObject(i.location) ? i.location.featureId || null : null, hidden: i.isHidden === true };
    });
    return { ui, cover, nav, map: nodeOf(doc, mapId) ? mapId : null, items };
  }

  // --------------------------------------------------------------------------------------------------------- words

  const plain = html => text(html).replace(/<br\s*\/?>|<\/(p|li|h\d|div)>/gi, " ").replace(/<[^>]*>/g, "").replace(/&nbsp;/g, " ").replace(/&lt;/g, "<").replace(/&gt;/g, ">")
    .replace(/&quot;/g, "\"").replace(/&#39;/g, "'").replace(/&amp;/g, "&").replace(/\s+/g, " ").trim();

  const TEXT_TAGS = new Set(["strong", "b", "em", "i", "u", "s", "sub", "sup", "a", "br", "li", "ul", "ol", "span", "code"]);
  const DROP = new Set(["script", "style", "iframe", "object", "embed", "svg", "math", "template", "noscript", "form", "textarea", "select", "title"]);
  const esc = v => text(v).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));

  /** A link a story may follow: the web's, mail and telephone, or a block of the same story (`#ref-n-…`). */
  function safeHref(v) {
    const u = text(v).trim();
    if (/^#(ref-)?[A-Za-z0-9_~-]+$/.test(u)) return u;
    if (/^(https?:\/\/|mailto:|tel:)[^\s]+$/i.test(u)) return u;
    if (/^[a-z0-9-]+(\.[a-z0-9-]+)+([/?#][^\s]*)?$/i.test(u)) return "https://" + u;
    return "";
  }

  /**
   * A block's words, as the tags StoryMaps' own editor writes and nothing else: no style, no handler, no other element.
   * A colour is the class `sm-text-color-…`, a theme's name or a hex; an action's words are a `span` with its id.
   */
  function words(html, actions = null) {
    const source = text(html);
    const tag = /<!--[\s\S]*?-->|<(\/?)([A-Za-z][A-Za-z0-9]*)((?:\s+[^\s"'>/=]+(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'>]+))?)*)\s*\/?>/g;
    const say = s => s.replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/&(?!(#\d+|#x[0-9a-f]+|[a-z][a-z0-9]*);)/gi, "&amp;");
    const attrOf = (s, name) => { const m = new RegExp(`(?:^|\\s)${name}\\s*=\\s*("[^"]*"|'[^']*'|[^\\s"'>]+)`, "i").exec(s); return m ? m[1].replace(/^["']|["']$/g, "") : ""; };
    let out = "", at = 0, dropping = null, m;
    const open = [];
    while ((m = tag.exec(source))) {
      if (!dropping) out += say(source.slice(at, m.index));
      at = tag.lastIndex;
      if (m[0].startsWith("<!--")) continue;
      const name = m[2].toLowerCase(), closing = m[1] === "/";
      if (dropping) { if (closing && name === dropping) dropping = null; continue; }
      if (DROP.has(name)) { if (!closing) dropping = name; continue; }
      if (closing) {
        const i = open.map(o => o.name).lastIndexOf(name);
        if (i < 0) continue;
        while (open.length > i) out += open.pop().end;
        continue;
      }
      if (name === "br") { out += "<br>"; continue; }
      if (!TEXT_TAGS.has(name)) continue;
      const colour = /(?:^|\s)sm-text-color-([A-Za-z0-9]+)/.exec(attrOf(m[3], "class"));
      const paint = colour ? ` class="smc" style="color:${colourOf(colour[1])}" data-colour="${esc(colour[1])}"` : "";
      let start, end;
      if (name === "a") {
        const href = safeHref(attrOf(m[3], "href").replace(/&amp;/g, "&"));
        if (!href) continue;
        start = `<a href="${esc(href)}"${href.startsWith("#") ? "" : ' target="_blank" rel="noopener noreferrer"'}${paint}>`;
        end = "</a>";
      } else if (name === "span" && attrOf(m[3], "data-action-type")) {
        const id = attrOf(m[3], "id");
        if (actions && !actions(id)) { start = `<span data-action-type="${esc(attrOf(m[3], "data-action-type"))}" id="${esc(id)}"${paint}>`; end = "</span>"; }
        else { start = `<button type="button" class="stAct" data-action="${esc(id)}"${paint}>`; end = "</button>"; }
      } else { start = `<${name}${paint}>`; end = `</${name}>`; }
      out += start;
      open.push({ name, end });
    }
    if (!dropping) out += say(source.slice(at));
    while (open.length) out += open.pop().end;
    return out;
  }

  /** What an editor's own markup is written back as: the document's tags, its colours as classes again. */
  function unwords(html) {
    let s = text(html)
      .replace(/<button type="button" class="stAct" data-action="([^"]*)"[^>]*>([\s\S]*?)<\/button>/g, '<span data-action-type="attachment-action" id="$1">$2</span>')
      .replace(/<(\/?)(b|i)(?=[\s>])/gi, (x, c, t) => `<${c}${t.toLowerCase() === "b" ? "strong" : "em"}`);
    s = s.replace(/<(strong|em|span|a|u|s|sub|sup|li)([^>]*)\sdata-colour="([A-Za-z0-9]+)"([^>]*)>/gi, (x, t, a, c, b) => {
      const href = /href="[^"]*"/.exec(a + b);
      return `<${t}${href ? ` ${href[0]}` : ""} class="sm-text-color-${c}">`;
    });
    // Read again through the same list, so that what a paste brought in is not stored.
    return words(s).replace(/ class="smc" style="[^"]*" data-colour="([^"]*)"/g, ' class="sm-text-color-$1"')
      .replace(/<button type="button" class="stAct" data-action="([^"]*)">([\s\S]*?)<\/button>/g, '<span data-action-type="attachment-action" id="$1">$2</span>')
      .replace(/<span>([\s\S]*?)<\/span>/g, "$1").replace(/(?:<br>|&nbsp;|\s)+$/g, "");
  }

  /** The colours a document names in its text, which StoryMaps lists beside it. */
  const customColours = html => [...new Set([...text(html).matchAll(/sm-text-color-([0-9A-Fa-f]{6})\b/g)].map(m => m[1]))];

  // --------------------------------------------------------------------------------------------------------- themes

  /**
   * Six themes by StoryMaps' ids. The ids are the document's; the colours are ours, chosen to be of the same family (light
   * and plain, dark, warm …) and to read at 4.5:1 and better. `c` are the three theme colours a text or an accent may name.
   */
  const THEMES = {
    summit: { name: "Summit", paper: "#ffffff", panel: "#f3f5f7", ink: "#1f2933", muted: "#55616d", rule: "#d5dbe1", accent: "#0f6b5c", on: "#ffffff", c: ["#0f6b5c", "#8a4b08", "#5a3f9e"], dark: false, title: "sans" },
    obsidian: { name: "Obsidian", paper: "#14171c", panel: "#20252c", ink: "#f2f4f6", muted: "#b4bdc7", rule: "#3b444f", accent: "#8fc7ff", on: "#0d1722", c: ["#8fc7ff", "#ffc66b", "#d0b3ff"], dark: true, title: "sans" },
    ridgeline: { name: "Ridgeline", paper: "#faf7f0", panel: "#efe9dc", ink: "#2c2a25", muted: "#5f5a4e", rule: "#d9d0bd", accent: "#7a4a12", on: "#ffffff", c: ["#7a4a12", "#2f5d50", "#8a2f3c"], dark: false, title: "serif" },
    mesa: { name: "Mesa", paper: "#fff8f2", panel: "#fbe9dc", ink: "#33221a", muted: "#6b5145", rule: "#e8cfbd", accent: "#a33b14", on: "#ffffff", c: ["#a33b14", "#1f5f73", "#6d4a00"], dark: false, title: "serif" },
    slate: { name: "Slate", paper: "#26303a", panel: "#323e4a", ink: "#f4f6f8", muted: "#c3ccd5", rule: "#4e5c6a", accent: "#ffd166", on: "#211a04", c: ["#ffd166", "#8fe3c8", "#ffb3a1"], dark: true, title: "sans" },
    tidal: { name: "Tidal", paper: "#f2f9fb", panel: "#dff0f4", ink: "#12313b", muted: "#3f606b", rule: "#bcd9e1", accent: "#0a6178", on: "#ffffff", c: ["#0a6178", "#7b3f61", "#5b5a00"], dark: false, title: "sans" },
  };
  const FONTS = {
    sans: '"IBM Plex Sans", "IBM Plex Sans Arabic", system-ui, sans-serif',
    serif: 'Georgia, "Noto Serif", "Times New Roman", serif',
    mono: '"IBM Plex Mono", ui-monospace, Consolas, monospace',
  };
  /** A StoryMaps font by its id: its family is not on this server, so its kind is what is kept. */
  const fontKind = id => (/serif|lora|merri|playfair|garamond|slab|klint|domine|cormorant|bodoni/i.test(text(id)) && !/sans/i.test(text(id)) ? "serif" : /mono|code/i.test(text(id)) ? "mono" : "sans");

  const hex6 = v => { const m = /^#?([0-9a-f]{6})$/i.exec(text(v).trim()); return m ? "#" + m[1].toLowerCase() : ""; };
  const lum = h => { const [r, g, b] = [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16) / 255).map(v => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4)); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
  const contrast = (a, b) => { const [x, y] = [lum(a), lum(b)].sort((p, q) => q - p); return (x + 0.05) / (y + 0.05); };
  /** A colour moved toward black or white until it reads on `paper`: what an author chose for another background. */
  function readable(colour, paper, least = 4.5) {
    let c = hex6(colour);
    if (!c) return "";
    const to = lum(paper) > 0.4 ? 0 : 255;
    for (let i = 0; i < 20 && contrast(c, paper) < least; i++)
      c = "#" + [1, 3, 5].map(k => { const v = parseInt(c.slice(k, k + 2), 16); return Math.round(v + (to - v) * 0.12 + (to ? 1 : -1)); }).map(v => Math.max(0, Math.min(255, v)).toString(16).padStart(2, "0")).join("");
    return c;
  }

  /** A text colour as CSS: a theme's by its variable, a hex as itself, guarded against the page by `--st-…` at drawing. */
  function colourOf(name) {
    const m = /^(themeColor|accentColor)([1-9])$/.exec(name);
    if (m) return `var(--st-c${Math.min(3, Number(m[2]))})`;
    if (name === "titleColor") return "var(--st-ink)";
    const h = hex6(name);
    return h ? h : "inherit";
  }

  /** The theme a document is drawn in: its own, with what it overrides, as the page's variables. */
  function themeOf(doc) {
    const n = doc ? nodeOf(doc, doc.root) : null;
    const r = resourceOf(doc, dataOf(n).storyTheme);
    const d = r && isObject(r.data) ? r.data : {};
    const id = THEMES[d.themeId] ? d.themeId : "summit";
    const t = THEMES[id], over = isObject(d.themeBaseVariableOverrides) ? d.themeBaseVariableOverrides : {};
    const named = /^themeColor([1-3])$/.exec(text(over.accentColor1));
    const accent = named ? t.c[Number(named[1]) - 1] : hex6(over.accentColor1) ? readable(over.accentColor1, t.paper) : t.accent;
    const on = contrast(accent, "#ffffff") >= 4.5 ? "#ffffff" : "#101010";
    return { id, dark: t.dark, paper: t.paper, accentIs: text(over.accentColor1), titleKind: over.titleFontId ? fontKind(over.titleFontId) : t.title, bodyKind: over.bodyFontId ? fontKind(over.bodyFontId) : "sans",
      vars: { "--st-paper": t.paper, "--st-panel": t.panel, "--st-ink": t.ink, "--st-muted": t.muted, "--st-rule": t.rule, "--st-accent": accent, "--st-on": on,
        "--st-c1": t.c[0], "--st-c2": t.c[1], "--st-c3": t.c[2],
        "--st-title": FONTS[over.titleFontId ? fontKind(over.titleFontId) : t.title], "--st-body": FONTS[over.bodyFontId ? fontKind(over.bodyFontId) : "sans"], "--st-mono": FONTS.mono } };
  }

  // --------------------------------------------------------------------------------------------------------- blocks

  /** An image's address among the item's resources, or its own: `{ resource }`, `{ url }` or null. */
  function mediaOf(doc, id) {
    const r = resourceOf(doc, id);
    if (!r || !isObject(r.data)) return null;
    const d = r.data;
    if (d.provider === "uri" || (!d.resourceId && d.src)) return /^https?:\/\//i.test(text(d.src)) ? { url: d.src, width: d.width, height: d.height } : null;
    if (d.resourceId || d.itemId) return { resource: text(d.resourceId || d.itemId), width: d.width, height: d.height };
    return null;
  }

  /** What a webmap block shows: its resource's settings with the block's own over them. */
  function mapOf(doc, id) {
    const n = nodeOf(doc, id);
    if (!n) return null;
    const d = dataOf(n), r = resourceOf(doc, d.map);
    if (!r || !isObject(r.data)) return null;
    const m = { ...r.data, ...Object.fromEntries(Object.entries(d).filter(([, v]) => v !== undefined && v !== null)) };
    return { itemId: text(r.data.itemId), scene: r.data.itemType === "Web Scene", minimal: r.data.type === "minimal",
      extent: isObject(m.extent) ? m.extent : null, viewpoint: isObject(m.viewpoint) ? m.viewpoint : null, center: isObject(m.center) ? m.center : null, zoom: Number(m.zoom) || null,
      byView: d.viewPlacement === "viewpoint", layers: Array.isArray(m.mapLayers) ? m.mapLayers.filter(isObject).map(l => ({ id: text(l.id), title: text(l.title), visible: l.visible !== false })) : null,
      legend: d.isShowingLegend === true, legendPinned: d.legendPinned === true, search: d.search === true, locate: d.locate === true, time: d.timeSlider === true,
      navigation: d.navigation !== false, popup: d.popup !== false, caption: d.caption, alt: plain(d.alt) };
  }

  /** The scenes of an express map (or a tour's map): its drawings as shapes in degrees, with their pop-ups. */
  function drawingsOf(express) {
    const e = isObject(express) ? express : {};
    const named = isObject(e.drawings) ? e.drawings : isObject(e.geometries) ? e.geometries : {};
    const order = [...list(e.groups).filter(isObject).flatMap(g => list(g.drawingIds)), ...Object.keys(named)];
    const out = [];
    for (const id of new Set(order)) {
      const g = named[id];
      if (!isObject(g)) continue;
      const at = list(g.nodes).filter(p => isObject(p) && Number.isFinite(Number(p.long)) && Number.isFinite(Number(p.lat))).map(p => [Number(p.long), Number(p.lat)]);
      if (!at.length) continue;
      const kind = text(g.type).toUpperCase();
      const shape = /POINT|TEXT|LABEL|NOTE/.test(kind) || at.length === 1 ? "point" : /POLYGON|CIRCLE|RECT|AREA/.test(kind) ? "polygon" : /ARROW/.test(kind) ? "arrow" : "polyline";
      const pop = isObject(e.popups) && isObject(e.popups[id]) ? e.popups[id] : {};
      const attrs = isObject(g.attributes) ? g.attributes : {};
      out.push({ id, shape, at, radius: /CIRCLE/.test(kind) && at.length === 2 ? "edge" : "", numbered: /NUMBERED/.test(kind), text: plain(g.text || attrs.text || ""),
        colour: hex6(g.color || attrs.color || (isObject(g.symbol) ? g.symbol.color : "")), scale: Number(g.scale) || null,
        title: plain(pop.title || g.title), description: text(pop.description), media: pop.media || null });
    }
    return out;
  }

  /** The basemap a block names, as our own maps' ground: `osm`, `imagery` (not here: said), `light`, `dark` or a web map's id. */
  function groundOf(basemap) {
    const v = isObject(basemap) ? basemap.value : basemap;
    if (isObject(basemap) && basemap.type === "item") return { item: text(v) };
    if (/dark|night|obsidian/i.test(text(v))) return { tone: "dark" };
    if (/light|gray|grey|human/i.test(text(v))) return { tone: "light" };
    return { tone: "", imagery: /imagery|satellite|hybrid/i.test(text(v)) };
  }

  /**
   * A chart kept in a story's own resource: its ArcGIS chart and its rows, as chart-core.js reads a layer — an `info` with
   * the fields and an `ask` that answers from the rows. Rows with no category, which the editor pads a table with, are out.
   */
  function chartOf(json) {
    const c = isObject(json) && isObject(json.chartConfig) ? json.chartConfig : null, inline = isObject(json) && isObject(json.inlineData) ? json.inlineData : {};
    if (!c) return null;
    const named = isObject(inline.fieldDetails) ? inline.fieldDetails : {}, cat = isObject(named.categoryField) ? named.categoryField : { name: "category", label: "" };
    const values = list(named.valueFields).filter(isObject);
    const rows = list(inline.dataItems).filter(r => isObject(r) && r[cat.name] !== undefined && r[cat.name] !== null && String(r[cat.name]) !== "" && values.some(v => r[v.name] !== undefined && r[v.name] !== null && r[v.name] !== ""));
    const chart = copy(c);
    for (const s of list(chart.series)) if (isObject(s) && !text(s.name).trim()) s.name = text((values.find(v => v.name === s.y) || {}).label);
    const info = { asGiven: true, objectIdField: "__row", maxRecordCount: 2000, fields: [{ name: "__row", type: "esriFieldTypeOID" }, { name: cat.name, alias: text(cat.label), type: "esriFieldTypeString" }, ...values.map(v => ({ name: v.name, alias: text(v.label), type: "esriFieldTypeDouble" }))] };
    const ask = async p => (p.returnCountOnly ? { count: rows.length } : { features: rows.slice(Number(p.resultOffset) || 0).map((r, i) => ({ attributes: { ...r, __row: i + 1 } })) });
    return { chart, info, ask, rows, cat, values };
  }

  /** What a block's buttons and marked words do: `{ id, trigger, event, target, data }`, the id an inline action's. */
  const actionsOf = (doc, origin) => list(doc.actions).filter(a => isObject(a) && a.origin === origin)
    .map(a => ({ id: text(isObject(a.data) && a.data.actionId), event: text(a.event), target: text(a.target), data: isObject(a.data) ? a.data : {}, inline: a.trigger === "InlineAction_Apply" }));

  /** A tour: its places in order, each with its words, its picture and its point. */
  function tourOf(doc, id) {
    const n = nodeOf(doc, id), d = dataOf(n);
    const mapNode = nodeOf(doc, d.map), geo = isObject(dataOf(mapNode).geometries) ? dataOf(mapNode).geometries : {};
    const places = list(d.places).filter(p => isObject(p) && configOf(p).isHidden !== true && p.isHidden !== true).map(p => {
      const g = geo[p.featureId], at = g && isObject(list(g.nodes)[0]) ? g.nodes[0] : null;
      return { id: text(p.id), title: nodeOf(doc, p.title) ? p.title : null, contents: list(p.contents).filter(c => nodeOf(doc, c)), media: nodeOf(doc, p.media) ? p.media : null,
        featureId: text(p.featureId), at: at && Number.isFinite(Number(at.long)) && Number.isFinite(Number(at.lat)) ? [Number(at.long), Number(at.lat)] : null, scale: g ? Number(g.scale) || null : null };
    });
    return { id, guided: d.type !== "explorer", look: text(d.subtype) || (d.type === "explorer" ? "list" : "map-focused"), end: d.narrativePanelPosition === "end",
      size: text(d.narrativePanelSize) || "small", accent: hex6(d.accentColor), map: mapNode ? d.map : null, ground: groundOf(dataOf(mapNode).basemap),
      scale: Number(dataOf(mapNode).defaultScale) || null, places, driven: isObject(d.dataDriven) ? d.dataDriven : null, resource: isObject(d.dataDriven) ? resourceOf(doc, d.dataDriven.dataSource) : null };
  }

  /** An address a player can be framed from, for the video sites whose watch pages refuse to be framed. */
  function framedUrl(url) {
    let u;
    try { u = new URL(text(url)); } catch { return ""; }
    if (u.protocol !== "https:") return "";
    const host = u.hostname.replace(/^www\.|^m\./, "");
    let id = "";
    if (host === "youtu.be") id = u.pathname.slice(1);
    else if (host === "youtube.com" || host === "youtube-nocookie.com") id = u.searchParams.get("v") || (/^\/(?:embed|shorts|live)\/([^/?]+)/.exec(u.pathname) || [])[1] || "";
    if (/^[\w-]{6,20}$/.test(id)) return `https://www.youtube-nocookie.com/embed/${id}`;
    if (host === "vimeo.com" && /^\/(\d+)/.test(u.pathname)) return `https://player.vimeo.com/video/${/^\/(\d+)/.exec(u.pathname)[1]}`;
    return u.href;
  }

  /** The address to frame for an embed: what a site gave for framing where it is a site's own, else the page itself. */
  function embedOf(d) {
    const url = safeHref(d.url);
    const src = text(d.embedSrc);
    // embedly's wrapper names the player it frames in `src`; the player is asked directly, and embedly is asked nothing.
    const inner = /^https:\/\/cdn\.embedly\.com\//.test(src) ? (() => { try { return new URL(src).searchParams.get("src") || ""; } catch { return ""; } })() : src;
    return { url, frame: framedUrl(inner && /^https:/.test(inner) ? inner : url) || framedUrl(url), card: d.display === "card" };
  }

  // ------------------------------------------------------------------------------------------------------- changing

  const LETTERS = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
  let seed = null;
  const random = () => (seed ? (seed = (seed * 16807) % 2147483647) / 2147483647 : Math.random());
  function newId(prefix, used) {
    for (;;) {
      let s = prefix + "-";
      for (let i = 0; i < 6; i++) s += LETTERS[Math.floor(random() * LETTERS.length)];
      if (!used || !(s in used)) return s;
    }
  }
  const uuid = () => "xxxxxxxx-xxxx-4xxx-8xxx-xxxxxxxxxxxx".replace(/x/g, () => Math.floor(random() * 16).toString(16));

  const addNode = (doc, node) => { const id = newId("n", doc.nodes); doc.nodes[id] = node; return id; };
  const addResource = (doc, resource) => { const id = newId("r", doc.resources); doc.resources[id] = resource; return id; };
  const textNode = (type, words = "", data = {}) => ({ type: "text", data: { type, text: words, ...data } });

  /** A new, empty document of a kind, as StoryMaps begins one. */
  function blank(kind, title = "") {
    const doc = { root: "", nodes: {}, resources: {} };
    const theme = addResource(doc, { type: "story-theme", data: { themeId: "summit", themeBaseVariableOverrides: {} } });
    const cover = (type, data) => addNode(doc, { type, data: { title, summary: "", byline: "", ...data } });
    if (kind === "collection") {
      const ui = addNode(doc, { type: "collection-ui", data: { items: [] }, children: [cover("collection-cover", { type: "tiles" }), addNode(doc, { type: "collection-nav", data: { type: "compact" } })] });
      doc.root = addNode(doc, { type: "collection", data: { storyTheme: theme }, config: { isSocialIconsHidden: false }, children: [ui] });
      return doc;
    }
    if (kind === "briefing") {
      const first = addNode(doc, { type: "briefing-slide", data: { layout: "cover" }, config: { isHidden: false },
        children: [cover("storycover", { type: "full", titlePanelVerticalPosition: "middle", titlePanelHorizontalPosition: "start", titlePanelStyle: "gradient" })] });
      const ui = addNode(doc, { type: "briefing-ui", children: [first] });
      doc.root = addNode(doc, { type: "briefing", data: { storyTheme: theme }, config: { isSocialIconsHidden: false, coverDate: "none", shouldHideSimilarItems: true }, children: [ui] });
      addSlide(doc, "single");
      return doc;
    }
    const kids = [
      cover("storycover", { type: "minimal", titlePanelVerticalPosition: "top", titlePanelHorizontalPosition: "start", titlePanelStyle: "gradient" }),
      addNode(doc, { type: "navigation", data: { links: [] }, config: { isHidden: true } }),
      addNode(doc, textNode("paragraph")),
      addNode(doc, { type: "credits", children: [addNode(doc, textNode("h4")), addNode(doc, textNode("paragraph")), addNode(doc, { type: "attribution", data: { content: "", attribution: "" } })] }),
    ];
    doc.root = addNode(doc, { type: "story", data: { storyTheme: theme }, config: { coverDate: "first-published", isSocialIconsHidden: false, shouldPushMetaToAGOItemDetails: true }, children: kids });
    return doc;
  }

  /** The list a block is in: its array, held by whom, and its place — `fixed` where the owner always has it, as a place its title; or null for the root and what is in nobody's list. */
  function homeOf(doc, id) {
    for (const [owner, n] of Object.entries(doc.nodes)) {
      if (list(n.children).includes(id)) return { owner, items: n.children, at: n.children.indexOf(id) };
      const d = dataOf(n);
      if (isObject(d.contents)) for (const [key, v] of Object.entries(d.contents)) {
        if (Array.isArray(v) && v.includes(id)) return { owner, key, items: v, at: v.indexOf(id) };
        if (v === id) return { owner, key, items: null, at: 0 };
      }
      for (const p of list(d.places)) if (isObject(p)) {
        if (list(p.contents).includes(id)) return { owner, place: p.id, items: p.contents, at: p.contents.indexOf(id) };
        if (p.title === id || p.media === id) return { owner, place: p.id, items: null, at: 0, fixed: true };
      }
      if (n.type === "briefing-slide" && (d.title === id || d.subtitle === id)) return { owner, items: null, at: 0, fixed: true };
    }
    return null;
  }

  /** A new block of a kind, with what belongs inside it; answers its id. It is in no list yet. */
  function make(doc, kind, given = {}) {
    const N = n => addNode(doc, n);
    switch (kind) {
      case "paragraph": case "h2": case "h3": case "h4": case "quote": case "large-paragraph": return N(textNode(kind, given.text || ""));
      case "bullet-list": case "numbered-list": return N(textNode(kind, given.text || "<li></li>"));
      case "button": return N({ type: "button", data: { text: given.text || "", link: "" } });
      case "separator": return N({ type: "separator" });
      case "code": return N({ type: "code", data: { content: "", lang: "txt", lineNumbers: false } });
      case "table": return N({ type: "table", data: { numRows: 3, numColumns: 3, shouldShowHeaderRow: true, cells: Object.fromEntries([0, 1, 2].map(r => [r, Object.fromEntries([0, 1, 2].map(c => [c, { value: "" }]))])) } });
      case "image": return N({ type: "image", data: { image: given.resource || "", caption: "", alt: "", isExpandable: true }, config: { size: "wide" } });
      case "video": return N({ type: "video", data: { video: given.resource || "", caption: "", alt: "", hasControls: true, autoplay: false, loop: false }, config: { size: "wide" } });
      case "audio": return N({ type: "audio", data: { audio: given.resource || "", caption: "" }, config: { size: "wide" } });
      case "gallery": return N({ type: "gallery", data: { galleryLayout: "square-dynamic", caption: "" }, children: list(given.images).map(r => N({ type: "image", data: { image: r, caption: "", alt: "", isExpandable: true } })) });
      case "embed": return N({ type: "embed", data: { url: given.url || "", embedType: framedUrl(given.url) !== text(given.url) && framedUrl(given.url) ? "video" : "link", title: given.title || "", description: given.description || "", providerUrl: given.providerUrl || "", caption: "", alt: "", display: given.display || "card", isEmbedSupported: true } });
      case "app": {
        const r = addResource(doc, { type: "portal-item", data: { itemId: given.itemId, itemType: given.itemType } });
        return N({ type: "embed", data: { url: r, embedType: "link", title: given.title || "", description: "", providerUrl: "", caption: "", alt: "", display: "inline", isEmbedSupported: true } });
      }
      case "webmap": {
        const r = addResource(doc, { type: "webmap", data: { itemId: given.itemId, itemType: given.scene ? "Web Scene" : "Web Map", type: "default", ...(given.layers ? { mapLayers: given.layers } : {}) } });
        return N({ type: "webmap", data: { map: r, caption: "", alt: "", timeSlider: false, search: false }, config: { size: "wide" } });
      }
      case "expressmap": {
        const r = addResource(doc, { type: "expressmap", data: { itemId: given.resource || "" } });
        return N({ type: "expressmap", data: { map: r, caption: "", alt: "", basemap: "primary" }, config: { size: "wide" } });
      }
      case "swipe": return N({ type: "swipe", data: { contents: { 0: given.a || null, 1: given.b || null }, caption: "", viewPlacement: "extent" }, config: { size: "wide" } });
      case "sidecar": case "slideshow": {
        const id = N({ type: "immersive", data: { type: "sidecar", subtype: kind === "slideshow" ? "slideshow" : given.subtype || "docked-panel", narrativePanelPosition: "start", narrativePanelSize: "small" }, children: [] });
        addSidecarSlide(doc, id);
        return id;
      }
      case "timeline": return N({ type: "timeline", data: { type: "waterfall" }, children: [1, 2].map(() => N({ type: "timeline-event", children: [N(textNode("h3")), N(textNode("paragraph"))] })) });
      case "tour": {
        const map = N({ type: "tour-map", data: { geometries: {}, mode: "2d", basemap: { type: "name", value: "community" }, alt: "" } });
        const id = N({ type: "tour", data: { type: given.explorer ? "explorer" : "guided-tour", subtype: given.explorer ? "grid" : "map-focused", narrativePanelPosition: "start", narrativePanelSize: "small", accentColor: "accentColor1", places: [], map } });
        addPlace(doc, id);
        return id;
      }
      case "large-number": return N({ type: "large-number", data: { title: "", description: "", alignment: "center", descriptionPosition: "bottom" } });
      case "chart": { const r = addResource(doc, { type: "json", data: { resourceId: given.resource || "", provider: "item-resource" } }); return N({ type: "chart", data: { chart: r, caption: "", alt: "" }, config: { size: "wide" } }); }
      case "grid": {
        const kids = [0, 1].map(() => N(textNode("paragraph")));
        return N({ type: "grid", data: { cols: 2, rows: 1, items: [0, 1].map(i => ({ colStart: i, colEnd: i + 1, rowStart: 0, rowEnd: 1 })) }, config: { size: "wide" }, children: kids });
      }
      case "quiz": {
        const options = [0, 1].map(() => N({ type: "quiz-question-option", data: { text: "" } }));
        const q = N({ type: "quiz-question", data: { type: "single-select", correctOptions: [options[0]] }, children: [N({ type: "quiz-question-prompt", data: { text: "" } }), N({ type: "quiz-question-options", children: options })] });
        return N({ type: "quiz", children: [q] });
      }
      default: throw new Error(`No block is called ${kind}.`);
    }
  }

  function addSidecarSlide(doc, immersive, at = null) {
    const n = doc.nodes[immersive];
    const panel = addNode(doc, { type: "immersive-narrative-panel", data: { panelStyle: "themed", position: "start", size: "small" }, children: [addNode(doc, textNode("paragraph"))] });
    const id = addNode(doc, { type: "immersive-slide", data: { transition: "fade" }, children: [panel] });
    n.children.splice(at === null ? n.children.length : at, 0, id);
    return id;
  }

  function addPlace(doc, tour, at = null, point = null) {
    const n = doc.nodes[tour], place = addNode(doc, { type: "carousel", children: [] });
    const feature = point ? uuid() : "";
    if (point) setPoint(doc, tour, feature, point);
    const p = { id: newId("n", doc.nodes), featureId: feature, contents: [addNode(doc, textNode("paragraph"))], media: place, title: addNode(doc, textNode("h3")) };
    n.data.places.splice(at === null ? n.data.places.length : at, 0, p);
    return p;
  }

  function setPoint(doc, tour, feature, [long, lat], scale = null) {
    const m = doc.nodes[doc.nodes[tour].data.map];
    if (!isObject(m.data.geometries)) m.data.geometries = {};
    m.data.geometries[feature] = { id: feature, type: "POINT_NUMBERED_TOUR", nodes: [{ long, lat }], ...(scale ? { scale } : {}) };
  }

  const SLIDES = ["single", "double", "full", "section-single", "section-double", "titleless-single", "titleless-double", "flexible"];
  /** A new slide after a place, or last. */
  function addSlide(doc, layout, at = null) {
    const ui = childrenOf(doc, doc.root).find(k => nodeOf(doc, k).type === "briefing-ui");
    const n = { type: "briefing-slide", data: { layout }, config: { isHidden: false } };
    setLayout(doc, n, layout);
    const id = addNode(doc, n);
    doc.nodes[ui].children.splice(at === null ? doc.nodes[ui].children.length : at, 0, id);
    return id;
  }

  /** A slide's layout changed, with the areas it had kept in order and what no area holds put into the last one. */
  function setLayout(doc, n, layout, sub = null) {
    const d = n.data, had = Object.keys(isObject(d.contents) ? d.contents : {}).sort((a, b) => a - b).map(k => (Array.isArray(d.contents[k]) ? d.contents[k] : [d.contents[k]]).filter(Boolean));
    d.layout = layout;
    const titled = !/^titleless-|^full$/.test(layout);
    if (titled && !d.title) d.title = addNode(doc, textNode("h2"));
    if (/^section-/.test(layout) && !d.subtitle) d.subtitle = addNode(doc, textNode("paragraph"));
    const want = layout === "section-single" ? 0 : layout === "double" || layout === "titleless-double" ? 2 : layout === "flexible" ? 3 : 1;
    const next = [];
    for (let i = 0; i < want; i++) next.push(had[i] || []);
    if (had.length > want && want) next[want - 1] = [...next[want - 1], ...had.slice(want).flat()];
    if (want) d.contents = Object.fromEntries(next.map((v, i) => [i, v.length === 1 && isMedia(nodeOf(doc, v[0])) ? v[0] : v])); else if (!had.flat().length) delete d.contents;
    if (/double$/.test(layout)) { if (sub) d.sublayout = sub; else if (typeof d.sublayout !== "string") delete d.sublayout; }
    else if (layout === "flexible") d.sublayout = { cols: 2, rows: 2, items: [{ colStart: 0, colEnd: 1, rowStart: 0, rowEnd: 2 }, { colStart: 1, colEnd: 2, rowStart: 0, rowEnd: 1 }, { colStart: 1, colEnd: 2, rowStart: 1, rowEnd: 2 }] };
    else delete d.sublayout;
  }
  const MEDIA = new Set(["image", "video", "webmap", "expressmap", "embed", "swipe", "image360", "chart", "gallery"]);
  const isMedia = n => !!n && MEDIA.has(n.type);

  /** Puts a block into a list, after a place; a briefing's area takes one block bare, as StoryMaps writes media. */
  function insert(doc, owner, id, at = null, key = null) {
    const n = doc.nodes[owner];
    if (key !== null) {
      if (!isObject(n.data.contents)) n.data.contents = {};
      const v = n.data.contents[key], had = (Array.isArray(v) ? v : [v]).filter(Boolean);
      had.splice(at === null ? had.length : at, 0, id);
      n.data.contents[key] = had.length === 1 && isMedia(nodeOf(doc, had[0])) ? had[0] : had;
      return;
    }
    if (!Array.isArray(n.children)) n.children = [];
    let to = at === null ? n.children.length : at;
    // The credits end a story, and nothing goes before its cover.
    if (owner === doc.root) {
      const end = n.children.findIndex(c => nodeOf(doc, c)?.type === "credits");
      if (end >= 0) to = Math.min(to, end);
      while (to < n.children.length && ["storycover", "navigation"].includes(nodeOf(doc, n.children[to])?.type)) to++;
    }
    n.children.splice(to, 0, id);
  }

  /** Takes a block out of its list and drops what nothing names any more. */
  function remove(doc, id) {
    const h = homeOf(doc, id);
    if (!h || h.fixed) return false;
    if (h.items) h.items.splice(h.at, 1); else delete doc.nodes[h.owner].data.contents[h.key];
    sweep(doc);
    return true;
  }

  /** A block one place up or down among its neighbours; false where it is at the end already. */
  function move(doc, id, by) {
    const h = homeOf(doc, id);
    if (!h || !h.items) return false;
    const to = h.at + by, other = nodeOf(doc, h.items[to]);
    if (!other || (h.owner === doc.root && ["storycover", "navigation", "credits"].includes(other.type))) return false;
    h.items.splice(h.at, 1);
    h.items.splice(to, 0, id);
    return true;
  }

  /** A copy of a block after it, with copies of everything under it; its media are the same files. */
  function duplicate(doc, id) {
    const h = homeOf(doc, id);
    if (!h || !h.items) return null;
    const ids = new Map([...reach(doc, id)].map(old => [old, null]));
    for (const old of ids.keys()) ids.set(old, addNode(doc, {}));
    const swap = v => (typeof v === "string" ? (ids.get(v) || v) : Array.isArray(v) ? v.map(swap) : isObject(v) ? Object.fromEntries(Object.entries(v).map(([k, x]) => [k, swap(x)])) : v);
    for (const [old, now] of ids) doc.nodes[now] = swap(copy(doc.nodes[old]));
    h.items.splice(h.at + 1, 0, ids.get(id));
    return ids.get(id);
  }

  /**
   * Drops the nodes and resources nothing reaches from the root, and the actions and links that name them. Answers the
   * files of the item that no resource names any more, for the builder to delete from it.
   */
  function sweep(doc) {
    const kept = reach(doc, doc.root);
    for (const a of list(doc.actions)) if (isObject(a) && kept.has(a.origin)) for (const k of ["attachment", "media"]) if (isObject(a.data) && nodeOf(doc, a.data[k])) reach(doc, a.data[k], kept);
    for (const id of Object.keys(doc.nodes)) if (!kept.has(id)) delete doc.nodes[id];
    if (Array.isArray(doc.actions)) doc.actions = doc.actions.filter(a => !isObject(a) || !a.origin || doc.nodes[a.origin]);
    for (const n of Object.values(doc.nodes)) if (n.type === "navigation" && Array.isArray(dataOf(n).links)) n.data.links = n.data.links.filter(l => !isObject(l) || !l.nodeId || doc.nodes[l.nodeId]);
    const used = new Set(Object.values(doc.nodes).flatMap(n => named(n, doc.resources || {})));
    const gone = [];
    for (const [id, r] of Object.entries(doc.resources || {})) {
      if (used.has(id)) continue;
      if (isObject(r.data) && r.data.provider === "item-resource") gone.push(r.data.resourceId || r.data.itemId);
      delete doc.resources[id];
    }
    const still = new Set(Object.values(doc.resources || {}).map(r => isObject(r.data) ? r.data.resourceId || r.data.itemId : ""));
    return gone.filter(f => f && !still.has(f));
  }

  function setTheme(doc, change) {
    const n = doc.nodes[doc.root];
    if (!isObject(n.data)) n.data = {};
    let r = resourceOf(doc, n.data.storyTheme);
    if (!r) { n.data.storyTheme = addResource(doc, { type: "story-theme", data: { themeId: "summit", themeBaseVariableOverrides: {} } }); r = doc.resources[n.data.storyTheme]; }
    if (change.themeId) { r.data.themeId = change.themeId; delete r.data.themeItemId; }
    const o = isObject(r.data.themeBaseVariableOverrides) ? r.data.themeBaseVariableOverrides : (r.data.themeBaseVariableOverrides = {});
    for (const k of ["titleFontId", "bodyFontId", "accentColor1"]) if (k in change) { if (change[k]) o[k] = change[k]; else delete o[k]; }
  }

  // --------------------------------------------------------------------------------------------------- the item's words

  /** The item's keywords with a draft saved, or a publication, written as StoryMaps writes them; every other is kept. */
  function keywords(had, { kind, draft, published = null, at }) {
    const ours = /^(smstatus|smdraftresourceid|smpublisheddate|smeditorapp|smpublisherapp|arcgis-storymaps$|StoryMap$|Web Application$|storymapbriefing$|alphabriefing$|storymapcollection$)/i;
    const was = list(had), old = was.find(k => /^smpublisheddate:/i.test(k));
    const out = [...was.filter(k => !ours.test(k)), "arcgis-storymaps", "StoryMap", "Web Application",
      ...(kind === "briefing" ? ["alphabriefing", "storymapbriefing"] : kind === "collection" ? ["storymapcollection"] : []),
      `smdraftresourceid:${draft}`, "smeditorapp:graticula"];
    if (published) out.push("smstatuspublished", "smpublisherapp:graticula", `smpublisheddate:${at}`);
    else if (old) out.push("smstatusunpublishedchanges", old);
    else out.push("smstatusdraft");
    return [...new Set(out)];
  }

  /** Which kind of document an item's keywords say it is, for one that has none yet. */
  const variantOf = had => (list(had).some(k => /^(storymapbriefing|alphabriefing)$/i.test(k)) ? "briefing" : list(had).some(k => /^storymapcollection$/i.test(k)) ? "collection" : "story");

  /** The draft a story's keywords name, or the newest among its resources. */
  function draftOf(keywordsHad, resources = []) {
    const named = list(keywordsHad).map(k => /^smdraftresourceid:(.+)$/i.exec(k)).find(Boolean);
    const all = list(resources).filter(r => /^draft_\d{13}\.json$|^draft\.json$/.test(r)).sort((a, b) => (Number(/\d+/.exec(b)) || 0) - (Number(/\d+/.exec(a)) || 0));
    return named && (!all.length || all.includes(named[1])) ? named[1] : all[0] || (named ? named[1] : null);
  }

  /** Whether a block has nothing in it for a reader: a gallery without pictures, a slide with neither words nor a map … */
  function bare(doc, id) {
    const n = nodeOf(doc, id);
    if (!n) return true;
    const d = dataOf(n), none = v => !plain(v), all = ids => ids.every(k => bare(doc, k));
    switch (n.type) {
      case "text": return none(d.text);
      case "image": return !d.image && !d.expressImage;
      case "video": case "audio": case "image360": return !d[n.type];
      case "gallery": case "carousel": case "grid": case "timeline": case "timeline-event": case "immersive": case "immersive-slide": case "immersive-narrative-panel": case "quiz":
        return all(childrenOf(doc, id));
      case "quiz-question": return !questionOf(doc, id).whole;
      case "table": return none(d.caption) && Object.values(isObject(d.cells) ? d.cells : {}).every(r => Object.values(isObject(r) ? r : {}).every(c => none(c && c.value)));
      case "tour": { const t = tourOf(doc, id); return !t.driven && t.places.every(p => barePlace(doc, p)); }
      case "webmap": { const m = mapOf(doc, id); return !m || !m.itemId; }
      case "swipe": return !(isObject(d.contents) && [0, 1].every(k => nodeOf(doc, d.contents[k]) && !bare(doc, d.contents[k])));
      case "embed": return !d.url;
      case "button": return !safeHref(d.link);
      case "code": return !text(d.content).trim();
      case "large-number": return none(d.title) && none(d.description);
      case "pictograph": return !(Number(d.numActiveIcons) > 0) && !(Number(d.numInactiveIcons) > 0);
      default: return false;
    }
  }
  /** A tour's place with neither a point, a name, a picture nor words. */
  const barePlace = (doc, p) => !p.at && (!p.title || bare(doc, p.title)) && (!p.media || bare(doc, p.media)) && p.contents.every(c => bare(doc, c));
  /** A question as a reader meets it: its words, the answers that have words, and whether it can be asked at all. */
  function questionOf(doc, id) {
    const kids = childrenOf(doc, id), of = t => kids.find(k => nodeOf(doc, k).type === t) || null;
    const prompt = of("quiz-question-prompt"), options = childrenOf(doc, of("quiz-question-options"));
    const said = options.filter(o => plain(dataOf(nodeOf(doc, o)).text)), right = list(dataOf(nodeOf(doc, id)).correctOptions);
    const asks = !!prompt && (!!plain(dataOf(nodeOf(doc, prompt)).text) || childrenOf(doc, prompt).some(k => isMedia(nodeOf(doc, k)) && !bare(doc, k)));
    return { prompt, options, said, asks, answered: said.some(o => right.includes(o)), whole: asks && said.length > 1 && said.some(o => right.includes(o)) };
  }

  /** What a reader would miss and an author can mend, each `{ id, what }`: a picture without words for it, an empty map … */
  function checks(doc) {
    const out = [], within = new Set();
    for (const id of reach(doc, doc.root)) {
      if (within.has(id)) continue;
      const n = nodeOf(doc, id), d = dataOf(n);
      const say = what => { if (!out.some(o => o.id === id && o.what === what)) out.push({ id, what }); };
      // A block with nothing in it is said once, and not again for each empty part of it.
      const hollow = () => { say("no-content"); for (const k of reach(doc, id)) within.add(k); };
      if (/^(gallery|carousel|table|timeline|timeline-event|immersive|immersive-slide|webmap|image360|code|large-number|pictograph)$/.test(n.type) && bare(doc, id)) { hollow(); continue; }
      if (n.type === "text" && /^h[234]$/.test(d.type || "") && !plain(d.text)) say("no-words");
      if (n.type === "immersive-slide" && childrenOf(doc, id).filter(k => nodeOf(doc, k).type !== "immersive-narrative-panel").every(k => bare(doc, k))) say("no-media");
      if (n.type === "briefing-slide") {
        const s = readSlides(doc).find(x => x.id === id);
        if (s && !s.cover && (s.bare || !s.title || bare(doc, s.title)) && (!s.subtitle || bare(doc, s.subtitle)) && s.areas.every(a => a.ids.every(k => bare(doc, k)))) { hollow(); continue; }
      }
      if (n.type === "tour") {
        const t = tourOf(doc, id);
        if (!t.driven && !t.places.length) { hollow(); continue; }
        if (!t.driven && t.places.some(p => !p.title || bare(doc, p.title))) say("no-place");
        if (!t.driven && t.places.some(p => !p.at)) say("no-point");
      }
      if (n.type === "quiz") for (const q of childrenOf(doc, id)) {
        const x = questionOf(doc, q);
        if (!x.asks) say("no-question");
        if (x.said.length < x.options.length || x.said.length < 2) say("no-answer");
        else if (!x.answered) say("no-right");
      }
      if (n.type === "image") { if (!mediaOf(doc, d.image)) say("no-file"); else if (!plain(d.alt)) say("no-alt"); }
      if (n.type === "video" && !mediaOf(doc, d.video)) say("no-file");
      if (n.type === "audio" && !mediaOf(doc, d.audio)) say("no-file");
      if (n.type === "webmap" && !plain(d.alt)) say("no-alt");
      if (n.type === "button" && !safeHref(d.link)) say("no-link");
      if (n.type === "embed" && !d.url) say("no-link");
      if (n.type === "swipe" && !(isObject(d.contents) && nodeOf(doc, d.contents[0]) && nodeOf(doc, d.contents[1]))) say("no-two");
      if (/cover$/.test(n.type) && !plain(d.title)) say("no-title");
    }
    return out;
  }

  const API = { KINDS, bare, barePlace, questionOf, THEMES, FONTS, SLIDES, plain, words, unwords, customColours, safeHref, esc, hex6, contrast, readable, colourOf, themeOf, kindOf, nodeOf, resourceOf, dataOf, configOf, childrenOf, firstOf, reach,
    readStory, readSlides, readCollection, headingsOf, slideGrid, mediaOf, mapOf, drawingsOf, groundOf, chartOf, actionsOf, tourOf, framedUrl, embedOf, blank, make, homeOf, insert, remove, move, duplicate, sweep, addSlide, setLayout, addSidecarSlide,
    addPlace, setPoint, setTheme, addNode, addResource, textNode, isMedia, keywords, variantOf, draftOf, checks, uuid, copy, seeded(n) { seed = n; } };
  if (typeof module === "object" && module.exports) module.exports = API;
  else root.GraticulaStory = API;
})(typeof window === "undefined" ? globalThis : window);
