/*
  A site's and a page's document, read and changed — ADR-386. No page state and no fetch, so tests/studio-js runs it
  headless; site.js draws what this reads and site-builder.js changes it through this file.

  The document is ArcGIS Hub's and ArcGIS Enterprise Sites' own: `values.layout` holds a header, a footer and sections;
  a section holds rows, a row holds cards of 1 to 12 twelfths, and a card is `{ component: { name, settings }, width }`.
  Shapes are those of public items (docs/research/site-format.md). A card this file does not know is kept as it came.
*/
(function (root) {
  "use strict";

  const S = root.GraticulaStory || (typeof require === "function" ? require("./story-core.js") : null);
  const D = root.GraticulaDashboard || (typeof require === "function" ? require("./dashboard-core.js") : null);

  const isObject = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);
  const text = v => (typeof v === "string" ? v : v === null || v === undefined ? "" : String(v));
  const obj = v => (isObject(v) ? v : {});
  const copy = v => (v === undefined ? undefined : JSON.parse(JSON.stringify(v)));
  const number = (v, least, most, or) => { const n = Number.parseFloat(v); return Number.isFinite(n) ? Math.max(least, Math.min(most, n)) : or; };
  const isId = v => /^[A-Za-z0-9_-]{1,64}$/.test(text(v));

  // ------------------------------------------------------------------------------------------------------- items

  const SITE_TYPES = ["Site Application", "Hub Site Application"], PAGE_TYPES = ["Site Page", "Hub Page"];
  const isSite = type => SITE_TYPES.includes(type);
  const isPage = type => PAGE_TYPES.includes(type);

  /** What an item is on a site: data, a document, an app or a map, or another site. */
  const FAMILIES = {
    dataset: ["Feature Service", "Map Service", "Image Service", "Vector Tile Service", "Scene Service", "WFS", "WMS", "WMTS", "OGCFeatureServer", "Feature Collection", "Feature Layer", "CSV", "CSV Collection", "Shapefile", "GeoJson", "GeoPackage",
      "File Geodatabase", "Microsoft Excel", "KML", "KML Collection", "Raster Layer", "Table", "Tile Package", "Vector Tile Package", "Scene Package", "Scene Layer Package", "Mobile Geodatabase", "Stream Service", "SQLite Geodatabase"],
    document: ["PDF", "Microsoft Word", "Microsoft Powerpoint", "Document Link", "Image", "Report Template", "iWork Keynote", "iWork Pages", "iWork Numbers", "Visio Document", "Code Attachment"],
    appAndMap: ["Web Map", "Web Scene", "Dashboard", "Web Experience", "StoryMap", "Form", "Web Mapping Application", "Application", "Mobile Application", "Notebook", "Insights Workbook", "Insights Page", "Web AppBuilder Widget", "Map Area", "Workforce Project"],
    site: [...SITE_TYPES, ...PAGE_TYPES],
  };
  const familyOf = type => Object.keys(FAMILIES).find(k => FAMILIES[k].includes(type)) || "other";
  /** A family as Hub names one in a query (`$dataset`), or a type as itself. */
  const typesOf = names => list(names).flatMap(n => {
    const k = /^\$(\w+)$/.exec(text(n));
    if (!k) return [text(n)];
    return { dataset: FAMILIES.dataset, document: FAMILIES.document, site: FAMILIES.site, app: FAMILIES.appAndMap.filter(t => !/^Web (Map|Scene)$/.test(t)), application: FAMILIES.appAndMap.filter(t => !/^Web (Map|Scene)$/.test(t)), map: ["Web Map", "Web Scene"], storymap: ["StoryMap"],
      dashboard: ["Dashboard"], form: ["Form"], experience: ["Web Experience"], template: [], solution: ["Solution"], notebook: ["Notebook"] }[k[1].toLowerCase()] || (k[1] === "appAndMap" ? FAMILIES.appAndMap : []);
  });

  // ------------------------------------------------------------------------------------------------------- reading

  /** The document as this file reads it: a layout with sections, whatever the item held. */
  const valuesOf = data => obj(obj(data).values);
  const layoutOf = data => obj(valuesOf(data).layout);
  const readable = data => Array.isArray(layoutOf(data).sections);

  /** What a card is, whichever of its names and versions it was written by. */
  const CARDS = {
    "markdown-card": "text", "image-card": "image", "spacer-card": "space", "umbrella-hub/vertical-spacer": "space", "category-card": "category", "items/gallery-card": "gallery", "hub-gallery-card": "gallery", "arcgis-hub-gallery-card": "gallery",
    "hub-item-gallery-card": "gallery", "search-card": "search", "summary-statistic-card": "stat", "arcgis-stat-card": "stat", "iframe-card": "frame", "embed-card": "embed", "app-card": "app", "jumbotron-card": "banner", "social-media-card": "social",
    "webmap-card": "map", "survey-card": "survey", "contact-card": "contact", "chart-card": "chart", "featured-dataset-card": "featured", "sign-up-card": "signin", "umbrella-hub/sign-in": "signin", "follow-initiative-card": "follow", "event-list-card": "events",
  };
  const kindOf = card => { const n = text(obj(obj(card).component).name), s = settingsOf(card); return CARDS[n] === "gallery" && (s.targetEntity === "event" || obj(s.query).targetEntity === "event") ? "events" : CARDS[n] || "unknown"; };
  const settingsOf = card => obj(obj(obj(card).component).settings);

  /** The sections, each `{ at, contained, style, only, rows: [{ at, cards: [{ at, kind, width, set, card }] }] }`. */
  function sectionsOf(data) {
    return list(layoutOf(data).sections).map((s, i) => ({
      at: i, contained: obj(s).containment !== "fluid", footer: obj(s).isFooter === true, style: styleOf(s), only: onlyOf(s), section: s,
      rows: list(obj(s).rows).map((r, j) => ({ at: j, cards: list(obj(r).cards).filter(isObject).map((c, k) => ({ at: [i, j, k], kind: kindOf(c), width: Math.round(number(c.width, 1, 12, 12)), set: settingsOf(c), card: c })) })),
    }));
  }

  /** Who a section is drawn for: everybody (null), or the members of some groups. It hides, it does not protect. */
  function onlyOf(section) {
    const v = obj(obj(section).visibility);
    if (v.access !== "group" && v.access !== "groups") return null;
    return list(v.groups).map(g => text(isObject(g) ? g.id : g)).filter(isId);
  }

  const COLOUR = /^(#[0-9a-f]{3,8}|rgba?\([\d.,%\s/]+\)|transparent|[a-z]{3,20})$/i;
  const colour = v => (COLOUR.test(text(v).trim()) && !/^(inherit|initial|unset|auto|none)$/i.test(text(v).trim()) ? text(v).trim() : "");

  /** A section's ground: its colour, its picture and how much of the picture is seen, and the colour of its words. */
  function styleOf(section) {
    const s = obj(obj(section).style), b = obj(s.background), at = obj(b.position);
    const has = b.isFile === true ? text(b.cropSrc) || text(b.fileSrc) : "", address = text(b.image);
    return {
      ink: colour(s.color), ground: colour(b.color), wide: s.rowLayout === "wide",
      file: has && !/^(https?:)?\/\//i.test(has) ? has : "", image: has && /^https?:/i.test(has) ? has : address, seen: 1 - number(b.transparency, 0, 100, 0) / 100,
      place: `${/^(left|center|right)$/.test(at.x) ? at.x : "center"} ${/^(top|center|bottom)$/.test(at.y) ? at.y : "center"}`,
    };
  }

  const THEME = {
    header: { background: "#ffffff", text: "#1f2933" }, body: { background: "#ffffff", text: "#1f2933", link: "#0b63b4" }, button: { background: "#0b63b4", text: "#ffffff" },
    globalNav: { background: "#1f2933", text: "#ffffff" }, footer: { background: "#1f2933", text: "#ffffff" },
  };
  /** The site's colours and typefaces, with what is missing or cannot be read filled in. */
  function themeOf(data) {
    const t = obj(valuesOf(data).theme), out = {};
    for (const [part, own] of Object.entries(THEME)) {
      out[part] = {};
      for (const [k, v] of Object.entries(own)) out[part][k] = S.hex6(text(obj(t[part])[k])) || (part === "footer" ? S.hex6(text(obj(t.globalNav)[k])) : "") || v;
    }
    // Words that cannot be read on their ground are moved until they can.
    for (const p of Object.values(out)) p.text = S.readable(p.text, p.background);
    out.body.link = S.readable(out.body.link, out.body.background);
    const f = obj(t.fonts);
    out.fonts = { base: fontOf(obj(f.base).family), heading: fontOf(obj(f.heading).family || obj(f.base).family) };
    return out;
  }
  const SERIF = /georgia|serif(?!-)|merriweather|playfair|lora|garamond|times|noto serif|slab|baskerville|crimson/i;
  /** A typeface of another site is not fetched: a serif is read in Studio's serif, the rest in its sans. */
  const fontOf = family => (/sans/i.test(text(family)) ? "sans" : SERIF.test(text(family)) ? "serif" : "sans");

  const SOCIAL = { facebook: "Facebook", twitter: "X", instagram: "Instagram", youtube: "YouTube", linkedin: "LinkedIn" };

  /** The header: its kind, its words, its picture and its links. */
  function headerOf(data) {
    const s = obj(obj(obj(layoutOf(data).header).component).settings), logo = obj(s.logo);
    const kind = ["default", "prominent", "custom", "none"].includes(s.headerType) ? s.headerType : text(s.iframeUrl) && !text(s.markdown) ? "default" : text(s.markdown).trim() ? "custom" : "default";
    const file = logo.isFile === true ? text(logo.cropSrc) || text(logo.fileSrc) : "";
    return {
      kind, wide: s.fullWidth === true, title: text(s.title), short: text(s.shortTitle), showTitle: s.showTitle !== false, showLogo: s.showLogo !== false,
      logoFile: file && !/^https?:/i.test(file) ? file : "", logo: file && /^https?:/i.test(file) ? file : text(logo.isUrl === true ? logo.fileSrc || s.logoUrl : s.logoUrl || logo.url), alt: text(logo.alt || s.alt), html: text(s.markdown),
      links: list(s.menuLinks).filter(isObject).map((l, i) => ({ at: i, name: text(l.name).trim(), url: text(l.url).trim(), out: l.newTab === true })).filter(l => l.name && l.url),
      social: Object.keys(SOCIAL).map(k => ({ key: k, name: SOCIAL[k], ...obj(obj(s.socialLinks)[k]) })).filter(l => l.visible === true && /^https?:\/\//i.test(text(l.url))).map(l => ({ key: l.key, name: l.name, url: text(l.url) })),
    };
  }
  function footerOf(data) {
    const s = obj(obj(obj(layoutOf(data).footer).component).settings), html = text(s.markdown);
    return { kind: s.footerType === "none" ? "none" : s.footerType === "custom" || (!s.footerType && html.trim()) ? "custom" : "none", html };
  }

  /** The site's pages as its document lists them. */
  const pagesOf = data => list(valuesOf(data).pages).filter(p => isObject(p) && isId(p.id)).map(p => ({ id: text(p.id), title: text(p.title), slug: text(p.slug) || slug(p.title) || text(p.id) }));
  const nameOf = data => text(valuesOf(data).subdomain).trim();

  // ------------------------------------------------------------------------------------------------------- the catalog

  const anyOf = v => (isObject(v) ? [...list(v.any), ...list(v.all)] : Array.isArray(v) ? v : v === undefined || v === null || v === "" ? [] : [v]).map(text);

  /** The groups whose items are the site's: of its newer catalog, else of its older one. */
  function groupsOf(data) {
    const out = [];
    for (const f of list(obj(obj(obj(obj(data).catalogV2).scopes).item).filters)) for (const p of list(obj(f).predicates)) out.push(...anyOf(obj(p).group));
    if (!out.length) out.push(...list(obj(obj(data).catalog).groups).map(g => text(isObject(g) ? g.id : g)));
    return [...new Set(out.filter(isId))];
  }
  function setGroups(data, groups) {
    const ids = [...new Set(groups.filter(isId))];
    data.catalog = { ...obj(data.catalog), groups: ids };
    data.catalogV2 = { ...catalogBlank(data), ...obj(data.catalogV2) };
    data.catalogV2.scopes = { ...obj(data.catalogV2.scopes), item: { targetEntity: "item", filters: [{ predicates: [{ group: { any: ids } }] }] } };
  }

  const COLLECTIONS = [["dataset", "Data", "$dataset"], ["document", "Documents", "$document"], ["appAndMap", "Apps and maps", "$appAndMap"]];
  const catalogBlank = data => ({ schemaVersion: 1, title: "Default Site Catalog", scopes: { item: { targetEntity: "item", filters: [{ predicates: [{ group: { any: list(obj(obj(data).catalog).groups) } }] }] } },
    collections: COLLECTIONS.map(([key, label, family]) => ({ key, label, targetEntity: "item", include: [], scope: { targetEntity: "item", filters: [{ predicates: [{ type: { any: [family] } }] }] }, displayConfig: { hidden: false } })) });

  /** The tabs of the site's search: its catalog's collections, or the three every site has. */
  function collectionsOf(data) {
    const own = list(obj(obj(data).catalogV2).collections).filter(c => isObject(c) && c.targetEntity !== "event" && obj(c.displayConfig).hidden !== true && c.key);
    const read = own.map(c => {
      const ask = askOf({ query: c.scope });
      // Hub writes "$application" and "$appAndMap" for one tab; what names no type at all is every type.
      return { key: text(c.key), label: text(c.label) || text(c.key), types: c.key === "appAndMap" ? FAMILIES.appAndMap : ask.types, groups: ask.groups, tags: ask.tags };
    });
    return read.length ? read : COLLECTIONS.map(([key, label, family]) => ({ key, label, types: typesOf([family]), groups: [], tags: [] }));
  }
  const inCollection = (item, c) => (!c.types.length || c.types.includes(item.type)) && (!c.tags.length || c.tags.some(t => list(item.tags).some(x => text(x).toLowerCase() === t.toLowerCase())));

  /** What a gallery shows: the items it names, or those of its groups of its types and tags, in its order. */
  function askOf(set) {
    const out = { ids: [], groups: [], types: [], tags: [], words: "" };
    let chosen = false;
    for (const f of list(obj(set.query).filters)) for (const p of list(obj(f).predicates)) {
      if (!isObject(p)) continue;
      if (p.id !== undefined) { chosen = true; out.ids.push(...anyOf(p.id).map(i => i.replace(/_\d+$/, "")).filter(isId)); }
      out.groups.push(...anyOf(p.group).filter(isId));
      out.types.push(...typesOf(anyOf(p.type)));
      out.tags.push(...anyOf(p.tags));
      if (typeof p.term === "string") out.words = p.term;
    }
    if (set.mode === "static" || (!chosen && list(set.entityIds).length)) { const own = list(set.entityIds).map(i => text(i).replace(/_\d+$/, "")).filter(isId); if (own.length) { chosen = true; out.ids = own; } }
    const sort = { manual: "manual", title: "title", modified: "modified", created: "created", numviews: "numViews", numViews: "numViews", relevance: "manual" }[text(set.sortField)] || (chosen ? "manual" : "modified");
    return { ...out, ids: [...new Set(out.ids)], types: [...new Set(out.types)], chosen, sort, down: set.sortOrder ? set.sortOrder === "desc" : sort !== "title", limit: set.shouldLimitResults === false ? 100 : Math.round(number(set.limit, 1, 100, 16)) };
  }
  /** A gallery's settings written back from what `askOf` reads. */
  function writeAsk(set, ask) {
    set.targetEntity = "item";
    set.query = { targetEntity: "item", filters: ask.chosen ? [{ predicates: [{ id: { any: ask.ids } }] }]
      : [...(ask.types.length ? [{ predicates: [{ type: { any: ask.types } }] }] : []), ...(ask.tags.length ? [{ predicates: [{ tags: { any: ask.tags } }] }] : []), ...(ask.groups.length ? [{ predicates: [{ group: { any: ask.groups } }] }] : [])] };
    set.entityIds = [];
    set.mode = "dynamic"; set.source = "all"; set.shouldLimitResults = true; set.limit = ask.limit;
    set.sortField = ask.sort === "numViews" ? "numviews" : ask.sort; set.sortOrder = ask.down ? "desc" : "asc";
  }

  /** A search's words and choices over the items already read: `{ q, collection, types, tags, sort }`. */
  function pick(items, want, collections) {
    const words = text(want.q).toLowerCase().split(/\s+/).filter(Boolean), c = collections.find(x => x.key === want.collection);
    const found = items.filter(i => (!c || inCollection(i, c)) && (!want.type || i.type === want.type) && (!want.tag || list(i.tags).includes(want.tag))
      && words.every(w => [i.title, i.snippet, i.owner, i.type, plain(i.description), ...list(i.tags)].some(v => text(v).toLowerCase().includes(w))));
    const by = { title: (a, b) => text(a.title).localeCompare(text(b.title)), modified: (a, b) => (b.modified || 0) - (a.modified || 0), created: (a, b) => (b.created || 0) - (a.created || 0), numViews: (a, b) => (b.numViews || 0) - (a.numViews || 0) };
    // By match: the words in the name first, then the newest.
    const near = i => words.filter(w => text(i.title).toLowerCase().includes(w)).length;
    return found.sort(by[want.sort] || ((a, b) => near(b) - near(a) || by.modified(a, b)));
  }
  /** What there is to narrow by, most first: `[[value, count]]`. */
  function counts(items, of, most = 12) {
    const n = new Map();
    for (const i of items) for (const v of new Set([].concat(of(i) ?? []))) if (v) n.set(v, (n.get(v) || 0) + 1);
    return [...n].sort((a, b) => b[1] - a[1] || String(a[0]).localeCompare(String(b[0]))).slice(0, most);
  }

  // ------------------------------------------------------------------------------------------------------- words

  const CLASSES = { btn: "hbBtn", "btn-primary": "hbStrong", "btn-lg": "hbBig", "btn-sm": "hbSmall", "btn-block": "hbBlock", "btn-group": "hbRow", "btn-group-justified": "hbEven", "text-center": "hbCentre", "center-block": "hbMiddle", "text-right": "hbEnd", "text-left": "hbStart",
    "text-muted": "hbSoft", lead: "hbLead", well: "hbWell", panel: "hbWell", card: "hbWell", "card-base": "hbWell", row: "hbRow", "pull-right": "hbFarEnd", "pull-left": "hbNear", "img-responsive": "hbFit", "img-circle": "hbRound", "list-inline": "hbInline", "list-unstyled": "hbBare",
    nav: "hbInline", "navbar-nav": "hbInline", "sr-only": "vh" };
  /** An author's Bootstrap classes, as the page's own; any other class is dropped. */
  function classes(value) {
    const names = text(value).split(/\s+/), out = new Set(names.map(n => CLASSES[n]).filter(Boolean));
    let col = 0, rank = -1;
    for (const n of names) { const m = /^col-(xs|sm|md|lg)-(\d{1,2})$/.exec(n), r = m ? ["xs", "sm", "lg", "md"].indexOf(m[1]) : -1; if (m && r > rank && Number(m[2]) >= 1 && Number(m[2]) <= 12) { rank = r; col = Number(m[2]); } }
    if (col) out.add(`hbCol${col}`);
    return [...out].join(" ");
  }

  const TAG = /<\/?(p|h[1-6]|div|ul|ol|li|table|a|span|img|center|br|hr|b|strong|em|i|u|section|nav|style|figure|blockquote|button|footer|header|iframe|script)\b[^>]*>/i;
  /** A text card's words: HTML, as nearly all are, or Markdown; kept to formatting either way. */
  function html(v) {
    let s = text(v);
    if (!TAG.test(s)) s = markdown(s);
    s = s.replace(/<center\b[^>]*>/gi, '<div style="text-align:center">').replace(/<\/center>/gi, "</div>").replace(/<(\/?)(section|nav|header|footer|article|main|aside)\b/gi, "<$1div").replace(/<button\b[^>]*>|<\/button>/gi, "");
    return D.sanitizeHtml(s, { classes });
  }
  const BACK = Object.entries(CLASSES).reduce((o, [theirs, ours]) => { if (!o[ours]) o[ours] = theirs; return o; }, { hbRow: "row" });
  /** Words edited on the page, as the document keeps them: the page's own classes go back to the author's. */
  const unhtml = v => D.sanitizeHtml(text(v), { classes: value => text(value).split(/\s+/).map(n => { const c = /^hbCol(\d{1,2})$/.exec(n); return c ? `col-md-${c[1]}` : BACK[n]; }).filter(Boolean).join(" ") });
  const esc = v => D.escapeHtml(text(v));
  const plain = v => D.stripTags(text(v));

  /** Markdown's everyday part: headings, lists, quotes, rules, bold, italic, code, links and pictures. */
  function markdown(v) {
    const inline = s => esc(s).replace(/`([^`]+)`/g, "<code>$1</code>")
      .replace(/!\[([^\]]*)\]\(([^)\s]+)\)/g, '<img src="$2" alt="$1">').replace(/\[([^\]]+)\]\(([^)\s]+)(?:\s+&quot;[^)]*&quot;)?\)/g, '<a href="$2">$1</a>')
      .replace(/(\*\*|__)(?=\S)(.+?)\1/g, "<strong>$2</strong>").replace(/(^|[\s(])([*_])(?=\S)(.+?)\2(?=$|[\s).,;:!?])/g, "$1<em>$3</em>");
    const out = [];
    let kind = null, held = [];
    const flush = () => {
      if (!held.length) return;
      out.push(kind === "ul" || kind === "ol" ? `<${kind}>${held.map(x => `<li>${inline(x)}</li>`).join("")}</${kind}>` : kind === "quote" ? `<blockquote><p>${inline(held.join(" "))}</p></blockquote>` : `<p>${held.map(inline).join("<br>")}</p>`);
      held = []; kind = null;
    };
    for (const line of text(v).replace(/\r/g, "").split("\n")) {
      const h = /^(#{1,6})\s+(.*?)\s*#*$/.exec(line), b = /^\s*[-*+]\s+(.*)$/.exec(line), n = /^\s*\d+[.)]\s+(.*)$/.exec(line), q = /^\s*>\s?(.*)$/.exec(line);
      if (!line.trim()) { flush(); continue; }
      if (h) { flush(); out.push(`<h${h[1].length}>${inline(h[2])}</h${h[1].length}>`); continue; }
      if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) { flush(); out.push("<hr>"); continue; }
      const now = b ? "ul" : n ? "ol" : q ? "quote" : "p";
      if (now !== kind) flush();
      kind = now;
      held.push(b ? b[1] : n ? n[1] : q ? q[1] : line.trim());
    }
    flush();
    return out.join("\n");
  }

  // ------------------------------------------------------------------------------------------------------- addresses

  const slug = v => text(v).normalize("NFKD").replace(/[\u0300-\u036f]/g, "").replace(/[ıİ]/g, "i").toLowerCase().replace(/[^\p{L}\p{N}]+/gu, "-").replace(/^-+|-+$/g, "").slice(0, 60);
  /** Why a site cannot have an address, or null. It is the last part of /sites/…, so it is letters, digits and dashes. */
  const nameWhy = v => (!text(v) ? "empty" : !/^[a-z0-9](?:[a-z0-9-]{0,58}[a-z0-9])?$/.test(text(v)) ? "letters" : null);

  /** The site's own hosts: a link to one of them is a link inside the site. */
  function hostsOf(data) {
    const v = valuesOf(data);
    return [v.defaultHostname, v.customHostname, v.internalUrl, v.externalUrl].map(x => text(x).replace(/^https?:\/\//i, "").replace(/\/.*$/, "").toLowerCase()).filter(Boolean);
  }
  /**
   * Where a link goes, as a place in the site (`{ page | search | item | home }`) or as an address (`{ href }`); null for one
   * that goes nowhere a reader may be sent.
   */
  function whereTo(url, data) {
    let u = text(url).trim().replace(/&amp;/g, "&");
    if (!u) return null;
    if (/^(mailto:|tel:)/i.test(u)) return { href: u };
    const m = /^(?:https?:)?\/\/([^/?#]+)(.*)$/i.exec(u);
    if (m && !hostsOf(data).includes(m[1].toLowerCase())) return { href: /^https?:/i.test(u) ? u : "https:" + u };
    if (/^[a-z][a-z0-9+.-]*:/i.test(u) && !m) return null;
    const rest = m ? m[2] || "/" : u;
    if (/^#[^/]/.test(rest)) return { anchor: rest.slice(1) };
    const p = rest.replace(/^#(?=\/)/, "").replace(/^\/?#?\/?/, "/"), [path, ask = ""] = p.split("#")[0].split("?"), q = new URLSearchParams(ask), parts = path.split("/").filter(Boolean);
    if (!parts.length) return { home: true };
    if (parts[0] === "pages" && parts[1]) return { page: decodeURIComponent(parts[1]) };
    if (parts[0] === "search") return { search: { q: q.get("q") || "", collection: { Dataset: "dataset", Document: "document", "App,Map": "appAndMap", "App, Map": "appAndMap" }[q.get("collection")] || q.get("collection") || "", tag: q.get("tags") || "" } };
    if (/^(datasets|documents|maps|apps|content|items)$/.test(parts[0]) && parts[1]) {
      const id = /([0-9a-f]{32})(?:_(\d+))?/i.exec(parts[1]) || (isId(parts[1]) ? [null, parts[1]] : null);
      if (id) return { item: id[1], layer: id[2] ? Number(id[2]) : null };
    }
    // An address of this server that is not a page of the site: another item's file, another app.
    return /^\//.test(rest) && !m ? { href: rest } : null;
  }
  /** A place in the site as the fragment of its page's address. */
  function fragment(to) {
    if (to.page) return `#/pages/${encodeURIComponent(to.page)}`;
    if (to.item) return `#/content/${encodeURIComponent(to.item)}${Number.isInteger(to.layer) ? `?layer=${to.layer}` : ""}`;
    if (to.search) { const q = new URLSearchParams(Object.entries(to.search).filter(([, v]) => v)); return `#/search${String(q) ? "?" + q : ""}`; }
    return "#/";
  }
  function placeOf(hash) {
    const [path, ask = ""] = text(hash).replace(/^#\/?/, "").split("?"), q = new URLSearchParams(ask), parts = path.split("/").filter(Boolean);
    let second = "";
    try { second = decodeURIComponent(parts[1] || ""); } catch { /* a broken address is the home page */ }
    if (parts[0] === "pages" && second) return { page: second };
    if (parts[0] === "content" && isId(second)) return { item: second, layer: /^\d+$/.test(q.get("layer") || "") ? Number(q.get("layer")) : null };
    if (parts[0] === "search") return { search: { q: q.get("q") || "", collection: q.get("collection") || "", type: q.get("type") || "", tag: q.get("tag") || "", group: isId(q.get("group") || "") ? q.get("group") : "", sort: q.get("sort") || "" } };
    return { home: true };
  }

  // ------------------------------------------------------------------------------------------------------- figures and charts

  const STATS = ["count", "sum", "avg", "min", "max", "stddev", "var"];
  /** A figure as either of its two cards writes it: typed, or one statistic of one field of a layer. */
  function statOf(set) {
    const m = obj(set.dynamicMetric), newer = set.dynamicMetric !== undefined || set.cardTitle !== undefined || set.type !== undefined;
    const layer = text(newer ? m.layerId : set.layerId);
    let url = text(newer ? m.serviceUrl : set.url).replace(/\/+$/, "");
    if (url && layer !== "" && !/\/\d+$/.test(url)) url += `/${layer}`;
    const stat = text(newer ? m.statistic : set.statType).toLowerCase();
    return {
      typed: newer && set.type === "static", value: text(set.value), title: text(newer ? set.cardTitle : set.title), before: text(set.leadingText || set.unitPosition === "before" ? set.leadingText || set.unit : ""),
      after: text(set.trailingText), unit: text(set.unit), url, field: text(newer ? m.field : set.statFieldName), stat: STATS.includes(stat) ? stat : stat === "average" ? "avg" : "count", where: text(newer ? m.where || obj(m.allowExpressionSet).where : set.where),
      decimals: number(set.decimalPlaces, 0, 10, 2), currency: set.showAsCurrency === true ? text(set.currencyCode) || "USD" : "", ink: colour(set.valueColor || set.statValueColor), at: /^(left|start)$/.test(set.textAlign || set.titleAlign) ? "start" : /^(right|end)$/.test(set.textAlign || set.titleAlign) ? "end" : "center",
    };
  }
  /** A chart card as columns, bars, lines or a pie over one layer. */
  function chartOf(set) {
    const d = obj(set.definition), type = text(set.chartType === "custom" || !set.chartType ? d.type : set.chartType).toLowerCase();
    let url = text(set.url).replace(/\/+$/, "");
    if (url && !/\/\d+$/.test(url) && set.layerId !== undefined) url += `/${set.layerId}`;
    return { kind: /pie|donut/.test(type) ? "pie" : /line|area/.test(type) ? "line" : /horizontal/.test(type) ? "bar" : "column", title: set.titleVisible === false ? "" : text(set.title), url, category: text(set.categoryField), values: list(set.valueFields).map(text).filter(Boolean),
      stat: STATS.includes(set.statType) ? set.statType : list(set.valueFields).length ? "sum" : "count", where: text(set.where), height: number(set.height, 160, 900, 360), label: text(set.categoryLabel || set.categoryField) };
  }

  // ------------------------------------------------------------------------------------------------------- making and changing

  let seed = 0;
  const cardId = () => "c" + (seed ? (seed++).toString(36) : Math.random().toString(36).slice(2, 10));
  const card = (name, settings, width = 12) => ({ component: { name, settings: { cardId: cardId(), schemaVersion: 2.1, ...settings } }, width, showEditor: false });
  /** The cards that can be made, each as ArcGIS Enterprise Sites writes it. */
  const MAKE = {
    text: g => card("markdown-card", { markdown: g.html || "" }),
    image: g => card("image-card", { src: g.src || "", fileSrc: g.file || "", cropSrc: "", isUrl: !g.file, isFile: !!g.file, alt: g.alt || "", caption: "", captionAlign: "center", hyperlink: "", hyperlinkTabOption: "new", state: "valid", display: { position: { x: "center", y: "center" }, reflow: false } }),
    space: () => card("spacer-card", { height: "50" }),
    banner: g => card("jumbotron-card", { header: g.title || "", subheader: "", minHeight: "250", showLocation: false, imageUrl: "", fileSrc: "", cropSrc: "", isUrl: true, isFile: false, position: { x: "center", y: "center" }, display: {}, showSearch: false, searchPlaceholder: "" }),
    search: () => card("search-card", { searchPlaceholder: "", showBrowseButton: false, browseButtonText: "", browseButtonStyle: "outline", size: "large", showLocation: false }),
    category: g => card("category-card", { category: g.title || "", type: "keyword", keyword: "", searchCategories: [], iconName: "data", iconType: "library", iconColor: g.colour || "#0b63b4", customUrl: "", customAltText: "", groupId: "" }, 3),
    gallery: () => { const c = card("arcgis-hub-gallery-card", { schemaVersion: 9, appearance: { cardTitleTag: "h3", corners: "round", imageType: "thumbnail", layout: "grid-filled", shadow: "low", showLinkButton: false, showThumbnail: "show" }, options: { openInNewTab: false } }); writeAsk(settingsOf(c), { chosen: false, ids: [], groups: [], types: [], tags: [], limit: 8, sort: "modified", down: true }); return c; },
    stat: () => card("arcgis-stat-card", { schemaVersion: 1, type: "static", value: "", cardTitle: "", subtitle: "", trailingText: "", textAlign: "center", layout: "simple", visualInterest: "none", allowLink: false, dynamicMetric: {} }, 4),
    chart: () => card("chart-card", { chartType: "bar", title: "", titleVisible: true, titleAlign: "left", height: "360", url: "", categoryField: "", valueFields: [], statType: "count", where: "" }, 6),
    map: g => card("webmap-card", { webmap: g.scene ? null : g.itemId || null, webscene: g.scene ? g.itemId || null : null, title: g.title || "", titleAlign: "left", height: 500, showTitle: false, enableMapLegend: false }),
    app: g => card("app-card", { itemId: g.itemId || "", itemUrl: "", itemTitle: g.title || "", title: g.title || "", height: "600", scrollable: true, shareable: false }),
    survey: g => card("survey-card", { surveyId: g.itemId || "", embed: true, options: { height: "600", sameTab: false, buttonText: "" } }),
    frame: g => card("iframe-card", { src: g.url || "", title: g.title || "", height: "500", scrollable: true, hideOnMobile: false }),
    embed: g => card("embed-card", { src: g.url || "", fullIframeSrc: "", iframeTitle: g.title || "" }),
    contact: () => card("contact-card", { email: "", subject: "" }),
    signin: () => card("sign-up-card", { appearance: { title: "", subtitle: "", includeSignUpBtn: false, includeSignInBtn: true, signInBtnText: "", signInBtnStyle: "solid", contentAlign: "center" } }),
  };
  const make = (kind, given = {}) => MAKE[kind](given);
  const sectionBlank = (cards = []) => ({ containment: "fixed", isFooter: false, style: { background: { color: "transparent", image: "", isUrl: true, isFile: false, position: { x: "center", y: "center" }, transparency: 0 }, color: null, rowLayout: "box" }, rows: cards.length ? [{ cards }] : [] });

  /** A new site or page. */
  function blank(kind, title, given = {}) {
    if (kind === "page") return { source: "site-page", folderId: null, values: { title, layout: { sections: [sectionBlank([MAKE.text({ html: `<h1>${esc(title)}</h1>` })])], header: { component: { name: "site-header", settings: {} } }, footer: { component: { name: "site-footer", settings: {} } } }, sites: given.site ? [given.site] : [], slug: slug(title), updatedAt: new Date().toISOString() } };
    const hero = sectionBlank([MAKE.banner({ title })]);
    Object.assign(settingsOf(hero.rows[0].cards[0]), { showSearch: true });
    hero.containment = "fluid";
    hero.style.background.color = "#0b3d63"; hero.style.color = "#ffffff";
    const say = given.say || (x => x);
    const data = {
      catalog: { groups: [] },
      values: {
        title, subdomain: given.name || "", faviconUrl: "", capabilities: ["api_explorer", "pages", "document_iframes"], pages: [], searchCategories: [],
        theme: { globalNav: { background: "#0b3d63", text: "#ffffff" }, header: { background: "#ffffff", text: "#1f2933" }, body: { background: "#ffffff", text: "#1f2933", link: "#0b63b4" }, button: { background: "#0b63b4", text: "#ffffff" }, logo: { small: "" }, fonts: { base: { family: "Avenir Next" }, heading: { family: "Avenir Next" } } },
        layout: {
          header: { component: { name: "site-header", settings: { schemaVersion: 2, headerType: "default", fullWidth: false, showTitle: true, title, shortTitle: "", showLogo: true, logoUrl: "", logo: {}, menuLinks: [{ name: say("Search"), url: "/search", external: false, newTab: false }], socialLinks: {}, markdown: "" } }, showEditor: false },
          footer: { component: { name: "site-footer", settings: { footerType: "none", markdown: "" } }, showEditor: false },
          sections: [hero, sectionBlank([MAKE.text({ html: `<h2>${esc(say("Explore the data"))}</h2>` })])],
        },
        updatedAt: new Date().toISOString(), uiVersion: "2.4",
      },
      feeds: {},
    };
    data.values.layout.sections[1].rows.push({ cards: [MAKE.gallery({})] });
    setGroups(data, given.groups || []);
    return data;
  }

  const sectionsIn = data => { const v = data.values || (data.values = {}), l = v.layout || (v.layout = {}); return Array.isArray(l.sections) ? l.sections : (l.sections = []); };
  const cardAt = (data, at) => obj(list(obj(list(obj(sectionsIn(data)[at[0]]).rows)[at[1]]).cards)[at[2]]);
  const cardsOf = (data, at) => sectionsIn(data)[at[0]].rows[at[1]].cards;

  function addSection(data, at, section = sectionBlank()) { sectionsIn(data).splice(at, 0, section); return at; }
  /** A card put in a row of its own: before row `r` of section `s`. */
  function addRow(data, s, r, c) { const sec = sectionsIn(data)[s]; if (!Array.isArray(sec.rows)) sec.rows = []; sec.rows.splice(r, 0, { cards: [c] }); c.width = 12; return [s, r, 0]; }
  /** A card put beside others: the row is shared out evenly when it is full. Four in a row is the most. */
  function addBeside(data, at, c) {
    const row = cardsOf(data, at);
    if (row.length >= 4) return null;
    const used = row.reduce((n, x) => n + number(x.width, 1, 12, 12), 0);
    row.splice(at[2] + 1, 0, c);
    if (used + number(c.width, 1, 12, 12) > 12) share(row); else c.width = Math.min(c.width, 12 - used);
    return [at[0], at[1], at[2] + 1];
  }
  const share = row => { const w = Math.floor(12 / row.length); row.forEach((c, i) => { c.width = w + (i < 12 - w * row.length ? 1 : 0); }); };

  /** A card made wider or narrower by one twelfth, taken from or given to its neighbour where the row is full. */
  function resize(data, at, by) {
    const row = cardsOf(data, at), c = row[at[2]], used = row.reduce((n, x) => n + number(x.width, 1, 12, 12), 0), was = Math.round(number(c.width, 1, 12, 12)), least = row.length > 1 ? 2 : 1;
    if (was + by < least || was + by > 12) return false;
    if (by < 0 || used + by <= 12) { c.width = was + by; return true; }
    const other = row[at[2] + 1] || row[at[2] - 1];
    if (!other || number(other.width, 1, 12, 12) - by < 2) return false;
    other.width -= by; c.width = was + by;
    return true;
  }

  /** A card moved one place on: along its row, then into the row before or after as a row of its own. Null where it cannot. */
  function moveCard(data, at, by) {
    const [s, r, k] = at, row = cardsOf(data, at), all = sectionsIn(data);
    if (row[k + by]) { [row[k], row[k + by]] = [row[k + by], row[k]]; return [s, r, k + by]; }
    if (row.length > 1) { const [c] = row.splice(k, 1); share(row); c.width = 12; all[s].rows.splice(by < 0 ? r : r + 1, 0, { cards: [c] }); return [s, by < 0 ? r : r + 1, 0]; }
    if (all[s].rows[r + by]) { const rows = all[s].rows; [rows[r], rows[r + by]] = [rows[r + by], rows[r]]; return [s, r + by, 0]; }
    if (!all[s + by]) return null;
    const [moved] = all[s].rows.splice(r, 1), rows = Array.isArray(all[s + by].rows) ? all[s + by].rows : (all[s + by].rows = []);
    if (by < 0) { rows.push(moved); return [s - 1, rows.length - 1, 0]; }
    rows.unshift(moved);
    return [s + 1, 0, 0];
  }
  function removeCard(data, at) {
    const row = cardsOf(data, at), rows = sectionsIn(data)[at[0]].rows;
    row.splice(at[2], 1);
    if (!row.length) rows.splice(at[1], 1); else share(row);
  }
  function moveSection(data, at, by) { const all = sectionsIn(data); if (!all[at + by]) return false; [all[at], all[at + by]] = [all[at + by], all[at]]; return true; }

  /** What a reader would find missing, before a site is published: `{ at, why }`. */
  function checks(data, kind) {
    const out = [];
    for (const s of sectionsOf(data)) for (const r of s.rows) for (const c of r.cards) {
      const say = why => out.push({ at: c.at, kind: c.kind, why }), x = c.set;
      if (c.kind === "image" && !(x.isFile ? x.fileSrc || x.cropSrc : x.src)) say("no-file");
      else if (c.kind === "image" && !text(x.alt).trim()) say("no-alt");
      if (c.kind === "text" && !plain(html(x.markdown)) && !/<(img|hr)\b/i.test(text(x.markdown))) say("no-words");
      if (c.kind === "map" && !x.webmap && !x.webscene) say("no-item");
      if (c.kind === "app" && !x.itemId && !x.itemUrl) say("no-item");
      if (c.kind === "survey" && !x.surveyId) say("no-item");
      if ((c.kind === "frame" || c.kind === "embed") && !x.src) say("no-link");
      if (c.kind === "contact" && !/^[^\s@]+@[^\s@]+$/.test(text(x.email))) say("no-link");
      if (c.kind === "gallery") { const a = askOf(x); if (a.chosen && !a.ids.length) say("no-item"); }
      if (c.kind === "stat") { const f = statOf(x); if (f.typed ? !f.value.trim() : !f.url) say("no-value"); }
      if (c.kind === "chart") { const f = chartOf(x); if (!f.url || !f.category) say("no-value"); }
      if (c.kind === "category" && !text(x.category).trim()) say("no-words");
    }
    if (kind === "site" && !groupsOf(data).length) out.push({ at: null, why: "no-groups" });
    return out;
  }

  // ------------------------------------------------------------------------------------------------------- the item

  const DRAFT = "state:hasUnpublishedChanges";
  /** The item's type keywords: its address, and whether a draft waits. The others stay. */
  function keywords(had, { site = false, name = null, slug: path = null, draft = null } = {}) {
    let out = list(had).map(text).filter(Boolean);
    if (!out.length) out = site ? ["Hub", "hubSite", "Map", "Mapping Site", "OpenData", "Registered App", "selfConfigured", "Web Map", "JavaScript", "Online Map"] : ["Hub", "hubPage", "OpenData", "selfConfigured", "JavaScript"];
    if (name !== null) out = [...out.filter(k => !/^hubsubdomain\|/i.test(k)), ...(name ? [`hubsubdomain|${name}`] : [])];
    if (path !== null) out = [...out.filter(k => !/^slug\|/i.test(k)), ...(path ? [`slug|${path}`] : [])];
    if (draft !== null) out = [...out.filter(k => k !== DRAFT), ...(draft ? [DRAFT] : [])];
    return out;
  }
  const hasDraft = had => list(had).includes(DRAFT);
  /** The newest draft among an item's files. */
  const draftOf = names => list(names).map(text).filter(n => /^draft-\d+\.json$/.test(n)).sort((a, b) => Number(/\d+/.exec(b)[0]) - Number(/\d+/.exec(a)[0]))[0] || null;
  /** The item's files a document shows. */
  function filesOf(data) {
    const out = [], is = v => typeof v === "string" && v && !/^(https?:)?\/\//i.test(v) && !v.startsWith("data:");
    for (const s of sectionsOf(data)) {
      const b = obj(obj(obj(s.section).style).background);
      if (b.isFile === true) out.push(b.fileSrc, b.cropSrc);
      for (const r of s.rows) for (const c of r.cards) if (c.set.isFile === true) out.push(c.set.fileSrc, c.set.cropSrc);
    }
    const logo = obj(obj(obj(obj(layoutOf(data).header).component).settings).logo);
    if (logo.isFile === true) out.push(logo.fileSrc, logo.cropSrc);
    return [...new Set(out.filter(is))];
  }

  const API = { isSite, isPage, SITE_TYPES, PAGE_TYPES, FAMILIES, familyOf, typesOf, valuesOf, layoutOf, readable, kindOf, settingsOf, sectionsOf, styleOf, onlyOf, themeOf, headerOf, footerOf, pagesOf, nameOf, groupsOf, setGroups, collectionsOf, inCollection, askOf, writeAsk, pick, counts,
    html, unhtml, markdown, classes, plain, esc, colour, slug, nameWhy, hostsOf, whereTo, fragment, placeOf, statOf, chartOf, STATS, SOCIAL, make, KINDS: Object.keys(MAKE), blank, sectionBlank, cardAt, addSection, addRow, addBeside, resize, moveCard, removeCard, moveSection, checks, keywords, hasDraft, draftOf, filesOf, copy, seeded(n) { seed = n; } };
  if (typeof module === "object" && module.exports) module.exports = API;
  else root.GraticulaSite = API;
})(typeof window === "undefined" ? globalThis : window);
