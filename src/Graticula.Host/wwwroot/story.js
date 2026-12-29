/*
  Studio's story runtime — ADR-384. The page around story-core.js: it reads a StoryMap item, and draws a story, a briefing,
  a collection or a frame from its document. Maps are the dashboard runtime's, drawn when they come near the screen.
  Everything is inside one function, leaving one global (GraticulaStoryPage) for the builder.
*/
(function () {
  "use strict";

  const S = window.GraticulaStory;
  const Dash = window.GraticulaDashboardPage;
  const Charts = window.GraticulaCharts;
  const $ = id => document.getElementById(id);
  const h = S.esc;
  // English, filled in; i18n.js translates what reaches the page, patterns included, as on every Studio page.
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  const QUERY = new URLSearchParams(location.search);
  const ITEM_ID = (QUERY.get("id") || "").trim();
  const WANT_DRAFT = QUERY.get("draft") === "true";
  const EDITING = () => /(?:^|[#&])mode=edit(?:&|$)/.test(location.hash);
  const FRAMED = window.top !== window.self;
  const calm = () => window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const PHONE = window.matchMedia("(max-width: 760px)");

  const state = {
    item: null, doc: null, kind: null, draft: false, draftName: null, me: null, manages: false, designing: false, published: null,
    sites: [],            // the other sites whose pages and pictures may be shown here (ADR-384 §5.4)
    stages: new Map(),    // a sidecar's id → its stage, for the buttons that act on it
    boxes: new Map(),     // a map block's id → what `mapBox` made
    deck: null,           // a briefing's: { go, at, count }
    onDrawn: null,        // the builder's hook: the page was drawn again
    slide: 0,
  };
  let maps = 0;

  const say = (text, bad = false) => { const p = $("stSays"); p.textContent = text; p.hidden = !text; p.classList.toggle("bad", !!bad); };
  const heard = text => { const p = $("stHeard"); p.textContent = ""; setTimeout(() => { p.textContent = text; }, 30); };

  /** An element: its class (or `tag.class`), attributes, and children as nodes or text. */
  function el(name, attrs = {}, ...kids) {
    const [tag, ...classes] = name.split(".");
    const e = document.createElement(tag || "div");
    if (classes.length) e.className = classes.join(" ");
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === "html") e.innerHTML = v; else if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v === true ? "" : v);
    }
    e.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
    return e;
  }
  /** Children put in a box, those that are nothing left out: `append` itself writes "null". */
  const add = (box, ...kids) => box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
  /** What the author wrote: left as written by the page's translation, and read in its own direction. */
  const theirs = (e, html) => { e.setAttribute("translate", "no"); e.dir = "auto"; if (html !== undefined) e.innerHTML = html; return e; };
  /** A sentence in the page's language, for where it stands beside an author's words the translation leaves alone. */
  const tn = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s) : s);
  const D = id => S.dataOf(S.nodeOf(state.doc, id));
  const C = id => S.configOf(S.nodeOf(state.doc, id));
  const typeOf = id => (S.nodeOf(state.doc, id) || {}).type;

  // --------------------------------------------------------------------------------------------- files and other sites

  const fileUrl = (name, item = ITEM_ID) => `/sharing/rest/content/items/${encodeURIComponent(item)}/resources/${String(name).split("/").map(encodeURIComponent).join("/")}`;
  const files = new Map();
  /** A file of the item as a blob's address, read with this tab's token. */
  const blobOf = name => {
    if (!files.has(name)) files.set(name, Dash.fileUrl(fileUrl(name), new Map()));
    return files.get(name);
  };

  /** Whether another site may be shown here: on the administrator's list, by the rule the browser's policy reads it by. */
  const mayShow = url => window.GraticulaDashboard.siteAllowed(state.sites, url, location.href);
  const hostOf = url => { try { return new URL(url, location.href).host; } catch { return ""; } };

  /**
   * A picture, a video or a sound given its file: by its own address, so that a video is played as it arrives, and read
   * with this tab's token where the address alone is refused — a tab signed in by token has no cookie to send.
   */
  let byToken = false;  // whether this tab's files are read by token: found out once, not refused once per picture
  function fill(e, media, failed) {
    if (!media) { failed(t("Its file is missing.")); return e; }
    if (media.url) {
      if (!mayShow(media.url)) { failed(null, media.url); return e; }
      e.addEventListener("error", () => failed(t("It could not be read from {0}.", hostOf(media.url))), { once: true });
      e.src = media.url;
      return e;
    }
    const read = async () => {
      const url = await blobOf(media.resource);
      if (!url) { failed(t("Its file could not be read.")); return; }
      byToken = true;
      e.addEventListener("error", () => failed(t("Its file could not be read.")), { once: true });
      e.src = url;
    };
    if (byToken) { read(); return e; }
    e.addEventListener("error", read, { once: true });
    e.src = fileUrl(media.resource);
    return e;
  }

  /** What stands where an item has no picture of its own: its kind, drawn. */
  const MARKS = {
    map: '<path d="M3 6l6-2.5 6 2.5 6-2.5V18l-6 2.5L9 18l-6 2.5zM9 3.5V18M15 6v14.5"/>', scene: '<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9"/>',
    story: '<path d="M12 6.5C10 5 7 4.5 3.5 4.5v13.5c3.5 0 6.5.5 8.5 2 2-1.5 5-2 8.5-2V4.5C17 4.5 14 5 12 6.5zM12 6.5V20"/>', dashboard: '<path d="M3.5 4.5h17v15h-17zM3.5 9.5h17M10 9.5v10"/>',
    form: '<path d="M6 3.5h12v17H6zM9 8h6M9 12h6M9 16h3"/>', file: '<path d="M6 3.5h8l4 4v13H6zM14 3.5v4h4"/>', image: '<path d="M3.5 5h17v14h-17zM3.5 16l5-5 4 4 3-3 5 5M15 9h.01"/>', page: '<path d="M3.5 5h17v14h-17zM3.5 9h17M6 7h.01"/>',
  };
  const typeMark = type => `<svg class="stMarkOf" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${MARKS[/Scene/.test(type) ? "scene" : /Map$/.test(type) ? (type === "StoryMap" ? "story" : "map") : type === "Dashboard" ? "dashboard" : type === "Form" ? "form" : type === "file-item" ? "file" : type === "image" ? "image" : "page"]}</svg>`;

  /** What stands where a file or a page cannot be shown: why, and the way to it. */
  function instead(what, url = null, link = "Open it in a new tab") {
    const p = el("p.stInstead", {}, el("span", {}, what));
    if (url) add(p, " ", el("a", { href: url, target: "_blank", rel: "noopener noreferrer" }, link), hostOf(url) && hostOf(url) !== location.host ? el("bdi.stHost", { translate: "no" }, hostOf(url)) : "");
    return p;
  }

  // --------------------------------------------------------------------------------------------- drawing one block

  const DRAW = {};
  /** Those of some blocks a reader is shown: the ones with something in them; an author sees them all. */
  const full = ids => (state.designing ? ids : ids.filter(k => !S.bare(state.doc, k)));
  /** The kinds that hold no words of the reader's size: drawn wide where the author says so. */
  const SIZED = new Set(["image", "video", "audio", "webmap", "expressmap", "embed", "swipe", "gallery", "grid", "chart", "image360", "pictograph", "word-cloud", "table", "timeline", "tour", "mobile-package"]);
  const kept = new Map();

  /** A block's element. While a story is built, one whose content has not changed is the one drawn before: its map stays. */
  function block(id, place = "flow") {
    const n = S.nodeOf(state.doc, id);
    // What its author never filled is nothing to a reader; while the story is built it says what it waits for.
    if (!n || (!state.designing && S.bare(state.doc, id))) return el("span", { hidden: true });
    let mark = null;
    if (state.designing) {
      mark = place + JSON.stringify([...S.reach(state.doc, id)].map(k => [k, state.doc.nodes[k], S.dataOf(state.doc.nodes[k]).map && S.resourceOf(state.doc, state.doc.nodes[k].data.map)]));
      const was = kept.get(id);
      if (was && was.mark === mark) return was.e;
    }
    let e;
    try { e = DRAW[n.type] ? DRAW[n.type](id, n, place) : null; }
    catch (error) { e = instead(t("This block could not be drawn: {0}", error.message || "")); console.error(error); }
    if (!e) e = instead(t("Studio cannot show this block yet."));
    e.classList.add("stBlock", `is-${n.type}`);
    e.dataset.node = id;
    if (!e.id) e.id = `ref-${id}`;
    const size = S.configOf(n).size;
    if (place === "flow" && SIZED.has(n.type)) e.classList.add(size === "full" ? "full" : size === "float" ? "float" : size === "standard" || size === "small" ? "standard" : "wide");
    if (size === "float" && /right|end/.test(S.configOf(n).floatAlignment || S.dataOf(n).floatAlignment || "")) e.classList.add("end");
    if (mark) kept.set(id, { mark, e });
    return e;
  }

  const TEXT = { h2: "h2", h3: "h3", h4: "h4", quote: "blockquote", "bullet-list": "ul", "numbered-list": "ol", paragraph: "p", "large-paragraph": "p" };
  DRAW.text = (id, n, place) => {
    const d = S.dataOf(n);
    const kind = TEXT[d.type] ? d.type : "paragraph";
    const e = theirs(el(TEXT[kind]), textHtml(d.text));
    e.classList.add("stText", `t-${kind}`);
    if (/^(start|center|end)$/.test(d.textAlignment || "")) e.classList.add(`al-${d.textAlignment}`);
    if (/^(small|medium|large|xlarge)$/.test(d.textSize || "")) e.classList.add(`sz-${d.textSize}`);
    if (!S.plain(d.text) && !state.designing) e.hidden = true;
    if (kind === "quote" && S.plain(d.attribution)) add(e, el("footer", {}, theirs(el("cite"), textHtml(d.attribution))));
    wireActions(e, id);
    guard(e);
    return e;
  };
  const textHtml = v => S.words(v);

  /** Colours an author chose for another background are moved until they read on this one. */
  function guard(root) {
    const paper = getComputedStyle(document.documentElement).getPropertyValue("--st-paper").trim() || "#ffffff";
    for (const e of root.querySelectorAll(".smc[data-colour]")) {
      const c = S.hex6(e.dataset.colour);
      if (c && !e.closest(".stOnDark")) e.style.color = S.readable(c, paper);
    }
  }

  const captionOf = d => {
    const c = S.plain(d.caption), a = S.plain(d.attribution);
    if (!c && !a) return null;
    return el("figcaption", {}, c ? theirs(el("span.stCaption"), textHtml(String(d.caption).replace(/^<p>|<\/p>$/g, ""))) : null, a ? theirs(el("span.stCredit"), textHtml(d.attribution)) : null);
  };

  DRAW.image = (id, n, place) => {
    const d = S.dataOf(n), media = S.mediaOf(state.doc, d.expressImage && S.mediaOf(state.doc, d.expressImage) ? d.expressImage : d.image);
    const fig = el("figure.stFigure");
    if (!d.image && state.designing) { add(fig, el("p.stEmpty", {}, "No picture chosen yet.")); return fig; }
    const alt = S.plain(d.alt);
    const img = el("img", { alt, loading: "lazy", decoding: "async" });
    if (media && media.width && media.height) { img.width = media.width; img.height = media.height; }
    // Placed to fill its area, it is cut around the point its author chose; else it is whole.
    const p = d.placement && d.placement.type === "fill" ? d.placement.fill || {} : null;
    if (p || place === "stage") { img.classList.add("fills"); if (p && Number.isFinite(p.x) && Number.isFinite(p.y)) img.style.objectPosition = `${Math.round(p.x * 100)}% ${Math.round(p.y * 100)}%`; }
    if (d.placement && d.placement.type === "fit") img.classList.add("fits");
    fill(img, media, (why, url) => { const s = instead(why || t("This picture is on another site."), url); if (alt) s.prepend(el("bdi", { translate: "no" }, alt), " "); (img.closest("button,a") || img).replaceWith(s); });
    const link = S.safeHref(d.link);
    if (link) add(fig, anchor(link, img, alt || t("Open the picture's link")));
    else if (d.isExpandable !== false && place !== "stage" && !state.designing) add(fig, el("button.stExpand", { type: "button", "aria-label": alt ? null : t("Open the picture larger"), onclick: e => lightbox(id, e.currentTarget) }, img));
    else add(fig, img);
    if (place === "stage" && alt) img.setAttribute("aria-label", alt);
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    return fig;
  };

  /** A link: another site's in a new tab, a block of this story as a jump to it. */
  function anchor(href, inside, label = null) {
    const own = href.startsWith("#");
    const a = el("a", { href, ...(own ? {} : { target: "_blank", rel: "noopener noreferrer" }), "aria-label": label }, inside);
    return a;
  }

  /** A picture as large as the screen allows, with the others of its gallery one key away. */
  function lightbox(id, from) {
    const gallery = Object.entries(state.doc.nodes).find(([, n]) => (n.type === "gallery" || n.type === "carousel") && (n.children || []).includes(id));
    const all = gallery ? gallery[1].children.filter(k => typeOf(k) === "image") : [id];
    let at = Math.max(0, all.indexOf(id));
    const frame = el("div.stBoxFrame"), words = el("p.stBoxWords", { "aria-live": "polite" });
    const box = el("dialog.stBox", { "aria-label": t("Picture") });
    const show = () => {
      const d = D(all[at]);
      const img = el("img", { alt: S.plain(d.alt) });
      fill(img, S.mediaOf(state.doc, d.expressImage || d.image) || S.mediaOf(state.doc, d.image), why => img.replaceWith(instead(why || t("Its file could not be read."))));
      frame.replaceChildren(img);
      const said = [S.plain(d.caption), S.plain(d.attribution)].filter(Boolean).join(" — ");
      words.replaceChildren(...(all.length > 1 ? [el("span", {}, t("Picture {0} of {1}", at + 1, all.length))] : []), ...(said ? [theirs(el("span"), h(said))] : []));
    };
    const step = by => { at = (at + by + all.length) % all.length; show(); };
    add(box, el("div.stBoxBar", {}, words, ...(all.length > 1 ? [el("button", { type: "button", onclick: () => step(-1) }, "Previous"), el("button", { type: "button", onclick: () => step(1) }, "Next")] : []),
      el("button", { type: "button", onclick: () => box.close() }, "Close")), frame);
    box.addEventListener("keydown", e => { if (all.length < 2) return; if (e.key === "ArrowRight") step(isRtl() ? -1 : 1); if (e.key === "ArrowLeft") step(isRtl() ? 1 : -1); });
    box.addEventListener("click", e => { if (e.target === box) box.close(); });
    box.addEventListener("close", () => { box.remove(); if (from && from.isConnected) from.focus(); });
    document.body.append(box);
    show();
    box.showModal();
  }
  const isRtl = () => document.documentElement.dir === "rtl";

  DRAW.video = (id, n, place) => {
    const d = S.dataOf(n), fig = el("figure.stFigure");
    // A background video is decoration: silent, over and over, and still for a reader who asked for less motion.
    const back = d.type === "background" || (d.autoplay === true && d.hasControls === false);
    const v = el("video", { controls: !back || calm(), playsinline: true, preload: "metadata", loop: back || d.loop === true, "aria-label": S.plain(d.alt) || S.plain(d.caption) || t("Video") });
    if (back || d.autoplay === true) v.muted = true;
    if ((back || d.autoplay === true) && !calm()) near(v, on => { if (on) v.play().catch(() => {}); else v.pause(); }, false);
    fill(v, S.mediaOf(state.doc, d.video), (why, url) => v.replaceWith(instead(why || t("This video is on another site."), url)));
    add(fig, v);
    // What moves on its own for more than five seconds can be stopped (WCAG 2.2.2).
    if (back && !calm()) add(fig, el("button.stPause", { type: "button", "aria-pressed": "false", onclick: e => { const stop = !v.paused; if (stop) v.pause(); else v.play().catch(() => {}); e.currentTarget.setAttribute("aria-pressed", String(stop)); } }, "Pause the video"));
    const caption = captionOf(d);
    if (caption && place !== "stage") add(fig, caption);
    return fig;
  };
  DRAW.audio = (id, n) => {
    const d = S.dataOf(n), fig = el("figure.stFigure.stAudio");
    const a = el("audio", { controls: true, preload: "metadata", loop: d.loop === true, "aria-label": S.plain(d.alt) || S.plain(d.caption) || t("Sound") });
    fill(a, S.mediaOf(state.doc, d.audio), (why, url) => a.replaceWith(instead(why || t("This sound is on another site."), url)));
    add(fig, a);
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    return fig;
  };

  DRAW.gallery = (id, n) => {
    const d = S.dataOf(n), fig = el("figure.stFigure");
    const grid = el(`div.stGallery.${d.galleryLayout === "filmstrip" ? "film" : d.galleryLayout === "jigsaw" ? "jigsaw" : "square"}`, { role: "group", "aria-label": S.plain(d.caption) || t("Gallery") });
    for (const c of full(S.childrenOf(state.doc, id))) add(grid, block(c, "gallery"));
    if (!grid.children.length) add(grid, el("p.stEmpty", {}, "No pictures yet."));
    if (d.galleryLayout === "filmstrip") grid.tabIndex = 0;
    add(fig, grid);
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    return fig;
  };

  /** Media one at a time, with buttons to the others. */
  DRAW.carousel = (id, n, place) => {
    const kids = full(S.childrenOf(state.doc, id));
    const box = el("div.stCarousel", { role: "group", "aria-label": t("Media") });
    if (!kids.length) { add(box, el("p.stEmpty", {}, "No media yet.")); return box; }
    const view = el("div.stCarouselView"), count = el("span", { "aria-live": "polite" });
    let at = 0;
    const show = () => { view.replaceChildren(block(kids[at], place === "stage" ? "stage" : "carousel")); count.textContent = t("{0} of {1}", at + 1, kids.length); };
    add(box, view);
    if (kids.length > 1) add(box, el("div.stPager", {}, el("button", { type: "button", onclick: () => { at = (at - 1 + kids.length) % kids.length; show(); } }, "Previous"), count, el("button", { type: "button", onclick: () => { at = (at + 1) % kids.length; show(); } }, "Next")));
    show();
    return box;
  };

  DRAW.separator = () => el("hr");
  DRAW.button = (id, n) => {
    const d = S.dataOf(n), href = S.safeHref(d.link), box = el("p.stButtonLine");
    const name = S.plain(d.text) || t("Open");
    if (href) { const a = anchor(href, S.plain(d.text) ? theirs(el("span"), h(name)) : name); a.classList.add("stButton"); add(box, a); }
    else if (state.designing) add(box, el("span.stButton.none", {}, S.plain(d.text) ? theirs(el("span"), h(name)) : "Button with no link yet"));
    return box;
  };
  DRAW["action-button"] = (id, n) => {
    const box = el("p.stButtonLine");
    add(box, el("button.stButton", { type: "button", onclick: e => act(S.actionsOf(state.doc, id)[0], e.currentTarget) }, S.plain(S.dataOf(n).text) ? theirs(el("span"), h(S.plain(S.dataOf(n).text))) : "Show"));
    return box;
  };

  /** The words marked with an action, and the buttons that carry one. */
  function wireActions(root, origin) {
    const all = S.actionsOf(state.doc, origin);
    for (const b of root.querySelectorAll("button.stAct")) {
      const a = all.find(x => x.id === b.dataset.action);
      if (!a) { b.replaceWith(...b.childNodes); continue; }
      b.addEventListener("click", () => act(a, b));
    }
  }

  function act(a, from) {
    if (!a || state.designing) return;
    if (a.event === "Briefing_ShowAttachment" || (a.event === "ImmersiveSlide_ReplaceMedia" && !stageOf(a.target))) {
      const id = a.data.attachment || a.data.media;
      if (!S.nodeOf(state.doc, id)) return;
      if (typeOf(id) === "image") { lightbox(id, from); return; }
      const box = el("dialog.stBox", { "aria-label": t("Attachment") }, el("div.stBoxBar", {}, el("p"), el("button", { type: "button", onclick: () => box.close() }, "Close")), el("div.stBoxFrame", {}, block(id, "carousel")));
      box.addEventListener("close", () => { box.remove(); kept.delete(id); from.focus(); });
      document.body.append(box);
      box.showModal();
      return;
    }
    if (a.event === "ImmersiveSlide_ReplaceMedia") { stageOf(a.target).replace(a.data.media); pressed(from); heard(t("The picture beside the text changed.")); return; }
    if (a.event === "WebMap_UpdateData") {
      const box = state.boxes.get(a.target);
      const view = a.data.mapData || a.data;
      if (box) { box.apply({ extent: view.extent || null, viewpoint: view.viewpoint || null, layers: Array.isArray(view.mapLayers) ? view.mapLayers : null }); pressed(from); heard(t("The map changed.")); if (!inSight(box.host)) box.host.scrollIntoView({ block: "center", behavior: calm() ? "auto" : "smooth" }); }
    }
  }
  const pressed = b => { const root = b.closest(".stPanel, .stArea, main"); for (const o of root ? root.querySelectorAll(".stAct[aria-pressed], .stButton[aria-pressed]") : []) o.removeAttribute("aria-pressed"); b.setAttribute("aria-pressed", "true"); };
  const inSight = e => { const r = e.getBoundingClientRect(); return r.bottom > 80 && r.top < innerHeight - 80; };
  const stageOf = id => state.stages.get(id) || [...state.stages.values()].find(s => s.holds(id)) || null;

  DRAW.table = (id, n) => {
    const d = S.dataOf(n), rows = Math.min(200, Number(d.numRows) || 0), cols = Math.min(50, Number(d.numColumns) || 0);
    const cell = (r, c) => ((d.cells || {})[r] || {})[c] || {};
    const make = (r, c) => {
      const head = d.shouldShowHeaderRow !== false && r === 0, side = d.shouldShowHeaderColumn === true && c === 0;
      const v = cell(r, c), e = theirs(el(head || side ? "th" : "td", head ? { scope: "col" } : side ? { scope: "row" } : {}), textHtml(v.value));
      if (/^(start|center|end)$/.test(v.textAlignment || "")) e.classList.add(`al-${v.textAlignment}`);
      return e;
    };
    const line = r => el("tr", {}, Array.from({ length: cols }, (_, c) => make(r, c)));
    const head = d.shouldShowHeaderRow !== false && rows > 0;
    const caption = S.plain(d.caption);
    const tbl = el("table", {}, caption ? theirs(el("caption"), h(caption)) : null, head ? el("thead", {}, line(0)) : null, el("tbody", {}, Array.from({ length: Math.max(0, rows - (head ? 1 : 0)) }, (_, i) => line(i + (head ? 1 : 0)))));
    const box = el("div.stTable", { tabindex: "0", role: "region", "aria-label": caption || t("Table") }, tbl);
    guard(box);
    return box;
  };

  DRAW.code = (id, n) => {
    const d = S.dataOf(n), text = String(d.content || "");
    const pre = el("pre", { tabindex: "0" });
    const code = el("code");
    if (d.lineNumbers) { code.className = "lined"; for (const l of text.split("\n")) add(code, el("span", {}, l + "\n")); } else code.textContent = text;
    add(pre, code);
    return el("div.stCode", { dir: "ltr", role: "region", "aria-label": t("Code") }, el("button", { type: "button", onclick: async e => { const b = e.currentTarget; try { await navigator.clipboard.writeText(text); b.textContent = "Copied"; setTimeout(() => { b.textContent = "Copy"; }, 2000); } catch { heard(t("The browser did not allow copying.")); } } }, "Copy"), pre);
  };

  DRAW["large-number"] = (id, n) => {
    const d = S.dataOf(n), box = el(`div.stNumber.al-${/^(start|center|end)$/.test(d.alignment) ? d.alignment : "center"}`);
    const big = theirs(el("p.big"), h(S.plain(d.title))), words = theirs(el("p"), textHtml(d.description));
    add(box, ...(d.descriptionPosition === "top" ? [words, big] : [big, words]));
    if (state.designing && !S.plain(d.title)) { big.removeAttribute("translate"); big.textContent = "0"; }
    return box;
  };

  DRAW.pictograph = (id, n) => {
    const d = S.dataOf(n), on = Math.min(400, Number(d.numActiveIcons) || 0), off = Math.min(400, Number(d.numInactiveIcons) || 0);
    const title = S.plain(d.title);
    const row = el("div.stPicto", { role: "img", "aria-label": t("{0} of {1}", on, on + off), style: `--per:${Math.max(1, Math.min(40, Number(d.iconsPerRow) || 10))}` });
    for (let i = 0; i < on + off; i++) add(row, el(i < on ? "i.on" : "i"));
    return el("figure.stFigure", {}, title ? theirs(el("p.stPictoTitle"), h(title)) : null, row, S.plain(d.legend) ? el("figcaption", {}, theirs(el("span"), h(S.plain(d.legend)))) : null);
  };

  /** A word cloud's words with their weights: the file's, whatever it calls them. */
  DRAW["word-cloud"] = (id, n) => {
    const box = el("figure.stFigure"), cloud = el("ul.stCloud", { "aria-label": t("Words by how often they are used") });
    add(box, cloud);
    const m = S.mediaOf(state.doc, S.dataOf(n).wordResource);
    if (!m || !m.resource) { cloud.replaceWith(instead(t("Its file is missing."))); return box; }
    Dash.api(fileUrl(m.resource)).then(json => {
      const found = [];
      const walk = v => { if (Array.isArray(v)) v.forEach(walk); else if (v && typeof v === "object") { const w = v.text ?? v.word ?? v.label ?? v.name, c = Number(v.value ?? v.count ?? v.weight ?? v.frequency ?? v.size); if (typeof w === "string" && Number.isFinite(c)) found.push([w, c]); else Object.values(v).forEach(walk); } };
      walk(json);
      if (!found.length) throw new Error();
      const most = Math.max(...found.map(f => f[1])), least = Math.min(...found.map(f => f[1]));
      for (const [w, c] of found.sort((a, b) => b[1] - a[1]).slice(0, 120)) add(cloud, el("li", { style: `font-size:${(1 + 2 * ((c - least) / (most - least || 1))).toFixed(2)}em` }, theirs(el("span"), h(w)), el("span.vh", {}, ` ${c}`)));
    }).catch(() => cloud.replaceWith(instead(t("Its file could not be read."))));
    return box;
  };

  DRAW["mobile-package"] = (id, n) => {
    const d = S.dataOf(n), r = S.resourceOf(state.doc, d.package), item = r && S.dataOf(r).itemId;
    return el("p.stInstead", {}, theirs(el("strong"), h(S.plain(d.title) || "")), " ", item && /^[a-f0-9]{32}$/i.test(item) ? el("a", { href: `/studio/item/${item}` }, "Open the map package") : el("span", {}, "A map package for ArcGIS Field Maps."));
  };

  DRAW.quiz = (id) => el("div.stQuiz", {}, full(S.childrenOf(state.doc, id)).map((q, i) => question(q, i)));
  function question(id, i) {
    const d = D(id), kids = S.childrenOf(state.doc, id);
    const prompt = kids.find(k => typeOf(k) === "quiz-question-prompt"), options = S.childrenOf(state.doc, kids.find(k => typeOf(k) === "quiz-question-options"));
    const many = d.type === "multi-select", right = new Set(d.correctOptions || []), name = `q-${id}`;
    const says = el("p.stQuizSays", { role: "status" });
    const list = options.filter(o => state.designing || S.plain(D(o).text)).map(o => {
      const why = S.childrenOf(state.doc, o).find(k => typeOf(k) === "quiz-question-explanation");
      const line = el("li", {}, el("label", {}, el("input", { type: many ? "checkbox" : "radio", name, value: o }), theirs(el("span"), textHtml(D(o).text))));
      return { o, line, why };
    });
    const check = el("button.stButton", { type: "button", onclick: () => {
      const chosen = new Set([...box.querySelectorAll("input:checked")].map(x => x.value));
      if (!chosen.size) { says.textContent = "Choose an answer first."; return; }
      let good = chosen.size === right.size;
      for (const { o, line, why } of list) {
        line.querySelector(".stWhy")?.remove();
        const mine = chosen.has(o), is = right.has(o);
        if (mine !== is) good = false;
        line.classList.toggle("right", is); line.classList.toggle("wrong", mine && !is);
        line.querySelector(".stMark")?.remove();
        if (is || mine) add(line, el("span.stMark", {}, is ? "Correct" : "Not correct"));
        if (why && mine) add(line, theirs(el("p.stWhy"), textHtml(D(why).text)));
      }
      says.textContent = good ? "That is right." : many ? "Not quite: the correct answers are marked." : "Not quite: the correct answer is marked.";
      check.textContent = "Check again";
    } }, "Check the answer");
    const text = prompt ? S.plain(D(prompt).text) : "";
    const box = el("fieldset", {}, el("legend", {}, text ? theirs(el("span"), textHtml(D(prompt).text)) : t("Question {0}", i + 1)), S.plain(d.label) ? theirs(el("p.stQuizLabel"), h(S.plain(d.label))) : null, el("ul", {}, list.map(l => l.line)), check, says);
    const media = prompt && D(prompt).isMediaHidden !== true ? S.childrenOf(state.doc, prompt).find(k => S.isMedia(S.nodeOf(state.doc, k))) : null;
    if (media) box.insertBefore(block(media, "carousel"), box.children[1]);
    return box;
  }

  DRAW.timeline = (id, n) => el(`ol.stTimeline.${/^(condensed|waterfall|single-side)$/.test(S.dataOf(n).type) ? S.dataOf(n).type : "single-side"}`, {},
    full(S.childrenOf(state.doc, id)).map(e => { const li = el("li", {}, S.childrenOf(state.doc, e).map(c => block(c, "event"))); li.dataset.node = e; return li; }));

  DRAW.grid = (id, n) => {
    const g = S.slideGrid("flexible", S.dataOf(n), 0), box = el("div.stGrid", { style: `grid-template-columns:repeat(${g.cols},minmax(0,1fr))` });
    S.childrenOf(state.doc, id).forEach((c, i) => { const p = g.items[i]; const e = el("div", p ? { style: `grid-column:${p.c0 + 1}/${p.c1 + 1};grid-row:${p.r0 + 1}/${p.r1 + 1}` } : {}, block(c, "cell")); add(box, e); });
    return box;
  };

  DRAW.chart = (id, n) => {
    const d = S.dataOf(n), fig = el("figure.stFigure"), plot = el("div.stChart"), table = el("details.stData", {}, el("summary", {}, "Show the values"));
    add(fig, plot, table);
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    const m = S.mediaOf(state.doc, d.chart);
    const fail = why => plot.replaceChildren(instead(why));
    if (!m) { fail(t("Its file is missing.")); table.remove(); return fig; }
    (state.charts && state.charts.get(m.resource) ? Promise.resolve(state.charts.get(m.resource)) : Dash.api(fileUrl(m.resource))).then(async json => {
      const c = S.chartOf(json);
      if (!c || !Charts.kindOf(c.chart)) { fail(t("Studio cannot draw this kind of chart yet.")); table.remove(); return; }
      const data = await Charts.read(c.chart, { ask: c.ask, info: c.info });
      if (data.empty || data.need) { fail(t("This chart has no values.")); table.remove(); return; }
      const number = v => (Number.isFinite(Number(v)) ? Number(v).toLocaleString(document.documentElement.lang || undefined, { maximumFractionDigits: 2 }) : String(v ?? ""));
      const title = Charts.choiceOf(c.chart).title;
      const holder = el("div.stPlot", { role: "img", "aria-label": S.plain(d.alt) || title || t("Chart") });
      plot.replaceChildren(...(title ? [theirs(el("p.stChartTitle"), h(title))] : []), holder);
      const draw = () => { const w = holder.clientWidth; if (w > 40) holder.innerHTML = Charts.draw(c.chart, data, w, Math.min(420, Math.max(220, w * 0.55)), { number }).svg; };
      new ResizeObserver(draw).observe(holder);
      if (data.series && data.series.length > 1) add(plot, theirs(el("ul.stKeys"), data.series.map((s, i) => `<li><i style="background:${h(s.colour || Charts.colour(i))}"></i>${h(s.name)}</li>`).join("")));
      const tab = Charts.table(c.chart, data, { category: c.cat.label || t("Category"), value: (c.values[0] || {}).label || t("Value") });
      add(table, el("div.stTable", {}, theirs(el("table"), `<thead><tr>${tab.head.map(x => `<th scope="col">${h(x)}</th>`).join("")}</tr></thead><tbody>${tab.rows.map(r => `<tr>${r.map((x, i) => (i ? `<td>${h(number(x))}</td>` : `<th scope="row">${h(x)}</th>`)).join("")}</tr>`).join("")}</tbody>`)));
    }).catch(() => { fail(t("Its file could not be read.")); table.remove(); });
    return fig;
  };

  // --------------------------------------------------------------------------------------------- pages inside a story

  const PAGES = { "StoryMap": "/studio/story.html?id=", "Dashboard": "/studio/dashboard.html?id=", "Web Experience": "/studio/experience.html?id=", "Web Mapping Application": "/studio/experience.html?id=", "Web Scene": "/studio/scene-embed.html?id=", "Form": "/forms/" };

  /** An item of this server inside a story: its own page in a frame, a web map as a map, anything else as a link. */
  function itemBox(itemId, title, place, whole = false) {
    const box = el("div.stFrameBox", {}, el("p.stWait", {}, "Loading…"));
    near(box, () => Dash.itemOf(itemId).then(item => {
      const name = S.plain(title) || item.title || "";
      if (item.type === "Web Map") { box.replaceChildren(mapBox({ itemId, layers: null, search: true, legend: false, alt: name, popup: true, navigation: true }, {}).host); return; }
      const page = PAGES[item.type];
      if (!page || (item.type === "Web Mapping Application" && !(item.typeKeywords || []).includes("instantApp"))) {
        const url = /^https:\/\//.test(item.url || "") ? item.url : null;
        if (url && mayShow(url)) { box.replaceChildren(frameOf(url, name)); return; }
        box.replaceChildren(card({ title: name, description: S.plain(item.snippet), url: url || `/studio/item/${encodeURIComponent(itemId)}` }));
        return;
      }
      const url = page + encodeURIComponent(itemId);
      const f = frameOf(url, name, true);
      box.replaceChildren(f);
      if (!whole) add(box, el("p.stFrameLink", {}, el("a", { href: url, target: "_blank", rel: "noopener" }, "Open it on its own page")));
    }).catch(() => box.replaceChildren(instead(t("It is not on this server, or is not shared with you.")))), true);
    return box;
  }

  function frameOf(url, title, own = false) {
    const f = el("iframe.stFrame", { src: url, title: title || t("Embedded page"), loading: "lazy", allow: "fullscreen; geolocation", referrerpolicy: own ? "same-origin" : "strict-origin-when-cross-origin" });
    // Another site's page runs apart from this one; this server's own is trusted as the page it is.
    if (!own) f.setAttribute("sandbox", "allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox allow-forms allow-presentation");
    return f;
  }

  /** A page of another site as a card: its name, what it says, and the way to it. */
  function card({ title, description, url, host, picture }) {
    const a = el("a.stCard", { href: url, ...(url.startsWith("/") ? {} : { target: "_blank", rel: "noopener noreferrer" }) });
    if (picture && mayShow(picture)) { const img = el("img", { alt: "", src: picture, loading: "lazy" }); img.addEventListener("error", () => img.remove()); add(a, img); }
    add(a, el("span.stCardWords", {}, theirs(el("strong"), h(S.plain(title) || hostOf(url))), S.plain(description) ? theirs(el("span"), h(S.plain(description))) : null, el("span.stHost", { translate: "no" }, host || hostOf(url))));
    return a;
  }

  DRAW.embed = (id, n, place) => {
    const d = S.dataOf(n), fig = el("figure.stFigure.stEmbed");
    const r = /^r-/.test(d.url || "") ? S.resourceOf(state.doc, d.url) : null;
    if (r) {
      const own = S.dataOf(r);
      if (own.itemId) add(fig, itemBox(own.itemId, d.title, place));
      else add(fig, instead(t("Its address is missing.")));
    } else {
      const e = S.embedOf(d);
      let own = null;
      try { const u = new URL(e.url, location.href); own = u.origin === location.origin ? u : null; } catch { /* no address */ }
      if (!e.url) add(fig, state.designing ? el("p.stEmpty", {}, "No address yet.") : instead(t("Its address is missing.")));
      else if (own) add(fig, frameOf(own.href, S.plain(d.title), true));
      else if (!e.card && e.frame && mayShow(e.frame)) {
        const f = frameOf(e.frame, S.plain(d.title) || S.plain(d.alt));
        if (d.embedType === "video" || /youtube|vimeo/.test(e.frame)) f.classList.add("film");
        add(fig, f);
      } else {
        const picture = S.resourceOf(state.doc, d.thumbnailResourceId || d.embedResourceId) ? S.mediaOf(state.doc, d.thumbnailResourceId || d.embedResourceId) : null;
        const c = card({ title: d.title, description: d.description, url: e.url, host: S.plain(d.providerUrl), picture: d.thumbnailUrl });
        if (picture && picture.resource) { const img = el("img", { alt: "" }); fill(img, picture, () => img.remove()); c.prepend(img); }
        add(fig, c);
      }
    }
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    return fig;
  };

  // --------------------------------------------------------------------------------------------- maps

  /** Runs once when an element comes near the screen; with `once` false, each time it comes and goes. */
  function near(e, then, once = true) {
    const o = new IntersectionObserver(all => { const on = all.some(x => x.isIntersecting); if (once) { if (on) { o.disconnect(); then(true); } } else then(on); }, { rootMargin: once ? "600px 0px" : "0px" });
    o.observe(e);
  }

  /** An extent or a viewpoint given to a map: the story's place in it. */
  function look(map, v, quick = false) {
    const view = map.getView();
    const go = o => (quick || calm() ? view.animate({ ...o, duration: 0 }) : view.animate({ ...o, duration: 700 }));
    const box = v.extent ? window.Graticula.mercatorExtent(ol, v.extent) : null;
    const target = v.viewpoint && v.viewpoint.targetGeometry;
    if (v.byView || !box) {
      if (target && Number.isFinite(Number(target.xmin))) { const b = window.Graticula.mercatorExtent(ol, target); if (b) { view.fit(b, { duration: quick || calm() ? 0 : 700 }); return true; } }
      const p = target && Number.isFinite(Number(target.x)) ? target : v.center && Number.isFinite(Number(v.center.x)) ? v.center : null;
      const scale = Number(v.viewpoint && v.viewpoint.scale);
      if (p && (scale > 0 || v.zoom)) {
        const sr = p.spatialReference || {}, wkid = sr.latestWkid || sr.wkid || 4326;
        const at = wkid === 3857 || wkid === 102100 ? [Number(p.x), Number(p.y)] : ol.proj.fromLonLat([Number(p.x), Number(p.y)]);
        go(scale > 0 ? { center: at, resolution: scale / 3779.52, rotation: -(Number(v.viewpoint && v.viewpoint.rotation) || 0) * Math.PI / 180 } : { center: at, zoom: v.zoom });
        return true;
      }
    }
    if (box) { view.fit(box, { duration: quick || calm() ? 0 : 700 }); return true; }
    return false;
  }

  /** A map's layers on and off as a block says: a layer shows when it and every group it is in do. */
  function turn(ctx, layers) {
    const said = new Map((layers || []).map(l => [String(l.id), l.visible !== false]));
    const walk = (list, open) => {
      for (const l of list || []) {
        if (!l || typeof l !== "object") continue;
        const on = open && (said.has(String(l.id)) ? said.get(String(l.id)) : l.visibility !== false);
        if (Array.isArray(l.layers) && l.layerType === "GroupLayer") walk(l.layers, on);
        else { const held = ctx.layers.get(l.id); if (held && held.layer) held.layer.setVisible(on); }
      }
    };
    walk(ctx.webmap.operationalLayers, true);
  }

  /** A web map or a web scene in a box, drawn when it comes near; `apply` gives it another place and other layers. */
  function mapBox(m, { quiet = false } = {}) {
    const host = el("div.stMapBox"), id = `m${++maps}`;
    let ready = null, want = m;
    if (m.scene) {
      let frame = null;
      const apply = v => { want = { ...want, ...v }; try { frame && frame.contentWindow && frame.contentWindow.GraticulaSceneFrame && frame.contentWindow.GraticulaSceneFrame.apply({ viewpoint: want.viewpoint, layers: want.layers }); } catch { /* not loaded yet: its load applies it */ } };
      near(host, () => {
        frame = frameOf(`/studio/scene-embed.html?id=${encodeURIComponent(m.itemId)}`, m.alt || t("3D scene"), true);
        frame.addEventListener("load", () => { try { frame.contentWindow.GraticulaSceneFrame.start({ viewpoint: want.viewpoint, layers: want.layers }); } catch { /* the scene opens at its own start */ } });
        host.replaceChildren(frame);
      });
      return { host, apply, map: async () => null, drop() {} };
    }
    const start = () => (ready = ready || (async () => {
      Dash.addMap({ id, itemId: m.itemId, name: m.alt || "", caption: m.alt || "", showNavigation: m.navigation !== false, showPopup: m.popup !== false, allLayers: true, layers: [],
        mapTools: [...(m.search ? [{ type: "searchTool" }] : []), ...(m.legend && !m.legendPinned ? [{ type: "legendTool" }] : []), ...(m.tools || [])], showLocate: m.locate === true });
      const frame = Dash.drawInto(id, host);
      const ctx = await until(() => Dash.state.maps.get(id));
      if (!ctx) return null;
      turn(ctx, want.layers);
      look(ctx.map, want, true);
      // A page is scrolled with the wheel over a map in it; the map zooms with the Ctrl key held, its buttons and a pinch.
      if (!quiet) for (const i of ctx.map.getInteractions().getArray()) if (i instanceof ol.interaction.MouseWheelZoom) { const own = i; ctx.map.removeInteraction(own); ctx.map.addInteraction(new ol.interaction.MouseWheelZoom({ condition: e => e.originalEvent.ctrlKey || e.originalEvent.metaKey || !!document.fullscreenElement })); break; }
      if (m.legendPinned) { const leg = el("div.stLegend", { role: "region", "aria-label": t("Legend") }); add(host, leg); await Dash.drawPanel("legend", id, leg); ctx.legend = leg; }
      return frame && ctx;
    })());
    near(host, () => { start(); });
    const apply = async v => { want = { ...want, ...v }; if (!ready) return; const ctx = await ready; if (!ctx) return; if (v.layers !== undefined) { turn(ctx, want.layers); if (ctx.legend) Dash.drawPanel("legend", id, ctx.legend); } look(ctx.map, want); };
    return { host, apply, map: async () => { const c = await start(); return c; }, now: () => ready, drop: () => Dash.dropMap(id) };
  }
  /** What a function answers once it answers something: the dashboard runtime makes a map's context a moment after its frame. */
  const until = async f => { for (let i = 0; i < 200; i++) { const v = f(); if (v) return await v; await new Promise(r => setTimeout(r, 25)); } return null; };

  DRAW.webmap = (id, n, place) => {
    const m = S.mapOf(state.doc, id), fig = el("figure.stFigure");
    if (!m || !m.itemId) { add(fig, state.designing ? el("p.stEmpty", {}, "No map chosen yet.") : instead(t("Its map is missing."))); return fig; }
    const box = mapBox(m, { quiet: place === "stage" && !!state.deck });
    state.boxes.set(id, box);
    add(fig, box.host);
    if (m.time) timeBar(box, fig);
    const caption = captionOf(S.dataOf(n));
    if (caption && place !== "stage") add(fig, caption);
    return fig;
  };

  /** A map's time slider: the steps of its layers' own times, which layers of a map drawn here are asked for. */
  function timeBar(box, fig) {
    const bar = el("div.stTime", { hidden: true });
    add(fig, bar);
    near(fig, async () => {
      const ctx = await box.map();
      if (!ctx) return;
      const timed = [...ctx.layers.values()].filter(l => l.source && l.info && l.info.timeInfo && l.info.timeInfo.startTimeField && Array.isArray(l.info.timeInfo.timeExtent));
      const from = Math.min(...timed.map(l => l.info.timeInfo.timeExtent[0])), to = Math.max(...timed.map(l => l.info.timeInfo.timeExtent[1]));
      if (!timed.length || !(to > from)) return;
      const steps = 24, day = v => new Date(v).toLocaleDateString(document.documentElement.lang || undefined);
      const range = el("input", { type: "range", min: "0", max: String(steps), value: String(steps), step: "1", "aria-label": t("Time shown on the map") }), said = el("output");
      const show = () => {
        const until = from + ((to - from) * Number(range.value)) / steps;
        said.textContent = Number(range.value) === steps ? t("All dates") : t("Until {0}", day(until));
        range.setAttribute("aria-valuetext", said.textContent);
        for (const l of timed) { const f = l.info.timeInfo.startTimeField, off = new ol.style.Style({}); l.own = l.own || l.layer.getStyle();
          l.layer.setStyle(Number(range.value) === steps ? l.own : (x, r) => (Number(x.get(f)) <= until ? (typeof l.own === "function" ? l.own(x, r) : l.own) : off)); }
      };
      range.addEventListener("input", show);
      add(bar, range, said);
      bar.hidden = false;
      show();
    });
  }

  /** A map of a story's own drawings: a plain ground and what is drawn on it. */
  function plainMap(ground = {}) {
    const host = el("div.stMapBox.plain");
    if (ground.tone) host.classList.add(ground.tone);
    const target = el("div.dbMap", { role: "region", "aria-label": t("Map") });
    add(host, target);
    const source = new ol.source.Vector();
    const map = new ol.Map({ target, layers: [window.Graticula.osmLayer(ol), new ol.layer.Vector({ source, style: drawnStyle, zIndex: 5 })], view: new ol.View({ center: [0, 0], zoom: 1 }), controls: ol.control.defaults.defaults({ rotate: false }) });
    for (const [sel, name] of [[".ol-zoom-in", "Zoom in"], [".ol-zoom-out", "Zoom out"], [".ol-attribution button", "Map credits"]]) for (const b of target.querySelectorAll(sel)) { b.setAttribute("aria-label", name); b.title = name; }
    for (const i of map.getInteractions().getArray().slice()) if (i instanceof ol.interaction.MouseWheelZoom) { map.removeInteraction(i); map.addInteraction(new ol.interaction.MouseWheelZoom({ condition: e => e.originalEvent.ctrlKey || e.originalEvent.metaKey })); }
    if (ground.item) Dash.webmapOf(ground.item).then(w => { const l = map.getLayers(); l.removeAt(0); window.Graticula.basemapLayers(ol, w.baseMap, { fetchJson: u => Dash.api(u), fetchTile: Dash.tileBytes }).reverse().forEach(x => l.insertAt(0, x)); }).catch(() => {});
    new ResizeObserver(() => map.updateSize()).observe(target);
    return { host, map, source };
  }
  const accentNow = () => getComputedStyle(document.documentElement).getPropertyValue("--st-accent").trim() || "#0f6b5c";
  function drawnStyle(f) {
    const colour = f.get("colour") || accentNow(), on = f.get("on"), n = f.get("number"), type = f.getGeometry().getType();
    if (type === "Point") return new ol.style.Style({ zIndex: on ? 9 : 1,
      image: new ol.style.Circle({ radius: (n ? 13 : 8) + (on ? 4 : 0), fill: new ol.style.Fill({ color: colour }), stroke: new ol.style.Stroke({ color: "#fff", width: on ? 4 : 2 }) }),
      text: n || f.get("text") ? new ol.style.Text({ text: String(n || f.get("text")), font: `600 13px "IBM Plex Sans", sans-serif`, offsetY: n ? 1 : -18, fill: new ol.style.Fill({ color: n ? (S.hex6(colour) && S.contrast(S.hex6(colour), "#ffffff") < 4.5 ? "#101010" : "#fff") : "#1b1f24" }), stroke: n ? undefined : new ol.style.Stroke({ color: "#fff", width: 3 }) }) : undefined });
    return new ol.style.Style({ stroke: new ol.style.Stroke({ color: colour, width: on ? 5 : 3 }), fill: new ol.style.Fill({ color: S.hex6(colour) ? S.hex6(colour) + "33" : "rgba(15,107,92,.2)" }) });
  }
  const shapeOf = d => {
    const at = d.at.map(p => ol.proj.fromLonLat(p));
    if (d.shape === "point") return new ol.geom.Point(at[0]);
    if (d.radius === "edge") { const r = Math.hypot(at[1][0] - at[0][0], at[1][1] - at[0][1]); return ol.geom.Polygon.fromCircle(new ol.geom.Circle(at[0], r), 64); }
    if (d.shape === "polygon" && at.length > 2) return new ol.geom.Polygon([[...at, at[0]]]);
    return new ol.geom.LineString(at);
  };

  DRAW.expressmap = (id, n, place) => {
    const d = S.dataOf(n), r = S.resourceOf(state.doc, d.map), fig = el("figure.stFigure");
    const holder = el("div.stMapBox.plain", {}, el("p.stWait", {}, "Loading the map…"));
    add(fig, holder);
    const file = r && S.dataOf(r).itemId;
    const read = state.express && state.express.get(file) ? Promise.resolve(state.express.get(file)) : file ? Dash.api(fileUrl(file)) : Promise.reject(new Error());
    near(holder, () => read.then(json => {
      const made = plainMap(S.groundOf(d.basemapOverride || json.basemap)), drawn = S.drawingsOf(json);
      if (S.plain(d.alt)) made.host.querySelector(".dbMap").setAttribute("aria-label", S.plain(d.alt));
      holder.replaceWith(made.host);
      let number = 0;
      const features = drawn.map(g => { const f = new ol.Feature(shapeOf(g)); f.setProperties({ colour: g.colour, text: g.text, number: g.numbered ? ++number : null, of: g }); return f; });
      made.source.addFeatures(features);
      const box = json.extent && Number.isFinite(Number(json.extent.xmin)) ? window.Graticula.mercatorExtent(ol, json.extent) : null;
      const fit = () => { made.map.updateSize(); if (box) made.map.getView().fit(box); else if (features.length) made.map.getView().fit(made.source.getExtent(), { padding: [50, 50, 50, 50], maxZoom: 15 }); };
      requestAnimationFrame(fit);
      const pop = f => {
        made.host.querySelector(".stPop")?.remove();
        for (const x of features) x.set("on", x === f);
        const g = f && f.get("of");
        if (!g || (!g.title && !S.plain(g.description) && !g.media)) return;
        const img = g.media && S.mediaOf(state.doc, g.media) ? el("img", { alt: "" }) : null;
        if (img) fill(img, S.mediaOf(state.doc, g.media), () => img.remove());
        const card = el("div.stPop", { role: "dialog", "aria-label": g.title || t("Place") }, el("button.stPopClose", { type: "button", "aria-label": t("Close"), onclick: () => { pop(null); } }, "×"), img, g.title ? theirs(el("h4"), h(g.title)) : null, theirs(el("p"), textHtml(g.description)));
        card.addEventListener("keydown", e => { if (e.key === "Escape") pop(null); });
        made.host.append(card);
        return card;
      };
      made.map.on("singleclick", e => { const f = made.map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 6 }); const c = pop(f || null); if (c) c.querySelector("button").focus(); });
      const named = features.filter(f => f.get("of").title);
      if (named.length) fig.insertBefore(el("details.stPlaces", {}, el("summary", {}, "Places on this map"), el("ul", {}, named.map(f => el("li", {}, el("button", { type: "button", onclick: () => { const c = pop(f); made.map.getView().fit(f.getGeometry().getExtent(), { maxZoom: Math.max(12, made.map.getView().getZoom() || 0), duration: calm() ? 0 : 400 }); if (c) c.querySelector("button").focus(); } }, el("bdi", { translate: "no" }, f.get("of").title)))))), made.host.nextSibling);
    }).catch(() => holder.replaceChildren(instead(t("Its file could not be read.")))));
    const caption = captionOf(d);
    if (caption && place !== "stage") add(fig, caption);
    return fig;
  };

  /** Two maps or two pictures, one over the other, and a handle that uncovers one or the other. */
  DRAW.swipe = (id, n) => {
    const d = S.dataOf(n), c = d.contents || {}, fig = el("figure.stFigure"), box = el("div.stSwipe");
    const ids = [c[0], c[1]];
    if (!ids.every(k => S.nodeOf(state.doc, k))) { add(fig, state.designing ? el("p.stEmpty", {}, "A swipe needs two maps or two pictures.") : instead(t("One of its two sides is missing."))); return fig; }
    const sides = ids.map((k, i) => {
      const side = el(`div.stSwipeSide.s${i}`);
      if (typeOf(k) === "webmap") { const b = mapBox({ ...S.mapOf(state.doc, k), alt: S.mapOf(state.doc, k)?.alt || t("Map {0}", i + 1) }); state.boxes.set(k, b); add(side, b.host); side.box = b; }
      else add(side, block(k, "stage"));
      return side;
    });
    const range = el("input", { type: "range", min: "0", max: "100", value: "50", "aria-label": t("Share of the first side shown") });
    const set = () => { box.style.setProperty("--at", `${range.value}%`); range.setAttribute("aria-valuetext", `${range.value}%`); };
    range.addEventListener("input", set);
    const line = el("div.stSwipeLine", { "aria-hidden": "true" });
    let holding = false;
    line.addEventListener("pointerdown", e => { holding = true; line.setPointerCapture(e.pointerId); e.preventDefault(); });
    line.addEventListener("pointermove", e => { if (!holding) return; const r = box.getBoundingClientRect(); const p = ((e.clientX - r.left) / r.width) * 100; range.value = String(Math.round(Math.max(0, Math.min(100, isRtl() ? 100 - p : p)))); set(); });
    line.addEventListener("pointerup", () => { holding = false; });
    add(box, sides[0], sides[1], line);
    add(fig, box, range);
    set();
    if (sides[0].box && sides[1].box && !S.mapOf(state.doc, ids[0]).scene && !S.mapOf(state.doc, ids[1]).scene) near(box, async () => {
      const [a, b] = await Promise.all(sides.map(s => s.box.map()));
      if (!a || !b) return;
      // One view for both: moving either moves the other, with nothing to answer back.
      b.map.setView(a.map.getView());
    });
    const caption = captionOf(d);
    if (caption) add(fig, caption);
    return fig;
  };

  /** A photograph of everything around a point: turned by dragging and by the arrow keys, drawn by one small shader. */
  DRAW.image360 = (id, n, place) => {
    const d = S.dataOf(n), fig = el("figure.stFigure"), box = el("div.stAround");
    const canvas = el("canvas", { tabindex: "0", role: "img", "aria-label": (S.plain(d.alt) ? S.plain(d.alt) + ". " : "") + t("Turn it with the arrow keys") });
    add(box, canvas);
    add(fig, box);
    const caption = captionOf(d);
    if (caption && place !== "stage") add(fig, caption);
    near(box, async () => {
      const media = S.mediaOf(state.doc, d.image360);
      const flat = why => { box.replaceChildren(instead(why)); };
      if (!media || !media.resource) { flat(t("Its file is missing.")); return; }
      const img = new Image();
      const url = await blobOf(media.resource);
      if (!url) { flat(t("Its file could not be read.")); return; }
      img.src = url;
      try { await img.decode(); } catch { flat(t("Its file could not be read.")); return; }
      const gl = canvas.getContext("webgl");
      if (!gl) { box.replaceChildren(el("img", { src: url, alt: S.plain(d.alt) })); return; }
      const shader = (type, src) => { const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); return s; };
      const p = gl.createProgram();
      gl.attachShader(p, shader(gl.VERTEX_SHADER, "attribute vec2 a; varying vec2 v; void main(){ v = a; gl_Position = vec4(a, 0., 1.); }"));
      gl.attachShader(p, shader(gl.FRAGMENT_SHADER, "precision highp float; varying vec2 v; uniform sampler2D t; uniform vec3 w; uniform float r; void main(){ vec3 d = normalize(vec3(v.x * r * w.z, v.y * w.z, 1.)); float c = cos(w.y), s = sin(w.y); d = vec3(d.x, d.y * c + d.z * s, d.z * c - d.y * s); float o = atan(d.x, d.z) + w.x; gl_FragColor = texture2D(t, vec2(fract(o / 6.2831853 + .5), .5 - asin(clamp(d.y, -1., 1.)) / 3.14159265)); }"));
      gl.linkProgram(p); gl.useProgram(p);
      gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
      gl.enableVertexAttribArray(0); gl.bindAttribLocation(p, 0, "a"); gl.vertexAttribPointer(gl.getAttribLocation(p, "a"), 2, gl.FLOAT, false, 0, 0);
      const most = Math.min(gl.getParameter(gl.MAX_TEXTURE_SIZE), 8192);
      let from = img;
      if (img.naturalWidth > most) { from = document.createElement("canvas"); from.width = most; from.height = most / 2; from.getContext("2d").drawImage(img, 0, 0, most, most / 2); }
      gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, from);
      for (const [k, v] of [[gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE], [gl.TEXTURE_MIN_FILTER, gl.LINEAR]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
      let yaw = 0, pitch = 0, wide = 0.8, ask = 0;
      const draw = () => { ask = 0; const w = box.clientWidth, H = box.clientHeight, q = Math.min(2, devicePixelRatio || 1); canvas.width = w * q; canvas.height = H * q; gl.viewport(0, 0, canvas.width, canvas.height);
        gl.uniform3f(gl.getUniformLocation(p, "w"), yaw, pitch, wide); gl.uniform1f(gl.getUniformLocation(p, "r"), w / Math.max(1, H)); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4); };
      const again = () => { if (!ask) ask = requestAnimationFrame(draw); };
      const turnBy = (x, y) => { yaw += x; pitch = Math.max(-1.4, Math.min(1.4, pitch + y)); again(); };
      let last = null;
      canvas.addEventListener("pointerdown", e => { last = [e.clientX, e.clientY]; canvas.setPointerCapture(e.pointerId); });
      canvas.addEventListener("pointermove", e => { if (!last) return; const k = (2 * wide) / box.clientHeight; turnBy(-(e.clientX - last[0]) * k, (e.clientY - last[1]) * k); last = [e.clientX, e.clientY]; });
      canvas.addEventListener("pointerup", () => { last = null; });
      canvas.addEventListener("keydown", e => { const by = { ArrowLeft: [-0.1, 0], ArrowRight: [0.1, 0], ArrowUp: [0, 0.1], ArrowDown: [0, -0.1] }[e.key]; if (by) { e.preventDefault(); turnBy(...by); } });
      const zoom = by => { wide = Math.max(0.25, Math.min(1.6, wide * by)); again(); };
      add(box, el("div.stAroundTools", {}, el("button", { type: "button", "aria-label": t("Zoom in"), onclick: () => zoom(0.8) }, "+"), el("button", { type: "button", "aria-label": t("Zoom out"), onclick: () => zoom(1.25) }, "−")));
      new ResizeObserver(again).observe(box);
      again();
    });
    return fig;
  };

  // --------------------------------------------------------------------------------------------- a stage and its panels

  /**
   * The place beside (or behind) a sidecar's words where its media stand. One web map is one map however many slides show
   * it: a slide gives it another place and other layers, which is what makes it move between them.
   */
  function stage() {
    const host = el("div.stStage");
    const layers = new Map();
    let shown = null;
    const keyOf = id => { const m = typeOf(id) === "webmap" ? S.mapOf(state.doc, id) : null; return m && m.itemId ? `map:${m.scene ? "s" : "m"}:${m.itemId}` : id; };
    const layerOf = id => {
      const key = keyOf(id);
      let l = layers.get(key);
      if (!l) {
        l = { e: el("div.stLayer"), box: null };
        if (key !== id) { l.box = mapBox(S.mapOf(state.doc, id)); l.e.append(l.box.host); } else l.e.append(block(id, "stage"));
        layers.set(key, l);
        add(host, l.e);
      }
      if (l.box) { l.box.id = id; state.boxes.set(id, l.box); }
      return l;
    };
    // An author's empty place says what goes there; its button leads to the slide's own settings.
    const nothing = state.designing ? el("p.stNothing", { hidden: true }, el("button", { type: "button" }, "Choose what is shown")) : null;
    if (nothing) host.append(nothing);
    const show = (id, colour = "") => {
      if (nothing) nothing.hidden = !!id;
      host.style.background = S.hex6(colour) || "";
      const l = id ? layerOf(id) : null;
      if (l && l.box && shown !== null) l.box.apply(viewOf(id));
      shown = id;
      for (const x of layers.values()) { const on = x === l; x.e.classList.toggle("on", on); x.e.inert = !on; }
    };
    const viewOf = id => { const m = S.mapOf(state.doc, id); return { extent: m.extent, viewpoint: m.viewpoint, center: m.center, zoom: m.zoom, byView: m.byView, layers: m.layers }; };
    return { host, show, ready: id => { if (id) layerOf(id); }, replace: id => show(id), holds: id => layers.has(id) || layers.has(keyOf(id)), get shown() { return shown; } };
  }

  DRAW.immersive = (id, n) => {
    const d = S.dataOf(n), kind = d.subtype === "slideshow" ? "slideshow" : d.subtype === "floating-panel" ? "floating" : "docked";
    const box = el(`section.stSide.${kind}.${d.narrativePanelPosition === "end" ? "end" : "start"}.w-${/^(small|medium|large)$/.test(d.narrativePanelSize) ? d.narrativePanelSize : "small"}`, { "aria-label": t("Sidecar") });
    const st = stage(), panels = el("div.stPanels");
    state.stages.set(id, st);
    const slides = full(S.childrenOf(state.doc, id)).map(s => {
      const kids = S.childrenOf(state.doc, s), panel = kids.find(k => typeOf(k) === "immersive-narrative-panel"), media = full(kids.filter(k => k !== panel))[0] || null, p = D(panel);
      state.stages.set(s, st);
      const e = el(`div.stPanel.p-${p.position || "start"}.w-${p.size || "small"}.${p.panelStyle || "themed"}`, { tabindex: "-1" });
      e.dataset.slide = s;
      const inner = el("div.stPanelIn", {}, S.childrenOf(state.doc, panel).map(k => block(k, "panel")));
      inner.dataset.owner = panel || "";
      if (![...inner.children].some(k => !k.hidden) && !state.designing) e.classList.add("none");
      add(e, inner);
      return { id: s, media, colour: D(s).backgroundColor, e };
    });
    if (!slides.length) return el("p.stEmpty", {}, "No slides yet.");
    add(box, st.host, panels);
    let at = -1;
    box.slideNow = () => (slides[at] || slides[0]).id;
    const show = i => { if (i === at || !slides[i]) return; at = i; st.show(slides[i].media, slides[i].colour); if (slides[i + 1]) (window.requestIdleCallback || setTimeout)(() => st.ready(slides[i + 1].media)); };
    if (kind === "slideshow") {
      const count = el("span", { "aria-live": "polite" });
      const go = i => { const k = Math.max(0, Math.min(slides.length - 1, i)); panels.replaceChildren(slides[k].e); show(k); count.textContent = t("{0} of {1}", k + 1, slides.length); prev.disabled = k === 0; next.disabled = k === slides.length - 1; };
      const prev = el("button", { type: "button", onclick: () => { go(at - 1); if (prev.disabled) next.focus(); } }, "Previous"), next = el("button", { type: "button", onclick: () => { go(at + 1); if (next.disabled) prev.focus(); } }, "Next");
      add(box, el("div.stPager.over", {}, prev, count, next));
      box.goSlide = s => go(slides.findIndex(x => x.id === s));
      near(box, () => go(Math.max(0, at)));
      if (state.designing) go(0);
      return box;
    }
    add(panels, ...slides.map(s => s.e));
    // The slide whose words cross the middle of the screen is the one shown.
    const o = new IntersectionObserver(all => { for (const x of all) if (x.isIntersecting) show(slides.findIndex(s => s.e === x.target)); }, { rootMargin: "-50% 0px -49% 0px" });
    slides.forEach(s => o.observe(s.e));
    near(box, () => { if (at < 0) show(0); });
    return box;
  };

  DRAW.tour = (id, n) => {
    const tour = S.tourOf(state.doc, id);
    if (!state.designing) tour.places = tour.places.filter(p => !S.barePlace(state.doc, p));
    const colour = tour.accent || "";
    const box = el(`section.stTour.${tour.guided ? "guided" : "explorer"}.${/^[\w-]+$/.test(tour.look) ? tour.look : "map-focused"}.${tour.end ? "end" : "start"}`, { "aria-label": t("Map tour") });
    if (tour.driven && !tour.places.length) { driven(tour, box); return box; }
    if (!tour.places.length) { add(box, el("p.stEmpty", {}, "No places yet.")); return box; }
    const made = plainMap(tour.ground);
    const mapHost = el("div.stTourMap", {}, made.host);
    const features = tour.places.map((p, i) => { if (!p.at) return null; const f = new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat(p.at))); f.setProperties({ number: i + 1, colour, place: i }); return f; });
    made.source.addFeatures(features.filter(Boolean));
    const all = () => { made.map.updateSize(); if (made.source.getFeatures().length) made.map.getView().fit(made.source.getExtent(), { padding: [60, 60, 60, 60], maxZoom: 14 }); };
    const goto = i => {
      features.forEach((f, k) => f && f.set("on", k === i));
      const p = tour.places[i];
      if (!p || !p.at) return;
      const scale = p.scale || tour.scale || 50000;
      made.map.getView().animate({ center: ol.proj.fromLonLat(p.at), resolution: Math.max(0.3, scale / 3779.52), duration: calm() ? 0 : 700 });
    };
    const placeEl = (p, i) => {
      const e = el("article.stPlace", { tabindex: "-1" });
      e.dataset.place = p.id;
      const head = p.title ? block(p.title, "place") : null;
      add(e, ...(p.media ? [block(p.media, tour.guided && tour.look === "media-focused" ? "stage" : "place")] : []), el("div.stPlaceWords", {}, el("span.stPlaceNumber", { style: colour ? `background:${colour}` : "" }, String(i + 1)), head, ...p.contents.map(c => block(c, "place"))));
      return e;
    };
    const cards = tour.places.map(placeEl);
    if (tour.guided) {
      const list = el("div.stTourPlaces", {}, cards);
      add(box, ...(tour.look === "media-focused" ? [list, mapHost] : [mapHost, list]));
      const o = new IntersectionObserver(seen => { for (const x of seen) if (x.isIntersecting) goto(cards.indexOf(x.target)); }, { rootMargin: "-45% 0px -50% 0px" });
      near(box, () => { all(); cards.forEach(c => o.observe(c)); });
    } else {
      const list = el("ul.stTourGrid", {}, cards.map((c, i) => { const li = el("li", {}, c); c.addEventListener("focusin", () => features.forEach((f, k) => f && f.set("on", k === i))); if (features[i]) c.querySelector(".stPlaceWords").append(el("button.stSmall", { type: "button", onclick: () => goto(i) }, "Show on the map")); return li; }));
      add(box, list, mapHost);
      near(box, all);
    }
    made.map.on("singleclick", e => { const f = made.map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 6 }); if (!f) return; const c = cards[f.get("place")]; c.scrollIntoView({ block: tour.guided ? "center" : "nearest", behavior: calm() ? "auto" : "smooth" }); c.focus({ preventScroll: true }); if (!tour.guided) goto(f.get("place")); });
    return box;
  };

  /** A tour whose places are a feature layer's features: one card each, with the fields the tour names. */
  async function driven(tour, box) {
    add(box, el("p.stWait", {}, "Loading the places…"));
    try {
      const src = tour.resource ? S.dataOf(tour.resource) : {}, item = src.itemId ? await Dash.itemOf(src.itemId) : null;
      const url = src.url || (item && item.url);
      if (!url) throw new Error();
      const layer = Dash.layerUrl(url, src.layerId ?? src.sublayerId ?? 0), info = await Dash.layerInfoOf(layer);
      const names = tour.driven.fieldMapping || tour.driven.fields || tour.driven;
      const pick = (...keys) => { for (const k of keys) { const v = names[k]; const f = typeof v === "string" ? v : v && v.fieldName; if (f) return f; } return null; };
      const title = pick("title", "titleField", "name") || info.displayField, words = pick("description", "descriptionField", "content");
      const got = await Dash.api(`${layer}/query`, { f: "json", where: tour.driven.where || "1=1", outFields: "*", returnGeometry: "true", outSR: "4326", resultRecordCount: "100" });
      const made = plainMap(tour.ground);
      const list = el("ul.stTourGrid", {}, (got.features || []).map((f, i) => {
        const g = f.geometry || {}, at = Number.isFinite(g.x) ? [g.x, g.y] : null;
        if (at) { const p = new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat(at))); p.setProperties({ number: i + 1, colour: tour.accent }); made.source.addFeature(p); }
        return el("li", {}, el("article.stPlace", {}, el("div.stPlaceWords", {}, el("span.stPlaceNumber", {}, String(i + 1)), theirs(el("h3"), h(String(f.attributes[title] ?? ""))), words ? theirs(el("p"), textHtml(f.attributes[words])) : null)));
      }));
      box.replaceChildren(list, el("div.stTourMap", {}, made.host));
      made.map.updateSize();
      if (made.source.getFeatures().length) made.map.getView().fit(made.source.getExtent(), { padding: [60, 60, 60, 60], maxZoom: 14 });
    } catch { box.replaceChildren(instead(t("Its places could not be read: their layer is not on this server, or is not shared with you."))); }
  }

  // --------------------------------------------------------------------------------------------- covers and credits

  function cover(id) {
    const n = S.nodeOf(state.doc, id);
    if (!n) return null;
    const d = S.dataOf(n), media = S.childrenOf(state.doc, id).find(k => S.isMedia(S.nodeOf(state.doc, k)));
    const type = { full: "full", sidebyside: "beside", split: "beside", card: "card", top: "top" }[d.type] || "minimal";
    const root = S.configOf(S.nodeOf(state.doc, state.doc.root));
    const title = theirs(el("h1"), h(S.plain(d.title) || (state.designing ? "" : state.item.title || "")));
    const words = [title, S.plain(d.summary) || state.designing ? theirs(el("p.stSummary"), textHtml(d.summary)) : null, S.plain(d.byline) || state.designing ? theirs(el("p.stByline"), textHtml(d.byline)) : null];
    const when = root.coverDate && root.coverDate !== "none" ? publishedAt(root.coverDate) : null;
    if (when) words.push(el("p.stDate", {}, el("time", { datetime: new Date(when).toISOString() }, new Date(when).toLocaleDateString(document.documentElement.lang || undefined, { dateStyle: "long" }))));
    const e = el(`header.stCover.${media || type === "minimal" ? type : "minimal"}.v-${d.titlePanelVerticalPosition || "middle"}.h-${d.titlePanelHorizontalPosition || "start"}.ps-${d.titlePanelStyle || "gradient"}`, {}, media ? el("div.stCoverMedia", {}, block(media, "stage")) : null, el("div.stCoverWords", {}, words));
    if (media && (type === "full")) e.querySelector(".stCoverWords").classList.add("stOnDark");
    e.dataset.node = id;
    return e;
  }
  const publishedAt = which => { const k = (state.item.typeKeywords || []).map(x => /^smpublisheddate:(\d+)$/.exec(x)).find(Boolean); return which === "first-published" ? Number(state.item.created) || (k && Number(k[1])) || null : (k && Number(k[1])) || Number(state.item.modified) || null; };

  DRAW.credits = (id) => {
    const kids = S.childrenOf(state.doc, id).map(k => block(k, "credits"));
    const box = el("footer.stCredits", {}, kids);
    if (!state.designing && !kids.some(k => !k.hidden)) box.hidden = true;
    return box;
  };
  DRAW.attribution = (id, n) => {
    const d = S.dataOf(n), a = S.plain(d.content), b = S.plain(d.attribution);
    const p = el("p.stAttribution", {}, a ? theirs(el("strong"), textHtml(d.content)) : null, a && b ? " " : null, b ? theirs(el("span"), textHtml(d.attribution)) : null);
    if (!a && !b) p.hidden = true;
    return p;
  };

  // --------------------------------------------------------------------------------------------- whole pages

  /**
   * A list of elements put into a box in order, touching only what changed: a page or a scene framed in a block starts
   * again each time its element is moved, so while a story is built the others stay where they are.
   */
  function settle(box, wanted) {
    const keep = new Set(wanted);
    for (const e of [...box.children]) if (!keep.has(e) && !e.classList.contains("sbAdd")) e.remove();
    let at = box.firstElementChild;
    for (const e of wanted) { if (e === at) at = at.nextElementSibling; else box.insertBefore(e, at); }
  }

  function drawStory(main) {
    const r = S.readStory(state.doc);
    const body = (state.designing && state.flow) || el("div.stFlow");
    body.dataset.owner = state.doc.root;
    settle(body, r.blocks.map(id => block(id)));
    state.flow = body;
    settle(main, [r.cover && cover(r.cover), body, r.credits && block(r.credits)].filter(Boolean));
    const nav = $("stNav");
    nav.replaceChildren(...r.links.map(l => el("a", { href: `#ref-${l.id}` }, l.own ? theirs(el("span"), h(l.name)) : el("span", {}, "Credits"))));
    nav.hidden = !r.links.length;
    $("stParts").hidden = !r.links.length;
    if (r.links.length) {
      // The part being read is the last named heading above a third of the screen, whichever way the reader scrolls.
      const places = r.links.map((l, i) => [document.getElementById(`ref-${l.id}`), nav.children[i]]).filter(([e]) => e);
      state.follow = () => {
        let on = null;
        for (const [e, a] of places) if (e.isConnected && e.getClientRects().length && e.getBoundingClientRect().top < innerHeight / 3) on = a;
        for (const a of nav.children) if (a !== on) a.removeAttribute("aria-current");
        if (on && !on.hasAttribute("aria-current")) { on.setAttribute("aria-current", "true"); nav.scrollTo({ left: on.offsetLeft - nav.clientWidth / 2 + on.offsetWidth / 2, behavior: "auto" }); }
      };
      state.follow();
    } else state.follow = null;
  }

  /** A slide of a briefing: its title over its areas, or a cover. */
  function slideEl(s) {
    const e = el(`section.stSlide.l-${s.layout.replace(/[^\w-]/g, "")}`, { "aria-roledescription": t("slide"), tabindex: "-1" });
    e.dataset.node = s.id;
    if (s.cover) { add(e, cover(s.cover)); return e; }
    if (s.title && !s.bare) add(e, el("div.stSlideTitle", {}, block(s.title, "slide"), s.subtitle ? block(s.subtitle, "slide") : null));
    if (s.areas.length) {
      const grid = el("div.stAreas", { style: `grid-template-columns:repeat(${s.grid.cols},minmax(0,1fr));grid-template-rows:repeat(${s.grid.rows},minmax(0,1fr))` });
      s.areas.forEach((a, i) => {
        const p = s.grid.items[i];
        const only = a.ids.length === 1 && S.isMedia(S.nodeOf(state.doc, a.ids[0]));
        const area = el(only ? "div.stArea.media" : "div.stArea", p ? { style: `grid-column:${p.c0 + 1}/${p.c1 + 1};grid-row:${p.r0 + 1}/${p.r1 + 1}` } : {}, a.ids.map(id => block(id, only ? "stage" : "area")));
        area.dataset.area = a.key ?? String(i);
        if (!only) area.tabIndex = 0, area.setAttribute("role", "group"), area.setAttribute("aria-label", t("Part {0} of the slide", i + 1));
        add(grid, area);
      });
      add(e, grid);
    }
    return e;
  }

  function drawDeck(main) {
    const slides = S.readSlides(state.doc).filter(s => !s.hidden || state.designing);
    const deck = el("div.stDeck", { role: "region", "aria-roledescription": t("slides"), "aria-label": S.plain(state.item.title) || t("Briefing") });
    if (state.kind === "frame") deck.classList.add("upright");
    if (!slides.length) { add(main, el("p.stEmpty", {}, "This briefing has no slides.")); return; }
    const view = el("div.stDeckView"), count = el("span.stCount"), list = el("select", { "aria-label": t("Go to a slide") }, slides.map((s, i) => el("option", { value: String(i) }, s.name ? `${i + 1}. ${s.name}` : tn(t("Slide {0}", i + 1)))));
    list.setAttribute("translate", "no");
    const drawn = new Map();
    const go = (i, focus = false) => {
      const at = Math.max(0, Math.min(slides.length - 1, i));
      state.slide = at;
      if (!drawn.has(at)) { const e = slideEl(slides[at]); drawn.set(at, e); add(view, e); }
      for (const [k, e] of drawn) { e.hidden = k !== at; }
      const e = drawn.get(at);
      e.setAttribute("aria-label", t("Slide {0} of {1}", at + 1, slides.length));
      count.textContent = t("{0} of {1}", at + 1, slides.length);
      list.value = String(at);
      prev.disabled = at === 0; next.disabled = at === slides.length - 1;
      if (focus) { e.focus({ preventScroll: true }); heard(t("Slide {0} of {1}", at + 1, slides.length)); }
      const hash = `#slide=${slides[at].id}`;
      if (!state.designing && location.hash !== hash && (focus || location.hash)) history.replaceState(null, "", hash);
      if (typeof state.onSlide === "function") state.onSlide(slides[at], at);
    };
    const prev = el("button", { type: "button", onclick: () => { go(state.slide - 1, true); } }, "Previous"), next = el("button.primary", { type: "button", onclick: () => { go(state.slide + 1, true); } }, "Next");
    const full = document.fullscreenEnabled && !state.designing ? el("button", { type: "button", "aria-pressed": "false", onclick: () => { if (document.fullscreenElement) document.exitFullscreen(); else deck.requestFullscreen().catch(() => heard(t("The browser did not allow full screen here."))); } }, "Full screen") : null;
    if (full) document.addEventListener("fullscreenchange", () => { const on = !!document.fullscreenElement; full.setAttribute("aria-pressed", String(on)); full.textContent = on ? "Leave full screen" : "Full screen"; });
    list.addEventListener("change", () => go(Number(list.value), true));
    add(deck, view, el("div.stDeckBar", { role: "toolbar", "aria-label": t("Slides") }, prev, count, next, list, full));
    // The arrows turn the slides, except where they already mean something: a map, a field, a list, a sound.
    deck.addEventListener("keydown", e => {
      if (e.defaultPrevented || e.altKey || e.ctrlKey || e.metaKey || e.target.closest("input, select, textarea, video, audio, canvas, iframe, .ol-viewport, [contenteditable=true]")) return;
      const by = { ArrowRight: isRtl() ? -1 : 1, ArrowLeft: isRtl() ? 1 : -1, PageDown: 1, PageUp: -1 }[e.key];
      if (by) { e.preventDefault(); go(state.slide + by, true); } else if (e.key === "Home") { e.preventDefault(); go(0, true); } else if (e.key === "End") { e.preventDefault(); go(slides.length - 1, true); }
    });
    state.deck = { go, slides, get at() { return state.slide; } };
    add(main, deck);
    const m = /#slide=([\w~-]+)/.exec(location.hash), at = m ? slides.findIndex(s => s.id === m[1]) : -1;
    go(at >= 0 ? at : Math.min(state.designing ? state.slide : 0, slides.length - 1));
  }

  function drawCollection(main) {
    const c = S.readCollection(state.doc), type = c.cover ? D(c.cover).type : "tiles";
    const items = c.items.filter(i => !i.hidden || state.designing);
    if (c.cover) add(main, cover(c.cover));
    const list = el(`ul.stEntries.${/^(grid|tiles|journal|magazine)$/.test(type) ? type : "tiles"}`);
    add(main, el("div.stFlow.wide", {}, list));
    const viewer = el("div.stViewer", { hidden: true });
    add(main, viewer);
    if (!items.length) list.replaceWith(el("p.stEmpty", {}, "This collection is empty."));
    items.forEach((it, i) => {
      const li = el("li"), open = el("a.stEntry", { href: `#item=${i + 1}` });
      const name = el("strong"), words = el("span.stEntryWords");
      theirs(name, h(it.title)); theirs(words, h(it.summary));
      const pic = el("span.stEntryPicture", { "aria-hidden": "true", html: typeMark(it.itemId ? "" : it.type) });
      add(open, pic, name, words);
      add(li, open);
      li.dataset.entry = String(i);
      add(list, li);
      const picture = src => { const img = el("img", { alt: "", loading: "lazy" }); pic.replaceChildren(img); return img; };
      const own = it.thumbnail && S.mediaOf(state.doc, it.thumbnail);
      if (own) { const img = picture(); fill(img, own, () => { pic.innerHTML = typeMark(it.type); }); }
      if (it.itemId) Dash.itemOf(it.itemId).then(item => {
        if (!it.title) name.textContent = item.title || "";
        if (!it.summary) words.textContent = S.plain(item.snippet || "");
        if (!own) pic.innerHTML = typeMark(item.type || "");
        if (!own && item.thumbnail) { const img = picture(); Dash.fileUrl(`/sharing/rest/content/items/${encodeURIComponent(it.itemId)}/info/${item.thumbnail}`, new Map()).then(u => { img.addEventListener("error", () => { pic.innerHTML = typeMark(item.type || ""); }); if (u) img.src = u; else pic.innerHTML = typeMark(item.type || ""); });  }
      }).catch(() => { if (!it.title) { name.removeAttribute("translate"); name.textContent = "An item that is not here, or is not shared with you"; } open.classList.add("gone"); });
      else if (!it.title) name.textContent = hostOf(it.url) || t("Entry {0}", i + 1);
    });
    if (c.map && c.cover && (D(c.cover).mapOptions || {}).isEnabled === true) entriesMap(main, c, items);
    const show = i => {
      const it = items[i];
      const open = !!it;
      viewer.hidden = !open;
      document.body.classList.toggle("viewing", open);
      if (!open) { viewer.replaceChildren(); return; }
      const title = it.title || t("Entry {0}", i + 1);
      const bar = el("nav.stViewerBar", { "aria-label": t("Collection") }, el("a", { href: "#" }, "All items"),
        i > 0 ? el("a", { href: `#item=${i}` }, "Previous") : null, el("span", {}, t("{0} of {1}", i + 1, items.length)), i < items.length - 1 ? el("a", { href: `#item=${i + 2}` }, "Next") : null);
      const url = S.safeHref(it.url), media = S.mediaOf(state.doc, it.resourceId);
      const body = it.itemId ? itemBox(it.itemId, it.title, "stage", true) : media && it.type === "image" ? (() => { const img = el("img.fits", { alt: title }); return fill(img, media, why => img.replaceWith(instead(why))); })()
        : media && it.type === "file-item" ? fileBox(media, title)
        : url && mayShow(S.framedUrl(url)) ? frameOf(S.framedUrl(url), title) : url ? card({ title, description: it.summary, url }) : instead(t("Its address is missing."));
      viewer.replaceChildren(bar, el("div.stViewerBody", {}, body));
      window.scrollTo(0, 0);
      bar.querySelector("a").focus({ preventScroll: true });
    };
    const from = () => { const m = /^#item=(\d+)$/.exec(location.hash); const was = !viewer.hidden; show(m ? Number(m[1]) - 1 : -1); if (was && viewer.hidden) list.querySelector("a")?.focus(); };
    state.onHash = from;
    from();
  }

  /** A PDF of a collection: opened in the browser's own reader, in a tab of its own, or kept. */
  function fileBox(media, title) {
    const box = el("div.stFile"), says = el("p", { role: "status" }, "Reading the file…");
    add(box, theirs(el("h2"), h(title)), says);
    blobOf(media.resource).then(url => {
      if (!url) { says.textContent = "Its file could not be read."; return; }
      byToken = true;
      says.textContent = "A PDF file.";
      add(box, el("p.stFileActs", {}, el("a.stButton", { href: url, target: "_blank", rel: "noopener" }, "Open the PDF"), " ", el("a", { href: url, download: `${title.replace(/[\\/:*?"<>|]+/g, " ").trim() || "file"}.pdf` }, "Download it")));
    });
    return box;
  }

  function entriesMap(main, c, items) {
    const geo = D(c.map).geometries || {}, made = plainMap(S.groundOf(D(c.map).basemap));
    items.forEach((it, i) => { const p = it.featureId && geo[it.featureId] && geo[it.featureId].nodes && geo[it.featureId].nodes[0]; if (!p) return; const f = new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat([Number(p.long), Number(p.lat)]))); f.setProperties({ number: i + 1, entry: i }); made.source.addFeature(f); });
    if (!made.source.getFeatures().length) return;
    add(main, el("div.stFlow.wide", {}, el("h2", {}, "On the map"), el("div.stEntriesMap", {}, made.host)));
    made.map.on("singleclick", e => { const f = made.map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 6 }); if (f) location.hash = `#item=${f.get("entry") + 1}`; });
    requestAnimationFrame(() => { made.map.updateSize(); made.map.getView().fit(made.source.getExtent(), { padding: [50, 50, 50, 50], maxZoom: 13 }); });
  }

  // --------------------------------------------------------------------------------------------- the page

  function paint() {
    const th = S.themeOf(state.doc);
    for (const [k, v] of Object.entries(th.vars)) document.documentElement.style.setProperty(k, v);
    document.body.classList.toggle("dark", th.dark);
    // What Studio draws inside the story, its maps and their windows, follows the story's own ground and not the reader's Studio.
    $("stMain").dataset.theme = th.dark ? "dark" : "light";
  }

  function render() {
    const main = $("stMain");
    state.kind = S.kindOf(state.doc);
    paint();
    if (!state.designing) { state.boxes.clear(); }
    state.stages.clear();
    state.deck = null;
    state.onHash = null;
    if (!state.designing || state.kind !== "story") main.replaceChildren();
    document.body.dataset.kind = state.kind || "";
    if (state.kind === "story") drawStory(main);
    else if (state.kind === "briefing" || state.kind === "frame") drawDeck(main);
    else if (state.kind === "collection") drawCollection(main);
    else { say(t("This item's document is not a story Studio can read."), true); return; }
    if (typeof state.onDrawn === "function") state.onDrawn();
  }

  async function start() {
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { say(t("This page opens a story: its address needs ?id= and the story item's id."), true); return; }
    if (FRAMED || QUERY.get("embed") === "true") document.body.classList.add("framed");
    try { state.me = await Dash.api("/rest/whoami"); } catch { state.me = null; }
    if (state.me && state.me.authenticated) await Dash.exchangeSession();
    $("stSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    $("stSignIn").hidden = !!(state.me && state.me.authenticated);
    try { state.item = await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}`, { f: "json" }); }
    catch (e) {
      say("");
      Dash.closed(Dash.closedFor(e, state.me), $("stMain"));
      return;
    }
    if (state.item.type !== "StoryMap") { say(t("This item is not a story, a briefing or a collection."), true); return; }
    const [sites, doc] = await Promise.all([Dash.api("/studio/content-origins.json").catch(() => null), state.me && state.me.authenticated ? Dash.api(`/content/documents/${encodeURIComponent(ITEM_ID)}`).catch(() => null) : null]);
    state.sites = (sites && sites.origins) || [];
    state.manages = !!(doc && doc.manages);
    Dash.embed({ item: state.item, raw: { version: 1, desktopView: { widgets: [] } }, me: state.me, manages: state.manages });

    // Published is the item's data, or its copy among the resources; the draft is the resource its keywords name.
    const whole = d => (S.kindOf(d) ? d : null);
    let published = null;
    try { published = whole(await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/data`, { f: "json" })); } catch { /* none */ }
    if (!published) try { published = whole(await Dash.api(fileUrl("published_data.json"))); } catch { /* none */ }
    const drafted = (state.item.typeKeywords || []).some(k => /^smstatusdraft$/i.test(k));
    if (drafted && published && !state.manages) published = null;
    state.published = published;
    const editing = EDITING() && state.manages;
    let draft = null;
    if (state.manages && (WANT_DRAFT || editing || !published)) {
      let names = [];
      try { names = ((await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/resources`, { f: "json", num: 100 })).resources || []).map(r => r.resource); } catch { /* the keyword's name is tried */ }
      state.draftName = S.draftOf(state.item.typeKeywords, names);
      if (state.draftName) try { draft = whole(await Dash.api(fileUrl(state.draftName))); } catch { /* none */ }
    }
    if ((editing || WANT_DRAFT) && draft) { state.doc = draft; state.draft = true; }
    else if (published) state.doc = published;
    else if (draft) { state.doc = draft; state.draft = true; }
    else if (editing) state.doc = S.blank(S.variantOf(state.item.typeKeywords), state.item.title);
    else { say(t("This story has not been published yet."), true); return; }
    if (editing && !state.draft) state.doc = S.copy(state.doc);

    document.title = `${state.item.title} · Graticula`;
    theirs($("stBarTitle"), h(state.item.title || ""));
    $("stItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    $("stItem").hidden = !(state.me && state.me.authenticated);
    $("stEdit").hidden = !state.manages || editing || S.kindOf(state.doc) === "frame";
    say(state.draft && !editing ? t("This is a draft: only those who may change it see it.") : "");
    if (editing && window.GraticulaStoryBuilder) { state.designing = true; document.body.classList.add("designing"); window.GraticulaStoryBuilder.open(page); }
    render();
    if (state.designing) window.GraticulaStoryBuilder.ready();
    let due = false;
    window.addEventListener("scroll", () => { if (due) return; due = true; requestAnimationFrame(() => { due = false; if (state.follow) state.follow(); }); }, { passive: true });
    // On a phone the parts of the story are a list its button opens.
    const parts = $("stParts"), list = $("stNav"), open = on => { list.classList.toggle("open", on); parts.setAttribute("aria-expanded", String(on)); };
    parts.addEventListener("click", () => { const on = !list.classList.contains("open"); open(on); if (on) (list.querySelector("[aria-current]") || list.querySelector("a"))?.focus(); });
    list.addEventListener("click", e => { if (e.target.closest("a")) open(false); });
    $("stBar").addEventListener("keydown", e => { if (e.key === "Escape" && list.classList.contains("open")) { e.preventDefault(); open(false); parts.focus(); } });
    $("stBar").addEventListener("focusout", e => { if (e.relatedTarget && !e.relatedTarget.closest("#stNav, #stParts")) open(false); });
    document.addEventListener("pointerdown", e => { if (!e.target.closest("#stNav, #stParts")) open(false); });
    window.addEventListener("hashchange", () => {
      if (EDITING() !== state.designing && state.manages) { location.reload(); return; }
      if (state.onHash) { state.onHash(); return; }
      const m = /^#(?:ref-)?(n-[\w~-]+)$/.exec(location.hash), e = m && document.getElementById(`ref-${m[1]}`);
      if (e) { e.scrollIntoView({ behavior: calm() ? "auto" : "smooth" }); if (!e.hasAttribute("tabindex")) e.tabIndex = -1; e.focus({ preventScroll: true }); }
      const s = /^#slide=([\w~-]+)$/.exec(location.hash);
      if (s && state.deck) { const i = state.deck.slides.findIndex(x => x.id === s[1]); if (i >= 0 && i !== state.deck.at) state.deck.go(i, true); }
    });
    const m = /^#(?:ref-)?(n-[\w~-]+)$/.exec(location.hash);
    if (m) document.getElementById(`ref-${m[1]}`)?.scrollIntoView();
  }

  const page = { state, el, theirs, typeMark, t, say, heard, render, block, paint, wordsOf: () => $("stMain").innerText.trim(), fileUrl, blobOf, mapBox, plainMap, shapeOf, forget: id => (id ? kept.delete(id) : kept.clear()), mayShow, itemId: ITEM_ID, isRtl, calm, PHONE };
  window.GraticulaStoryPage = page;
  start();
})();
