/*
  Studio's site runtime — ADR-386. The page around site-core.js: it reads a site or a page item, draws its sections, and
  answers the places every site has — its search, and a page for each item of its catalog with its map, its table and its
  downloads. Maps and charts are the dashboard runtime's, drawn when they come near the screen.
  Everything is inside one function, leaving one global (GraticulaSitePage) for the builder.
*/
(function () {
  "use strict";

  const S = window.GraticulaSite, St = window.GraticulaStory;
  const Dash = window.GraticulaDashboardPage, Charts = window.GraticulaCharts;
  const $ = id => document.getElementById(id);
  const h = S.esc;
  // English, filled in; i18n.js translates what reaches the page, patterns included, as on every Studio page.
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  /** A sentence in the page's language, for where the page's own translation does not look: an attribute built here, a title. */
  const tl = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s, ...a) : t(s, ...a));
  const QUERY = new URLSearchParams(location.search);
  const EDITING = () => /(?:^|[#&])mode=edit(?:&|$)/.test(location.hash);
  const FRAMED = window.top !== window.self;
  const calm = () => window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const isRtl = () => document.documentElement.dir === "rtl";
  const lang = () => document.documentElement.lang || undefined;
  const nf = (v, o = {}) => Number(v).toLocaleString(lang(), o);
  const day = v => (v ? new Date(v).toLocaleDateString(lang(), { year: "numeric", month: "long", day: "numeric" }) : "");

  const state = {
    item: null, data: null, kind: "site",       // the item opened, its document, and which of the two it is
    site: null,                                  // for a page: the site it is seen in, `{ item, data }`
    me: null, groups: new Set(), manages: false, designing: false, draft: false, draftName: null, published: null,
    sites: [], catalog: null, place: { home: true }, onDrawn: null, page: null,
  };
  let maps = 0, turn = 0;

  const say = (text, bad = false) => { const p = $("stSays"); p.textContent = text; p.hidden = !text; p.classList.toggle("bad", !!bad); };
  const heard = text => { const p = $("stHeard"); p.textContent = ""; setTimeout(() => { p.textContent = text; }, 30); };

  function el(name, attrs = {}, ...kids) {
    const [tag, ...classes] = name.split(".");
    const e = document.createElement(tag || "div");
    if (classes.length) e.className = classes.join(" ");
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === "html") e.innerHTML = v; else if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v === true ? "" : v);
    }
    add(e, ...kids);
    return e;
  }
  const add = (box, ...kids) => box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
  /** What the author wrote: left as written by the page's translation, and read in its own direction. */
  const theirs = (e, words) => { e.setAttribute("translate", "no"); e.dir = "auto"; if (words !== undefined) e.textContent = words; return e; };
  const svg = (paths, cls = "") => { const s = document.createElement("span"); s.className = `shIcon${cls ? " " + cls : ""}`; s.setAttribute("aria-hidden", "true"); s.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" focusable="false">${paths}</svg>`; return s; };

  // ------------------------------------------------------------------------------------------------- files and other sites

  const siteItem = () => (state.kind === "page" ? state.site && state.site.item : state.item);
  const siteData = () => (state.kind === "page" ? state.site && state.site.data : state.data);
  const itemPath = id => `/sharing/rest/content/items/${encodeURIComponent(id)}`;
  const fileUrl = (name, item = state.item.id) => `${itemPath(item)}/resources/${String(name).split("/").map(encodeURIComponent).join("/")}`;
  const mayShow = url => window.GraticulaDashboard.siteAllowed(state.sites, url, location.href);
  const hostOf = url => { try { return new URL(url, location.href).host; } catch { return ""; } };
  /** An address of this server as a path, so that a site read at another of its names still asks where it is read. */
  function ownPath(url) {
    try { const u = new URL(url, location.href); return u.origin === location.origin || /\/(rest\/services|sharing\/rest)\//.test(u.pathname) && state.hosts && state.hosts.has(u.host) ? u.pathname + u.search : null; } catch { return null; }
  }
  const files = new Map();

  /** A picture given its address: by itself, and read with this tab's token where the address alone is refused. */
  function fill(img, url, failed) {
    const own = ownPath(url);
    if (!own && !mayShow(url)) { failed(url); return img; }
    img.addEventListener("error", async () => {
      if (!own) { failed(url); return; }
      const read = await Dash.fileUrl(own, files);
      if (!read) { failed(null); return; }
      img.addEventListener("error", () => failed(null), { once: true });
      img.src = read;
    }, { once: true });
    img.src = own || url;
    return img;
  }
  /** A picture behind something: shown when it is read, and nothing when it is not. */
  function ground(box, url) {
    const probe = new Image();
    // A picture that does not come leaves the section's colour, and words are read against that.
    fill(probe, url, () => { const s = box.closest(".shPictured"); if (s) { s.classList.add("unpictured"); guard(s); } });
    probe.addEventListener("load", () => { box.style.backgroundImage = `url("${probe.src.replace(/["\\\n]/g, encodeURIComponent)}")`; });
  }
  const pictureOf = (set, item) => (set.isFile === true && (set.cropSrc || set.fileSrc) && !/^https?:/i.test(set.cropSrc || set.fileSrc) ? fileUrl(set.cropSrc || set.fileSrc, item) : set.src || set.imageUrl || (/^https?:/i.test(set.fileSrc || "") ? set.fileSrc : ""));

  function instead(what, url = null, link = "Open it in a new tab") {
    const p = el("p.stInstead", {}, el("span", {}, what));
    if (url) add(p, " ", el("a", { href: url, target: "_blank", rel: "noopener noreferrer" }, link), hostOf(url) && hostOf(url) !== location.host ? [" ", el("bdi.stHost", { translate: "no" }, hostOf(url))] : null);
    return p;
  }
  const empty = words => el("p.stEmpty", {}, words);

  /** What `start` does, when the box comes near the screen; `again` for each time it does. */
  function near(box, start) {
    if (!("IntersectionObserver" in window)) { start(); return; }
    const seen = new IntersectionObserver(on => { if (on.some(e => e.isIntersecting)) { seen.disconnect(); start(); } }, { rootMargin: "400px" });
    seen.observe(box);
  }

  // ------------------------------------------------------------------------------------------------- links

  /** Where a link of the author's goes: a place in the site as its fragment, another address in a new tab, or null. */
  function hrefOf(url) {
    const to = S.whereTo(url, siteData() || state.data);
    if (!to) return null;
    if (to.href) return { href: to.href, out: /^https?:/i.test(to.href) && hostOf(to.href) !== location.host };
    if (to.anchor !== undefined) return { anchor: to.anchor };
    return { href: S.fragment(to), to };
  }
  function anchor(url, kids, { newTab = null, cls = "" } = {}) {
    const to = hrefOf(url);
    if (!to || !to.href) return el(`span${cls}`, {}, kids);
    const out = newTab === null ? to.out : newTab;
    return el(`a${cls}`, { href: to.href, target: out ? "_blank" : null, rel: out ? "noopener noreferrer" : null }, kids);
  }
  /** The author's words made ready: their links to places of the site, their pictures by the rule for pictures. */
  function wire(box) {
    for (const a of box.querySelectorAll("a[href]")) {
      const to = hrefOf(a.getAttribute("href"));
      if (to && to.href) { a.setAttribute("href", to.href); if (to.out) { a.target = "_blank"; a.rel = "noopener noreferrer"; } else if (to.to) a.removeAttribute("target"); continue; }
      const name = to && to.anchor ? S.slug(decode(to.anchor)) : "";
      a.removeAttribute("target");
      if (!name) { a.removeAttribute("href"); continue; }
      a.setAttribute("href", "#" + to.anchor);
      a.addEventListener("click", e => { e.preventDefault(); const at = [...$("stMain").querySelectorAll("h1,h2,h3,h4")].find(x => S.slug(x.textContent) === name); if (at) { at.tabIndex = -1; at.scrollIntoView({ behavior: calm() ? "auto" : "smooth" }); at.focus({ preventScroll: true }); } });
    }
    for (const img of box.querySelectorAll("img")) {
      const src = img.getAttribute("src");
      img.removeAttribute("src");
      if (!img.hasAttribute("alt")) img.alt = "";
      img.loading = "lazy";
      if (!src) { img.remove(); continue; }
      const rel = !/^(https?:)?\/\//i.test(src) && !src.startsWith("/") ? null : src;
      if (!rel) { img.remove(); continue; }
      fill(img, rel, url => { const alt = img.alt; if (!alt && !url) { img.remove(); return; } img.replaceWith(alt ? el("bdi", { translate: "no" }, alt) : url && !img.closest("a") ? el("a", { href: url, target: "_blank", rel: "noopener noreferrer" }, "Picture on another site") : ""); });
    }
    for (const table of box.querySelectorAll("table")) if (!table.closest(".shScroll")) { const wrap = el("div.shScroll", { tabindex: "0", role: "region", "aria-label": t("Table") }); table.replaceWith(wrap); wrap.append(table); }
    return box;
  }
  const decode = v => { try { return decodeURIComponent(v); } catch { return v; } };

  /** A figure's or an icon's own colour, against the ground its card stands on. */
  function guardMarks(root) {
    for (const e of root.querySelectorAll("[data-ink]")) {
      if (e.closest(".shPictured:not(.unpictured)")) { e.style.color = e.dataset.ink; continue; }
      e.style.color = St.readable(e.dataset.ink, St.hex6(getComputedStyle(e).getPropertyValue("--st-paper").trim()) || "#ffffff", 3) || e.dataset.ink;
    }
  }
  /** Colours an author chose for another ground are moved until they read on the one they stand on. */
  function guard(root) {
    guardMarks(root);
    const rgb = v => { const m = /^rgba?\((\d+), (\d+), (\d+)(?:, ([\d.]+))?\)/.exec(v); return m && (m[4] === undefined || Number(m[4]) > 0.6) ? "#" + [1, 2, 3].map(i => Number(m[i]).toString(16).padStart(2, "0")).join("") : null; };
    for (const e of root.querySelectorAll(".shText *, .shText")) {
      if (!e.style.color && !e.style.backgroundColor && !e.hasAttribute("color")) continue;
      let under = e, paper = null;
      while (under && !paper) { if (under.classList && under.classList.contains("shPictured") && !under.classList.contains("unpictured")) break; paper = rgb(getComputedStyle(under).backgroundColor); under = under.parentElement; }
      if (under && !paper) continue;   // Over a picture there is no one colour to read against.
      const ink = rgb(getComputedStyle(e).color);
      // The builder reads these words back from the page: what the author wrote is kept beside what is shown.
      if (ink && St.contrast(ink, paper || "#ffffff") < 4.5 && !e.hasAttribute("data-was")) e.dataset.was = e.getAttribute("style") || "";
      if (ink && St.contrast(ink, paper || "#ffffff") < 4.5) e.style.color = St.readable(ink, paper || "#ffffff");
    }
  }

  // ------------------------------------------------------------------------------------------------- the frame around the site

  function paint() {
    const d = siteData() || state.data, th = S.themeOf(d), r = document.documentElement.style, set = (k, v) => r.setProperty(k, v), mix = (a, b, w) => `color-mix(in srgb, ${a} ${w}%, ${b})`;
    const b = th.body, dark = St.contrast(b.background, "#ffffff") > St.contrast(b.background, "#000000");
    set("--st-paper", b.background); set("--st-ink", b.text); set("--st-accent", b.link); set("--st-on", St.contrast("#ffffff", b.link) >= 4.5 ? "#ffffff" : "#101826");
    set("--st-muted", St.readable(St.hex6(b.text), b.background, 4.5) && mix(b.text, b.background, 72)); set("--st-rule", mix(b.text, b.background, 18)); set("--st-panel", mix(b.text, b.background, 5));
    set("--sh-head", th.header.background); set("--sh-head-ink", th.header.text); set("--sh-foot", th.footer.background); set("--sh-foot-ink", th.footer.text); set("--sh-btn", th.button.background); set("--sh-btn-ink", th.button.text);
    const faces = { sans: '"IBM Plex Sans", "Segoe UI", system-ui, sans-serif', serif: 'Georgia, "Times New Roman", serif' };
    set("--st-body", faces[th.fonts.base]); set("--st-title", faces[th.fonts.heading]);
    document.body.classList.toggle("dark", dark);
    $("stMain").dataset.theme = dark ? "dark" : "light";
  }

  const SEARCH = '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l5 5"/>';
  const NETS = { facebook: '<path d="M14 8h3V4h-3c-2.8 0-4.500 1.800-4.500 4.500V11H7v4h2.500v6h4v-6h3l.7-4h-3.700V9c0-.6.300-1 .5-1z"/>', twitter: '<path d="M4 4l16 16M20 4L4 20"/>', instagram: '<rect x="4" y="4" width="16" height="16" rx="4"/><circle cx="12" cy="12" r="3.600"/><path d="M16.800 7.200h.01"/>', youtube: '<rect x="3" y="6" width="18" height="12" rx="3"/><path d="M10.500 9.500v5l4-2.500z"/>', linkedin: '<path d="M5 9v10M5 5.500h.01M10 19v-6c0-2 1.500-3.500 3.500-3.500S17 11 17 13v6M10 9.500V19"/>' };

  function drawHead() {
    const box = $("shHead"), d = siteData();
    box.replaceChildren();
    box.hidden = !d;
    if (!d) return;
    const x = S.headerOf(d), item = siteItem();
    box.className = `sh-${x.kind}${x.wide ? " wide" : ""}`;
    box.hidden = x.kind === "none";
    if (x.kind === "none") return;
    if (x.kind === "custom") { const own = theirs(el("div.shText.shWide")); own.innerHTML = S.html(x.html); add(box, wire(own)); requestAnimationFrame(() => guard(box)); return; }
    const name = x.title || (item && item.title) || "", picture = x.logoFile ? fileUrl(x.logoFile, item.id) : x.logo;
    const home = el("a.shName", { href: "#/" });
    if (x.showLogo && picture) { const img = el("img.shLogo", { alt: x.showTitle ? "" : x.alt || name }); add(home, img); fill(img, picture, () => { img.remove(); if (!home.textContent) add(home, theirs(el("span"), name)); }); }
    if (x.showTitle || !home.firstChild) add(home, theirs(el("span"), name));
    const links = el("ul", {}, x.links.map(l => el("li", {}, anchor(l.url, theirs(el("span"), l.name), { newTab: l.out || null }))),
      x.social.map(s => el("li.shNet", {}, el("a", { href: s.url, target: "_blank", rel: "noopener noreferrer", title: s.name }, svg(NETS[s.key]), el("span.vh", { translate: "no" }, s.name)))));
    const nav = el("nav.shNav", { id: "shNav", "aria-label": t("Site") }, links);
    const more = el("button.shMore", { type: "button", "aria-expanded": "false", "aria-controls": "shNav", onclick: () => openMenu(!nav.classList.contains("open")) }, "Menu");
    const shut = e => { if (e.key === "Escape" && nav.classList.contains("open")) { e.preventDefault(); openMenu(false); more.focus(); } };
    nav.addEventListener("keydown", shut); more.addEventListener("keydown", shut);
    add(box, el("div.shWide", {}, home, links.children.length ? [more, nav] : null));
    nav.addEventListener("keydown", e => { if (e.key === "Escape" && nav.classList.contains("open")) { nav.classList.remove("open"); more.setAttribute("aria-expanded", "false"); more.focus(); } });
    nav.addEventListener("click", e => { if (e.target.closest("a")) { nav.classList.remove("open"); more.setAttribute("aria-expanded", "false"); } });
    here();
  }
  function openMenu(on) { const nav = $("shNav"), more = document.querySelector(".shMore"); if (nav && more) { nav.classList.toggle("open", on); more.setAttribute("aria-expanded", String(on)); } }
  /** The menu's link to the place shown says so, and a phone's menu closes once one is chosen. */
  function here() {
    openMenu(false);
    const now = S.fragment(state.place.search ? { search: {} } : state.place);
    for (const a of document.querySelectorAll("#shNav a[href^='#']")) { if (a.getAttribute("href").split("?")[0] === now.split("?")[0]) a.setAttribute("aria-current", "page"); else a.removeAttribute("aria-current"); }
  }
  function drawFoot() {
    const box = $("shFoot"), d = siteData();
    box.replaceChildren();
    const f = d ? S.footerOf(d) : null;
    box.hidden = !f || (f.kind === "none" && !siteItem());
    if (!f) return;
    if (f.kind === "custom") { const own = theirs(el("div.shText.shWide")); own.innerHTML = S.html(f.html); add(box, wire(own)); requestAnimationFrame(() => guard(box)); }
    const name = addressName();
    // The feeds a data portal harvests are the site's own addresses; a reader finds them where a page keeps such things.
    if (name) add(box, el("p.shFeeds.shWide", {}, el("span", {}, "Data feeds:"), " ", el("a", { href: `/sites/${name}/api/feed/dcat-us/1.1.json`, translate: "no" }, "DCAT-US"), " · ", el("a", { href: `/sites/${name}/api/feed/dcat-ap/2.0.1.json`, translate: "no" }, "DCAT-AP"), " · ", el("a", { href: `/sites/${name}/api/feed/rss/2.0`, translate: "no" }, "RSS")));
  }
  const addressName = () => { const d = siteData(), n = d && S.nameOf(d); return n && !S.nameWhy(n) ? encodeURIComponent(n) : siteItem() ? encodeURIComponent(siteItem().id) : ""; };

  // ------------------------------------------------------------------------------------------------- sections and cards

  const mine = only => only === null || only.some(g => state.groups.has(g));
  /** A document's sections in a box; its author sees also those of groups they are not in, named as such. */
  let pool = null;              // in the builder: the cards of the last drawing, by what they were drawn from
  const drawnFrom = new WeakMap(), hosts = new Map();
  /** A card, drawn — or taken from the last drawing where nothing of it changed, so a map in it goes on as it stands. */
  function cardOf(c, item) {
    if (!state.designing) return drawCard(c, item);
    const key = JSON.stringify([c.card.component, c.kind === "gallery" ? S.groupsOf(siteData() || {}) : 0]), same = pool && pool.get(key), had = same && same.shift();
    const e = had || drawCard(c, item);
    drawnFrom.set(e, key);
    return e;
  }
  function drawSections(box, data, item) {
    for (const s of S.sectionsOf(data)) {
      if (!mine(s.only) && !state.designing) continue;
      const e = el(`section.shSection${s.contained ? "" : ".fluid"}`, { "data-section": s.at }), x = s.style;
      const picture = x.file ? fileUrl(x.file, item.id) : x.image;
      if (x.ground) { e.style.backgroundColor = x.ground; const solid = St.hex6(x.ground); if (solid) { e.style.setProperty("--st-paper", solid); const ink = St.readable(St.hex6(x.ink) || St.hex6(S.themeOf(siteData() || data).body.text), solid); e.style.setProperty("--st-ink", ink); e.style.setProperty("--st-accent", St.readable(S.themeOf(siteData() || data).body.link, solid)); } }
      if (x.ink) e.style.setProperty("--st-ink", St.hex6(x.ground) ? St.readable(St.hex6(x.ink) || x.ink, St.hex6(x.ground)) || x.ink : x.ink);
      if (picture) { const back = el("div.shGround", { "aria-hidden": "true" }); back.style.opacity = String(x.seen); back.style.backgroundPosition = x.place; e.classList.add("shPictured"); add(e, back); ground(back, picture); }
      if (s.only && state.designing) add(e, el("p.shOnly", {}, "Shown only to the members of the groups chosen for it"));
      const inner = el("div.shInner");
      for (const r of s.rows) {
        const row = el("div.shRow", { "data-row": `${s.at},${r.at}` });
        for (const c of r.cards) {
          const card = cardOf(c, item);
          card.classList.remove("half", "noPhone");
          card.classList.add("shCard", `is-${c.kind}`);
          card.style.setProperty("--w", c.width);
          if (c.width <= 3 && ["category", "image", "stat"].includes(c.kind)) card.classList.add("half");
          if (c.set.hideOnMobile === true) card.classList.add("noPhone");
          card.dataset.card = c.at.join(",");
          add(row, card);
        }
        add(inner, row);
      }
      add(e, inner);
      if (inner.children.length || state.designing) add(box, e);
    }
    requestAnimationFrame(() => guard(box));
  }
  function drawCard(c, item) {
    try { return (DRAW[c.kind] || DRAW.unknown)(c.set, item, c); }
    catch (error) { console.error(error); return el("div", {}, instead(t("This card could not be drawn: {0}", error.message || ""))); }
  }
  const nothing = words => (state.designing ? el("div", {}, empty(words)) : el("div", { hidden: true }));

  const DRAW = {};
  DRAW.unknown = () => nothing("Studio cannot show this card. It is kept as it came.");
  DRAW.follow = () => nothing("Following a site is ArcGIS Hub's own; readers here do not see this card.");
  DRAW.events = () => nothing("Events are kept in ArcGIS Hub; readers here do not see this card.");
  DRAW.space = set => { const e = el("div", { "aria-hidden": "true" }); e.style.blockSize = `${Math.max(0, Math.min(600, Number.parseInt(set.height, 10) || 0))}px`; return e; };

  DRAW.text = set => {
    const e = theirs(el("div.shText"));
    e.innerHTML = S.html(set.markdown);
    // Written in place in the builder, where its links stay as the author wrote them.
    return state.designing ? e : wire(e);
  };

  DRAW.image = (set, item) => {
    const url = pictureOf(set, item.id), fig = el("figure.stFigure.shPicture"), alt = S.plain(set.alt);
    if (!url) return nothing("No picture chosen yet.");
    const img = el("img", { alt, loading: "lazy", decoding: "async" });
    fill(img, url, other => { const s = instead(other ? t("This picture is on another site.") : t("Its file could not be read."), other); if (alt) s.prepend(el("bdi", { translate: "no" }, alt), " "); (img.closest("a") || img).replaceWith(s); });
    add(fig, set.hyperlink ? anchor(set.hyperlink, img, { newTab: set.hyperlinkTabOption === "new" ? true : null }) : img);
    if (S.plain(set.caption)) add(fig, theirs(el(`figcaption.al-${set.captionAlign === "left" ? "start" : set.captionAlign === "right" ? "end" : "center"}`), S.plain(set.caption)));
    return fig;
  };

  function searchForm(placeholder, big = false) {
    const id = `shq${++maps}`, input = el("input", { type: "search", id, name: "q", autocomplete: "off", placeholder: placeholder || t("Search the catalog") });
    if (placeholder) input.setAttribute("translate", "no");
    const f = el(`form.shSearch${big ? ".big" : ""}`, { role: "search", onsubmit: e => { e.preventDefault(); go({ search: { q: input.value.trim() } }); } }, el("label.vh", { for: id }, "Search the catalog"), input, el("button.shButton", { type: "submit" }, svg(SEARCH), el("span", {}, "Search")));
    f.input = input;
    return f;
  }
  DRAW.search = set => { const box = el("div", {}, searchForm(S.plain(set.searchPlaceholder), set.size !== "short")); if (set.showBrowseButton) add(box, el("p.shBrowse", {}, el("a.shButton.quiet", { href: "#/search" }, S.plain(set.browseButtonText) ? theirs(el("span"), S.plain(set.browseButtonText)) : el("span", {}, "Browse everything")))); return box; };
  DRAW.banner = (set, item) => {
    const e = el("div.shBanner"), picture = pictureOf({ ...set, src: set.imageUrl }, item.id);
    e.style.minBlockSize = `${Math.max(0, Math.min(900, Number.parseInt(set.minHeight, 10) || 0))}px`;
    if (picture) { const back = el("div.shGround", { "aria-hidden": "true" }); add(e, back); ground(back, picture); e.classList.add("shPictured"); }
    const words = el("div.shBannerWords");
    if (S.plain(set.header)) add(words, theirs(el("h1"), S.plain(set.header)));
    if (S.plain(set.subheader)) add(words, theirs(el("p"), S.plain(set.subheader)));
    if (set.showSearch) add(words, searchForm(S.plain(set.searchPlaceholder), true));
    add(e, words);
    return e;
  };

  /** Icons by what their names say; Hub's own set is not drawn here. */
  const ICONS = [[/water|rain|flood|sea|river/, '<path d="M12 3.500s6 6.500 6 11a6 6 0 0 1-12 0c0-4.500 6-11 6-11z"/>'], [/house|home|building|property|city|planning/, '<path d="M4 20V10l8-6 8 6v10zM9.500 20v-6h5v6"/>'], [/people|user|communit|demograph|group/, '<circle cx="9" cy="8.500" r="3.200"/><path d="M3 19c0-3.300 2.700-5.500 6-5.500s6 2.200 6 5.500M16 5.700a3.200 3.200 0 0 1 0 5.600M17.500 13.800c2.100.7 3.500 2.600 3.500 5.200"/>'],
    [/car|transport|road|traffic|bus|highway/, '<path d="M4 15l1.800-6h12.400L20 15v4H4zM4 15h16M7.500 19v1.500M16.500 19v1.500M7.500 17h.01M16.500 17h.01"/>'], [/health|hospital|medical|heart/, '<path d="M12 20s-8-4.800-8-10.500A4.400 4.400 0 0 1 12 7a4.400 4.400 0 0 1 8 2.500C20 15.200 12 20 12 20z"/>'], [/safety|shield|police|fire|crime|emergency/, '<path d="M12 3l7.500 3v5.500c0 4.700-3.200 7.900-7.500 9.500-4.300-1.600-7.500-4.800-7.500-9.500V6z"/>'],
    [/tree|leaf|environment|park|agri|nature|recreation/, '<path d="M12 21v-7M12 14c-4.500 0-7-2.500-7-6.500C5 5 8 3 12 3s7 2 7 4.500c0 4-2.500 6.500-7 6.500z"/>'], [/econom|money|financ|budget|business|tax/, '<path d="M4 20h16M6 20v-7M11 20V8M16 20v-9M4 8l6-4 5 3 5-4"/>'], [/book|education|school|graduat|librar/, '<path d="M12 6.500C10 5 7 4.500 3.500 4.500V18c3.500 0 6.500.500 8.500 2 2-1.500 5-2 8.500-2V4.500C17 4.500 14 5 12 6.500zM12 6.500V20"/>'],
    [/map|boundar|location|geo|elevation|layer/, '<path d="M3 6l6-2.500 6 2.500 6-2.500V18l-6 2.500L9 18l-6 2.500zM9 3.500V18M15 6v14.500"/>'], [/app|window|web/, '<path d="M3.500 5h17v14h-17zM3.500 9h17M6 7h.01"/>'], [/document|file|report|plan/, '<path d="M6 3.500h8l4 4v13H6zM14 3.500v4h4"/>']];
  const DATA = '<ellipse cx="12" cy="6" rx="7" ry="3"/><path d="M5 6v12c0 1.700 3.100 3 7 3s7-1.300 7-3V6M5 12c0 1.700 3.100 3 7 3s7-1.300 7-3"/>';
  DRAW.category = set => {
    const name = S.plain(set.category), icon = String(set.iconName || "") + " " + name.toLowerCase(), e = el("div");
    if (!name) return nothing("No name yet.");
    let mark = svg((ICONS.find(([is]) => is.test(icon)) || [null, DATA])[1]);
    if (set.iconType === "custom" && set.customUrl) { const img = el("img", { alt: "" }); mark = el("span.shIcon.own", { "aria-hidden": "true" }, img); fill(img, set.customUrl, () => mark.remove()); }
    else if (S.colour(set.iconColor)) { mark.style.color = S.colour(set.iconColor); if (St.hex6(set.iconColor)) mark.dataset.ink = St.hex6(set.iconColor); }
    const word = Array.isArray(set.keyword) ? set.keyword[0] : set.keyword, q = set.type === "group" && set.groupId ? { group: set.groupId } : set.type === "category" && (set.searchCategories || []).length ? { q: set.searchCategories[0] } : { q: word || name };
    add(e, el("a.shTile", { href: S.fragment({ search: q }) }, mark, theirs(el("span"), name)));
    return e;
  };

  const kindWords = type => ({ "StoryMap": "Story", "Web Experience": "Experience", "Web Mapping Application": "Web app", "Microsoft Powerpoint": "Microsoft PowerPoint", "GeoJson": "GeoJSON", "Hub Site Application": "Site", "Site Application": "Site", "Hub Page": "Page", "Site Page": "Page", "Vector Tile Service": "Vector tiles", "Feature Service": "Feature layer", "Map Service": "Map layer", "Image Service": "Imagery", "Scene Service": "3D layer" }[type] || type);
  const APPS = { "StoryMap": "/studio/story.html?id=", "Dashboard": "/studio/dashboard.html?id=", "Web Experience": "/studio/experience.html?id=", "Web Map": "/studio/webmap.html?id=", "Web Scene": "/studio/scene.html?id=", "Form": "/forms/", "Site Application": "/studio/site.html?id=", "Hub Site Application": "/studio/site.html?id=", "Site Page": "/studio/site.html?id=", "Hub Page": "/studio/site.html?id=" };
  /** Where an item that is an app or a map opens, or null for data and documents. */
  const opens = item => (APPS[item.type] ? APPS[item.type] + encodeURIComponent(item.id) : item.type === "Web Mapping Application" && (item.typeKeywords || []).some(k => /^instantapp$/i.test(k)) ? `/studio/experience.html?id=${encodeURIComponent(item.id)}` : S.familyOf(item.type) === "appAndMap" || item.type === "Document Link" ? (/^https?:/i.test(item.url || "") ? item.url : null) : null);
  const MARK = { dataset: DATA, document: '<path d="M6 3.500h8l4 4v13H6zM14 3.500v4h4"/>', appAndMap: '<path d="M3 6l6-2.500 6 2.500 6-2.500V18l-6 2.500L9 18l-6 2.500zM9 3.500V18M15 6v14.500"/>', site: '<path d="M3.500 5h17v14h-17zM3.500 9h17M6 7h.01"/>', other: '<path d="M3.500 5h17v14h-17z"/>',
    "Dashboard": '<path d="M4 4.500h7v6H4zM13 4.500h7v10h-7zM4 12.500h7v7H4zM13 16.500h7v3h-7z"/>', "Form": '<path d="M5 3.500h14v17H5zM8 8l1 1 1.800-2M13 8h3.500M8 13l1 1 1.800-2M13 13h3.500M8 17.500h8.500"/>', "StoryMap": '<path d="M12 6.500C10 5 7 4.500 3.500 4.500V18c3.500 0 6.500.500 8.500 2 2-1.500 5-2 8.500-2V4.500C17 4.500 14 5 12 6.500zM12 6.500V20"/>',
    "Web Experience": '<path d="M3.500 5h17v14h-17zM3.500 9h17M9 9v10"/>', "Web Mapping Application": '<path d="M3.500 5h17v14h-17zM3.500 9h17M6 7h.01"/>', "Web Scene": '<path d="M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9"/>' };

  function thumb(item) {
    const box = el("span.shThumb", { "aria-hidden": "true" }, svg(MARK[item.type] || MARK[S.familyOf(item.type)] || MARK.other));
    if (item.thumbnail) near(box, () => { const img = el("img", { alt: "" }); img.addEventListener("load", () => box.replaceChildren(img), { once: true }); fill(img, `${itemPath(item.id)}/info/${item.thumbnail}`, () => {}); });
    return box;
  }
  /** An item's place in the site: the site's own page as itself, anything else as an item of the catalog. */
  function placeOfItem(item) { const own = siteData() && S.pagesOf(siteData()).find(p => p.id === item.id); return own ? { page: own.slug } : { item: item.id }; }
  function itemCard(item, tag = "h3", { picture = true } = {}) {
    return el("li.shItem", {}, picture ? thumb(item) : null, el("div.shItemWords", {}, el(tag, {}, el("a", { href: S.fragment(placeOfItem(item)) }, theirs(el("span"), item.title || item.id))), el("p.shMeta", {}, el("span", {}, kindWords(item.type)), item.modified ? [" · ", el("span", {}, day(item.modified))] : null), item.snippet ? theirs(el("p.shSnippet"), S.plain(item.snippet)) : null));
  }

  /** The items of some groups, all of them up to a thousand, read once each. */
  const reads = new Map();
  function itemsOf(groups) {
    const key = [...groups].sort().join();
    if (!reads.has(key)) reads.set(key, (async () => {
      if (!groups.length) return { items: [], total: 0 };
      const items = [], q = groups.map(g => `group:"${g}"`).join(" OR ");
      let total = 0;
      for (let start = 1; start > 0 && items.length < 1000;) { const got = await Dash.api("/sharing/rest/search", { f: "json", num: 100, start, sortField: "modified", sortOrder: "desc", q }); items.push(...(got.results || [])); total = got.total || items.length; start = got.nextStart; }
      return { items, total };
    })().catch(e => { reads.delete(key); throw e; }));
    return reads.get(key);
  }
  /** What the site holds; the site is not in itself. */
  const holds = async groups => { const got = await itemsOf(groups), own = siteItem() && siteItem().id; const items = got.items.filter(i => i.id !== own); return { items, total: got.total - (got.items.length - items.length) }; };
  const catalog = () => holds(siteData() ? S.groupsOf(siteData()) : []);

  DRAW.gallery = set => {
    const ask = S.askOf(set), tag = /^h[2-6]$/.test((set.appearance || {}).cardTitleTag || "") ? set.appearance.cardTitleTag : "h3", list = el("ul.shItems"), box = el("div", {}, list);
    add(list, el("li.stWait", {}, "Loading…"));
    if (ask.chosen && !ask.ids.length) return nothing("No items chosen yet.");
    near(box, async () => {
      try {
        let items;
        if (ask.chosen) items = (await Promise.all(ask.ids.slice(0, 100).map(id => Dash.api(itemPath(id), { f: "json" }).catch(() => null)))).filter(Boolean);
        else { const got = await holds(ask.groups.length ? ask.groups : siteData() ? S.groupsOf(siteData()) : []); items = S.pick(got.items, { q: ask.words }, []).filter(i => (!ask.types.length ? !placeOfItem(i).page : ask.types.some(x => x.toLowerCase() === i.type.toLowerCase())) && (!ask.tags.length || ask.tags.some(x => (i.tags || []).includes(x)))); }
        if (ask.sort !== "manual") { items = S.pick(items, { sort: ask.sort }, []); if (ask.down === (ask.sort === "title")) items.reverse(); }
        list.replaceChildren(...items.slice(0, ask.limit).map(i => itemCard(i, tag)));
        if (!items.length) box.replaceChildren(state.designing ? empty("Nothing matches this gallery yet. It shows items shared with the site's groups.") : el("p.shNone", {}, "Nothing to show here yet."));
      } catch (e) { box.replaceChildren(instead(t("The items could not be read: {0}", e.message || ""))); }
    });
    return box;
  };
  DRAW.featured = set => {
    const box = el("div.shFeature"), own = /^[0-9a-f]{32}/i.test(set.datasetId || "") ? set.datasetId.slice(0, 32) : null, to = set.useExternalLink && set.externalUrl ? set.externalUrl : own ? `/datasets/${own}` : "";
    if (set.imageUrl) { const img = el("img", { alt: "" }); add(box, img); fill(img, set.imageUrl, () => img.remove()); }
    add(box, el("div", {}, el("h3", {}, to ? anchor(to, theirs(el("span"), S.plain(set.title))) : theirs(el("span"), S.plain(set.title))), theirs(el("p"), S.plain(set.description))));
    return box;
  };

  // ------------------------------------------------------------------------------------------------- figures, charts, maps, frames

  /** A layer's address as one of this server's, or null: the page connects to nothing else. */
  const layerPath = url => { const p = ownPath(url); return p && /^\/rest\/services\/.+\/(Feature|Map)Server\/\d+$/i.test(p) ? p : null; };
  const why = e => (e && [401, 403, 498, 499].includes(e.status) ? (state.me && state.me.authenticated ? t("Its data is not shared with you.") : t("Sign in to see this: its data is not shared with everyone.")) : t("Its data could not be read: {0}", (e && e.message) || ""));

  DRAW.stat = set => {
    const f = S.statOf(set), e = el(`div.shStat.al-${f.at}`), value = el("p.shValue", {}, f.typed ? theirs(el("span"), f.value) : "…");
    if (state.designing && (f.typed ? !f.value.trim() : !f.url)) return nothing("No figure chosen yet.");
    if (St.hex6(f.ink)) value.dataset.ink = value.style.color = St.hex6(f.ink); else if (f.ink) value.style.color = f.ink;
    if (S.plain(f.title)) add(e, theirs(el("p.shStatName"), S.plain(f.title)));
    add(e, value);
    const under = [S.plain(f.after), S.plain(set.subtitle)].filter(Boolean).join(" · ");
    if (under) add(e, theirs(el("p.shStatNote"), under));
    if (f.typed) { if (f.before || f.unit) value.replaceChildren(theirs(el("span"), [f.before, f.value, f.unit && !f.before ? f.unit : ""].filter(Boolean).join(" "))); return e; }
    const path = layerPath(f.url);
    if (!path) { value.replaceWith(instead(t("This figure's data is on another server, which this page does not read."))); return e; }
    near(e, () => Dash.api(`${path}/query`, { f: "json", where: f.where || "1=1", returnGeometry: false, outStatistics: JSON.stringify([{ statisticType: f.stat, onStatisticField: f.field || "OBJECTID", outStatisticFieldName: "value" }]) }).then(got => {
      const row = ((got.features || [])[0] || {}).attributes || {}, v = Object.values(row)[0];
      if (v === null || v === undefined) { value.textContent = "–"; return; }
      const o = f.currency ? { style: "currency", currency: /^[A-Z]{3}$/.test(f.currency) ? f.currency : "USD", maximumFractionDigits: f.decimals } : { maximumFractionDigits: f.stat === "count" ? 0 : f.decimals };
      value.replaceChildren(theirs(el("span"), [f.before, Number.isFinite(Number(v)) ? nf(v, o) : String(v), f.unit && !f.before ? f.unit : ""].filter(Boolean).join(" ")));
    }).catch(error => value.replaceWith(instead(why(error)))));
    return e;
  };

  /** One grouped question as a chart of the kind, drawn by the runtime every other chart is drawn by. */
  DRAW.chart = set => {
    const c = S.chartOf(set), fig = el("figure.stFigure"), plot = el("div.stChart", {}, el("p.stWait", {}, "Loading…"));
    if (!c.url || !c.category) return nothing("No chart data chosen yet.");
    if (S.plain(c.title)) add(fig, theirs(el("figcaption.shChartName"), S.plain(c.title)));
    add(fig, plot);
    const path = layerPath(c.url);
    if (!path) { plot.replaceChildren(instead(t("This chart's data is on another server, which this page does not read."))); return fig; }
    near(fig, async () => {
      try {
        const info = await Dash.layerInfoOf(path), type = c.kind === "line" ? "lineSeries" : c.kind === "pie" ? "pieSeries" : "barSeries", fields = (c.stat === "count" ? [info.objectIdField || "OBJECTID"] : c.values).slice(0, 6), alias = n => ((info.fields || []).find(x => x.name === n) || {}).alias || n;
        const chart = { version: "25.2.0", type: "chart", title: { visible: false, content: { text: "" } }, rotated: c.kind === "bar", stackedType: "sideBySide", series: (c.kind === "pie" ? fields.slice(0, 1) : fields).map((field, i) => ({ type, id: `s${i}`, name: c.stat === "count" ? tl("Number of records") : alias(field), x: c.category, y: `${c.stat.toUpperCase()}_${field}`, query: { groupByFieldsForStatistics: [c.category], orderByFields: [`${c.category} ASC`], outStatistics: [{ onStatisticField: field, outStatisticFieldName: `${c.stat.toUpperCase()}_${field}`, statisticType: c.stat }] } })) };
        const data = await Charts.read(chart, { ask: params => Dash.api(`${path}/query`, { f: "json", returnGeometry: false, ...params }), info, where: c.where || "1=1" });
        if (data.empty || data.need) { plot.replaceChildren(el("p.shNone", {}, "This chart has no values.")); return; }
        const holder = el("div.stPlot", { role: "img", "aria-label": S.plain(c.title) || tl("Chart") });
        plot.replaceChildren(holder);
        new ResizeObserver(() => { const w = holder.clientWidth; if (w > 40) holder.innerHTML = Charts.draw(chart, data, w, c.height, { number: v => nf(v, { maximumFractionDigits: 2 }) }).svg; }).observe(holder);
        if (data.series && data.series.length > 1) add(plot, theirs(el("ul.stKeys", { html: data.series.map((s, i) => `<li><i style="background:${h(s.colour || Charts.colour(i))}"></i>${h(s.name)}</li>`).join("") })));
        const tab = Charts.table(chart, data, { category: alias(c.category), value: chart.series[0].name });
        add(fig, el("details.stData", {}, el("summary", {}, "Show the values"), el("div.stTable", { tabindex: "0", role: "region", "aria-label": t("Table") }, theirs(el("table", { html: `<thead><tr>${tab.head.map(x => `<th scope="col">${h(x)}</th>`).join("")}</tr></thead><tbody>${tab.rows.map(r => `<tr>${r.map((x, i) => (i ? `<td>${h(Number.isFinite(Number(x)) ? nf(x, { maximumFractionDigits: 2 }) : x ?? "")}</td>` : `<th scope="row">${h(x)}</th>`)).join("")}</tr>`).join("")}</tbody>` })))));
      } catch (e) { plot.replaceChildren(instead(why(e))); }
    });
    return fig;
  };

  const height = v => `${Math.max(120, Math.min(2000, Number.parseInt(v, 10) || 500))}px`;
  function frameOf(url, title, own = false) {
    const f = el("iframe.stFrame", { src: url, title: title || tl("Embedded page"), loading: "lazy", allow: "fullscreen; geolocation", referrerpolicy: own ? "same-origin" : "strict-origin-when-cross-origin" });
    if (!own) f.setAttribute("sandbox", "allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox allow-forms allow-presentation");
    return f;
  }
  function framed(url, title, tall) {
    const box = el("div.shFrame");
    box.style.setProperty("--tall", height(tall));
    const own = ownPath(url);
    if (own) add(box, frameOf(own, title, true)); else if (mayShow(url)) add(box, frameOf(url, title)); else { box.classList.add("none"); add(box, instead(t("This page is on another site."), url)); }
    return box;
  }

  function mapBox(itemId, name, legend) {
    const host = el("div.stMapBox"), id = `m${++maps}`;
    hosts.set(id, host);
    near(host, async () => {
      Dash.addMap({ id, itemId, name, caption: name, showNavigation: true, showPopup: true, allLayers: true, layers: [], mapTools: [{ type: "searchTool" }, ...(legend ? [{ type: "legendTool" }] : [])] });
      Dash.drawInto(id, host);
      for (let i = 0; i < 200 && !Dash.state.maps.get(id); i++) await new Promise(r => setTimeout(r, 25));
      const ctx = await Dash.state.maps.get(id);
      if (!ctx || !ctx.map) return;
      // A page is scrolled with the wheel over a map in it; the map zooms with the Ctrl key held, its buttons and a pinch.
      for (const i of ctx.map.getInteractions().getArray().slice()) if (i instanceof ol.interaction.MouseWheelZoom) { ctx.map.removeInteraction(i); ctx.map.addInteraction(new ol.interaction.MouseWheelZoom({ condition: e => e.originalEvent.ctrlKey || e.originalEvent.metaKey })); }
    });
    return host;
  }
  DRAW.map = set => {
    const id = set.webmap || set.webscene, name = S.plain(set.title);
    if (!id) return nothing("No map chosen yet.");
    const fig = el("figure.stFigure");
    if (set.showTitle && name) add(fig, theirs(el(`h3.shMapName.al-${set.titleAlign === "center" ? "center" : "start"}`), name));
    const box = el("div.shFrame");
    box.style.setProperty("--tall", height(set.height));
    add(fig, box);
    near(box, () => Dash.api(itemPath(id), { f: "json" }).then(item => box.replaceChildren(item.type === "Web Scene" ? frameOf(`/studio/scene-embed.html?id=${encodeURIComponent(id)}`, name || item.title, true) : mapBox(id, name || item.title, set.enableMapLegend === true))).catch(() => { box.classList.add("none"); box.replaceChildren(instead(t("It is not on this server, or is not shared with you."))); }));
    return fig;
  };
  DRAW.app = set => {
    const url = S.plain(set.itemUrl), name = S.plain(set.title || set.itemTitle);
    if (!set.itemId && !url) return nothing("No app chosen yet.");
    if (!set.itemId) return framed(url, name, set.height);
    const box = el("div.shFrame", {}, el("p.stWait", {}, "Loading…"));
    box.style.setProperty("--tall", height(set.height));
    near(box, () => Dash.api(itemPath(set.itemId), { f: "json" }).then(item => {
      const own = item.type === "Web Map" ? null : opens(item), title = name || item.title;
      if (item.type === "Web Map") box.replaceChildren(mapBox(item.id, title, false));
      else if (own) { const f = framed(item.type === "Web Scene" ? `/studio/scene-embed.html?id=${encodeURIComponent(item.id)}` : own, title, set.height); if (f.classList.contains("none")) box.classList.add("none"); box.replaceChildren(...f.childNodes); }
      else { box.classList.add("none"); box.replaceChildren(el("ul.shItems", {}, itemCard(item))); }
    }).catch(() => { box.classList.add("none"); box.replaceChildren(instead(t("It is not on this server, or is not shared with you."))); }));
    return box;
  };
  DRAW.survey = set => {
    if (!set.surveyId) return nothing("No form chosen yet.");
    const o = set.options || {}, url = `/forms/${encodeURIComponent(set.surveyId)}`;
    return set.embed === false ? el("p.stButtonLine", {}, el("a.shButton", { href: url, target: o.sameTab ? null : "_blank" }, S.plain(o.buttonText) ? theirs(el("span"), S.plain(o.buttonText)) : el("span", {}, "Open the form"))) : framed(url, tl("Form"), o.height);
  };
  DRAW.frame = set => (set.src ? framed(/^\/\//.test(set.src) ? "https:" + set.src : set.src, S.plain(set.title), set.height) : nothing("No address yet."));
  DRAW.embed = set => { const u = St.framedUrl(set.src || set.fullIframeSrc); if (!u) return nothing("No address yet."); const e = framed(u, S.plain(set.iframeTitle) || tl("Video"), 0); e.classList.add("video"); return e; };
  DRAW.social = set => (/^https?:\/\//i.test(set.src || "") ? el("p.stButtonLine", {}, el("a", { href: set.src, target: "_blank", rel: "noopener noreferrer" }, "Open the page on its own site"), " ", el("bdi.stHost", { translate: "no" }, hostOf(set.src))) : nothing("No address yet."));
  DRAW.contact = set => {
    if (!/^[^\s@]+@[^\s@]+$/.test(set.email || "")) return nothing("No e-mail address yet.");
    const subject = el("input", { type: "text", id: `shs${++maps}`, maxlength: "200", value: S.plain(set.subject), dir: "auto" }), words = el("textarea", { id: `shs${++maps}`, rows: "5", maxlength: "1500", dir: "auto" });
    // The message leaves by the reader's own mail program: a public page that sent mail itself is a relay for anybody's.
    return el("form.shContact", { onsubmit: e => { e.preventDefault(); location.href = `mailto:${encodeURIComponent(set.email)}?subject=${encodeURIComponent(subject.value)}&body=${encodeURIComponent(words.value)}`; } },
      el("label", { for: subject.id }, "Subject"), subject, el("label", { for: words.id }, "Message"), words, el("button.shButton", { type: "submit" }, "Write the e-mail"), el("p.shNone", {}, el("span", {}, "It opens in your mail program, addressed to"), " ", el("bdi", { translate: "no" }, set.email)));
  };
  DRAW.signin = set => {
    const a = set.appearance || {}, on = state.me && state.me.authenticated, box = el("div.shSign");
    if (S.plain(a.title)) add(box, theirs(el("h2"), S.plain(a.title)));
    if (S.plain(a.subtitle)) add(box, theirs(el("p"), S.plain(a.subtitle)));
    if (on) add(box, el("p", {}, el("span", {}, "Signed in as"), " ", el("bdi", { translate: "no" }, state.me.name)));
    else add(box, el("a.shButton", { href: signIn() }, S.plain(a.signInBtnText) ? theirs(el("span"), S.plain(a.signInBtnText)) : el("span", {}, "Sign in")));
    return box;
  };
  const signIn = () => `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;

  // ------------------------------------------------------------------------------------------------- the search

  async function drawSearch(box, want) {
    const me = turn, tabs = el("ul.shTabs"), nav = el("nav", { "aria-label": t("Kinds") }, tabs), form = searchForm("", true), said = el("p.shCount", { role: "status" }), list = el("ul.shResults"), sides = el("div.shFilters"), more = el("p");
    form.input.value = want.q || "";
    add(box, el("div.shInner", {}, el("h1", { tabindex: "-1" }, "Search"), form, nav, el("div.shFound", {}, sides, el("div", {}, said, list, more))));
    said.textContent = tl("Loading…");
    let got;
    try { got = want.group ? await holds([want.group]) : await catalog(); } catch (e) { said.textContent = tl("The items could not be read: {0}", e.message || ""); return; }
    if (me !== turn) return;
    const all = S.collectionsOf(siteData() || {}), now = { collection: "", type: "", tag: "", sort: "", ...want };
    let shown = 20;
    const change = next => { Object.assign(now, next); shown = 20; const { group, ...rest } = now; history.replaceState(history.state, "", S.fragment({ search: { ...rest, group: group || "" } })); state.place = { search: { ...now } }; draw(); };
    const pickOne = (label, key, values, name) => { const id = `shf${++maps}`, s = el("select", { id, onchange: () => change({ [key]: s.value }) }, el("option", { value: "" }, "All"), values.map(([v, n]) => { const o = el("option", { value: v }); o.textContent = `${name(v)} (${nf(n)})`; if (key === "tag") o.setAttribute("translate", "no"); return o; })); s.value = now[key]; return el("p", {}, el("label", { for: id }, label), s); };
    const draw = () => {
      const held = document.activeElement && document.activeElement.id && sides.contains(document.activeElement) ? [...sides.querySelectorAll("select")].indexOf(document.activeElement) : -1;
      const base = S.pick(got.items, { ...now, collection: "", type: "", tag: "" }, all), inTab = S.pick(got.items, { ...now, type: "", tag: "" }, all), found = S.pick(got.items, now, all);
      const tab = (key, label, own, n) => el("li", {}, el("a", { href: S.fragment({ search: { ...now, collection: key, type: "", tag: "" } }), "aria-current": now.collection === key ? "true" : null, onclick: e => { e.preventDefault(); change({ collection: key, type: "", tag: "" }); tabs.querySelector("[aria-current]").focus(); } }, own ? el("span", { translate: ["Data", "Documents", "Apps and maps", "App & Map", "Sites"].includes(label) ? null : "no" }, label === "App & Map" ? "Apps and maps" : label) : el("span", {}, label), " ", el("span.shN", {}, nf(n))));
      tabs.replaceChildren(tab("", "All", false, base.length), ...all.map(c => tab(c.key, c.label, true, base.filter(i => S.inCollection(i, c)).length)));
      const order = el("select", { id: "shSort", onchange: () => change({ sort: order.value }) }, el("option", { value: "" }, "Best match"), el("option", { value: "modified" }, "Last changed"), el("option", { value: "created" }, "Newest"), el("option", { value: "title" }, "Title"), el("option", { value: "numViews" }, "Most viewed"));
      order.value = now.sort;
      const types = S.counts(S.pick(got.items, { ...now, type: "" }, all), i => i.type, 40), tags = S.counts(S.pick(got.items, { ...now, tag: "" }, all), i => i.tags || [], 40);
      if (now.tag && !tags.some(([v]) => v === now.tag)) tags.push([now.tag, 0]);
      sides.replaceChildren(el("p", {}, el("label", { for: "shSort" }, "Sort by"), order), pickOne("Type", "type", types, v => tl(kindWords(v))), ...(tags.length ? [pickOne("Tag", "tag", tags, v => v)] : []),
        ...(now.type || now.tag || now.q || now.group ? [el("p", {}, el("button.shButton.quiet", { type: "button", onclick: () => { form.input.value = ""; if (now.group) { go({ search: {} }); return; } change({ q: "", type: "", tag: "", collection: "" }); form.input.focus(); } }, "Clear the search"))] : []));
      if (held >= 0) sides.querySelectorAll("select")[held]?.focus();
      said.textContent = found.length === 1 ? tl("1 result") : tl("{0} results", nf(found.length));
      if (got.total > got.items.length) said.textContent += " · " + tl("only the {0} last changed of {1} items were read", nf(got.items.length), nf(got.total));
      list.replaceChildren(...found.slice(0, shown).map(i => itemCard(i, "h2")));
      if (!found.length) list.replaceChildren(el("li.shNone", {}, got.items.length ? "Nothing matches. Try fewer words, or clear the filters." : "Nothing is in this site's catalog that you may read."));
      more.replaceChildren(...(found.length > shown ? [el("button.shButton.quiet", { type: "button", onclick: () => { const at = shown; shown += 20; draw(); list.children[at]?.querySelector("a")?.focus(); } }, "Show more")] : []));
    };
    form.addEventListener("submit", e => { e.stopImmediatePropagation(); e.preventDefault(); change({ q: form.input.value.trim() }); }, true);
    draw();
  }

  // ------------------------------------------------------------------------------------------------- an item's page

  const ROWS = 200000;
  async function drawItem(box, id, wantLayer) {
    const me = turn, inner = el("div.shInner", {}, el("p.stWait", {}, "Loading…"));
    add(box, inner);
    let item;
    try { item = await Dash.api(itemPath(id), { f: "json" }); }
    catch (e) { if (me !== turn) return; inner.replaceChildren(el("h1", { tabindex: "-1" }, "This item could not be opened"), el("p", {}, state.me && state.me.authenticated ? "It was deleted, or it is not shared with you." : "It was deleted, or it is not shared with everyone."), el("p", {}, el("a", { href: "#/search" }, "Back to the search"), state.me && state.me.authenticated ? null : [" · ", el("a", { href: signIn() }, "Sign in")])); arrive(); return; }
    if (me !== turn) return;
    title(item.title);
    const open = opens(item), family = S.familyOf(item.type), app = SELF_APPS.has(item.type), dl = `${itemPath(item.id)}/data`;
    const acts = el("p.shActs"), lead = el("div.shLead"), side = el("aside.shAbout", { "aria-label": t("About this item") });
    if (open) add(acts, el("a.shButton", { href: open, target: /^https?:/i.test(open) && hostOf(open) !== location.host ? "_blank" : null, rel: "noopener" }, app ? "Open" : "Open the page"));
    const words = theirs(el("div.shText"));
    words.innerHTML = window.GraticulaDashboard.sanitizeHtml(item.description || "");
    const fact = (name, value, own = false) => (value ? [el("dt", {}, name), own ? theirs(el("dd"), value) : el("dd", {}, value)] : null);
    const licence = theirs(el("dd.shText"));
    licence.innerHTML = window.GraticulaDashboard.sanitizeHtml(item.licenseInfo || "");
    add(side, el("h2", {}, "About"), el("dl", {}, fact("Type", el("span", {}, kindWords(item.type))), fact("Owner", item.owner, true), fact("Published", day(item.created)), fact("Last changed", day(item.modified)), fact("Views", item.numViews ? nf(item.numViews) : ""), fact("Credits", S.plain(item.accessInformation), true), licence.textContent.trim() ? [el("dt", {}, "Terms of use"), wire(licence)] : null,
      (item.tags || []).length ? [el("dt", {}, "Tags"), el("dd", {}, el("ul.shTags", {}, item.tags.map(g => el("li", {}, el("a", { href: S.fragment({ search: { tag: g } }) }, theirs(el("span"), g))))))] : null));
    inner.replaceChildren(el("p.shBack", {}, el("a", { href: "#/search" }, "Back to the search")), theirs(el("h1", { tabindex: "-1" }), item.title || item.id), item.snippet ? theirs(el("p.shSnippet.big"), S.plain(item.snippet)) : "", acts, el("div.shItemPage", {}, el("div", {}, lead, S.plain(item.description) ? [el("h2", {}, "Description"), wire(words)] : null), side));
    arrive();
    if (family === "document" || (family === "dataset" && !item.url)) {
      const file = el("button.shButton", { type: "button", onclick: () => take(file, async () => { const u = await Dash.fileUrl(dl, new Map()); if (!u) throw new Error(tl("its file could not be read")); save(u, item.name || item.title || "file"); }) }, "Download the file");
      if (item.type !== "Document Link") add(acts, file);
      if (item.type === "Image") { const img = el("img.shWholePicture", { alt: item.title || "" }); add(lead, img); fill(img, dl, () => img.remove()); }
      return;
    }
    const url = ownPath(item.url || "");
    if (url && /\/(Feature|Map)Server$/i.test(url)) await drawLayers(lead, side, acts, url, item, wantLayer, me);
    else if (url && /\/ImageServer$/i.test(url)) { add(acts, viewer(url)); preview(lead, url, item.title); api(side, url); }
    else if (item.type === "Web Map") { const b = el("div.shFrame", {}, mapBox(item.id, item.title, true)); add(lead, b); }
    else if (url) { add(acts, viewer(url)); api(side, url); }
    else if (item.url && /^https?:/i.test(item.url) && !open) add(acts, el("a.shButton.quiet", { href: item.url, target: "_blank", rel: "noopener noreferrer" }, "Open its address"));
  }
  const SELF_APPS = new Set(Object.keys(APPS));
  const serviceOf = url => { const m = /^\/rest\/services\/(.+)\/(\w+)Server(?:\/\d+)?$/i.exec(url); return m ? { name: decode(m[1]), face: m[2] + "Server" } : null; };
  const viewer = url => { const s = serviceOf(url); return s ? el("a.shButton.quiet", { href: `/studio/webmap.html?${/^(Image|VectorTile|Map)Server$/i.test(s.face) ? `face=${s.face.toLowerCase()}&` : ""}service=${encodeURIComponent(s.name)}`, target: "_blank", rel: "noopener" }, "Open in Map Viewer") : null; };
  const api = (side, url) => add(side, el("h2", {}, "For developers"), el("p", {}, el("a", { href: url, target: "_blank", rel: "noopener" }, "The service's address"), " · ", el("a", { href: `${url}?f=pjson`, target: "_blank", rel: "noopener", translate: "no" }, "JSON")));

  /** One layer, or a picture service, on a map of its own. */
  function preview(box, url, name, info = null) {
    const G = window.Graticula, target = el("div.shPreview.dbMap", { role: "region", "aria-label": tl("Map of {0}", name || ""), tabindex: "0" }), says = el("p.shNone", { role: "status" });
    add(box, target, says);
    const map = new ol.Map({ target, layers: [G.osmLayer(ol)], view: new ol.View({ center: [0, 0], zoom: 1 }), controls: ol.control.defaults.defaults({ rotate: false }) });
    for (const [sel, label] of [[".ol-zoom-in", "Zoom in"], [".ol-zoom-out", "Zoom out"], [".ol-attribution button", "Map credits"]]) for (const b of target.querySelectorAll(sel)) { b.setAttribute("aria-label", label); b.title = label; }
    for (const i of map.getInteractions().getArray().slice()) if (i instanceof ol.interaction.MouseWheelZoom) { map.removeInteraction(i); map.addInteraction(new ol.interaction.MouseWheelZoom({ condition: e => e.originalEvent.ctrlKey || e.originalEvent.metaKey })); }
    new ResizeObserver(() => map.updateSize()).observe(target);
    (info ? Promise.resolve(info) : Dash.api(url, { f: "json" })).then(about => {
      const extent = G.mercatorExtent(ol, about.fullExtent || about.extent);
      map.updateSize();
      if (extent && !ol.extent.isEmpty(extent) && extent.every(Number.isFinite)) map.getView().fit(extent, { padding: [24, 24, 24, 24], maxZoom: 17 });
      if (/\/ImageServer$/i.test(url)) { map.addLayer(G.imageLayer(ol, { kind: "imagery", url, fetchFn: (u, o) => Dash.tileBytes(u, o) }).layer); return; }
      const source = G.featureSource(ol, { url, readJson: u => Dash.api(u), idField: about.objectIdField || "objectid", fields: ["*"], onError: e => { says.textContent = why(e); } });
      map.addLayer(new ol.layer.Vector({ source, zIndex: 2, style: G.rendererLook(ol, about.drawingInfo, "#1f5fa8").style }));
    }).catch(e => { says.textContent = why(e); });
    return map;
  }

  async function drawLayers(lead, side, acts, url, item, wantLayer, me) {
    let about;
    try { about = await Dash.api(url, { f: "json" }); } catch (e) { add(lead, instead(why(e))); return; }
    if (me !== turn) return;
    const all = [...(about.layers || []).filter(l => !(l.subLayerIds || []).length), ...(about.tables || [])], view = el("div");
    add(acts, viewer(url));
    api(side, url);
    if (!all.length) return;
    let at = all.find(l => l.id === wantLayer) || all[0];
    if (all.length > 1) {
      const s = el("select", { id: "shLayer", onchange: () => { at = all.find(l => String(l.id) === s.value); history.replaceState(history.state, "", S.fragment({ item: item.id, layer: at.id })); show(); } }, all.map(l => { const o = el("option", { value: l.id, translate: "no" }); o.textContent = l.name; return o; }));
      s.value = String(at.id);
      add(lead, el("p.shLayer", {}, el("label", { for: "shLayer" }, "Layer"), s));
    }
    add(lead, view);
    let turnOf = 0;
    const show = async () => {
      const mine = ++turnOf, path = `${url}/${at.id}`;
      view.replaceChildren(el("p.stWait", {}, "Loading…"));
      let info, count = null;
      try { info = await Dash.layerInfoOf(path); count = (await Dash.api(`${path}/query`, { f: "json", where: "1=1", returnCountOnly: true })).count; } catch (e) { if (mine === turnOf) view.replaceChildren(instead(why(e))); return; }
      if (mine !== turnOf || me !== turn) return;
      view.replaceChildren();
      if (info.geometryType) preview(view, path, at.name, info);
      add(view, el("p.shMeta", {}, count === 1 ? tl("1 record") : tl("{0} records", nf(count || 0))), downloads(path, info, at, item, url));
      table(view, path, info);
      add(view, el("details.stData", {}, el("summary", {}, "Fields"), el("div.stTable", { tabindex: "0", role: "region", "aria-label": t("Fields") }, el("table", {}, el("thead", {}, el("tr", {}, ["Name", "Label", "Type"].map(x => el("th", { scope: "col" }, x)))), el("tbody", {}, (info.fields || []).map(f => el("tr", {}, theirs(el("th", { scope: "row" }), f.name), theirs(el("td"), f.alias || ""), el("td", {}, { esriFieldTypeOID: "Record number", esriFieldTypeString: "Text", esriFieldTypeInteger: "Whole number", esriFieldTypeSmallInteger: "Whole number", esriFieldTypeBigInteger: "Whole number", esriFieldTypeDouble: "Number", esriFieldTypeSingle: "Number", esriFieldTypeDate: "Date", esriFieldTypeDateOnly: "Date", esriFieldTypeTimeOnly: "Time", esriFieldTypeGlobalID: "Global ID", esriFieldTypeGUID: "GUID" }[f.type] || f.type))))))));
    };
    await show();
  }

  /** Twenty records at a time, as text. */
  function table(box, path, info) {
    const fields = (info.fields || []).filter(f => !/Geometry|Blob|Raster|XML/.test(f.type)), oid = info.objectIdField || "OBJECTID", head = el("h2", {}, "Table"), body = el("tbody"), says = el("p.shMeta", { role: "status" }), size = 20;
    const wrap = el("div.stTable.shTable", { tabindex: "0", role: "region", "aria-label": t("Table") }, el("table", {}, el("thead", {}, el("tr", {}, fields.map(f => theirs(el("th", { scope: "col" }), f.alias || f.name)))), body));
    const cell = (f, v) => (v === null || v === undefined ? "" : /TypeDate$/.test(f.type) ? new Date(v).toLocaleString(lang()) : typeof v === "number" && !/OID/.test(f.type) && !(f.domain && f.domain.codedValues) ? nf(v, { maximumFractionDigits: 6, useGrouping: !/Integer/.test(f.type) }) : ((f.domain && f.domain.codedValues) || []).find(c => c.code === v)?.name ?? String(v));
    let at = 0;
    const step = async by => {
      at = Math.max(0, at + by);
      try {
        const got = await Dash.api(`${path}/query`, { f: "json", where: "1=1", outFields: "*", returnGeometry: false, orderByFields: oid, resultOffset: at, resultRecordCount: size }), rows = got.features || [];
        body.replaceChildren(...rows.map(r => el("tr", {}, fields.map(f => theirs(el("td"), cell(f, (r.attributes || {})[f.name]))))));
        says.textContent = rows.length ? tl("Records {0} to {1}", nf(at + 1), nf(at + rows.length)) : tl("No records.");
        before.setAttribute("aria-disabled", String(at === 0)); after.setAttribute("aria-disabled", String(!got.exceededTransferLimit));
      } catch (e) { says.textContent = why(e); }
    };
    const press = by => e => { if (e.currentTarget.getAttribute("aria-disabled") !== "true") step(by); };
    const before = el("button.shButton.quiet", { type: "button", onclick: press(-size) }, "Previous"), after = el("button.shButton.quiet", { type: "button", onclick: press(size) }, "Next");
    add(box, head, wrap, el("p.shPager", {}, before, after, says));
    step(0);
  }

  function save(url, name) { const a = el("a", { href: url, download: name }); document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(url), 60000); }
  /** One download at a time from a button, which says how it goes in the line beside it. */
  async function take(button, fn, says = null) {
    if (button.getAttribute("aria-disabled") === "true") return;
    button.setAttribute("aria-disabled", "true");
    try { await fn(); if (says) says.textContent = tl("Downloaded."); } catch (e) { const words = tl("It was not downloaded: {0}", String(e.message || e).replace(/\.+$/, "")); if (says) says.textContent = words; else heard(words); }
    button.removeAttribute("aria-disabled");
  }

  /**
   * What a reader may take. CSV and GeoJSON are written here from the same questions the table and the map ask, so they are
   * everybody's who may read the layer; the other formats are the server's exports, for whom the service offers them to.
   */
  function downloads(path, info, layer, item, url) {
    const says = el("p.shMeta", { role: "status" }), row = el("p.shPager"), file = `${S.slug(item.title) || "data"}${item.title === layer.name ? "" : "-" + S.slug(layer.name)}`, small = `${path}/query`;
    let stop = false;
    const read = async each => {
      stop = false;
      let at = 0;
      for (;;) {
        const got = await Dash.api(small, { f: "geojson", where: "1=1", outFields: "*", returnGeometry: !!info.geometryType, orderByFields: info.objectIdField || "OBJECTID", resultOffset: at, resultRecordCount: Math.min(2000, info.maxRecordCount || 2000) }), rows = got.features || [];
        each(rows);
        at += rows.length;
        says.textContent = tl("{0} records read…", nf(at));
        if (stop) throw new Error(tl("it was stopped"));
        if (!rows.length || !(got.exceededTransferLimit || (got.properties || {}).exceededTransferLimit)) return;
        if (at >= ROWS) throw new Error(tl("this layer is larger than {0} records. Use its service, or ask its owner for a file", nf(ROWS)));
      }
    };
    const parts = [];
    const geojson = el("button.shButton", { type: "button", onclick: () => take(geojson, async () => { parts.length = 0; await read(rows => { for (const r of rows) parts.push((parts.length ? ",\n" : "") + JSON.stringify(r)); }); save(URL.createObjectURL(new Blob(['{"type":"FeatureCollection","features":[\n', ...parts, "\n]}"], { type: "application/geo+json" })), `${file}.geojson`); parts.length = 0; }, says) }, "GeoJSON");
    const quote = v => { let s = v === null || v === undefined ? "" : typeof v === "object" ? JSON.stringify(v) : String(v); if (/^[=+\-@\t\r]/.test(s) && !/^[-+]?[\d.]/.test(s)) s = "'" + s; return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
    const csv = el("button.shButton", { type: "button", onclick: () => take(csv, async () => {
      const fields = (info.fields || []).filter(f => !/Geometry|Blob|Raster|XML/.test(f.type)).map(f => f.name), point = info.geometryType === "esriGeometryPoint", lines = [[...(point ? ["x", "y"] : []), ...fields].map(quote).join(",")];
      await read(rows => { for (const r of rows) lines.push([...(point ? ((r.geometry || {}).coordinates || ["", ""]).slice(0, 2) : []), ...fields.map(f => (r.properties || {})[f])].map(quote).join(",")); });
      save(URL.createObjectURL(new Blob(["\ufeff", lines.join("\r\n")], { type: "text/csv" })), `${file}.csv`);
    }, says) }, "CSV");
    add(row, csv, info.geometryType ? geojson : null);
    if (state.me && state.me.authenticated) offered(row, says, url, layer, file);
    window.addEventListener("hashchange", () => { stop = true; }, { once: true });
    return el("div", {}, el("h2", {}, "Download"), row, says);
  }
  const NAMES = { gpkg: ["GeoPackage", "gpkg"], shapefile: ["Shapefile", "zip"], xlsx: ["Excel", "xlsx"], fgdb: ["File geodatabase", "zip"], kml: ["KML", "kml"] };
  async function offered(row, says, url, layer, file) {
    const s = serviceOf(url);
    if (!s) return;
    const at = s.name.lastIndexOf("/"), base = `/admin/services/${encodeURIComponent(at < 0 ? s.name : s.name.slice(at + 1))}/data-exports`, folder = at < 0 ? "" : `?folder=${encodeURIComponent(s.name.slice(0, at))}`;
    let got;
    try { got = await Dash.api(base + folder); } catch { return; }
    const one = (got.layers || []).find(l => l.id === layer.id);
    if (!one || !one.mayExport) return;
    for (const format of (got.formats || []).filter(f => NAMES[f] && (f !== "shapefile" && f !== "kml" || one.geometryType))) {
      const [name, ext] = NAMES[format];
      const b = el("button.shButton.quiet", { type: "button", translate: format === "fgdb" ? null : "no", onclick: () => take(b, async () => {
        says.textContent = tl("The file is being written…");
        const made = await (await send(base + folder, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ format, layers: [layer.id] }) })).json();
        for (let i = 0; i < 600; i++) {
          const now = await Dash.api(`${base}/${made.id}${folder}`);
          if (/^(succeeded|done|completed)$/i.test(now.status || now.state || "")) { const blob = await (await send(`${base}/${made.id}/download${folder}`)).blob(); save(URL.createObjectURL(blob), now.fileName || `${file}.${ext}`); return; }
          if (/^(failed|cancelled|canceled)$/i.test(now.status || now.state || "")) throw new Error(now.error || now.message || tl("the file could not be written"));
          await new Promise(r => setTimeout(r, 1000));
        }
        throw new Error(tl("it took too long"));
      }, says) }, name);
      add(row, b);
    }
  }
  async function send(url, o = {}) {
    const headers = { Accept: "application/json", ...(o.headers || {}) };
    let token = null;
    try { token = sessionStorage.getItem("gis-token"); } catch { /* private mode */ }
    if (token) headers.Authorization = "Bearer " + token;
    const r = await fetch(url, { ...o, headers, credentials: "same-origin" });
    if (!r.ok) { const e = await r.json().catch(() => null); throw new Error((e && ((e.error && e.error.message) || e.message)) || String(r.status)); }
    return r;
  }

  // ------------------------------------------------------------------------------------------------- places

  function title(name) { const site = siteItem(); document.title = [name, site && site.title !== name ? site.title : "", "Graticula"].filter(Boolean).join(" · "); }
  let first = true;
  /** The place is on the page: its heading takes the focus, unless the page has only just opened. */
  function arrive() {
    here();
    if (first) { first = false; return; }
    window.scrollTo(0, 0);
    const head = $("stMain").querySelector("h1");
    if (head) { if (!head.hasAttribute("tabindex")) head.tabIndex = -1; head.focus({ preventScroll: true }); } else $("stMain").focus({ preventScroll: true });
  }
  function go(to) { const f = S.fragment(to); if (location.hash === f) draw(); else location.hash = f; }

  const pageCache = new Map();
  const readData = async id => { const d = await Dash.api(`${itemPath(id)}/data`, { f: "json" }); if (!S.readable(d)) throw Object.assign(new Error("not a page"), { status: 404 }); return d; };
  /** A page of the site by its address, or by its item's id. */
  async function pageOf(name) {
    const all = S.pagesOf(siteData()), want = name.toLowerCase(), one = all.find(p => p.slug.toLowerCase() === want || p.id.toLowerCase() === want) || (/^[0-9a-f]{32}$/i.test(name) ? { id: name } : null);
    if (!one) throw Object.assign(new Error("no such page"), { status: 404 });
    if (!pageCache.has(one.id)) pageCache.set(one.id, Promise.all([Dash.api(itemPath(one.id), { f: "json" }), readData(one.id)]).then(([item, data]) => ({ item, data })).catch(e => { pageCache.delete(one.id); throw e; }));
    return pageCache.get(one.id);
  }

  async function draw() {
    const me = ++turn, main = $("stMain"), box = el("div.shPlace");
    state.place = state.designing ? { home: true } : S.placeOf(location.hash);
    pool = null;
    if (state.designing) { pool = new Map(); for (const e of main.querySelectorAll("[data-card]")) { const k = drawnFrom.get(e); if (k) pool.set(k, [...(pool.get(k) || []), e]); } }
    // Its maps are let go: a place left is not drawn behind the one shown.
    else for (const id of [...Dash.state.maps.keys()]) Dash.dropMap(id);
    main.replaceChildren(box);
    say("");
    const p = state.place;
    if (p.search && siteData()) { title(tl("Search")); drawSearch(box, p.search); arrive(); return; }
    if (p.item) { await drawItem(box, p.item, p.layer); return; }
    let item = state.item, data = state.data;
    if (p.page && siteData()) {
      add(box, el("p.stWait", {}, "Loading…"));
      try { ({ item, data } = await pageOf(p.page)); }
      catch (e) { if (me !== turn) return; box.replaceChildren(el("div.shInner", {}, el("h1", { tabindex: "-1" }, "This page could not be opened"), el("p", {}, "It was taken off the site, or it is not shared with you."), el("p", {}, el("a", { href: "#/" }, "Go to the home page")))); title(tl("This page could not be opened")); arrive(); return; }
      if (me !== turn) return;
      box.replaceChildren();
    } else if (state.kind === "page" && p.home && !state.designing && state.site && location.hash === "#/") { item = state.site.item; data = state.site.data; }
    title(item.title);
    state.page = { item, data };
    drawSections(box, data, item);
    if (state.designing) for (const [id, host] of hosts) if (!host.isConnected) { hosts.delete(id); if (Dash.state.maps.has(id)) Dash.dropMap(id); }
    if (!box.querySelector("h1")) box.prepend(theirs(el("h1.vh"), item.title || ""));
    if (!state.designing) arrive();
    if (typeof state.onDrawn === "function") state.onDrawn();
  }
  function render() { paint(); drawHead(); drawFoot(); const y = scrollY; const done = draw(); if (state.designing) window.scrollTo(0, y); return done; }

  // ------------------------------------------------------------------------------------------------- start

  async function start() {
    if (FRAMED || QUERY.get("embed") === "true") document.body.classList.add("framed");
    try { state.me = await Dash.api("/rest/whoami"); } catch { state.me = null; }
    const on = !!(state.me && state.me.authenticated);
    if (on) await Dash.exchangeSession();
    let id = (QUERY.get("id") || "").trim(), name = (QUERY.get("site") || "").trim();
    // Enterprise's own address: /apps/sites/#/{name}/pages/{address}. The name moves into the query, the place stays.
    if (!id && !name) { const m = /^#\/([^/?]+)(\/.*)?$/.exec(location.hash); if (m) { name = decode(m[1]); history.replaceState(null, "", `/studio/site.html?site=${encodeURIComponent(name)}#${m[2] || "/"}`); } }
    if (!id && name) try { id = (await Dash.api(`/studio/sites/${encodeURIComponent(name)}.json`)).id; } catch (e) { say(""); Dash.closed(Dash.closedFor(e, state.me), $("stMain")); return; }
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(id)) { say(t("This page opens a site: its address needs the site's name, as in /sites/open-data."), true); return; }
    try { state.item = await Dash.api(itemPath(id), { f: "json" }); }
    catch (e) { say(""); Dash.closed(Dash.closedFor(e, state.me), $("stMain")); return; }
    if (!S.isSite(state.item.type) && !S.isPage(state.item.type)) { say(t("This item is not a site or a page."), true); return; }
    state.kind = S.isPage(state.item.type) ? "page" : "site";
    const [sites, doc, self] = await Promise.all([Dash.api("/studio/content-origins.json").catch(() => null), on ? Dash.api(`/content/documents/${encodeURIComponent(id)}`).catch(() => null) : null, on ? Dash.api("/sharing/rest/community/self", { f: "json" }).catch(() => null) : null]);
    state.sites = (sites && sites.origins) || [];
    state.manages = !!(doc && doc.manages);
    state.groups = new Set(((self && self.groups) || []).map(g => g.id));
    Dash.embed({ item: state.item, raw: { version: 1, desktopView: { widgets: [] } }, me: state.me, manages: state.manages });

    let published = null, draft = null;
    try { published = await readData(id); } catch { /* never published, or not a layout */ }
    state.published = published;
    const editing = EDITING() && state.manages;
    if (state.manages && (editing || QUERY.get("draft") === "true" || !published)) {
      let names = [];
      try { names = ((await Dash.api(`${itemPath(id)}/resources`, { f: "json", num: 100 })).resources || []).map(r => r.resource); } catch { /* no files */ }
      state.draftName = S.hasDraft(state.item.typeKeywords) || !published ? S.draftOf(names) : null;
      if (state.draftName) try { const d = await Dash.api(fileUrl(state.draftName)); if (S.readable(d)) draft = d; } catch { /* the published one is opened */ }
    }
    state.data = (editing || QUERY.get("draft") === "true" || !published) && draft ? draft : published;
    state.draft = state.data === draft && !!draft;
    if (!state.data && editing) state.data = S.blank(state.kind, state.item.title);
    if (!state.data) { say(t("This site has not been published yet."), true); return; }
    if (state.kind === "page") {
      // A page alone is drawn in its first site's frame, where that can be read.
      const of = (S.valuesOf(state.data).sites || []).map(s => (s && s.id) || s).filter(s => /^[A-Za-z0-9_-]{1,64}$/.test(s || ""));
      for (const s of of) { try { const [item, data] = await Promise.all([Dash.api(itemPath(s), { f: "json" }), readData(s)]); state.site = { item, data }; break; } catch { /* the next */ } }
    }
    $("shStudio").hidden = !on || editing || document.body.classList.contains("framed") || !state.manages;
    $("stItem").href = `/studio/item/${encodeURIComponent(id)}`;
    $("stItem").hidden = !state.manages;
    $("stEdit").textContent = state.kind === "page" ? "Edit page" : "Edit site";
    $("stEdit").href = `/studio/site.html?id=${encodeURIComponent(id)}#mode=edit`;
    $("stEdit").hidden = !state.manages;
    if (editing && window.GraticulaSiteBuilder) { state.designing = true; document.body.classList.add("designing"); window.GraticulaSiteBuilder.open(page); }
    await render();
    if (state.designing) window.GraticulaSiteBuilder.ready(); else if (state.draft) say(t("This is a draft: only those who may change it see it."));
    window.addEventListener("hashchange", () => { if (EDITING() !== state.designing && state.manages) { location.reload(); return; } if (!state.designing && (/^#\//.test(location.hash) || !location.hash)) draw(); });
  }

  const page = { state, el, add, theirs, t, tl, say, heard, render, svg, fileUrl, pictureOf, mayShow, ownPath, itemsOf, kindWords, thumb, isRtl, calm, layerPath, siteData, siteItem, wordsOf: () => $("stMain").innerText.trim(), get itemId() { return state.item.id; } };
  window.GraticulaSitePage = page;
  start();
})();
