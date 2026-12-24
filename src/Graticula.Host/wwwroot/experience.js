/*
  Studio's Experience Builder runtime — ADR-361. The page around experience-core.js: it reads a Web Experience item,
  chooses the page and the screen size, draws each layout as the format places it and each widget of ADR-361 §5.4 it
  can draw, and shows every other widget as a named box. Everything is inside one function, leaving one global
  (GraticulaExperiencePage) for the builder, because Studio's classic scripts share one namespace.
*/
(function () {
  "use strict";

  const X = window.GraticulaExperience;
  const D = window.GraticulaDashboard;
  const Dash = window.GraticulaDashboardPage;
  const $ = id => document.getElementById(id);
  const h = D.escapeHtml;
  // English, filled in; i18n.js translates what reaches the page, patterns included, as on every Studio page.
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  // A word put into another sentence's {0} is translated now: the page matches the sentence, and leaves what fills it
  // as it was given (fourth ux review of ADR-361 §5.35).
  const tw = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(String(s)) : String(s));
  // A sentence translated now, filled: for one said after another, where the page would match the two as one.
  const tn = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(String(s), ...a.map(String)) : t(s, ...a));
  const QUERY = new URLSearchParams(location.search);
  const ITEM_ID = (QUERY.get("id") || "").trim();
  const WANT_DRAFT = QUERY.get("draft") === "true";
  /** The builder is open when the address says `mode=edit`, as the dashboard designer is addressed (ADR-354). */
  const EDITING = () => /(?:^|[#&])mode=edit(?:&|$)/.test(location.hash);

  // --------------------------------------------------------------------------------------------- the session

  let token = (() => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } })();

  /** Trades the browsing cookie for a token of this tab's own, as the map viewer and dashboards do (ADR-023 §4c). */
  async function exchangeSession() {
    try {
      const r = await fetch("/rest/auth/session", { method: "POST", credentials: "same-origin" });
      if (!r.ok) return false;
      const body = await r.json();
      if (!body || typeof body.token !== "string" || !body.token) return false;
      token = body.token;
      try { sessionStorage.setItem("gis-token", token); } catch { /* private mode */ }
      return true;
    } catch { return false; }
  }

  /** A request to this server; ArcGIS refusals inside a 200 fail as an HTTP error does. The token goes nowhere else. */
  async function api(url, params = null, options = {}) {
    const headers = { Accept: "application/json" };
    let where = null;
    try { where = new URL(url, location.href); } catch { /* not an address */ }
    const own = !where || where.origin === location.origin;
    if (token && own) headers.Authorization = "Bearer " + token;
    let target = url;
    const init = { headers, method: options.method || "GET", credentials: own ? "same-origin" : "omit" };
    if (params) {
      const body = new URLSearchParams();
      for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null) body.set(k, String(v));
      const text = body.toString();
      if (init.method === "GET" && text.length + url.length < 1800) target = `${url}${url.includes("?") ? "&" : "?"}${text}`;
      else { init.method = "POST"; init.body = body; headers["Content-Type"] = "application/x-www-form-urlencoded"; }
    }
    const response = await fetch(target, init);
    const raw = await response.text();
    let body = null;
    try { body = raw ? JSON.parse(raw) : null; } catch { /* not JSON */ }
    const envelope = body && typeof body === "object" && body.error;
    if (!response.ok || envelope) {
      const failure = new Error((envelope && envelope.message) || `${response.status} ${response.statusText || ""}`.trim());
      failure.status = (envelope && Number(envelope.code)) || response.status;
      throw failure;
    }
    return body;
  }

  // --------------------------------------------------------------------------------------------- the page state

  const state = {
    item: null,       // the portal item
    raw: null,        // the configuration drawn: the published one, or the draft
    draft: false,     // whether `raw` is the draft
    model: null,      // X.read(raw)
    page: null,       // the page drawn
    size: null,       // the screen size drawn
    me: null,
    manages: false,
    designing: false,
    hasDraft: false,  // whether the item keeps a draft resource yet
    published: false, // whether the item has a published configuration
    publishedText: null, // the published configuration as text
    onRendered: null, // the builder's hook: the page was drawn again
    filterOn: new Map(), // a Filter widget's id → the indexes of its filters that are on
    views: new Map(),    // a section's id → the view it shows
    playing: new Map(),  // a section's id → its autoplay: { timer, on, ended } (step 43)
    splits: new Map(),   // a grid split's bar → the share the reader gave the part before it (step 45)
    folds: new Map(),    // an accordion's id → the set of its widgets the reader has open
    tabs: new Map(),     // a grid's tabs (layout id + node key) → the tab the reader chose
    view: null,          // the builder's: the view being edited, { section, view, width, height }
    held: null,          // the builder's: a widget's own layout being edited, { widget, slot, width, height }
    band: null,          // the builder's: "header" or "footer", being edited alone
    window: null,     // the builder's: the window being edited instead of a page
    editSize: "LARGE", // the builder's: the screen size being edited
    splashed: false,  // whether the windows that open with the experience have opened
  };

  /** A sentence for a screen reader only: what an action changed somewhere else on the page (WCAG 4.1.3). */
  /** Whether the reader last used the pointer on `el` rather than a key anywhere: the map's centre mark is the
   * keys' aim, and after a click or a tap on the map it sat on what the pointer drew (ux review 22, D12). */
  function pointerLast(el, then, keys) {
    let p = false;
    const off = () => { if (p) { p = false; setTimeout(then, 0); } };
    el.addEventListener("pointerdown", () => { p = true; then(); }, true);
    document.addEventListener("keydown", off, true);
    // The widget's own centre buttons aim with the mark, by touch as by keys.
    if (keys) keys.addEventListener("pointerdown", off, true);
    return () => p;
  }

  /** The map brought into view where it is wholly off screen, as a pick on it begins (ux review 22, C4). */
  function mapIntoView(map) {
    const el = map.getTargetElement(), m = el.getBoundingClientRect();
    if (m.bottom < 0 || m.top > window.innerHeight) el.scrollIntoView({ block: "nearest", behavior: window.matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
  }

  /** A panel that scrolls says that more of it is below, with a shade along its bottom edge while it does: on a phone
   * the panel scrolls inside the page, and its Print and Clear sat under the fold unseen (ux review 22, D9). */
  function moreBelow(el) {
    const check = () => el.classList.toggle("xbMoreBelow", el.scrollHeight - el.clientHeight - el.scrollTop > 4);
    let queued = false;
    const later = () => { if (!queued) { queued = true; requestAnimationFrame(() => { queued = false; check(); }); } };
    el.addEventListener("scroll", later, { passive: true });
    if (window.ResizeObserver) new ResizeObserver(later).observe(el);
    new MutationObserver(later).observe(el, { childList: true, subtree: true, attributes: true, attributeFilter: ["hidden"] });
    later();
  }

  /** The controls in an element the keyboard can reach, in order (inert aside: a stage is asked before it is shown). */
  function focusablesOf(el) {
    if (!el) return [];
    return [...el.querySelectorAll('a[href], button, input, select, textarea, summary, [tabindex]')]
      .filter(x => !x.disabled && (x.tabIndex >= 0 || x.hasAttribute("data-xb-tab")) && !x.closest("[hidden]") && x.getClientRects().length);
  }

  function heard(text) {
    const line = $("xbHeard");
    if (!line) return;
    line.textContent = "";
    // Emptied first, so the same sentence twice is announced twice.
    requestAnimationFrame(() => { line.textContent = text; });
  }

  function say(text, bad = false) {
    const line = $("xbSays");
    line.textContent = text ? t(text) : "";
    line.classList.toggle("bad", !!bad);
    line.hidden = !text;
  }

  // --------------------------------------------------------------------------------------------- colours

  /** A colour from the configuration, kept only if it is a colour: a theme variable, hex, rgb(a) or hsl(a), or a name. */
  function colour(c) {
    const s = String(c || "").trim();
    if (/^var\(--[a-z0-9-]+\)$/i.test(s) || /^#[0-9a-f]{3,8}$/i.test(s) || /^(rgb|hsl)a?\([\d\s.,%/]+\)$/i.test(s) || /^[a-z]{3,20}$/i.test(s)) return s;
    return "";
  }

  // --------------------------------------------------------------------------------------------- layouts

  const styleOf = (el, css) => { for (const [k, v] of Object.entries(css)) if (v !== null && v !== undefined) el.style[k] = v; };

  /**
   * One layout drawn into `host`: FIXED places each element on the host's area, ROW on twelve columns, COLUMN stacks;
   * a layout type not read yet stacks too, so nothing in it is lost (format §4). `owner` is the layout widget's config.
   */
  function drawLayout(layoutId, host, owner = null, stack = false) {
    const layout = state.model.layouts[layoutId];
    const type = layout && layout.type ? String(layout.type) : "FIXED";
    if (stack && type === "FIXED") return drawStacked(layout, layoutId, host);
    host.classList.add("xbLayout", `xb${type.charAt(0)}${type.slice(1).toLowerCase()}`);
    host.dataset.layout = layoutId || "";
    host.dataset.layoutType = type;
    if (!layout) return host;
    const cfg = owner && owner.config ? owner.config : {};
    const pad = X.padding((cfg.style && cfg.style.padding) || (layout.setting && layout.setting.padding));
    if (pad) host.style.padding = pad;
    if (type === "ROW" || type === "COLUMN") host.style.gap = X.space(cfg.space);
    if (type === "GRID") return drawGrid(layout, layoutId, host, owner ? D.stripTags(owner.label || "") : "");
    if (type === "FLOW") return drawFlow(layout, host);
    if (type === "ACCORDION") return drawAccordion(layout, host, owner);
    if (type === "FLEX_ROW") {
      host.style.gap = X.space(cfg.space);
      const st = cfg.style || {};
      if (["flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"].includes(st.justifyContent)) host.style.justifyContent = st.justifyContent;
      if (["stretch", "flex-start", "flex-end", "center", "baseline"].includes(st.alignItems)) host.style.alignItems = st.alignItems;
    }
    if (type === "COLUMN" && cfg.style) {
      const just = { "flex-start": "flex-start", "flex-end": "flex-end", center: "center", "space-between": "space-between", "space-around": "space-around" };
      if (just[cfg.style.justifyContent]) host.style.justifyContent = just[cfg.style.justifyContent];
      if (["stretch", "flex-start", "flex-end", "center"].includes(cfg.style.alignItems)) host.style.alignItems = cfg.style.alignItems;
    }
    for (const el of X.elements(layout)) {
      const section = el.type === "SECTION" && el.sectionId ? String(el.sectionId) : null;
      if (el.type && el.type !== "WIDGET" && !el.widgetId && !section) continue;
      const cell = document.createElement("div");
      cell.className = "xbCell";
      cell.dataset.key = el.key;
      if (type === "FIXED") styleOf(cell, X.fixedStyle(el));
      else if (type === "ROW") styleOf(cell, X.rowStyle(el));
      else if (type === "COLUMN") styleOf(cell, X.columnStyle(el));
      else if (type === "FLEX_ROW") styleOf(cell, X.flowStyle(el));
      if (section) cell.appendChild(drawSection(section));
      else if (el.widgetId) cell.appendChild(drawWidget(el.widgetId));
      // A placeholder (format §5.31): a WIDGET element no widget fills. The reader sees nothing there; the builder
      // draws it, so that it can be chosen and filled.
      else if (state.designing) cell.classList.add("xbPlaceCell");
      host.appendChild(cell);
    }
    return host;
  }

  /**
   * A FLOW layout (ADR-361 §5.35 step 45), the page of 4,493 scrolling pages: its elements one under another in
   * their order, `gutter` pixels apart, each as wide and as tall as its setting says; a floating one stays in its
   * area of the screen as the page scrolls; one with a scroll-in effect arrives as it comes into sight, for a reader
   * who has not asked for less motion. A screen group is drawn as one element across the page (step 70).
   */
  function drawFlow(layout, host) {
    const st = isObj(layout.setting) ? layout.setting : {};
    const gutter = Number(st.gutter);
    host.style.rowGap = Number.isFinite(gutter) && gutter >= 0 ? `${Math.min(gutter, 400)}px` : "0px";
    const pad = X.padding(isObj(st.style) ? st.style.padding : null);
    if (pad) host.style.padding = pad;
    const arriving = [];
    for (const el of X.elements(layout)) {
      const section = el.type === "SECTION" && el.sectionId ? String(el.sectionId) : null;
      const group = el.type === "SCREEN_GROUP" && el.screenGroupId ? String(el.screenGroupId) : null;
      if (group) {
        const cell = document.createElement("div");
        cell.className = "xbCell xbFlowItem xbScreenCell";
        cell.dataset.key = el.key;
        cell.appendChild(drawScreenGroup(group));
        host.appendChild(cell);
        continue;
      }
      if (!el.widgetId && !section) continue;
      const cell = document.createElement("div");
      cell.className = "xbCell xbFlowItem";
      cell.dataset.key = el.key;
      const float = X.flowFloat(el);
      if (float) {
        cell.classList.add("floating");
        styleOf(cell, { ...float, width: X.length(el.setting && el.setting.width) || X.length(el.bbox && el.bbox.width) || null, height: X.length(el.bbox && el.bbox.height) || null });
      } else styleOf(cell, X.flowItemStyle(el));
      cell.appendChild(section ? drawSection(section) : drawWidget(el.widgetId));
      const fx = state.designing ? "" : X.flowScrollIn(el);
      if (fx && !float && !calmReader()) { cell.classList.add("xbScrollIn", `xbIn-${fx}`); arriving.push(cell); }
      host.appendChild(cell);
    }
    const floor = X.elements(layout).map(el => X.flowFloat(el) && el.setting && Number(el.setting.floatingArea) >= 7
      ? (parseFloat(X.length(el.bbox && el.bbox.height)) || 0) + (Number(el.setting.offsetY) || 0) : 0);
    const room = Math.max(0, ...floor);
    if (room && !state.designing) { host.style.paddingBlockEnd = `${Math.min(room + 8, 600)}px`; host.style.scrollPaddingBlockEnd = `${Math.min(room + 8, 600)}px`; }
    if (arriving.length && typeof window.IntersectionObserver === "function") {
      const seen = new IntersectionObserver(entries => {
        for (const e of entries) if (e.isIntersecting) { e.target.classList.add("seen"); seen.unobserve(e.target); }
      }, { threshold: 0, rootMargin: ["0px", "0px", "-10%", "0px"].join(" ") });
      for (const c of arriving) seen.observe(c);
    } else for (const c of arriving) c.classList.add("seen");
    return host;
  }

  /** The element a page scrolls in: the nearest one above `el` whose content scrolls, or null where the window does. */
  function scrollerOf(el) {
    for (let p = el.parentElement; p && p !== document.body && p !== document.documentElement; p = p.parentElement) {
      const o = getComputedStyle(p).overflowY;
      if (o === "auto" || o === "scroll") return p;
    }
    return null;
  }

  /**
   * A screen group (ADR-361 §5.35 step 70): a main stage held on the screen while the panels scroll past it; the
   * stage shows the screen whose panel last crossed the trigger line, changing by fading, covering or pushing — at
   * once for a reader who asked for less motion. The stages not shown are inert, so that neither the keyboard nor a
   * screen reader finds what cannot be seen. In the builder each screen is drawn as its own block, its panel over or
   * beside its stage, so that every widget in it can be chosen.
   */
  function drawScreenGroup(gid) {
    const m = state.model;
    const look = X.screenGroupLook(m.screenGroups[gid]);
    const box = document.createElement("section");
    box.classList.add("xbScreens", "xbMain-" + look.main);
    box.dataset.screenGroup = gid;
    box.setAttribute("aria-label", D.stripTags(look.label) || t("Screen group"));
    const screens = look.screens.map(id => [id, m.screens[id]]).filter(([, s]) => isObj(s));
    if (!screens.length) { box.innerHTML = `<p class="xbBox">${h(t("This screen group has no screen yet."))}</p>`; return box; }
    const space = look.space.px !== undefined ? `${look.space.px}px` : `calc(var(--xb-stage-h) * ${look.space.share})`;
    const layoutOf = map => X.layoutFor(map, state.size, m.mainSize);
    const mainOf = (s, sid) => {
      const mb = isObj(s.main) ? s.main : {};
      const main = document.createElement("div");
      main.className = "xbStageMain";
      main.dataset.screen = sid;
      viewLookOn(main, X.screenLook(mb));
      main.appendChild(drawLayout(layoutOf(mb.layout), document.createElement("div")));
      return main;
    };
    // On a phone a panel at its author's share of the width leaves a few letters a line (ux review 2026-12-24, B2):
    // there it is over the stage, in the middle, as wide as the screen allows up to 480 px.
    // The builder's phone view draws it as a phone shows it (ux review 30, B3).
    const narrow = state.designing ? state.size === "SMALL" : window.innerWidth < 600;
    const paneOf = p => {
      if (narrow) p = { ...p, side: "center", overlay: true, size: "min(100% - 32px, 480px)", offset: "0px" };
      const pane = document.createElement("div");
      pane.classList.add("xbScreenPanel", "side-" + p.side);
      styleOf(pane, { width: p.size, padding: p.padding });
      if (p.side === "left") { pane.style.marginLeft = p.offset; pane.style.marginRight = "auto"; }
      else if (p.side === "right") { pane.style.marginLeft = "auto"; pane.style.marginRight = p.offset; }
      if (look.stretch) pane.style.minHeight = "var(--xb-stage-h)";
      viewLookOn(pane, p.look);
      const inner = drawLayout(layoutOf(p.layout), document.createElement("div"));
      if (p.gap) inner.style.gap = p.gap;
      pane.appendChild(inner);
      return pane;
    };
    // Beside the stage rather than over it, the panel's side of the stage is left to the panel.
    // As wide as the panel is at its least (its 280-pixel floor), so it covers none of the stage (ux review 31, B5).
    const beside = (main, p) => { if (p && !narrow && !p.overlay && p.side !== "center") main.style[p.side] = `calc(max(${p.size}, min(100% - 32px, 280px)) + ${p.offset})`; };
    const fit = () => {
      const sc = scrollerOf(box);
      const tall = sc ? sc.clientHeight : window.innerHeight;
      box.style.setProperty("--xb-stage-h", `${Math.max(200, tall)}px`);
    };
    if (state.designing) {
      box.classList.add("flat");
      screens.forEach(([sid, s], i) => {
        const p = X.screenPanel(s);
        const one = document.createElement("div");
        one.className = "xbScreenFlat";
        if (i) one.style.marginBlockStart = space;
        one.setAttribute("aria-label", t("Screen {0}: {1}", i + 1, D.stripTags(s.label || "") || sid));
        one.setAttribute("role", "group");
        const main = mainOf(s, sid);
        beside(main, p);
        one.appendChild(main);
        if (p) one.appendChild(paneOf(p));
        box.appendChild(one);
      });
      requestAnimationFrame(fit);
      return box;
    }
    const stage = document.createElement("div");
    stage.className = "xbStage";
    const panels = document.createElement("div");
    panels.className = "xbPanels";
    panels.style.paddingBlockEnd = `calc(var(--xb-stage-h) * ${1 - look.trigger})`;
    const mains = [], slots = [], arriving = [];
    screens.forEach(([sid, s], i) => {
      const p = X.screenPanel(s);
      const main = mainOf(s, sid);
      beside(main, p);
      main.inert = true;
      stage.appendChild(main);
      mains.push(main);
      const slot = document.createElement("div");
      slot.className = "xbScreenSlot";
      slot.dataset.screen = sid;
      slot.tabIndex = -1;
      if (i) slot.style.marginBlockStart = space;
      if (p) {
        const pane = paneOf(p);
        if (look.panel === "fade" && !calmReader()) { pane.classList.add("xbScrollIn", "xbIn-fade"); arriving.push(pane); }
        slot.appendChild(pane);
      } else slot.classList.add("bare");
      // The keyboard's way into this screen's stage (ux review 30, B1): the stages come before the panels and all but the
      // shown one are inert, so a control in stage 2 could not be reached. Shown only while the stage has one.
      const into = document.createElement("button");
      into.type = "button";
      into.className = "xbToStage";
      into.textContent = t("Go to this screen's content");
      into.hidden = true;
      // Beside its own panel, on the side the author put it, in Arabic too (ux review 31, B3).
      if (p && !narrow && (p.side === "left" || p.side === "right")) { into.style.insetInlineStart = "auto"; into.style[p.side] = "16px"; }
      into.addEventListener("click", () => { show(i); enter(i); const f = focusablesOf(mains[i])[0]; if (f) f.focus(); });
      slot.appendChild(into);
      panels.appendChild(slot);
      slots.push(slot);
    });
    box.append(stage, panels);
    // Tab past a stage's last control, or Shift+Tab before its first, goes back to the button that led there, and on.
    stage.addEventListener("keydown", e => {
      if (e.key !== "Tab") return;
      const i = mains.findIndex(m => m.contains(e.target));
      if (i < 0) return;
      const all = focusablesOf(mains[i]);
      if (e.target !== (e.shiftKey ? all[0] : all[all.length - 1])) return;
      const into = slots[i].querySelector(".xbToStage");
      if (!into || into.hidden) return;
      e.preventDefault();
      into.focus();
    });
    // A stage's controls are out of the Tab order until its button lets the keyboard in (ux review 31, B1): the shown
    // stage is not inert (the pointer needs it) and comes before the panels, so Tab met it before its panel and
    // Shift+Tab went round it. They are back in only while the focus is in that stage.
    let entered = -1;
    const quiet = j => { for (const x of focusablesOf(mains[j])) if (!x.hasAttribute("data-xb-tab")) { x.dataset.xbTab = x.getAttribute("tabindex") ?? ""; x.tabIndex = -1; } };
    const enter = j => {
      if (entered >= 0 && entered !== j) quiet(entered);
      entered = j;
      for (const x of mains[j].querySelectorAll("[data-xb-tab]")) { const was = x.dataset.xbTab; delete x.dataset.xbTab; if (was === "") x.removeAttribute("tabindex"); else x.setAttribute("tabindex", was); }
    };
    stage.addEventListener("focusout", e => {
      if (entered < 0 || (e.relatedTarget && mains[entered].contains(e.relatedTarget))) return;
      const j = entered; entered = -1; quiet(j);
    });
    const stageSaid = () => mains.forEach((m, j) => {
      if (j !== entered) quiet(j);
      const into = slots[j] && slots[j].querySelector(".xbToStage");
      if (into) into.hidden = !focusablesOf(m).length;
    });
    let at = -1;
    const show = i => {
      if (i === at) return;
      const back = i < at;
      // The focus in a stage that goes is given to its screen's panel, not dropped to the page (ux B4).
      const lost = mains.some((el, j) => j !== i && el.contains(document.activeElement));
      mains.forEach((el, j) => {
        el.classList.toggle("on", j === i);
        el.classList.toggle("before", j < i);
        el.classList.toggle("leaving", back && j === at);
        el.inert = j !== i;
      });
      at = i;
      box.dataset.shown = screens[i][0];
      stageSaid();
      // A panel jumped past from below the screen to above it never meets the observer; shown, it is seen (ux review 30, B6).
      const fading = slots[i].querySelector(".xbScrollIn");
      if (fading) fading.classList.add("seen");
      if (lost) slots[i].focus({ preventScroll: true });
      if (back) setTimeout(() => { for (const el of mains) if (!el.classList.contains("on")) el.classList.remove("leaving"); }, 600);
    };
    let queued = false, joined = false;
    const pick = () => {
      queued = false;
      if (!box.isConnected) { if (joined) { removeEventListener("scroll", later, true); removeEventListener("resize", resized); } return; }
      joined = true;
      const sc = scrollerOf(box);
      const top = sc ? sc.getBoundingClientRect().top : 0;
      const line = top + box.style.getPropertyValue("--xb-stage-h").replace("px", "") * look.trigger;
      let i = 0;
      slots.forEach((s, j) => { if (s.getBoundingClientRect().top <= line + 1) i = j; });
      show(i);
    };
    const later = () => { if (!queued) { queued = true; requestAnimationFrame(pick); } };
    const resized = () => { fit(); later(); };
    addEventListener("scroll", later, { capture: true, passive: true });
    addEventListener("resize", resized);
    // The keyboard reaching a panel brings its screen with it (ux review 2026-12-24, B1): the browser scrolls a focused
    // control only into view, short of the trigger line, so the slot is brought to the line.
    panels.addEventListener("focusin", e => {
      const i = slots.findIndex(s => s.contains(e.target));
      if (i < 0) return;
      const sc = scrollerOf(box);
      const top = sc ? sc.getBoundingClientRect().top : 0;
      const line = top + box.style.getPropertyValue("--xb-stage-h").replace("px", "") * look.trigger;
      const off = slots[i].getBoundingClientRect().top - line;
      const next = slots[i + 1];
      // Already at the line, or past it with the next one not yet there: this screen is shown as it is.
      if (!(off <= 1 && (!next || next.getBoundingClientRect().top > line + 1))) (sc || document.scrollingElement).scrollBy({ top: off, behavior: "instant" });
      // A control reached while its panel fades in is shown at once, not faint (ux review 30, B2; 31, B4: no fade either).
      const fading = slots[i].querySelector(".xbScrollIn");
      if (fading) fading.classList.add("seen", "now");
      show(i);
    });
    show(0);
    requestAnimationFrame(() => { fit(); pick(); stageSaid(); });
    // A stage's widgets draw late (a map); its button is shown once they have a control.
    let saidQueued = false;
    if (typeof MutationObserver === "function") new MutationObserver(() => {
      if (saidQueued) return;
      saidQueued = true;
      requestAnimationFrame(() => { saidQueued = false; stageSaid(); });
    }).observe(stage, { childList: true, subtree: true });
    if (arriving.length && typeof window.IntersectionObserver === "function") {
      const seen = new IntersectionObserver(entries => {
        for (const e of entries) if (e.isIntersecting) { e.target.classList.add("seen"); seen.unobserve(e.target); }
      }, { threshold: 0, rootMargin: ["0px", "0px", "-10%", "0px"].join(" ") });
      for (const c of arriving) seen.observe(c);
    } else for (const c of arriving) c.classList.add("seen");
    return box;
  }

  /**
   * A bar between two parts of a GRID split the reader may move (step 45, `resizable`, 248 grids): dragged, or with
   * the focus on it the arrow keys move it five in a hundred at a time, Home and End to its ends — the ARIA window
   * splitter. The parts keep the share the reader gave them while the page is open.
   */
  function splitBar(box, before, after, down, memo, name) {
    const bar = document.createElement("div");
    bar.className = "xbSplitBar";
    bar.tabIndex = 0;
    bar.setAttribute("role", "separator");
    bar.setAttribute("aria-orientation", down ? "horizontal" : "vertical");
    bar.setAttribute("aria-valuemin", "10");
    bar.setAttribute("aria-valuemax", "90");
    bar.setAttribute("aria-label", t("Size of the parts of “{0}”", name || t("Grid")));
    before.id = before.id || `xbPart-${memo.replace(/[^A-Za-z0-9_-]/g, "_")}`;
    bar.setAttribute("aria-controls", before.id);
    const grow = el => Number(el.style.flexGrow) || 1;
    const share = () => grow(before) / (grow(before) + grow(after));
    const set = f => {
      const sum = grow(before) + grow(after);
      const k = Math.min(0.9, Math.max(0.1, f));
      before.style.flexGrow = String(sum * k);
      after.style.flexGrow = String(sum * (1 - k));
      say(k);
      state.splits.set(memo, k);
    };
    // The value read out names each part's share (ux round 23, D6), the first part being the one before the bar.
    function say(k) {
      const a = Math.round(k * 100);
      bar.setAttribute("aria-valuenow", String(a));
      bar.setAttribute("aria-valuetext", t("First part {0}%, second part {1}%", a, 100 - a));
    }
    const kept = state.splits.get(memo);
    if (Number.isFinite(kept)) set(kept); else say(share());
    bar.addEventListener("keydown", e => {
      const rtl = !down && getComputedStyle(box).direction === "rtl";
      const by = { ArrowRight: rtl ? -0.05 : 0.05, ArrowLeft: rtl ? 0.05 : -0.05, ArrowDown: 0.05, ArrowUp: -0.05 }[e.key];
      if (by !== undefined && (down ? /Up|Down/.test(e.key) : /Left|Right/.test(e.key))) { e.preventDefault(); set(share() + by); return; }
      if (e.key === "Home") { e.preventDefault(); set(0.1); } else if (e.key === "End") { e.preventDefault(); set(0.9); }
      // A larger step, as a separator's PageUp and PageDown are (ux review 24, D7).
      else if (e.key === "PageUp" || e.key === "PageDown") { e.preventDefault(); set(share() + (e.key === "PageUp" ? 0.1 : -0.1)); }
    });
    bar.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      e.preventDefault();
      bar.setPointerCapture(e.pointerId);
      const a = before.getBoundingClientRect(), z = after.getBoundingClientRect(), b = bar.getBoundingClientRect();
      const rtl = !down && getComputedStyle(box).direction === "rtl";
      const off = down ? e.clientY - (b.top + b.height / 2) : e.clientX - (b.left + b.width / 2);
      const move = ev => {
        const x = ev.clientX - (down ? 0 : off), y = ev.clientY - (down ? off : 0);
        // The parts share what the bar leaves, so the bar's centre is mapped over that span, not over the bar too:
        // otherwise it jumps a few pixels at its ends (ux round 26, F26-1).
        const f = down ? (y - b.height / 2 - a.top) / (z.bottom - a.top - b.height)
          : rtl ? (a.right - x - b.width / 2) / (a.right - z.left - b.width) : (x - b.width / 2 - a.left) / (z.right - a.left - b.width);
        set(f);
      };
      const up = () => { bar.removeEventListener("pointermove", move); bar.removeEventListener("pointerup", up); bar.removeEventListener("pointercancel", up); window.dispatchEvent(new Event("resize")); };
      bar.addEventListener("pointermove", move);
      bar.addEventListener("pointerup", up);
      bar.addEventListener("pointercancel", up);
    });
    return bar;
  }

  /** A cell holding a widget or a section; an empty one holds nothing, and says so only to the builder. */
  function gridLeaf(node) {
    const cell = document.createElement("div");
    cell.className = "xbCell xbGridLeaf";
    cell.dataset.key = node.key;
    if (node.sectionId) cell.appendChild(drawSection(node.sectionId));
    else if (node.widgetId) cell.appendChild(drawWidget(node.widgetId));
    else {
      cell.classList.add("empty");
      if (state.designing) cell.innerHTML = `<span class="xbGridEmpty">${h(t("Empty"))}</span>`;
    }
    return cell;
  }

  /** What a tab is called: its widget's or section's label. */
  function tabName(node) {
    if (node.sectionId) return sectionName(node.sectionId);
    const w = node.widgetId ? state.model.widgets[node.widgetId] : null;
    return (w && D.stripTags(w.label || "")) || (w ? X.kindName(X.kindOf(w)) : t("Empty"));
  }

  /**
   * A GRID layout (ADR-361 §5.21, format §4.1): splits share their side by `bbox.width`, `splitSize` apart in
   * `splitColor`; tabs are a tab list over one panel at a time, opening on `activeTab`. A grid whose `resizable` is
   * true (248 grids) has a bar between its parts that the reader moves (step 45).
   */
  function drawGrid(layout, layoutId, host, name = "") {
    const s = layout.setting || {};
    const gap = Number.isFinite(Number(s.splitSize)) && Number(s.splitSize) >= 0 ? `${Number(s.splitSize)}px` : "1px";
    const line = colour(s.splitColor);
    const tree = X.gridTree(layout);
    const node = n => {
      if (n.kind === "leaf") return gridLeaf(n);
      if (n.kind === "tabs") return gridTabs(n, layoutId, name);
      const box = document.createElement("div");
      box.className = `xbSplit ${n.kind}`;
      box.style.gap = gap;
      if (line) box.style.background = line;
      const total = n.children.reduce((a, c) => a + (c.share || 0), 0) || n.children.length;
      const movable = s.resizable === true && !state.designing && n.children.length > 1;
      let last = null;
      n.children.forEach((c, i) => {
        const part = node(c);
        part.style.flex = `${(c.share || total / n.children.length) / total} 1 0`;
        // A bar the reader moves stands where the split line is (step 45), as wide as the line or wider.
        if (movable && last) box.appendChild(splitBar(box, last, part, n.kind === "down", `${layoutId}#${n.key}#${i}`, name));
        box.appendChild(part);
        last = part;
      });
      if (movable) { box.classList.add("movable"); box.style.setProperty("--xb-split", gap); box.style.gap = "0px"; }
      return box;
    };
    if (tree) host.appendChild(node(tree));
    return host;
  }

  /** A GRID's tabs: arrow keys, Home and End move along the list (the ARIA tabs pattern), and the choice is kept. */
  function gridTabs(n, layoutId, name = "") {
    const box = document.createElement("div");
    box.className = "xbGridTabs";
    const list = document.createElement("div");
    list.className = "xbTabList";
    list.setAttribute("role", "tablist");
    // Named for its grid, so a screen reader says more than "tab list" (eighth ux review).
    list.setAttribute("aria-label", name || t("Grid"));
    box.appendChild(list);
    const memo = `${layoutId}#${n.key}`;
    const kept = state.tabs.get(memo);
    let at = Number.isInteger(kept) && kept < n.children.length ? kept : n.activeTab;
    const base = `xbTab-${String(layoutId).replace(/[^\w-]/g, "_")}-${n.key}`;
    const tabs = [], panels = [];
    n.children.forEach((c, i) => {
      const tab = document.createElement("button");
      tab.type = "button";
      tab.className = "xbTab";
      tab.id = `${base}-t${i}`;
      tab.setAttribute("role", "tab");
      tab.setAttribute("aria-controls", `${base}-p${i}`);
      tab.textContent = c.kind === "leaf" ? tabName(c) : t("Tab {0}", i + 1);
      // An author's name stays as written (ninth ux review: "About" was translated, "Sources" not).
      if (c.kind === "leaf" && !c.empty) tab.setAttribute("translate", "no");
      list.appendChild(tab);
      const panel = document.createElement("div");
      panel.className = "xbTabPanel";
      panel.id = `${base}-p${i}`;
      panel.setAttribute("role", "tabpanel");
      panel.setAttribute("aria-labelledby", tab.id);
      panel.appendChild(c.kind === "leaf" ? gridLeaf(c) : drawGridNode(c, layoutId, name));
      // An empty tab is the author's to fill; the reader is not offered it (eighth ux review).
      if (c.kind === "leaf" && c.empty && !state.designing) { tab.hidden = true; tab.dataset.empty = "true"; }
      box.appendChild(panel);
      tabs.push(tab); panels.push(panel);
    });
    const show = (i, focus) => {
      at = i;
      state.tabs.set(memo, i);
      tabs.forEach((tab, k) => { tab.setAttribute("aria-selected", String(k === i)); tab.tabIndex = k === i ? 0 : -1; });
      panels.forEach((p, k) => { p.hidden = k !== i; });
      if (focus) tabs[i].focus();
    };
    tabs.forEach((tab, i) => tab.addEventListener("click", () => show(i, false)));
    const live = tabs.map((tab, i) => i).filter(i => !tabs[i].hidden);
    if (live.length && !live.includes(at)) at = live[0];
    list.addEventListener("keydown", e => {
      const rtl = getComputedStyle(list).direction === "rtl";
      const step = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1 }[e.key];
      let to = null;
      const k = live.indexOf(at);
      if (step) to = live[(k + step + live.length) % live.length];
      else if (e.key === "Home") to = live[0];
      else if (e.key === "End") to = live[live.length - 1];
      if (to === null) return;
      e.preventDefault();
      show(to, true);
    });
    if (tabs.length) show(at, false);
    return box;
  }

  /** One node of a GRID tree drawn on its own, for a tab that holds a split. */
  function drawGridNode(n, layoutId, name = "") {
    const layout = state.model.layouts[layoutId] || { setting: {} };
    const s = layout.setting || {};
    const host = document.createElement("div");
    host.className = "xbGridPart";
    return drawGrid({ type: "GRID", setting: { ...s, rootItem: n.key }, content: layout.content || {} }, layoutId, host, name);
  }

  /**
   * An ACCORDION (ADR-361 §5.21, format §4.3): a heading button per widget opens its panel; `singleMode` keeps one
   * open, `showToggleAll` offers all at once. It opens on `expandedItems`, none when it lists none (INFERRED (z)); the
   * builder shows every panel open, so each can be chosen.
   */
  function drawAccordion(layout, host, owner) {
    const c = owner && owner.config ? owner.config : {};
    const id = owner ? String(owner.id) : String(host.dataset.layout);
    const items = X.elements(layout).filter(el => el.widgetId);
    const ids = items.map(el => String(el.widgetId));
    if (!state.folds.has(id)) state.folds.set(id, X.accordionOpen(owner, ids));
    const open = state.folds.get(id);
    const single = c.singleMode === true;
    host.style.gap = X.space(Number.isFinite(Number(c.gap)) ? Number(c.gap) : 4);
    const panelPad = X.padding(c.panel && c.panel.padding);
    const base = `xbAcc-${id.replace(/[^\w-]/g, "_")}`;
    const rows = [];
    let all = null;
    if (c.showToggleAll === true && !single && items.length > 1 && !state.designing) {
      all = document.createElement("button");
      all.type = "button";
      all.className = "xbAccAll";
      host.appendChild(all);
    }
    const sync = () => {
      for (const r of rows) {
        const on = state.designing || open.has(r.wid);
        r.btn.setAttribute("aria-expanded", String(on));
        r.panel.hidden = !on;
      }
      if (all) {
        const every = ids.every(w => open.has(w));
        all.textContent = t(every ? "Collapse all" : "Expand all");
        all.dataset.every = String(every);
      }
    };
    items.forEach((el, i) => {
      const wid = String(el.widgetId);
      const item = document.createElement("div");
      item.className = "xbAccItem";
      const head = document.createElement("h3");
      head.className = "xbAccHead";
      const btn = document.createElement("button");
      btn.type = "button";
      btn.id = `${base}-h${i}`;
      btn.setAttribute("aria-controls", `${base}-p${i}`);
      if (c.header && c.header.togglePosition === "left") btn.classList.add("lead");
      accLook(btn, head, c.header);
      // Every panel is open while designing, so a heading opens nothing then, and says so (eighth ux review).
      // Every panel is open while designing, so a heading is no stop on the way (ninth ux review, 2.4.3).
      if (state.designing) { head.inert = true; btn.title = t("Every panel is open while you design."); }
      const w = state.model.widgets[wid];
      // The widget's icon before its name where the header says so (step 45, 1,001 of 3,204).
      const hd = isObj(c.header) ? c.header : {};
      const icon = hd.showWidgetIcon === true && w ? `<svg class="xbAccIcon" viewBox="0 0 24 24" aria-hidden="true" focusable="false"${Number(hd.widgetIconSize) >= 10 && Number(hd.widgetIconSize) <= 48 ? ` width="${Number(hd.widgetIconSize)}" height="${Number(hd.widgetIconSize)}"` : ""}>${X.iconOf(X.kindOf(w.uri))}</svg>` : "";
      btn.innerHTML = `${icon}<span class="xbAccName" translate="no">${h((w && D.stripTags(w.label || "")) || (w ? X.kindName(X.kindOf(w)) : wid))}</span>`
        + `<svg class="xbAccMark" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 9l6 6 6-6"/></svg>`;
      // The widget's own icon, where it has one, in place of the one drawn for its kind (§5.35 step 69).
      const ownIcon = icon && isObj(w.icon) ? X.svgIcon(w.icon) : { svg: "" };
      if (ownIcon.svg) {
        const n = Number(hd.widgetIconSize) >= 10 && Number(hd.widgetIconSize) <= 48 ? Number(hd.widgetIconSize) : 20;
        const mark = iconMark(ownIcon.svg, `inline-size:${n}px;block-size:${n}px`);
        mark.classList.add("xbAccIcon", "own");
        btn.querySelector(".xbAccIcon").replaceWith(mark);
      }
      // The header's own icons for opening and closing (§5.35 step 69; of 3,213 accordions, 3,163 carry one to open and 3,153 one to close): the one
      // that opens it while it is closed, the one that closes it while it is open, at their size and colour.
      const opens = X.svgIcon(hd.expandIcon), closes = X.svgIcon(hd.collapseIcon);
      if (opens.svg && closes.svg) {
        const pair = document.createElement("span");
        pair.className = "xbAccMark own";
        pair.setAttribute("aria-hidden", "true");
        const off = iconMark(opens.svg, opens.css), on = iconMark(closes.svg, closes.css);
        off.classList.add("off");
        on.classList.add("on");
        pair.append(off, on);
        btn.querySelector(".xbAccMark").replaceWith(pair);
      }
      head.appendChild(btn);
      const panel = document.createElement("div");
      panel.className = "xbAccPanel xbCell";
      panel.id = `${base}-p${i}`;
      panel.dataset.key = el.key;
      const auto = el.setting && el.setting.autoProps && el.setting.autoProps.height === "AUTO";
      const tall = X.length(el.bbox && el.bbox.height);
      panel.style.height = !auto && tall && tall !== "auto" ? tall : "auto";
      if (auto || !tall) panel.classList.add("auto");
      if (panelPad) panel.style.padding = panelPad;
      const bg = colour(c.panel && c.panel.backgroundColor);
      if (bg) panel.style.background = bg;
      const ink = colour(c.panel && c.panel.textColor);
      if (ink) panel.style.color = ink;
      panel.appendChild(drawWidget(wid));
      item.append(head, panel);
      host.appendChild(item);
      rows.push({ wid, btn, panel });
      btn.addEventListener("click", () => {
        if (state.designing) return;
        if (open.has(wid)) open.delete(wid);
        else { if (single) open.clear(); open.add(wid); }
        sync();
      });
    });
    if (all) all.addEventListener("click", () => {
      if (state.designing) return;
      const every = ids.every(w => open.has(w));
      open.clear();
      if (!every) ids.forEach(w => open.add(w));
      sync();
      heard(t(every ? "All sections are collapsed." : "All sections are expanded."));
    });
    sync();
    return host;
  }

  /**
   * An accordion header's own look (step 45, every one of the corpus's 3,204 carries it): its colour closed and open
   * (`collapsedColor`, `expandedColor`), its text's colour, weight and size, its corners, its padding, the lines above
   * and below it, and the colour of its widget's icon. Given to CSS as variables, so the open colour follows
   * `aria-expanded` and forced colours still win.
   */
  function accLook(btn, head, hd) {
    if (!isObj(hd)) return;
    const set = (k, v) => { if (v) btn.style.setProperty(k, v); };
    set("--xb-acc-bg", colour(hd.collapsedColor));
    set("--xb-acc-bg-open", colour(hd.expandedColor) || colour(hd.collapsedColor));
    const ts = isObj(hd.textStyle) ? hd.textStyle : {};
    set("--xb-acc-ink", colour(ts.color));
    if (ts.bold === true) btn.style.fontWeight = "600"; else if (ts.bold === false) btn.style.fontWeight = "400";
    const size = X.length(ts.size);
    if (size && /px$/.test(size) && parseFloat(size) >= 10 && parseFloat(size) <= 40) btn.style.fontSize = size;
    set("--xb-acc-icon", colour(hd.widgetIconColor));
    const pad = X.padding(hd.padding);
    if (pad) btn.style.padding = pad;
    const r = X.padding(hd.borderRadius);
    if (r) { btn.style.borderRadius = r; head.style.borderRadius = r; }
    const line = b => {
      if (!isObj(b)) return "";
      const w = X.length(b.width);
      return w && w !== "0px" ? `${w} ${["solid", "dashed", "dotted", "double"].includes(b.type) ? b.type : "solid"} ${colour(b.color) || "var(--light-500)"}` : "";
    };
    if (line(hd.borderTop)) head.style.borderTop = line(hd.borderTop);
    if (line(hd.borderBottom)) head.style.borderBottom = line(hd.borderBottom);
  }

  /** A FIXED layout read top to bottom at full width, for a phone the page has no layout for (X.stacked). */
  function drawStacked(layout, layoutId, host) {
    host.classList.add("xbLayout", "xbStacked");
    host.dataset.layout = layoutId || "";
    // Not FIXED to the builder: a stacked page is read, not placed (ADR-361 §5.14).
    host.dataset.layoutType = "STACKED";
    for (const el of X.stacked(layout, state.model.widgets)) {
      const section = el.type === "SECTION" && el.sectionId ? String(el.sectionId) : null;
      if (!el.widgetId && !section) continue;
      const cell = document.createElement("div");
      cell.className = "xbCell";
      cell.dataset.key = el.key;
      cell.style.height = el.stackHeight;
      cell.appendChild(section ? drawSection(section) : drawWidget(el.widgetId));
      host.appendChild(cell);
    }
    return host;
  }

  // --------------------------------------------------------------------------------------------- sections and views

  const sectionName = sid => D.stripTags(((state.model.sections[sid] || {}).label) || "") || t("Section");
  /** A view's name: its `label`, or its place in the section, as the templates' views carry no name (INFERRED (s)). */
  const viewName = (sid, vid) => D.stripTags(((state.model.views[vid] || {}).label) || "") || t("View {0}", X.sectionViews(state.model, sid).indexOf(vid) + 1);
  /** The view a section shows: the one last chosen, or the one it opens on (`defaultView`, step 43). */
  const currentView = sid => { const views = X.sectionViews(state.model, sid); const at = state.views.get(sid); return views.includes(at) ? at : X.sectionStart(state.model, sid); };
  /** Whether the reader has asked for less motion: a section then changes at once and does not play by itself. */
  const calmReader = () => !!(window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches);
  // Names joined as the page's language joins them — "a, b and c", "a، b و c" — not by a comma written in (ux round 86, B8).
  const joinNames = names => {
    try { return new Intl.ListFormat(document.documentElement.lang || undefined, { style: "long", type: "conjunction" }).format(names.map(String)); }
    catch { return names.join(", "); }
  };

  /**
   * A section (ADR-361 §5.15, format §3.2): its views drawn once, the one shown and the others hidden, so a map or a
   * selection in a view keeps its state when the reader comes back to it. Arrows and dots change the view when the
   * section says so (`arrowsNav`, `dotsNav`); so do a Navigator and a link to a view. A view changes with the section's
   * transition (step 43), unless the reader asked for less motion; a section that plays by itself has a button that
   * pauses it, and pauses while the pointer or the focus is in it (WCAG 2.2.2).
   */
  function drawSection(sid) {
    const m = state.model;
    const s = m.sections[sid];
    const frame = document.createElement("div");
    frame.className = "xbWidget xbSectionFrame";
    frame.dataset.widget = sid;
    frame.dataset.kind = "section";
    if (!isObj(s)) {
      frame.classList.add("xbMissing");
      frame.innerHTML = `<p class="xbBox">${h(t("A section this experience names is not in it."))}</p>`;
      return frame;
    }
    const views = X.sectionViews(m, sid);
    if (!views.length) { frame.innerHTML = `<p class="xbBox">${h(t("This section has no view yet."))}</p>`; return frame; }
    const shown = state.designing && state.view && state.view.section === sid ? state.view.view : currentView(sid);
    const region = document.createElement("section");
    region.className = "xbSection";
    region.dataset.section = sid;
    region.setAttribute("aria-label", sectionName(sid));
    for (const vid of views) {
      const v = m.views[vid];
      const pane = document.createElement("div");
      pane.className = "xbView";
      pane.dataset.view = vid;
      pane.hidden = vid !== shown;
      viewLookOn(pane, v);
      // A phone with no layout of its own for the view reads it top to bottom, as a page (§5.5).
      const stack = state.size === "SMALL" && !(isObj(v.layout) && v.layout.SMALL);
      pane.appendChild(drawLayout(X.layoutFor(v.layout, state.size, m.mainSize), document.createElement("div"), null, stack));
      region.appendChild(pane);
    }
    if (views.length > 1 && isObj(s.arrowsNav) && s.arrowsNav.visible) {
      for (const [cls, label, by] of [["prev", "Previous view", -1], ["next", "Next view", 1]]) {
        const b = document.createElement("button");
        b.type = "button";
        b.className = `xbArrow ${cls}`;
        b.setAttribute("aria-label", t(label));
        b.textContent = by < 0 ? "‹" : "›";
        b.addEventListener("click", () => step(sid, by, views));
        region.appendChild(b);
      }
    }
    if (views.length > 1 && isObj(s.dotsNav) && s.dotsNav.visible) {
      const dots = document.createElement("div");
      dots.className = "xbDots";
      dots.setAttribute("role", "group");
      dots.setAttribute("aria-label", t("Views of “{0}”", sectionName(sid)));
      for (const vid of views) {
        const b = document.createElement("button");
        b.type = "button";
        b.dataset.view = vid;
        const own = !!D.stripTags(((m.views[vid] || {}).label) || "");
        b.innerHTML = `<span class="xbSr"${own ? ' translate="no"' : ""}>${h(viewName(sid, vid))}</span>`;
        if (own) authored(b.firstElementChild);
        if (vid === shown) b.setAttribute("aria-current", "true");
        b.addEventListener("click", () => showView(sid, vid));
        dots.appendChild(b);
      }
      region.appendChild(dots);
    }
    const play = state.designing ? null : X.sectionPlay(m, sid);
    if (play) playSection(sid, region, play);
    frame.appendChild(region);
    return frame;
  }

  /** A view's colour, its text's colour and its picture (step 43); the picture only where it is on this server. */
  function viewLookOn(el, v) {
    const look = X.viewLook(v, state.item && state.item.id);
    const bg = colour(look.color);
    if (bg) el.style.background = bg;
    const ink = colour(look.ink);
    if (ink) el.style.color = ink;
    const picUrl = look.picture && D.safeUrl(look.picture.url, true);
    if (picUrl && ownUrl(picUrl)) {
      el.style.backgroundImage = `url("${String(picUrl).replace(/["\\]/g, "")}")`;
      el.style.backgroundSize = look.picture.size;
      el.style.backgroundRepeat = "no-repeat";
      el.style.backgroundPosition = "center";
    }
  }

  /**
   * A section that plays its views by itself (step 43, `autoPlay`): one view after another every so many seconds, round
   * again only where it loops. A button pauses and plays it; it waits while the pointer or the focus is in the section
   * and while the page is hidden; a reader who asked for less motion finds it paused, the button there to play it
   * (INFERRED (lllll)). Ended — the last view of one that does not loop — the button plays it from the first view.
   */
  function playSection(sid, region, play) {
    const old = state.playing.get(sid);
    if (old) clearInterval(old.timer);
    const run = { timer: 0, on: old ? old.on : !calmReader(), ended: false };
    state.playing.set(sid, run);
    const b = document.createElement("button");
    b.type = "button";
    b.className = "xbPlay";
    const name = sectionName(sid);
    const say = () => {
      b.setAttribute("aria-label", run.on ? t("Pause “{0}”", name) : t("Play “{0}”", name));
      b.dataset.on = run.on ? "1" : "";
      b.innerHTML = run.on
        ? '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="M5 3v10M11 3v10" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"/></svg>'
        : '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="M5 3l8 5-8 5z" fill="currentColor"/></svg>';
    };
    // The pointer or the focus in the section holds it — but not on its own button, which would stop it the moment it
    // was pressed to play (ux review 23, S1) — and so does the focus in a navigator of it (S2).
    // Held only by a mouse over it or a keyboard's focus in it (ux round 24, S1): a tap leaves the focus on the arrow
    // or dot it pressed, and a touch browser keeps :hover after it, so either held it for good while its button
    // still said Pause.
    const held = () => {
      const a = document.activeElement;
      const keys = !!a && a.matches && a.matches(":focus-visible") && !a.classList.contains("xbPlay");
      const sel = `[data-section="${CSS.escape(sid)}"]`;
      return [...document.querySelectorAll(`.xbSection${sel}`)].some(r => (r._xbMouse && !r.querySelector(":scope > .xbPlay:hover")) || (keys && r.contains(a)))
        || (keys && [...document.querySelectorAll(`.xbNav${sel}`)].some(n => n.contains(a)));
    };
    if (!region._xbWatched) {
      region._xbWatched = true;
      region.addEventListener("pointerenter", e => { region._xbMouse = e.pointerType === "mouse" || e.pointerType === "pen"; });
      region.addEventListener("pointerleave", () => {
        const was = region._xbMouse;
        region._xbMouse = false;
        // The mouse leaving gives the view its full time from now (S25-2).
        const now = state.playing.get(sid);
        if (was && now && now.on && typeof now.restart === "function") { now.wasHeld = false; now.restart(); }
      });
    }
    const tick = () => {
      if (!region.isConnected) { clearInterval(run.timer); if (state.playing.get(sid) === run) state.playing.delete(sid); return; }
      if (!run.on || document.hidden) return;
      if (held()) { run.wasHeld = true; return; }
      if (run.wasHeld) { run.wasHeld = false; run.restart(); return; }
      const views = X.sectionViews(state.model, sid);
      const at = views.indexOf(currentView(sid));
      if (at === views.length - 1 && !play.loop) { run.on = false; run.ended = true; say(); return; }
      showView(sid, views[(at + 1) % views.length], false, 1);
    };
    // A view chosen by the reader, or the play button pressed, gives the view its full time again (S1, S2).
    run.restart = () => { clearInterval(run.timer); run.timer = setInterval(tick, play.seconds * 1000); };
    b.addEventListener("click", () => {
      run.on = !run.on;
      if (run.on && run.ended) { run.ended = false; showView(sid, X.sectionViews(state.model, sid)[0], false, 1); }
      if (run.on) run.restart();
      say();
    });
    say();
    run.timer = setInterval(tick, play.seconds * 1000);
    // First in the section, so the focus meets it before the views it moves (S6); the views make room for it (S5).
    region.classList.add("plays");
    region.insertBefore(b, region.firstChild);
  }

  /** The next or previous view, round to the first after the last: an arrow never goes dead under the focus. */
  function step(sid, by, views = X.sectionViews(state.model, sid)) {
    if (!views.length) return;
    const at = views.indexOf(currentView(sid));
    showView(sid, views[(at + by + views.length) % views.length], true, by);
  }

  /**
   * The views of a section changing with its transition (step 43): the view leaving and the one arriving drawn together
   * for a moment, the way they move — from the side the reader is going to, the screen's side in either reading
   * direction, or from below — given to CSS, which plays it only for a reader who has not asked for less motion.
   */
  function moveViews(region, from, to, tr, by) {
    if (typeof region._xbMoved === "function") region._xbMoved();
    if (!tr || !from || !to || from === to || calmReader()) return false;
    const rtl = getComputedStyle(region).direction === "rtl";
    const sign = (by < 0 ? -1 : 1) * (tr.down ? 1 : rtl ? -1 : 1);
    region.style.setProperty("--xb-from", tr.down ? `0 ${sign * 100}%` : `${sign * 100}% 0`);
    region.style.setProperty("--xb-to", tr.down ? `0 ${-sign * 100}%` : `${-sign * 100}% 0`);
    region.style.setProperty("--xb-turn", `${tr.down ? "x" : "y"} ${(tr.down ? -sign : sign) * 90}deg`);
    region.style.setProperty("--xb-turned", `${tr.down ? "x" : "y"} ${(tr.down ? sign : -sign) * 90}deg`);
    region.classList.add("xbMoving", `xbT-${tr.type.toLowerCase()}`);
    from.hidden = false;
    from.classList.add("xbLeaving");
    to.classList.add("xbArriving");
    const done = () => {
      clearTimeout(timer);
      region._xbMoved = null;
      region.classList.remove("xbMoving", `xbT-${tr.type.toLowerCase()}`);
      from.classList.remove("xbLeaving");
      to.classList.remove("xbArriving");
      from.hidden = from.dataset.view !== currentView(region.dataset.section);
    };
    const timer = setTimeout(done, 520);
    region._xbMoved = done;
    return true;
  }

  /** A section shows another view: every drawing of it, its dots, and every navigator that follows it. */
  function showView(sid, vid, announce = true, by = 0) {
    const views = X.sectionViews(state.model, sid);
    if (!views.includes(vid)) return;
    const was = currentView(sid);
    state.views.set(sid, vid);
    const tr = state.designing ? null : X.sectionTransition(state.model.sections[sid]);
    const toward = by || (views.indexOf(vid) < views.indexOf(was) ? -1 : 1);
    for (const region of document.querySelectorAll(`.xbSection[data-section="${CSS.escape(sid)}"]`)) {
      const pane = v => region.querySelector(`:scope > .xbView[data-view="${CSS.escape(v)}"]`);
      for (const p of region.querySelectorAll(":scope > .xbView")) p.hidden = p.dataset.view !== vid;
      moveViews(region, pane(was), pane(vid), tr, toward);
      for (const dot of region.querySelectorAll(":scope > .xbDots button")) {
        if (dot.dataset.view === vid) dot.setAttribute("aria-current", "true"); else dot.removeAttribute("aria-current");
      }
    }
    for (const nav of document.querySelectorAll(`.xbNav[data-section="${CSS.escape(sid)}"]`)) syncNav(nav);
    const run = state.playing.get(sid);
    if (announce && run && typeof run.restart === "function") run.restart();
    if (announce) heard(t("“{0}” shows {1} of {2}: {3}.", sectionName(sid), views.indexOf(vid) + 1, views.length, viewName(sid, vid)));
  }

  /** A navigator marks the view its section shows. */
  function syncNav(nav) {
    const sid = nav.dataset.section;
    const views = nav.dataset.views.split(" ");
    const now = currentView(sid);
    for (const b of nav.querySelectorAll("[data-view]")) {
      if (b.dataset.view === now) b.setAttribute("aria-current", "true"); else b.removeAttribute("aria-current");
    }
    const at = nav.querySelector(".xbStepAt");
    if (at) at.textContent = tn("{0} of {1}: {2}", views.indexOf(now) + 1, views.length, viewName(sid, now));
  }

  // --------------------------------------------------------------------------------------------- widgets

  const DRAW = {};

  /** The frame every widget is drawn in, carrying its id and kind for the builder. */
  function drawWidget(id) {
    const widget = state.model.widgets[id];
    const frame = document.createElement("div");
    frame.className = "xbWidget";
    frame.dataset.widget = id;
    if (!widget) {
      frame.classList.add("xbMissing");
      frame.innerHTML = `<p class="xbBox">${h(t("A widget this experience names is not in it."))}</p>`;
      return frame;
    }
    const kind = X.kindOf(widget.uri);
    frame.dataset.kind = kind;
    if (state.dash && state.dash.drawn.has(id)) return mapSwitch(id, widget, kind, drawData(id, widget, kind, frame));
    if (state.dash && state.dash.panels.has(id)) return drawMapPanel(id, frame);
    const sceneItem = kind === "arcgis/arcgis-map" ? X.webSceneOf(state.model, widget) : null;
    if (sceneItem) return mapSwitch(id, widget, kind, drawScene(id, widget, frame, sceneItem));
    const draw = DRAW[kind];
    if (!draw) return box(frame, widget, kind);
    try { draw(widget, frame); } catch (e) { box(frame, widget, kind, e.message); }
    return frame;
  }

  /**
   * A map widget holding two web maps or scenes switches between them, as Portal's does (§5.35 step 88): a button on
   * the map names the other. Switched, the page is drawn again, as the widgets that follow the map follow the one now
   * shown; the focus comes back to the button.
   */
  function mapSwitch(id, widget, kind, frame) {
    if (kind !== "arcgis/arcgis-map" || state.designing || !frame) return frame;
    const sources = X.mapSources(state.model, widget);
    if (sources.length < 2) return frame;
    const shownItem = X.webSceneOf(state.model, widget) || X.webMapOf(state.model, widget);
    const now = Math.max(0, sources.findIndex(x => x.itemId === shownItem));
    const next = sources[(now + 1) % sources.length];
    const b = document.createElement("button");
    b.type = "button";
    b.className = "xbMapSwitch";
    b.dataset.switch = id;
    b.textContent = t(next.type === "WEB_SCENE" ? "Show the 3D scene" : "Show the 2D map");
    Dash.itemOf(next.itemId).then(item => {
      if (item && item.title) { b.textContent = t("Show {0}", item.title); b.title = t(next.type === "WEB_SCENE" ? "A 3D scene" : "A 2D map"); }
    }).catch(() => {});
    b.addEventListener("click", async () => {
      (state.activeSources = state.activeSources || {})[id] = next.id;
      state.switchedMap = id;
      await render();
    });
    frame.appendChild(b);
    if (state.switchedMap === id) {
      state.switchedMap = "";
      requestAnimationFrame(() => b.focus());
      Dash.itemOf(shownItem).then(item => heard(t("Showing {0}.", (item && item.title) || ""))).catch(() => {});
    }
    return frame;
  }

  /**
   * A map, table, list or chart, drawn by the dashboard runtime from the dashboard JSON experience-core made of it
   * (ADR-361 §5.4). A map framed on the experience's own initial extent once it is drawn.
   */
  function drawData(id, widget, kind, frame) {
    const host = document.createElement("div");
    host.className = "xbDash";
    frame.appendChild(host);
    Dash.drawInto(id, host);
    if (X.DATA_ACTION_KINDS.has(kind) && kind !== "arcgis/arcgis-map") dataActionsButton(id, widget, kind, frame);
    // A table of several layers, or one sent records, shows its sheets as tabs (ADR-361 §5.35 step 50).
    if (kind === "common/table" && !EDITING() && (tableSheetsOf.has(id) || X.tableSheets(state.model, widget).length > 1)) drawSheets(id, frame);
    const c = widget.config || {};
    if (kind === "arcgis/arcgis-map") whenMap(id).then(async ok => {
      if (!ok) return;
      const ctx = await Dash.state.maps.get(id);
      if (ctx) viewsNow.set(id, { ctx });
      // The author's own initial view (step 90 gave it its rotation, and the builder a way to set it).
      const ims = c.isUseCustomMapState ? c.initialMapState : null;
      if (ims && ims.extent) {
        await Dash.fitMap(id, ims.extent);
        if (ctx && Number.isFinite(Number(ims.rotation)) && Number(ims.rotation)) ctx.map.getView().setRotation(-Number(ims.rotation) * Math.PI / 180);
      }
      if (ctx) mapOwnTools(id, c, ctx, frame);
    });
    return frame;
  }

  // --------------------------------------------------------------------------------------------- web scenes

  /**
   * A map widget showing a web scene (ADR-361 §5.35 step 83). Drawn by the ArcGIS Maps SDK, as the scene viewer draws one
   * (ADR-253, ADR-269), from the scene's item on this server's portal: the dashboard runtime's maps are OpenLayers and
   * flat. The SDK is fetched the first time a scene is on the page, from the address the server gives (`surface.js`), so
   * an experience without one fetches nothing more. `scenes` holds each scene's view, or null when it could not be drawn.
   */
  const scenes = new Map();
  const sceneTops = new Map(); // map widget id → the second view a Swipe draws over its scene (step 89)
  const viewsNow = new Map();  // map widget id → { ctx } of a drawn web map or { view } of a drawn scene, once drawn

  /**
   * A map's view as it is now, as the Map widget's `initialMapState` holds one (step 90): on a web map its extent and
   * rotation, on a scene its viewpoint — the camera — and extent. Null for a map not drawn yet.
   */
  function viewNow(id) {
    const got = viewsNow.get(id);
    if (!got) return null;
    if (got.view) {
      const v = got.view;
      return { viewPoint: v.viewpoint.toJSON(), extent: v.extent.toJSON(), rotation: v.viewpoint.rotation || 0, viewType: "3d" };
    }
    const map = got.ctx.map, view = map.getView(), size = map.getSize();
    if (!size) return null;
    const [xmin, ymin, xmax, ymax] = view.calculateExtent(size);
    const code = Number(String(view.getProjection().getCode()).replace(/^EPSG:/, ""));
    const wkid = code === 3857 ? 102100 : code;
    const rotation = ((-view.getRotation() * 180 / Math.PI) % 360 + 360) % 360;
    return { extent: { xmin, ymin, xmax, ymax, spatialReference: wkid === 102100 ? { wkid: 102100, latestWkid: 3857 } : { wkid } }, rotation, viewType: "2d" };
  }
  let sceneSdk = null;
  const sceneRequire = names => new Promise((resolve, reject) => require(names, (...loaded) => resolve(loaded), reject));
  function sceneScript(src, module = false) {
    return new Promise((resolve, reject) => {
      const el = document.createElement("script");
      if (module) el.type = "module";
      el.src = src;
      el.onload = () => resolve();
      el.onerror = () => reject(new Error(t("The map SDK could not be fetched from {0}.", src)));
      document.head.append(el);
    });
  }
  function loadSceneSdk() {
    if (!sceneSdk) sceneSdk = (async () => {
      if (!window.GRATICULA_MAP_SDK) await sceneScript("surface.js");
      const url = window.GRATICULA_MAP_SDK;
      if (!url) throw new Error(t("The server named no map SDK for this page."));
      const dark = document.documentElement.dataset.theme === "dark";
      const css = document.createElement("link");
      css.rel = "stylesheet";
      css.href = `${url}esri/themes/${dark ? "dark" : "light"}/main.css`;
      document.head.append(css);
      // The SDK's widgets are Calcite components, which read their mode from an ancestor's class (scene.js).
      document.body.classList.toggle("calcite-mode-dark", dark);
      document.body.classList.toggle("calcite-mode-light", !dark);
      // ADR-281: 5.x is a module (core.js) that still answers `require`; 4.x is its classic script.
      const modular = !/\/4\.\d+\/$/.test(url);
      await sceneScript(modular ? url + "core.js" : url, modular);
      const [esriConfig, WebTileLayer] = await sceneRequire(["esri/config", "esri/layers/WebTileLayer"]);
      esriConfig.request.useIdentity = false;
      esriConfig.portalUrl = `${location.origin}/studio`;
      // A read carries the session cookie; this tab's token is added for this server only, as scene.js adds it.
      esriConfig.request.interceptors.push({ urls: location.origin, before: params => {
        let own = false;
        try { own = new URL(params.url, location.href).origin === location.origin; } catch { /* not an address */ }
        if (token && own) params.requestOptions.headers = { ...(params.requestOptions.headers || {}), Authorization: "Bearer " + token };
      } });
      return { WebTileLayer };
    })();
    return sceneSdk;
  }

  /**
   * A widget following a map that shows a web scene (step 83): the SDK's own Legend, Layer List, Basemap Gallery and
   * Search on the scene's view, as Portal's widgets are on one; Bookmark lists the scene's slides, which are its
   * bookmarks; Measurement measures in 3D, a distance or an area. Coordinates is drawn by drawCoordinates.
   */
  function drawScenePanel(id, p, host) {
    const note = text => { host.innerHTML = `<p class="dbToolNote">${h(text)}</p>`; };
    whenScene(p.mapId).then(async view => {
      if (!view) { note(t("The map this widget follows is not drawn here.")); return; }
      host.innerHTML = "";
      const own = document.createElement("div");
      host.append(own);
      if (p.kind === "bookmarks") {
        const slides = view.map.presentation ? view.map.presentation.slides.toArray() : [];
        if (!slides.length) { note(t("This scene has no slides.")); return; }
        const named = (sl, i) => (sl.title && sl.title.text) || t("Slide {0}", i + 1);
        own.innerHTML = `<ul class="xbSceneSlides">${slides.map((sl, i) => `<li><button type="button" data-slide="${i}"><bdi translate="no">${h(named(sl, i))}</bdi></button></li>`).join("")}</ul><p class="xbHint xbSlideSays" role="status"></p>`;
        // The slide shown is marked and said (ux round 86, A-9).
        for (const b of own.querySelectorAll("[data-slide]")) b.addEventListener("click", () => {
          const i = Number(b.dataset.slide);
          slides[i].applyTo(view, { animate: !calmReader() });
          for (const o of own.querySelectorAll("[data-slide]")) if (o === b) o.setAttribute("aria-current", "true"); else o.removeAttribute("aria-current");
          own.querySelector(".xbSlideSays").textContent = t("Showing {0}.", named(slides[i], i));
        });
        return;
      }
      if (p.kind === "coordinates") { sceneCoordinates(view, own, state.model.widgets[id]); return; }
      if (p.kind === "measure") {
        const [Measurement] = await sceneRequire(["esri/widgets/Measurement"]);
        own.innerHTML = `<div class="xbSceneMeasure" role="group" aria-label="${h(t("Measure"))}"><button type="button" data-tool="direct-line" aria-pressed="false">${h(t("Distance"))}</button><button type="button" data-tool="area" aria-pressed="false">${h(t("Area"))}</button><button type="button" data-tool="" >${h(t("Clear"))}</button></div><p class="xbHint xbSceneMeasureHow">${h(t("Click on the scene to place the points."))}</p><div></div>`;
        const tool = new Measurement({ view, container: own.lastElementChild });
        for (const b of own.querySelectorAll("[data-tool]")) b.addEventListener("click", () => {
          // Pressed again, a tool is put away, as the 3D Toolbox's are (ux round 86, A-8).
          const on = !!b.dataset.tool && b.getAttribute("aria-pressed") !== "true";
          if (on) tool.activeTool = b.dataset.tool; else tool.clear();
          for (const o of own.querySelectorAll("[aria-pressed]")) o.setAttribute("aria-pressed", String(on && o === b));
          // The SDK takes the focus into the scene; it is given back, so a keyboard reader keeps their place (A-2).
          // It takes it late, once its own panel has drawn, so for a few seconds any focus that lands in the panel or the
          // scene is sent back to the button.
          // Once only: a reader who tabs on into the panel is not sent back (ux round 87).
          const back = e => { if (own.lastElementChild.contains(e.target) || view.container.contains(e.target)) { document.removeEventListener("focusin", back); b.focus(); } };
          document.addEventListener("focusin", back);
          setTimeout(() => document.removeEventListener("focusin", back), 2500);
          requestAnimationFrame(() => { if (document.activeElement !== b) b.focus(); });
        });
        return;
      }
      const module = { legend: "esri/widgets/Legend", layers: "esri/widgets/LayerList", basemap: "esri/widgets/BasemapGallery", search: "esri/widgets/Search" }[p.kind];
      if (!module) { note(t("This widget is not drawn beside a 3D scene yet.")); return; }
      const [Widget] = await sceneRequire([module]);
      new Widget({ view, container: own });
    }).catch(e => note(t("Could not be drawn: {0}", (e && e.message) || "")));
  }

  /** Whether a map widget shows a web scene, drawn or still to be. */
  const isScene = mapId => !!(mapId && state.model.widgets[mapId] && X.webSceneOf(state.model, state.model.widgets[mapId]));

  /** A scene's view once it is made — null when it could not be — waiting up to fifteen seconds for it to be started. */
  async function whenScene(mapId) {
    for (let i = 0; i < 150 && !scenes.has(mapId); i++) await new Promise(r => setTimeout(r, 100));
    return scenes.has(mapId) ? scenes.get(mapId) : null;
  }

  /**
   * Coordinates on a scene (step 83; step 92 gave it the 2D widget's systems): where the pointer is over the ground,
   * or the view's centre, in each system the widget lists — degrees, Web Mercator and UTM here, any other projected by
   * this server's GeometryServer once the pointer rests — with its elevation, and the camera's altitude, in the
   * system's elevation unit (`elevationUnit`) to `altitudeDecimal` places, as Portal's shows them on a scene. A point
   * is placed by a click, and Copy copies what is shown. Esri's page says a scene offers WGS 84 and CGCS 2000 only;
   * every system listed is offered here, as on a web map.
   */
  function sceneCoordinates(view, own, w) {
    const systems = X.coordinateSystems(w || {});
    const lang = document.documentElement.lang || "en";
    let system = systems[0];
    own.innerHTML = `<div class="xbCoords xbSceneXY"><span class="xbCoordsWhere"></span><span class="xbCoordsAt xbSceneAt" dir="ltr" translate="no"></span>
      <span class="xbSceneZ"></span><span class="xbSceneCam"></span>
      ${systems.length > 1 ? `<select aria-label="${h(t("Coordinate system"))}">${systems.map((s, i) => `<option value="${i}"${s.named ? ' translate="no"' : ""}>${h(s.named ? s.name : t(s.name))}</option>`).join("")}</select>` : ""}
      <span class="xbCoordsActs"><button type="button" data-co="pin" aria-pressed="false">${h(t("Place a point"))}</button><button type="button" data-co="copy">${h(t("Copy"))}</button></span>
      <span class="xbCoordsSays" role="status"></span></div>`;
    const where = own.querySelector(".xbCoordsWhere"), at = own.querySelector(".xbSceneAt"), z = own.querySelector(".xbSceneZ"), cam = own.querySelector(".xbSceneCam");
    const said = own.querySelector(".xbCoordsSays"), pinButton = own.querySelector('[data-co="pin"]');
    const height = metres => {
      const ft = system.elevation === "ft";
      const v = ft ? metres / 0.3048 : metres;
      return `${new Intl.NumberFormat(lang, { minimumFractionDigits: system.altitudeDecimals, maximumFractionDigits: system.altitudeDecimals, useGrouping: system.separators }).format(v)} ${ft ? t("ft") : t("m")}`;
    };
    const grid = new Map();
    let last = null, pointer = false, pinned = null, pinning = null, asked = 0, rest = 0, sayWhenRead = false;
    const valueAt = ll => {
      if (system.how === "degrees" || (system.how === "mercator" && ["dd", "dms", "ddm"].includes(system.unit))) return ll;
      if (system.how === "mercator") return [ll[0] * 20037508.342789244 / 180, Math.log(Math.tan((90 + ll[1]) * Math.PI / 360)) * 6378137];
      if (system.how === "utm") {
        const cm = system.utm.zone * 6 - 183, off = Math.abs(((ll[0] - cm + 540) % 360) - 180);
        if (off > 45) return "none";
        const u = X.toUtm(ll[1], ll[0], system.utm.zone); return u ? [u.easting, u.northing - (u.north ? 0 : 10000000) + (system.utm.south ? 10000000 : 0)] : "none";
      }
      return grid.get(`${system.wkid}:${ll[0].toFixed(7)},${ll[1].toFixed(7)}`) || null;
    };
    const fromServer = async (ll, mine) => {
      const key = `${system.wkid}:${ll[0].toFixed(7)},${ll[1].toFixed(7)}`;
      if (grid.has(key)) return;
      try {
        const r = await api(`/rest/services/Utilities/Geometry/GeometryServer/project`, { f: "json", inSR: 4326, outSR: system.wkid,
          geometries: JSON.stringify({ geometryType: "esriGeometryPoint", geometries: [{ x: ll[0], y: ll[1] }] }),
          ...(system.datum ? { transformation: system.datum.wkid, transformForward: String(system.datum.forward) } : {}) });
        const g = r && r.geometries && r.geometries[0];
        grid.set(key, g && Number.isFinite(g.x) ? [g.x, g.y] : "none");
      } catch { grid.set(key, "none"); }
      if (mine === asked) {
        show(last);
        if (sayWhenRead && at.textContent !== "…") { sayWhenRead = false; said.textContent = tn("Point placed: {0}", `\u2066${at.textContent}\u2069`); }
      }
    };
    const show = point => {
      last = point;
      where.textContent = pinned ? t("Placed point") : pointer ? t("Pointer") : t("Map center");
      const c = view.camera && view.camera.position;
      cam.textContent = c && Number.isFinite(c.z) ? t("Camera altitude: {0}", height(c.z)) : "";
      if (!point || !Number.isFinite(point.latitude) || !Number.isFinite(point.longitude)) { at.textContent = ""; z.textContent = ""; return; }
      const ll = [point.longitude, point.latitude];
      z.textContent = Number.isFinite(point.z) ? t("Elevation: {0}", height(point.z)) : "";
      const v = valueAt(ll);
      if (v === "none") { at.textContent = tn("Not available in this system"); return; }
      if (!v) { at.textContent = "…"; clearTimeout(rest); const mine = ++asked; rest = setTimeout(() => fromServer(ll, mine), pointer && !pinned ? 250 : 0); return; }
      at.textContent = X.coordinateLine(system, v, lang);
    };
    const centre = () => { if (pinned) return; pointer = false; show(view.center); };
    const pick = own.querySelector("select");
    if (pick) pick.addEventListener("change", () => { system = systems[Number(pick.value)]; show(last); });
    centre();
    view.watch("stationary", still => { if (still) { if (pinned) show(pinned); else centre(); } });
    view.on("pointer-move", e => { if (pinned) return; pointer = true; show(view.toMap({ x: e.x, y: e.y })); });
    view.on("pointer-leave", centre);
    const place = point => {
      pinned = point; show(point);
      sayWhenRead = at.textContent === "…";
      said.textContent = at.textContent && !sayWhenRead ? tn("Point placed: {0}", `\u2066${at.textContent}\u2069`) : t("Point placed.");
    };
    const release = () => { if (pinning) { pinning.remove(); pinning = null; } pinned = null; sayWhenRead = false; pinButton.setAttribute("aria-pressed", "false"); said.textContent = t("The placed point is removed."); centre(); };
    pinButton.addEventListener("click", () => {
      if (pinButton.getAttribute("aria-pressed") === "true") { release(); return; }
      pinButton.setAttribute("aria-pressed", "true");
      pinning = view.on("click", e => { e.stopPropagation(); if (e.mapPoint) place(e.mapPoint); });
      said.textContent = t("Click the scene to place a point.");
    });
    own.querySelector('[data-co="copy"]').addEventListener("click", async () => {
      const text = [at.textContent, z.textContent].filter(Boolean).join("  ");
      if (!at.textContent || at.textContent === "…" || at.textContent === tn("Not available in this system")) { said.textContent = t("There is nothing to copy yet."); return; }
      try { await navigator.clipboard.writeText(text); said.textContent = tn("Copied: {0}", `\u2066${text}\u2069`); }
      catch { said.textContent = t("The browser did not allow copying."); }
    });
  }

  /**
   * Where a scene opens (step 90): the map widget's own initial view, where the author set one (`isUseCustomMapState`)
   * — on a scene its `viewPoint`, with the camera's place, heading and tilt, or else its extent — and then the page's
   * address, whose `viewpoint` is taken whole on a scene, its camera with it, and whose `center`, `scale` and
   * `rotation` are left to a web map, as Portal's are.
   */
  async function sceneStart(id, c, view) {
    const [Viewpoint, Extent] = await sceneRequire(["esri/Viewpoint", "esri/geometry/Extent"]);
    const set = async target => { try { await view.goTo(target, { animate: false }); } catch { /* a place the scene cannot show is left */ } };
    const ims = c.isUseCustomMapState ? c.initialMapState : null;
    if (ims && ims.viewPoint && typeof ims.viewPoint === "object") await set(Viewpoint.fromJSON(ims.viewPoint));
    else if (ims && ims.extent && typeof ims.extent === "object") await set(Extent.fromJSON(ims.extent));
    const u = state.url && state.url.widgets && state.url.widgets[id];
    if (u && u.sceneViewpoint) await set(Viewpoint.fromJSON(u.sceneViewpoint));
    viewsNow.set(id, { view });
  }

  /** A number of metres as a scale bar's label: a round length that fits, in metres or kilometres. */
  function scaleLength(metresPerPixel, most = 100) {
    const most_m = metresPerPixel * most;
    if (!(most_m > 0)) return null;
    const p = Math.pow(10, Math.floor(Math.log10(most_m)));
    const n = [5, 2, 1].map(k => k * p).find(v => v <= most_m) || p;
    const lang = document.documentElement.lang || undefined;
    return { px: n / metresPerPixel, text: n >= 1000 ? t("{0} km", (n / 1000).toLocaleString(lang)) : t("{0} m", n.toLocaleString(lang)) };
  }

  /**
   * The Map widget's own tools on a web map (step 91), those its `toolConfig` turns on beyond zoom, search, layers,
   * basemap, legend, measure, my location and select, which the dashboard runtime draws: Home, back to where the map
   * opened; Compass, which shows north and turns the map back to it; Extent navigate, the views before and after;
   * Fullscreen; a scale bar; an overview map.
   */
  function mapOwnTools(id, c, ctx, frame) {
    const tools = c.toolConfig || {};
    const map = ctx.map, view = map.getView(), target = map.getTargetElement();
    if (!target || target.querySelector(".xbMapOwn")) return;
    const group = document.createElement("div");
    group.className = "xbMapOwn ol-unselectable ol-control";
    const zoom = target.querySelector(".ol-zoom");
    if (zoom) group.classList.add("xbUnderZoom");
    const button = (cls, label, svg, act) => {
      const b = document.createElement("button");
      b.type = "button"; b.className = cls; b.title = label; b.setAttribute("aria-label", label);
      b.innerHTML = `<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${svg}</svg>`;
      b.addEventListener("click", act);
      group.append(b);
      return b;
    };
    const says = document.createElement("p");
    says.className = "xbSr";
    says.setAttribute("role", "status");
    target.append(says);
    const home = { center: view.getCenter(), resolution: view.getResolution(), rotation: view.getRotation() };
    const calm = calmReader() ? 0 : 400;
    if (tools.canHome) button("xbMapHome", t("Default map view"), '<path d="M3 11l9-8 9 8"/><path d="M5 10v10h14V10"/>', () => {
      view.animate({ ...home, duration: calm });
      says.textContent = t("The map is back where it opened.");
    });
    if (tools.canCompass) {
      const b = button("xbMapCompass", t("Reset map to north"), '<path d="M12 2l4 10h-8z" fill="currentColor"/><path d="M12 22l-4-10h8z"/>', () => {
        view.animate({ rotation: 0, duration: calm });
        says.textContent = t("North is up.");
      });
      const turn = () => { b.firstElementChild.style.transform = `rotate(${view.getRotation()}rad)`; };
      view.on("change:rotation", turn); turn();
    }
    if (tools.canExtentNavigate) {
      // Each view the map settles at, kept as the reader moves it; Previous and Next walk them.
      const seen = [{ center: view.getCenter(), resolution: view.getResolution(), rotation: view.getRotation() }];
      let at = 0, walking = false;
      const prev = button("xbMapPrev", t("Previous view"), '<path d="M15 5l-7 7 7 7"/>', () => go(-1));
      const next = button("xbMapNext", t("Next view"), '<path d="M9 5l7 7-7 7"/>', () => go(1));
      const mark = () => { prev.disabled = at <= 0; next.disabled = at >= seen.length - 1; };
      const go = step => {
        const i = at + step;
        if (i < 0 || i >= seen.length) return;
        at = i; walking = true;
        view.animate({ ...seen[i], duration: calm }, () => { walking = false; });
        mark();
        says.textContent = t("View {0} of {1}.", i + 1, seen.length);
      };
      map.on("moveend", () => {
        if (walking) return;
        const now = { center: view.getCenter(), resolution: view.getResolution(), rotation: view.getRotation() };
        const last = seen[at];
        if (last && last.resolution === now.resolution && last.rotation === now.rotation && last.center[0] === now.center[0] && last.center[1] === now.center[1]) return;
        seen.splice(at + 1);
        seen.push(now);
        if (seen.length > 50) seen.shift();
        at = seen.length - 1;
        mark();
      });
      mark();
    }
    if (tools.canFullScreen && document.fullscreenEnabled) {
      const b = button("xbMapFull", t("Full screen"), '<path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5"/>', () => {
        if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
        else frame.requestFullscreen().catch(() => {});
      });
      b.setAttribute("aria-pressed", "false");
      document.addEventListener("fullscreenchange", () => {
        const on = document.fullscreenElement === frame;
        b.setAttribute("aria-pressed", String(on));
        setTimeout(() => map.updateSize(), 50);
      });
    }
    if (group.children.length) {
      (target.querySelector(".ol-overlaycontainer-stopevent") || target).append(group);
      // Under the zoom buttons, however tall a touch screen makes them.
      const under = () => { if (zoom && zoom.isConnected) group.style.top = `${zoom.offsetTop + zoom.offsetHeight + 4}px`; };
      under(); requestAnimationFrame(under);
      window.matchMedia("(pointer:coarse)").addEventListener("change", under);
    }
    if (tools.canScaleBar) {
      const lang = document.documentElement.lang;
      map.addControl(new ol.control.ScaleLine({ units: lang === "en-US" ? "us" : "metric", className: "xbScaleLine ol-scale-line" }));
    }
    if (tools.canOverviewMap) {
      const over = new ol.control.OverviewMap({ className: ["ol-overviewmap", "xbOverview"].join(" "), collapsed: true, tipLabel: t("Overview map"),
        layers: [new ol.layer.Tile({ source: new ol.source.XYZ({ url: "https://tile.openstreetmap.org/{z}/{x}/{y}.png", maxZoom: 19 }) })] });
      map.addControl(over);
      const b = target.querySelector(".xbOverview button");
      if (b) b.setAttribute("aria-label", t("Overview map"));
    }
  }

  /**
   * The Map widget's own tools on a web scene (step 91), as Portal's on a scene: zoom, the pan and rotate toggle
   * (Navigation) and the compass where the widget turns them on; Home, My location and Fullscreen; Search, Layers,
   * Basemap, Measure, Select and an overview map, each behind a button that opens it; Previous and Next view; and a
   * scale bar, measured on the ground at the middle of the view, which the SDK's own does not do on a scene.
   */
  async function sceneOwnTools(id, c, view, frame) {
    const tools = c.toolConfig;
    if (!tools || typeof tools !== "object") return;
    // Taken away one by one: SDK 5.2 fails when the list of components is set over again.
    for (const [name, on] of [["zoom", tools.canZoom !== false], ["navigation-toggle", !!tools.canNavigation], ["compass", !!tools.canCompass]]) if (!on) view.ui.remove(name);
    const [Home, Locate, Fullscreen, Expand] = await sceneRequire(["esri/widgets/Home", "esri/widgets/Locate", "esri/widgets/Fullscreen", "esri/widgets/Expand"]);
    if (tools.canHome) view.ui.add(new Home({ view, container: document.createElement("div") }), "top-left");
    if (tools.canLocate && navigator.geolocation) view.ui.add(new Locate({ view, container: document.createElement("div") }), "top-left");
    if (tools.canFullScreen && document.fullscreenEnabled) view.ui.add(new Fullscreen({ view, element: frame, container: document.createElement("div") }), "top-right");
    const expand = async (module, label, icon, make) => {
      const holder = document.createElement("div");
      holder.className = "xbSceneTool";
      const ex = new Expand({ view, container: document.createElement("div"), content: holder, expandTooltip: label, collapseTooltip: label, ...(icon ? { expandIcon: icon } : {}), group: `xbScene-${id}` });
      view.ui.add(ex, "top-right");
      let made = false;
      ex.watch("expanded", async open => { if (open && !made) { made = true; await make(holder); } });
      return ex;
    };
    const sdk = async (module, holder) => { const [Widget] = await sceneRequire([module]); new Widget({ view, container: holder }); };
    if (tools.canSearch) await expand("search", t("Search"), "search", h2 => sdk("esri/widgets/Search", h2));
    if (tools.canLayers || tools.canMapLayers) await expand("layers", t("Layers"), "layers", h2 => sdk("esri/widgets/LayerList", h2));
    if (tools.canBaseMap) await expand("basemap", t("Basemap"), "basemap", h2 => sdk("esri/widgets/BasemapGallery", h2));
    if (tools.canLegend) await expand("legend", t("Legend"), "legend", h2 => sdk("esri/widgets/Legend", h2));
    if (tools.canMeasure) await expand("measure", t("Measure"), "measure", h2 => sceneMeasure(view, h2));
    if (tools.canSelect) await expand("select", t("Select"), "cursor-marquee", h2 => sceneSelect(view, h2));
    if (tools.canOverviewMap) await expand("overview", t("Overview map"), "zoom-to-object", h2 => sceneOverview(view, h2));
    if (tools.canExtentNavigate) sceneExtentNav(view);
    if (tools.canScaleBar) sceneScaleBar(view);
  }

  /** Distance and area in 3D, behind its buttons (the Measurement widget's panel, as on a scene's Measurement). */
  async function sceneMeasure(view, own) {
    const [Measurement] = await sceneRequire(["esri/widgets/Measurement"]);
    own.innerHTML = `<div class="xbSceneMeasure" role="group" aria-label="${h(t("Measure"))}"><button type="button" data-tool="direct-line" aria-pressed="false">${h(t("Distance"))}</button><button type="button" data-tool="area" aria-pressed="false">${h(t("Area"))}</button><button type="button" data-tool="">${h(t("Clear"))}</button></div><p class="xbHint">${h(t("Click on the scene to place the points."))}</p><div></div>`;
    const tool = new Measurement({ view, container: own.lastElementChild });
    for (const b of own.querySelectorAll("[data-tool]")) b.addEventListener("click", () => {
      const on = !!b.dataset.tool && b.getAttribute("aria-pressed") !== "true";
      if (on) tool.activeTool = b.dataset.tool; else tool.clear();
      for (const o of own.querySelectorAll("[aria-pressed]")) o.setAttribute("aria-pressed", String(on && o === b));
    });
  }

  /**
   * Select on a scene (step 91): a rectangle, a polygon or a circle drawn on the ground, or what the view holds,
   * selects the features of every feature layer of the scene inside it or touching it, each layer asked by its
   * service; they are highlighted, and how many is said.
   */
  async function sceneSelect(view, own, opts = {}) {
    const [SketchViewModel, GraphicsLayer] = await sceneRequire(["esri/widgets/Sketch/SketchViewModel", "esri/layers/GraphicsLayer"]);
    const shapes = new GraphicsLayer({ listMode: "hide", elevationInfo: { mode: "on-the-ground" } });
    view.map.add(shapes);
    const sk = new SketchViewModel({ view, layer: shapes, defaultCreateOptions: { mode: "click" } });
    const ALL_TOOLS = { rectangle: t("Select by rectangle"), polygon: t("Select by polygon"), circle: t("Select by circle"), polyline: t("Select by line"), point: t("Select by point") };
    const TOOLS = Object.fromEntries(Object.entries(ALL_TOOLS).filter(([k]) => !opts.tools || opts.tools.includes(k)));
    own.innerHTML = `<div class="xbSelectTools" role="group" aria-label="${h(t("Draw to select"))}">${Object.entries(TOOLS).map(([k, v]) => `<button type="button" data-tool="${k}" aria-pressed="false">${h(v)}</button>`).join("")}
      <button type="button" data-view>${h(t("Select what is in view"))}</button><button type="button" data-clear disabled>${h(t("Clear selection"))}</button></div><p class="xbSelectSays" role="status"></p>`;
    const says = own.querySelector(".xbSelectSays"), clear = own.querySelector("[data-clear]");
    let lit = [];
    const unlight = () => { for (const x of lit) x.remove(); lit = []; };
    const select = async geometry => {
      unlight();
      let total = 0;
      const shared = [];
      for (const layer of view.map.allLayers.toArray().filter(l => l.type === "feature" && l.visible && (!opts.only || opts.only.includes(String(l.id))))) {
        try {
          // A point selects what is drawn under it: six pixels around it, as a click finds a feature.
          const near = geometry.type === "point" ? { distance: Math.max(1, (view.extent ? view.extent.width / view.width : 1) * 6), units: "meters" } : {};
          const ids = await layer.queryObjectIds({ geometry, ...near, spatialRelationship: "intersects", where: layer.definitionExpression || "1=1" });
          if (opts.share) shared.push(opts.share(layer, ids || []));
          if (!ids || !ids.length) continue;
          total += ids.length;
          const lv = await view.whenLayerView(layer);
          lit.push(lv.highlight(ids));
        } catch { /* a layer that cannot be asked keeps nothing selected */ }
      }
      await Promise.all(shared);
      clear.disabled = !total;
      says.textContent = total === 0 ? t("Nothing is selected.") : total === 1 ? t("One feature selected.") : t("{0} features selected.", total.toLocaleString(document.documentElement.lang || undefined));
    };
    sk.on("create", e => {
      if (e.state !== "complete") return;
      shapes.removeAll();
      for (const b of own.querySelectorAll("[data-tool]")) b.setAttribute("aria-pressed", "false");
      select(e.graphic.geometry);
    });
    for (const b of own.querySelectorAll("[data-tool]")) b.addEventListener("click", () => {
      const on = b.getAttribute("aria-pressed") !== "true";
      sk.cancel();
      for (const o of own.querySelectorAll("[data-tool]")) o.setAttribute("aria-pressed", String(on && o === b));
      if (on) { sk.create(b.dataset.tool); says.textContent = t("Click on the scene to place the points."); }
    });
    own.querySelector("[data-view]").addEventListener("click", () => select(view.extent));
    clear.addEventListener("click", async () => {
      sk.cancel(); shapes.removeAll(); unlight(); clear.disabled = true;
      if (opts.share) for (const layer of view.map.allLayers.toArray().filter(l => l.type === "feature")) await opts.share(layer, []);
      says.textContent = t("Nothing is selected.");
    });
  }

  /** An overview of a scene: a small 2D map of its basemap with the ground the scene shows drawn on it. */
  async function sceneOverview(view, own) {
    const [Map, MapView, Graphic] = await sceneRequire(["esri/Map", "esri/views/MapView", "esri/Graphic"]);
    own.innerHTML = `<div class="xbSceneOverview" role="img" aria-label="${h(t("Overview map"))}"></div>`;
    const ov = new MapView({ container: own.firstElementChild, map: new Map({ basemap: view.map.basemap ? view.map.basemap.clone() : undefined }), constraints: { rotationEnabled: false }, ui: { components: [] } });
    ov.when(() => {
      const box = new Graphic({ symbol: { type: "simple-fill", color: [0, 0, 0, 0.1], outline: { color: [200, 30, 30, 1], width: 2 } } });
      ov.graphics.add(box);
      const follow = () => { if (!view.extent) return; box.geometry = view.extent; ov.goTo({ center: view.extent.center, scale: view.scale * 8 }, { animate: false }).catch(() => {}); };
      view.watch("stationary", still => { if (still) follow(); });
      follow();
    });
  }

  /** Previous and next view of a scene: each camera it settles at, as the 2D map keeps its views. */
  function sceneExtentNav(view) {
    const holder = document.createElement("div");
    holder.className = "xbSceneNav esri-widget";
    holder.setAttribute("role", "group");
    holder.setAttribute("aria-label", t("Views"));
    holder.innerHTML = `<button type="button" class="esri-widget--button" data-step="-1" aria-label="${h(t("Previous view"))}" title="${h(t("Previous view"))}"><svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2"><path d="M15 5l-7 7 7 7"/></svg></button><button type="button" class="esri-widget--button" data-step="1" aria-label="${h(t("Next view"))}" title="${h(t("Next view"))}"><svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2"><path d="M9 5l7 7-7 7"/></svg></button>`;
    view.ui.add(holder, "top-left");
    const seen = [view.camera.clone()];
    let at = 0, walking = false;
    const [prev, next] = holder.querySelectorAll("button");
    const mark = () => { prev.disabled = at <= 0; next.disabled = at >= seen.length - 1; };
    view.watch("stationary", still => {
      if (!still || walking) return;
      const cam = view.camera;
      if (seen[at] && seen[at].equals && seen[at].equals(cam)) return;
      seen.splice(at + 1); seen.push(cam.clone());
      if (seen.length > 50) seen.shift();
      at = seen.length - 1; mark();
    });
    for (const b of [prev, next]) b.addEventListener("click", () => {
      const i = at + Number(b.dataset.step);
      if (i < 0 || i >= seen.length) return;
      at = i; walking = true; mark();
      view.goTo(seen[i], { animate: !calmReader() }).catch(() => {}).finally(() => { walking = false; });
    });
    mark();
  }

  /** A scale bar on a scene: the ground's metres across a hundred pixels at the middle of the view, once it settles. */
  function sceneScaleBar(view) {
    const bar = document.createElement("div");
    bar.className = "xbSceneScale esri-widget";
    bar.innerHTML = `<span class="xbSceneScaleLine"></span><span class="xbSceneScaleText"></span>`;
    view.ui.add(bar, "bottom-left");
    const line = bar.firstElementChild, text = bar.lastElementChild;
    const show = () => {
      const w = view.width, hgt = view.height;
      const a = view.toMap({ x: w / 2 - 50, y: hgt / 2 }), b = view.toMap({ x: w / 2 + 50, y: hgt / 2 });
      if (!a || !b) { bar.hidden = true; return; }
      const R = 6371008.8, rad = Math.PI / 180;
      const dLat = (b.latitude - a.latitude) * rad, dLon = (b.longitude - a.longitude) * rad;
      const q = Math.sin(dLat / 2) ** 2 + Math.cos(a.latitude * rad) * Math.cos(b.latitude * rad) * Math.sin(dLon / 2) ** 2;
      const m = 2 * R * Math.asin(Math.min(1, Math.sqrt(q)));
      const s = scaleLength(m / 100);
      if (!s) { bar.hidden = true; return; }
      bar.hidden = false;
      line.style.width = `${Math.round(s.px)}px`;
      text.textContent = s.text;
    };
    view.watch("stationary", still => { if (still) show(); });
    show();
  }

  /** The first map a widget follows. */
  const firstMapOf = w => (Array.isArray(w && w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];

  /**
   * A widget that works on the map's features, drawn on a scene (step 93): Portal's widgets on a scene are the SDK's,
   * and these are too — Select, Draw, My Location, Coordinate Conversion and Edit. Print is said not to print a
   * scene, as Portal's Print needs a map widget with 2D data.
   */
  function sceneWidget(kind, w, frame) {
    const mapId = firstMapOf(w);
    const host = document.createElement("div");
    host.className = "xbPanel xbSceneWidget";
    frame.appendChild(host);
    const note = text => { host.innerHTML = `<p class="dbToolNote">${h(text)}</p>`; };
    if (kind === "print") { note(t("Print works on a 2D map. The map this widget follows shows a web scene, which, as in ArcGIS, is not printed.")); return frame; }
    note(t("Waiting for the map…"));
    whenScene(mapId).then(async view => {
      if (!view) { note(t("The map this widget follows is not drawn here.")); return; }
      host.innerHTML = "<div></div>";
      const own = host.firstElementChild;
      const sceneItem = X.webSceneOf(state.model, state.model.widgets[mapId]);
      if (kind === "select") {
        const o = X.selectOptions(state.model, w);
        await sceneSelect(view, own, { tools: o.tools, only: o.layers, share: async (layer, ids) => {
          const idField = layer.objectIdField || "OBJECTID";
          for (const id of X.layerReaders(state.model, sceneItem, layer.id)) {
            try { await Dash.select(id, ids.length ? { objectIds: ids, idField, geometries: [], label: layer.title || "" } : null, [], { quiet: true, act: false }); } catch { /* a reader that cannot take it keeps its own */ }
          }
        } });
        return;
      }
      if (kind === "draw") {
        const [Sketch, GraphicsLayer] = await sceneRequire(["esri/widgets/Sketch", "esri/layers/GraphicsLayer"]);
        let layer = view.map.layers.find(l => l.id === `xbDraw-${w.id}`);
        if (!layer) {
          layer = new GraphicsLayer({ id: `xbDraw-${w.id}`, title: D.stripTags(w.label || "") || t("Drawings"), elevationInfo: { mode: "on-the-ground" } });
          view.map.add(layer);
        }
        new Sketch({ view, layer, container: own, creationMode: "update" });
        return;
      }
      if (kind === "my-location") {
        const o = X.myLocationOptions ? X.myLocationOptions(w) : {};
        if (!navigator.geolocation) { note(t("This browser cannot tell where you are.")); return; }
        const [Widget] = await sceneRequire([o && o.follow ? "esri/widgets/Track" : "esri/widgets/Locate"]);
        new Widget({ view, container: own });
        own.insertAdjacentHTML("beforeend", `<p class="xbHint">${h(o && o.follow ? t("Press the button to follow where you are; press it again to stop.") : t("Press the button to go to where you are."))}</p>`);
        return;
      }
      if (kind === "coordinate-conversion") {
        const [CoordinateConversion] = await sceneRequire(["esri/widgets/CoordinateConversion"]);
        new CoordinateConversion({ view, container: own });
        return;
      }
      if (kind === "edit") {
        const [Editor] = await sceneRequire(["esri/widgets/Editor"]);
        new Editor({ view, container: own });
        return;
      }
      if (kind === "near-me") { await sceneNearMe(w, view, own, mapId); return; }
      if (kind === "add-data") { await sceneAddData(w, view, own); return; }
      if (kind === "directions") {
        const o = X.directionsOptions(w, state.model);
        const hs = await helpersOf().catch(() => ({}));
        const url = X.routeServiceUrl(o.utility, (hs.route && hs.route.url) || "", location.origin);
        if (!url) { note(t("This organization has no route service. An administrator can choose one under Network services.")); return; }
        // Not the SDK's Directions: it reads a route service's description this server does not write (measured).
        await sceneDirections(w, view, own, url, hs);
        return;
      }
    }).catch(e => note(t("Could not be drawn: {0}", (e && e.message) || "")));
    return frame;
  }

  /**
   * Near Me on a scene (step 93): a place chosen by a click on the scene, or its centre; each layer the widget names —
   * or every feature layer of the scene where it names none — asked for what lies within its distance; the results
   * listed by layer, nearest first, and highlighted; a result chosen is gone to.
   */
  async function sceneNearMe(w, view, own, mapId) {
    const m = state.model.widgets[mapId] || {};
    const src = (X.mapSources(state.model, m).find(x => x.type === "WEB_SCENE") || {}).id;
    const o = X.nearMeOptions(w, src);
    const unit = o.unit || "kilometers", size = { meters: 1, kilometers: 1000, feet: 0.3048, miles: 1609.344, yards: 0.9144 }[unit] || 1000;
    const UNIT_NAMES = { meters: "Meters", kilometers: "Kilometers", feet: "Feet", miles: "Miles", yards: "Yards" };
    const named = (o.layers || []).map(l => ({ l, s: X.layerSource(state.model, l.use) })).filter(x => x.s && x.s.layerId);
    const uid = `xbNs-${String(w.id).replace(/[^\w-]/g, "_")}`;
    own.innerHTML = `<div class="xbNearScene"><p><label for="${uid}-d">${h(t("Distance"))}</label> <input id="${uid}-d" type="number" min="0" step="any" value="${o.distance || 1}" style="width:7em"> <span>${h(t(UNIT_NAMES[unit] || "Kilometers"))}</span></p>
      <p class="xbSelectTools"><button type="button" data-at="click" aria-pressed="false">${h(t("Choose a place on the scene"))}</button> <button type="button" data-at="centre">${h(t("Search around the centre of the view"))}</button></p>
      <p class="xbSelectSays" role="status"></p><div class="xbNearResults"></div></div>`;
    const says = own.querySelector(".xbSelectSays"), results = own.querySelector(".xbNearResults"), pickBtn = own.querySelector('[data-at="click"]');
    let lit = [], picking = null;
    const R = 6371008.8, rad = Math.PI / 180;
    const metres = (a, b) => { const q = Math.sin((b[1] - a[1]) * rad / 2) ** 2 + Math.cos(a[1] * rad) * Math.cos(b[1] * rad) * Math.sin((b[0] - a[0]) * rad / 2) ** 2; return 2 * R * Math.asin(Math.min(1, Math.sqrt(q))); };
    const near = async point => {
      for (const x of lit) x.remove(); lit = [];
      const d = Number(own.querySelector(`#${uid}-d`).value) || 0;
      if (!(d > 0)) { says.textContent = t("Give a distance greater than zero."); return; }
      says.textContent = t("Searching…");
      const layers = view.map.allLayers.toArray().filter(l => l.type === "feature" && (!named.length || named.some(x => String(x.s.layerId) === String(l.id))));
      const at = [point.longitude, point.latitude];
      let total = 0;
      const blocks = [];
      for (const layer of layers) {
        try {
          const fs = await layer.queryFeatures({ geometry: point, distance: d * size, units: "meters", spatialRelationship: "intersects", where: layer.definitionExpression || "1=1", outFields: ["*"], returnGeometry: true, outSpatialReference: { wkid: 4326 } });
          const label = (named.find(x => String(x.s.layerId) === String(layer.id)) || {}).l;
          const shown = (label && label.label) || layer.title || "";
          const field = (label && label.displayField) || layer.displayField || layer.objectIdField;
          const rows = fs.features.map(f => {
            const g = f.geometry, c = g && (g.type === "point" ? g : g.extent && g.extent.center);
            return { f, m: c ? metres(at, [c.longitude ?? c.x, c.latitude ?? c.y]) : 0 };
          }).sort((a, b) => a.m - b.m);
          total += rows.length;
          if (rows.length) { const lv = await view.whenLayerView(layer); lit.push(lv.highlight(rows.map(r => r.f.attributes[layer.objectIdField]))); }
          blocks.push({ shown, field, rows, layer });
        } catch { /* a layer that cannot be asked shows nothing */ }
      }
      const lang = document.documentElement.lang || undefined;
      const len = mm => mm >= 1000 ? t("{0} km", (mm / 1000).toLocaleString(lang, { maximumFractionDigits: 2 })) : t("{0} m", Math.round(mm).toLocaleString(lang));
      results.innerHTML = blocks.map((b, i) => `<details${b.rows.length ? " open" : ""}><summary><bdi translate="no">${h(b.shown)}</bdi> (${h(b.rows.length.toLocaleString(lang))})</summary><ul>${b.rows.map((r, j) =>
        `<li><button type="button" data-b="${i}" data-r="${j}"><bdi translate="no" dir="auto">${h(String(r.f.attributes[b.field] ?? r.f.attributes[b.layer.objectIdField]))}</bdi> — ${h(len(r.m))}</button></li>`).join("")}</ul></details>`).join("");
      for (const btn of results.querySelectorAll("button")) btn.addEventListener("click", () => {
        const r = blocks[Number(btn.dataset.b)].rows[Number(btn.dataset.r)];
        view.goTo({ target: r.f.geometry, zoom: Math.max(view.zoom, 15) }, { animate: !calmReader() }).catch(() => {});
      });
      says.textContent = total === 0 ? t("Nothing is near enough.") : total === 1 ? t("One feature found.") : t("{0} features found.", total.toLocaleString(lang));
    };
    pickBtn.addEventListener("click", () => {
      if (picking) { picking.remove(); picking = null; pickBtn.setAttribute("aria-pressed", "false"); says.textContent = ""; return; }
      pickBtn.setAttribute("aria-pressed", "true");
      says.textContent = t("Click the scene to place a point.");
      picking = view.on("click", e => { e.stopPropagation(); picking.remove(); picking = null; pickBtn.setAttribute("aria-pressed", "false"); if (e.mapPoint) near(e.mapPoint); });
    });
    own.querySelector('[data-at="centre"]').addEventListener("click", () => near(view.center));
  }

  /**
   * Add Data on a scene (step 93): a layer by its address on this server, an item of this portal found by its title,
   * or a GeoJSON or CSV file from the reader's computer, added to the scene for the visit and listed with Remove.
   */
  async function sceneAddData(w, view, own) {
    const uid = `xbAs-${String(w.id).replace(/[^\w-]/g, "_")}`;
    own.innerHTML = `<div class="xbAddScene">
      <form data-way="search"><label for="${uid}-q">${h(t("Search this portal"))}</label> <input id="${uid}-q" type="search" dir="auto"> <button type="submit">${h(t("Search"))}</button></form><ul class="xbAddFound"></ul>
      <form data-way="url"><label for="${uid}-u">${h(t("An address on this server"))}</label> <input id="${uid}-u" type="url" dir="ltr"> <button type="submit">${h(t("Add"))}</button></form>
      <p><label for="${uid}-f">${h(t("A file from the reader's computer"))}</label> <input id="${uid}-f" type="file" accept=".geojson,.json,.csv"></p>
      <p class="xbSelectSays" role="status"></p><h3>${h(t("Added"))}</h3><ul class="xbAddList"></ul></div>`;
    const says = own.querySelector(".xbSelectSays"), list = own.querySelector(".xbAddList"), found = own.querySelector(".xbAddFound");
    const [Layer, GeoJSONLayer, CSVLayer] = await sceneRequire(["esri/layers/Layer", "esri/layers/GeoJSONLayer", "esri/layers/CSVLayer"]);
    const added = async (make, name) => {
      says.textContent = t("Adding…");
      try {
        const layer = await make();
        view.map.add(layer);
        await layer.load();
        if (layer.fullExtent) view.goTo(layer.fullExtent, { animate: !calmReader() }).catch(() => {});
        const li = document.createElement("li");
        li.innerHTML = `<bdi translate="no" dir="auto">${h(layer.title || name)}</bdi> <button type="button">${h(t("Remove"))}</button>`;
        li.querySelector("button").addEventListener("click", () => { view.map.remove(layer); li.remove(); says.textContent = tn("{0} is removed.", layer.title || name); (own.querySelector("input") || own).focus(); });
        list.append(li);
        says.textContent = tn("{0} is added to the map.", layer.title || name);
      } catch (e) { says.textContent = t("This could not be added: {0}", (e && e.message) || ""); }
    };
    own.querySelector('[data-way="url"]').addEventListener("submit", e => {
      e.preventDefault();
      const u = own.querySelector(`#${uid}-u`).value.trim();
      let mine = false; try { mine = new URL(u, location.href).origin === location.origin; } catch { mine = false; }
      if (!mine) { says.textContent = t("Only layers of this server can be added."); return; }
      added(() => Layer.fromArcGISServerUrl({ url: u }), u);
    });
    own.querySelector('[data-way="search"]').addEventListener("submit", async e => {
      e.preventDefault();
      const text = own.querySelector(`#${uid}-q`).value.trim();
      // The 2D widget's own search (addDataQuery), across the portal (`PUBLIC` reads every item the reader may see).
      const r = await api("/sharing/rest/search", { f: "json", num: 20, q: X.addDataQuery({ type: "PUBLIC" }, text).replace(/ access:public/, "") }).catch(() => null);
      const items = (r && r.results) || [];
      found.innerHTML = items.length ? items.map((it, i) => `<li><bdi translate="no" dir="auto">${h(it.title)}</bdi> <span class="xbHint">${h(it.type)}</span> <button type="button" data-i="${i}">${h(t("Add"))}</button></li>`).join("") : `<li>${h(t("Nothing was found."))}</li>`;
      for (const b of found.querySelectorAll("[data-i]")) b.addEventListener("click", () => { const it = items[Number(b.dataset.i)]; added(() => Layer.fromPortalItem({ portalItem: { id: it.id, portal: { url: `${location.origin}/studio` } } }), it.title); });
    });
    own.querySelector(`#${uid}-f`).addEventListener("change", e => {
      const file = e.target.files && e.target.files[0];
      if (!file) return;
      const url = URL.createObjectURL(file);
      const csv = /\.csv$/i.test(file.name);
      added(async () => (csv ? new CSVLayer({ url, title: file.name }) : new GeoJSONLayer({ url, title: file.name })), file.name);
    });
  }

  /**
   * Directions on a scene (step 93): its stops typed — an address, found by this organization's geocoder, or a
   * coordinate — or chosen by a click on the scene; the route solved by the same route service the 2D widget asks,
   * drawn on the ground, its length, time and steps listed, a step chosen gone to.
   */
  async function sceneDirections(w, view, own, url, hs) {
    const [GraphicsLayer, Graphic] = await sceneRequire(["esri/layers/GraphicsLayer", "esri/Graphic"]);
    const geocoder = X.geocoderUrl(hs.geocode, location.origin);
    const lang = document.documentElement.lang || undefined;
    const uid = `xbDs-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const lines = new GraphicsLayer({ listMode: "hide", elevationInfo: { mode: "on-the-ground" } });
    view.map.add(lines);
    const stops = [{ text: "", point: null }, { text: "", point: null }];
    own.innerHTML = `<form class="xbDirScene"><ol class="xbDirStops"></ol>
      <p><button type="button" data-add>${h(t("Add a stop"))}</button> <button type="submit">${h(t("Get directions"))}</button></p>
      <p class="xbSelectSays" role="status"></p><div class="xbDirOut" hidden><p class="xbDirSum"></p><ol class="xbDirSteps"></ol></div></form>`;
    const form = own.querySelector("form"), list = own.querySelector(".xbDirStops"), says = own.querySelector(".xbSelectSays");
    const name = i => i === 0 ? t("Start") : i === stops.length - 1 ? t("Destination") : t("Stop {0}", i + 1);
    let picking = null;
    const draw = () => {
      list.innerHTML = stops.map((st, i) => `<li><label for="${uid}-${i}">${h(name(i))}</label> <input id="${uid}-${i}" type="text" dir="auto" value="${h(st.text)}">
        <button type="button" data-pick="${i}" aria-pressed="false">${h(t("Choose on the scene"))}</button></li>`).join("");
      list.querySelectorAll("input").forEach((input, i) => input.addEventListener("input", () => { stops[i] = { text: input.value, point: null }; }));
      list.querySelectorAll("[data-pick]").forEach(b => b.addEventListener("click", () => {
        const i = Number(b.dataset.pick);
        if (picking) { picking.remove(); picking = null; }
        if (b.getAttribute("aria-pressed") === "true") { b.setAttribute("aria-pressed", "false"); says.textContent = ""; return; }
        b.setAttribute("aria-pressed", "true");
        says.textContent = t("Click the scene to place a point.");
        picking = view.on("click", e => {
          e.stopPropagation(); picking.remove(); picking = null;
          if (!e.mapPoint) return;
          const p = e.mapPoint, text = `${p.latitude.toFixed(5)}, ${p.longitude.toFixed(5)}`;
          stops[i] = { text, point: { x: p.longitude, y: p.latitude, name: text } };
          draw();
          says.textContent = tn("{0}: {1}", name(i), text);
          list.querySelector(`[data-pick="${i}"]`).focus();
        });
      }));
    };
    draw();
    own.querySelector("[data-add]").addEventListener("click", () => { stops.splice(stops.length - 1, 0, { text: "", point: null }); draw(); list.querySelectorAll("input")[stops.length - 2].focus(); });
    const find = async st => {
      if (st.point) return st.point;
      const text = st.text.trim();
      if (!text) return null;
      const c = X.parseCoordinate(text);
      if (c) return { x: c[1], y: c[0], name: text };
      if (!geocoder) return null;
      const body = await Dash.api(`${geocoder}/findAddressCandidates`, { f: "json", SingleLine: text, outSR: "4326", maxLocations: 1 }).catch(() => null);
      const at = (((body && body.candidates) || [])[0] || {}).location || {};
      return Number.isFinite(at.x) ? { x: at.x, y: at.y, name: text } : null;
    };
    form.addEventListener("submit", async e => {
      e.preventDefault();
      says.textContent = t("Finding the route…");
      const points = [];
      for (const [i, st] of stops.entries()) {
        const pt = await find(st);
        if (!pt) { says.textContent = t("{0} could not be found. Type a coordinate, or choose the place on the scene.", name(i)); list.querySelectorAll("input")[i].focus(); return; }
        points.push(pt);
      }
      let answer;
      try {
        answer = await Dash.api(`${url}/solve`, { f: "json", stops: JSON.stringify(X.routeStops(points)), returnDirections: "true", returnRoutes: "true", outSR: "4326",
          directionsLanguage: "en", directionsLengthUnits: "esriNAUKilometers" }, { method: "POST" });
      } catch { answer = null; }
      const r = answer && X.routeSteps(answer);
      lines.removeAll();
      const out = own.querySelector(".xbDirOut");
      if (!r) { out.hidden = true; says.textContent = t("No route was found between these stops."); return; }
      lines.add(new Graphic({ geometry: { type: "polyline", paths: r.paths, spatialReference: { wkid: 4326 } }, symbol: { type: "simple-line", color: [0, 95, 200, 0.9], width: 5 } }));
      for (const pt of points) lines.add(new Graphic({ geometry: { type: "point", x: pt.x, y: pt.y, spatialReference: { wkid: 4326 } }, symbol: { type: "simple-marker", color: [255, 255, 255], size: 10, outline: { color: [0, 95, 200], width: 3 } } }));
      view.goTo(lines.graphics.toArray(), { animate: !calmReader() }).catch(() => {});
      const km = r.km.toLocaleString(lang, { maximumFractionDigits: 1 }), min = Math.round(r.minutes).toLocaleString(lang);
      out.querySelector(".xbDirSum").textContent = t("{0} km, about {1} minutes", km, min);
      const steps = out.querySelector(".xbDirSteps");
      steps.innerHTML = r.steps.map((st, i) => `<li><button type="button" data-step="${i}">${h(t(X.routeSentence(st.text).replace(/\u2066.*\u2069/, "{0}"), (X.routeSentence(st.text).match(/\u2066(.*)\u2069/) || [])[1] || ""))}</button></li>`).join("");
      steps.querySelectorAll("[data-step]").forEach(b => b.addEventListener("click", () => {
        const st = r.steps[Number(b.dataset.step)];
        if (st.paths.length) view.goTo({ type: "polyline", paths: st.paths, spatialReference: { wkid: 4326 } }, { animate: !calmReader() }).catch(() => {});
      }));
      out.hidden = false;
      says.textContent = t("{0} km, about {1} minutes", km, min);
    });
  }

  function drawScene(id, widget, frame, itemId) {
    const c = widget.config || {};
    const tools = c.toolConfig || {};
    const host = document.createElement("div");
    host.className = "xbScene";
    host.setAttribute("role", "region");
    host.setAttribute("aria-label", widget.label ? D.stripTags(widget.label) : t("Scene"));
    // While the experience is built a click places and selects widgets, so the scene takes none.
    if (state.designing) host.classList.add("still");
    const says = document.createElement("p");
    says.className = "xbSceneSays";
    says.setAttribute("role", "status");
    says.textContent = t("Loading the scene…");
    frame.append(host, says);
    const made = (async () => {
      const { WebTileLayer } = await loadSceneSdk();
      const [WebScene, SceneView] = await sceneRequire(["esri/WebScene", "esri/views/SceneView"]);
      const scene = new WebScene({ portalItem: { id: itemId, portal: { url: `${location.origin}/studio` } } });
      await scene.load();
      // OpenStreetMap from its one address, as scene.js draws it: the SDK's own layer asks a., b. and c.tile, which the
      // page's policy does not name.
      const bases = scene.basemap ? scene.basemap.baseLayers : null;
      for (const layer of bases ? bases.toArray() : []) {
        if (layer.type === "open-street-map") bases.splice(bases.indexOf(layer), 1, new WebTileLayer({ urlTemplate: "https://tile.openstreetmap.org/{level}/{col}/{row}.png",
          title: layer.title || "OpenStreetMap", visible: layer.visible, opacity: layer.opacity, copyright: "Map data © OpenStreetMap contributors" }));
      }
      // The view's own zoom, pan/rotate toggle and compass, as Portal's Map widget gives a scene; only the attribution
      // when the widget turns zooming off. Set once the view is made: SDK 5.2 failed on a `ui` given to its constructor.
      const view = new SceneView({ container: host, map: scene, popupEnabled: c.disablePopUp !== true });
      if (tools.canZoom === false) for (const name of ["zoom", "navigation-toggle", "compass"]) view.ui.remove(name);
      await view.when();
      await sceneStart(id, c, view);
      await sceneOwnTools(id, c, view, frame);
      // Filters the page holds already — the address's, a Filter's opening answers — once the scene is made.
      sceneFilters(id);
      says.textContent = "";
      says.hidden = true;
      return view;
    })().catch(e => {
      says.classList.add("bad");
      // A browser without WebGL draws no scene at all; the scene is not at fault, and is said not to be (scene.js).
      says.textContent = /webgl/i.test(`${e && e.name} ${e && e.message}`) ? t("This browser cannot draw a 3D scene.")
        : t("The scene could not be drawn: {0}", (e && e.message) || "");
      return null;
    });
    scenes.set(id, made);
    return frame;
  }

  // ------------------------------------------------------------------------------- what other widgets do on a scene

  /** A map widget's scene view once drawn (step 93 part three); null where it shows a web map or its scene failed. */
  const sceneOf = async id => (id && scenes.has(id) ? scenes.get(id) : null);

  /** A colour `#rrggbb` as its three numbers. */
  const hexRgb = x => [1, 3, 5].map(i => parseInt(String(x).slice(i, i + 2), 16) || 0);

  /** The address of a feature layer the SDK holds, with its layer's number, as the dashboard runtime names layers. */
  const sdkLayerUrl = l => (!l || !l.url ? "" : /\/\d+\/?$/.test(l.url) ? l.url : `${l.url}/${l.layerId ?? 0}`);
  const sameLayerUrl = (a, b) => !!a && !!b && bareUrl(new URL(a, location.href).href) === bareUrl(new URL(b, location.href).href);

  /** The symbol a shape is drawn with on a scene: a ring for a point (a solid dot with `solid`), a line, an area lightly filled. */
  const sceneSymbol = (type, rgb, o = {}) => (type === "point" || type === "multipoint"
    ? { type: "simple-marker", style: "circle", size: o.size || 14, color: o.solid ? [...rgb, 1] : [255, 255, 255, 0.6],
      outline: { color: o.solid ? [255, 255, 255, 1] : [...rgb, 1], width: o.solid ? 1.5 : 3 } }
    : type === "polyline" ? { type: "simple-line", color: [...rgb, 1], width: 3 }
    : { type: "simple-fill", color: [...rgb, o.fill ?? 0.12], outline: { color: [...rgb, 1], width: 3 } });

  /**
   * The page's filters on a scene's layers (step 93 part three): what a Filter, a Date Filter, a Timeline, a Search, a
   * data action's Set filter or the page's address sets on a layer narrows the scene's layer of the same id, joined
   * with the layer's own definition, as on a web map.
   */
  async function sceneFilters(id) {
    const view = await sceneOf(id);
    const ds = Dash.state;
    if (!view || !ds || !ds.model || !ds.wiring) return;
    const conds = D.mapLayerConditions(ds.model, id, ds.selections, { wiring: ds.wiring });
    for (const layer of view.map.allLayers.toArray()) {
      if (layer.type !== "feature") continue;
      if (layer.xbOwnWhere === undefined) layer.xbOwnWhere = layer.definitionExpression || "";
      const where = D.and(layer.xbOwnWhere, conds[String(layer.id)] || "");
      if ((layer.definitionExpression || "") !== where) layer.definitionExpression = where || null;
    }
  }
  window.addEventListener("graticula-selection", () => { for (const id of scenes.keys()) sceneFilters(id); });

  /** Esri JSON shapes, in WGS 84 unless they say otherwise, as the SDK's geometries: null where one cannot be read. */
  async function sceneGeometries(list) {
    const [jsonUtils] = await sceneRequire(["esri/geometry/support/jsonUtils"]);
    return list.map(g => {
      if (!g) return null;
      try { return jsonUtils.fromJSON({ ...g, spatialReference: g.spatialReference || { wkid: 4326 } }); } catch { return null; }
    });
  }

  /**
   * Shapes drawn on a scene's ground in a layer of their own under `key`, replacing what that key drew before; an empty
   * list leaves the layer empty. Answers the geometries drawn. `symbol` is an Esri JSON symbol the author chose.
   */
  async function sceneShapes(view, key, list, rgb, opts = {}) {
    const [GraphicsLayer, Graphic, symbolJson] = await sceneRequire(["esri/layers/GraphicsLayer", "esri/Graphic", "esri/symbols/support/jsonUtils"]);
    view.xbShapes = view.xbShapes || new Map();
    let layer = view.xbShapes.get(key);
    if (!layer) {
      layer = new GraphicsLayer({ listMode: "hide", elevationInfo: { mode: "on-the-ground" } });
      view.map.add(layer);
      view.xbShapes.set(key, layer);
    }
    layer.removeAll();
    let own = null;
    if (opts.symbol) { try { own = symbolJson.fromJSON(opts.symbol); } catch { own = null; } }
    const geoms = (await sceneGeometries(list)).filter(Boolean);
    for (const g of geoms) layer.add(new Graphic({ geometry: g, symbol: own || sceneSymbol(g.type, rgb, opts) }));
    return geoms;
  }

  /** Takes away the layer `sceneShapes` drew under a key. */
  function sceneUnshape(view, key) {
    const layer = view && view.xbShapes && view.xbShapes.get(key);
    if (!layer) return;
    view.map.remove(layer);
    view.xbShapes.delete(key);
  }

  /** The middle of shapes given in WGS 84, as `[lon, lat]`; null for none. */
  function middleOf(geometries) {
    const pts = geometries.map(g => X.markerPoint(g)).filter(Boolean);
    if (!pts.length) return null;
    const xs = pts.map(p => p[0]), ys = pts.map(p => p[1]);
    return [(Math.min(...xs) + Math.max(...xs)) / 2, (Math.min(...ys) + Math.max(...ys)) / 2];
  }

  /**
   * A scene as the Query widget's drawing asks a map for one (step 93 part three): the shape layer is an OpenLayers
   * source in Web Mercator whose shapes are drawn on the scene's ground, and a shape is drawn with the SDK's sketch, a
   * click at a time. Only what the drawing and "Within the map's view" read is here.
   */
  async function sceneDrawCtx(view) {
    if (view.xbDrawCtx) return view.xbDrawCtx;
    const [SketchViewModel, GraphicsLayer, Graphic, jsonUtils, wmu] = await sceneRequire(["esri/widgets/Sketch/SketchViewModel", "esri/layers/GraphicsLayer",
      "esri/Graphic", "esri/geometry/support/jsonUtils", "esri/geometry/support/webMercatorUtils"]);
    const merc = ol.proj.get("EPSG:3857");
    const drawnLayer = new GraphicsLayer({ listMode: "hide", elevationInfo: { mode: "on-the-ground" } });
    const sketchLayer = new GraphicsLayer({ listMode: "hide", elevationInfo: { mode: "on-the-ground" } });
    view.map.addMany([drawnLayer, sketchLayer]);
    const src = new ol.source.Vector();
    src.on("change", () => {
      drawnLayer.removeAll();
      for (const f of src.getFeatures()) {
        const json = ESRI_JSON.writeGeometryObject(f.getGeometry(), { featureProjection: merc, dataProjection: merc });
        json.spatialReference = { wkid: 102100 };
        let g = null;
        try { g = jsonUtils.fromJSON(json); } catch { g = null; }
        if (g) drawnLayer.add(new Graphic({ geometry: g, symbol: sceneSymbol(g.type, [179, 92, 0], { fill: 0.1 }) }));
      }
    });
    const sketch = new SketchViewModel({ view, layer: sketchLayer, defaultCreateOptions: { mode: "click" } });
    const ctx = { scene: view, sketch, xbQShape: { getSource: () => src }, onDrawn: null, claimed: false };
    sketch.on("create", e => {
      if (e.state !== "complete") return;
      sketchLayer.removeAll();
      let g = e.graphic.geometry;
      if (g.spatialReference && g.spatialReference.isWGS84) g = wmu.geographicToWebMercator(g);
      // x and y alone: the sketch draws on the ground and gives heights, which a query's shape does not carry (ADR-074).
      const json = g.toJSON();
      delete json.hasZ; delete json.hasM; delete json.z; delete json.m;
      for (const k of ["rings", "paths"]) if (json[k]) json[k] = json[k].map(part => part.map(pt => pt.slice(0, 2)));
      if (json.points) json.points = json.points.map(pt => pt.slice(0, 2));
      const drawn = ESRI_JSON.readGeometry(json, { dataProjection: merc, featureProjection: merc });
      if (ctx.onDrawn) ctx.onDrawn(drawn);
    });
    const olView = {
      getProjection: () => merc,
      calculateExtent: () => {
        let e = view.extent;
        if (e.spatialReference && e.spatialReference.isWGS84) e = wmu.geographicToWebMercator(e);
        return [e.xmin, e.ymin, e.xmax, e.ymax];
      },
    };
    ctx.map = { getView: () => olView, getSize: () => [view.width, view.height], getTargetElement: () => view.container,
      addInteraction: () => {}, removeInteraction: () => sketch.cancel() };
    view.xbDrawCtx = ctx;
    return ctx;
  }

  /**
   * A scene as the Analysis widget asks a map for one (step 93 part three): the feature layers it holds, by their
   * addresses, which a tool can be given, and the scene itself, which a result is added to.
   */
  function sceneAnalysisCtx(view) {
    const layers = new Map();
    for (const l of view.map.allLayers.toArray()) {
      if (l.type === "feature" && l.url) layers.set(String(l.id), { op: { id: String(l.id), title: l.title || "" }, url: sdkLayerUrl(l) });
    }
    return { scene: view, layers };
  }

  // --------------------------------------------------------------------------------------------- data actions

  /**
   * Data actions (ADR-361 §5.35 steps 49 and 50, format §6.1): what a reader does with a widget's records from its
   * Actions button — on a map (Zoom to, Pan to, Show on map, Add marker, Show pop-up), on the page (Set filter,
   * Statistics, Related records, Export, Save as an item), or with another widget (View in table, Add to table, Set
   * location of a Near Me). Every source widget of Portal's but Analysis has one. Not while the experience is being
   * built, where a click places and selects widgets.
   *
   * A widget's records come in groups, each one the records an action takes: the record shown (`current`), the
   * records selected (`selected`), the records loaded (`loaded`) and all the layer's (`all`). A group is
   * `{ label, level, layer: { url, info, popupInfo } | null, idField, ids | where | local, use, name }`: `ids` asks the
   * layer for those records, `where` for every record it matches, and `local` holds records the page made itself (Add
   * Data's, My Location's) as `{ features, fields, geometryType }`, Esri JSON in WGS 84.
   */
  const shownOnMap = new Map();  // `${source}|${map}` → the layer Show on map added
  const markedOnMap = new Map(); // `${source}|${map}` → the layer Add marker added
  const recordSources = new Map(); // widget id → () => its groups, for the widgets the dashboard runtime does not draw
  const nearSetters = new Map();   // Near Me widget id → records → its search from them
  let urlShapes = null;            // the shapes of what the page's address selected (`data_s`, step 76), once found
  const urlNearDone = new Set();   // the Near Me widgets that have searched from them
  const urlOutputs = new Map();    // the outputs an address selects in, waiting for their producer's first result (step 78)
  const directionSetters = new Map(); // Directions widget id → (how, places) → its stops from them (step 58)
  const editSetters = new Map();      // Edit widget id → { takes(url), open(url, ids) } (step 58)
  const profileSetters = new Map();   // Elevation Profile widget id → shapes → its profile of them (step 58)
  const analysisSetters = new Map();  // Analysis widget id → a layer → one its tools can be given (step 58)
  const tableSheetsOf = new Map(); // Table widget id → its sheets and the one shown
  const filterSet = new Map();     // Set filter's source id → the condition the reader set
  const ALL_CAP = 10000;           // the most records an action reads of a whole layer (INFERRED (ttttt))
  let actionsMenu = null;

  function closeActionsMenu(focusBack = true) {
    if (!actionsMenu) return;
    const { menu, button } = actionsMenu;
    actionsMenu = null;
    menu.remove();
    button.setAttribute("aria-expanded", "false");
    if (focusBack && button.isConnected) button.focus();
  }

  /** An Actions button for a widget's records: `groups` answers what they are when the button is pressed. */
  function actionsButton(id, widget, groups, name = widget.label || t("this widget")) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "xbDaButton";
    button.setAttribute("aria-haspopup", "menu");
    button.setAttribute("aria-expanded", "false");
    button.setAttribute("aria-label", tn("Actions for {0}", name));
    button.title = t("Actions");
    button.innerHTML = '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true" focusable="false"><circle cx="5" cy="12" r="1.8"/><circle cx="12" cy="12" r="1.8"/><circle cx="19" cy="12" r="1.8"/></svg>';
    button.addEventListener("click", async () => {
      if (actionsMenu && actionsMenu.button === button) { closeActionsMenu(); return; }
      closeActionsMenu(false);
      let got = [];
      try { got = (await groups()) || []; } catch { got = []; }
      // How many records all the data holds, where the widget says to show it (`showAllDataCount`, step 58).
      if (widget.showAllDataCount === true) for (const g of got) {
        if (g.level !== "all") continue;
        try {
          g.count = g.local ? g.local.features.length : g.layer && g.layer.url
            ? Number((await Dash.api(`${g.layer.url}/query`, { f: "json", where: g.where || "1=1", returnCountOnly: "true", ...(g.params || {}) })).count) : null;
        } catch { g.count = null; }
      }
      openActionsMenu(id, widget, got, button, name);
    });
    return button;
  }

  /** The Actions button of a widget the dashboard runtime draws — a table, a list, a Feature Info, a chart. */
  function dataActionsButton(id, widget, kind, frame) {
    if (EDITING()) return;
    if (!X.dataActionsOf(state.model, widget)) return;
    // First in the widget, so the keyboard reaches it where it is drawn, before the rows (ux review 28).
    frame.prepend(actionsButton(id, widget, () => dashGroups(id, widget, kind)));
  }

  /** A record's object id, as the layer's id field names it, in any case. */
  const recordId = (attributes, idField) => {
    const a = attributes || {};
    const k = Object.keys(a).find(x => x.toLowerCase() === String(idField || "").toLowerCase());
    return k === undefined || a[k] === null || a[k] === undefined ? "" : String(a[k]);
  };

  /** The conditions a layer is read with: its own, and every selection that filters the widget, joined. */
  const joinWhere = (...parts) => parts.filter(p => p && String(p).trim() && p !== "1=1").map(p => `(${p})`).join(" AND ") || "1=1";

  /** The groups of a widget the dashboard runtime draws: its selection, what it shows, and its whole layer. */
  async function dashGroups(id, widget, kind) {
    const sheet = activeSheet(id);
    if (sheet && sheet.extra) return sheet.groups();
    const rec = Dash.recordsOf(id);
    const out = [];
    if (kind === "common/chart") {
      // A chart's records are its layer's: those of the categories selected in it, and all of them.
      const c = X.layerSource(state.model, X.useOf(widget));
      if (!c) return out;
      const layer = await Dash.layerFor(c);
      const idField = (layer.info && layer.info.objectIdField) || "OBJECTID";
      const sel = Dash.state.selections[id];
      const base = layer.definitionExpression || "";
      if (sel && Array.isArray(sel.values) && sel.values.length && sel.field) {
        const f = ((layer.info && layer.info.fields) || []).find(x => x.name === sel.field);
        const quote = v => (f && /String|Date|GUID/.test(f.type) ? `'${String(v).replace(/'/g, "''")}'` : String(Number(v)));
        const vs = sel.values.filter(v => v !== null && v !== undefined);
        if (vs.length) out.push({ label: t("The records of the categories selected"), level: "selected", layer, idField, where: joinWhere(base, `${sel.field} IN (${vs.map(quote).join(",")})`), use: X.useOf(widget), name: widget.label });
      }
      out.push({ label: t("All records"), level: "all", layer, idField, where: joinWhere(base), use: X.useOf(widget), name: widget.label });
      return out;
    }
    if (!rec || !rec.layer) return out;
    const all = rec.rows.map(r => recordId(r, rec.idField)).filter(Boolean);
    const use = kind === "common/table" ? ((X.tableSheets(state.model, widget)[0] || {}).use || X.useOf(widget)) : X.useOf(widget);
    const base = { layer: rec.layer, idField: rec.idField, use, name: widget.label };
    if (kind === "arcgis/feature-info") {
      const row = rec.rows[rec.at || 0];
      if (row) out.push({ ...base, label: t("This record"), level: "current", ids: [recordId(row, rec.idField)] });
    } else {
      const picked = all.filter(x => rec.selected.has(x));
      if (picked.length) out.push({ ...base, label: picked.length === 1 ? t("The record selected") : tn("The {0} selected", picked.length), level: "selected", ids: picked });
      if (all.length) out.push({ ...base, label: all.length === 1 ? t("The record shown") : tn("All {0} shown", all.length), level: "loaded", ids: all });
    }
    out.push({ ...base, label: t("All data"), level: "all", where: joinWhere(rec.layer.definitionExpression || "") });
    return out;
  }

  /** The maps drawn here, by their labels, in the order they were drawn. */
  const drawnMaps = () => [...new Set([...Dash.state.maps.keys(), ...scenes.keys()])].filter(mid => state.model.widgets[mid])
    .map(mid => ({ id: mid, name: state.model.widgets[mid].label || t("Map") }));

  /** Widgets of a kind drawn on the page now, by their labels: where View in table and Set location may send records. */
  const drawnOf = kind => [...document.querySelectorAll(`.xbWidget[data-kind="${kind}"]`)].filter(f => f.isConnected && f.offsetParent !== null || f.closest("[open]"))
    .map(f => f.dataset.widget).filter((x, i, a) => a.indexOf(x) === i && state.model.widgets[x])
    .map(x => ({ id: x, name: D.stripTags(state.model.widgets[x].label || "") || x }));

  /** The fields of a group's records. */
  const groupFields = g => (g.local ? g.local.fields : ((g.layer && g.layer.info && g.layer.info.fields) || []));

  /** Which levels an action is offered at: the record-level ones at the records, the data-source-level ones at the layer. */
  const RECORD_LEVEL = new Set(["current", "selected", "loaded"]);

  function openActionsMenu(id, widget, groups, button, name) {
    const acts = X.dataActionsOf(state.model, widget, groups[0] && groups[0].use) || {};
    const menu = document.createElement("div");
    menu.className = "xbDaMenu";
    menu.setAttribute("role", "menu");
    menu.setAttribute("aria-label", tn("Actions for {0}", name));
    const maps = drawnMaps();
    const tables = drawnOf("common/table").filter(x => x.id !== id || acts.viewInTable);
    const nears = drawnOf("arcgis/near-me").filter(x => nearSetters.has(x.id) && x.id !== id);
    const dirs = drawnOf("arcgis/directions").filter(x => directionSetters.has(x.id) && x.id !== id);
    const editors = drawnOf("common/edit").filter(x => editSetters.has(x.id) && x.id !== id);
    const profiles = drawnOf("arcgis/elevation-profile").filter(x => profileSetters.has(x.id) && x.id !== id);
    const analyses = drawnOf("arcgis/analysis").filter(x => analysisSetters.has(x.id) && x.id !== id);
    const tg = acts.targets || {};
    const signedIn = !!(state.me && state.me.authenticated);
    const items = [];
    const item = (label, run) => {
      const b = document.createElement("button");
      b.type = "button";
      b.setAttribute("role", "menuitem");
      b.tabIndex = -1;
      b.textContent = label;
      b.addEventListener("click", () => { closeActionsMenu(false); run(button); });
      items.push(b);
      return b;
    };
    const group = label => {
      const g = document.createElement("div");
      g.setAttribute("role", "group");
      g.setAttribute("aria-label", label);
      const head = document.createElement("p");
      head.className = "xbDaHead";
      head.setAttribute("aria-hidden", "true");
      head.textContent = label;
      g.appendChild(head);
      menu.appendChild(g);
      return g;
    };
    const on = (list, x) => (list.length > 1 ? ` (${x.name})` : "");
    const lang = document.documentElement.lang || undefined;
    for (const scope of groups) {
      const g = group(Number.isFinite(scope.count) ? `${scope.label} (${scope.count.toLocaleString(lang)})` : scope.label);
      const records = RECORD_LEVEL.has(scope.level);
      const hasShape = scope.local ? !!scope.local.geometryType : !!(scope.layer && scope.layer.info && scope.layer.info.geometryType);
      if (hasShape) for (const m of maps) {
        if (acts.zoomTo) g.appendChild(item(t("Zoom to") + on(maps, m), () => runMapAction("zoom", scope, m)));
        if (acts.panTo) g.appendChild(item(t("Pan to") + on(maps, m), () => runMapAction("pan", scope, m)));
        if (records && acts.showOnMap) g.appendChild(item(t("Show on map") + on(maps, m), () => showRecords(id, widget, scope, m, acts.symbol)));
        if (records && acts.addMarker) g.appendChild(item(t("Add marker") + on(maps, m), () => addMarkers(id, scope, m)));
        if (records && acts.showPopup) g.appendChild(item(t("Show pop-up") + on(maps, m), () => showPopups(scope, m)));
      }
      if (hasShape && acts.locate) for (const n of nears) g.appendChild(item(t("Set location") + on(nears, n), () => setNearLocation(scope, n)));
      // The targets' own actions (step 58): a stop or a route of points, a line's profile, records to edit, a layer to analyse.
      const shape = scope.local ? scope.local.geometryType : scope.layer && scope.layer.info && scope.layer.info.geometryType;
      const many = scope.ids ? scope.ids.length : scope.local ? scope.local.features.length : 0;
      if (records && shape === "esriGeometryPoint") for (const d of dirs) {
        if (many === 1 && tg.DirectionsFrom) g.appendChild(item(t("Directions from") + on(dirs, d), () => sendToDirections(scope, d, "from")));
        if (many === 1 && tg.DirectionsTo) g.appendChild(item(t("Directions to") + on(dirs, d), () => sendToDirections(scope, d, "to")));
        if (many > 1 && tg.PlanRoute) g.appendChild(item(t("Plan route") + on(dirs, d), () => sendToDirections(scope, d, "plan")));
      }
      if (records && tg.view && shape === "esriGeometryPolyline") for (const p of profiles) g.appendChild(item(t("View elevation profile") + on(profiles, p), () => sendToProfile(scope, p)));
      if (records && tg.edit && !scope.local && scope.ids && scope.layer && scope.layer.url) {
        const can = editors.filter(e => editSetters.get(e.id).takes(scope.layer.url));
        for (const e of can) g.appendChild(item(t("Edit") + on(can, e), () => sendToEdit(scope, e)));
      }
      if (tg.setAsAnalysisInput && !scope.local && scope.layer && analysisLayer(scope.layer.url)) for (const a of analyses) g.appendChild(item(t("Set as analysis input") + on(analyses, a), () => sendToAnalysis(scope, a)));
      if (records && acts.related && scope.layer && ((scope.layer.info || {}).relationships || []).length) g.appendChild(item(t("Related records"), b => showRelated(scope, b)));
      if (records && acts.viewInTable) for (const x of tables) g.appendChild(item(t("View in table") + on(tables, x), () => sendToTable(id, scope, x)));
      if (!records && acts.addToTable) for (const x of tables.filter(x => x.id !== id)) g.appendChild(item(t("Add to table") + on(tables, x), () => sendToTable(id, scope, x)));
      if (!records && acts.setFilter && (scope.use || scope.mapLayer)) g.appendChild(item(t("Set filter"), b => openSetFilter(id, scope, b)));
      if (acts.statistics && X.statisticFields(groupFields(scope)).length) g.appendChild(item(t("Statistics"), b => openStatistics(scope, b)));
      for (const f of acts.exports || []) g.appendChild(item(tn("Export to {0}", f), () => exportRecords(scope, f, name)));
      if (signedIn) for (const f of acts.toItem || []) g.appendChild(item(tn("Save to My content as {0}", f), () => saveAsItem(scope, f, name)));
    }
    const shown = maps.filter(m => shownOnMap.has(`${id}|${m.id}`));
    const marked = maps.filter(m => markedOnMap.has(`${id}|${m.id}`));
    if (shown.length || marked.length) {
      const g = group(t("On the map"));
      for (const m of shown) g.appendChild(item(t("Clear from map") + on(maps, m), () => clearShown(id, m)));
      for (const m of marked) g.appendChild(item(t("Clear markers") + on(maps, m), () => clearMarkers(id, m)));
    }
    // A group with nothing to offer says nothing: it goes.
    for (const g of [...menu.querySelectorAll('[role="group"]')]) if (!g.querySelector('[role="menuitem"]')) g.remove();
    if (!items.length) {
      const p = document.createElement("p");
      p.className = "xbDaNone";
      p.setAttribute("role", "none");
      p.textContent = groups.length ? t("No action can be taken here.") : t("Nothing is loaded in this widget yet.");
      menu.appendChild(p);
      menu.removeAttribute("role");
    }
    $("xbApp").appendChild(menu);
    // Under the button, and inside the window: above it where there is no room below, and from its end edge.
    const r = button.getBoundingClientRect();
    const rtl = getComputedStyle(button).direction === "rtl";
    const w = menu.offsetWidth, hgt = menu.offsetHeight;
    // Where it fits neither below nor above, it goes where there is more room and is made as tall as that room, so
    // its last item can be scrolled to (ux review 2026-12-24, A1: a 24-item menu ended 74 px below the window).
    const below = innerHeight - r.bottom - 12, above = r.top - 12;
    let top;
    if (hgt <= below) top = r.bottom + 4;
    else if (hgt <= above) top = r.top - 4 - hgt;
    else if (below >= above) { top = r.bottom + 4; menu.style.maxHeight = `${Math.max(120, below)}px`; }
    else { menu.style.maxHeight = `${Math.max(120, above)}px`; top = r.top - 4 - Math.min(menu.offsetHeight, Math.max(120, above)); }
    const left = rtl ? Math.min(innerWidth - w - 8, r.left) : Math.max(8, r.right - w);
    menu.style.top = `${Math.max(8, top)}px`;
    menu.style.left = `${Math.max(8, left)}px`;
    button.setAttribute("aria-expanded", "true");
    actionsMenu = { menu, button };
    const focusAt = i => { if (items.length) items[(i + items.length) % items.length].focus(); };
    menu.addEventListener("keydown", e => {
      const at = items.indexOf(document.activeElement);
      if (e.key === "ArrowDown") { e.preventDefault(); focusAt(at + 1); }
      else if (e.key === "ArrowUp") { e.preventDefault(); focusAt(at - 1); }
      else if (e.key === "Home") { e.preventDefault(); focusAt(0); }
      else if (e.key === "End") { e.preventDefault(); focusAt(items.length - 1); }
      else if (e.key === "Escape") { e.preventDefault(); closeActionsMenu(); }
      // Tab leaves from the button, so the reader keeps their place (ux review 27).
      else if (e.key === "Tab") closeActionsMenu();
    });
    if (items.length) focusAt(0); else { menu.tabIndex = -1; menu.focus(); }
  }

  // A click outside the menu closes it, and so does a scroll or a resize that moves the button away from it.
  document.addEventListener("pointerdown", e => {
    if (actionsMenu && !actionsMenu.menu.contains(e.target) && !actionsMenu.button.contains(e.target)) closeActionsMenu(false);
  }, true);
  addEventListener("resize", () => closeActionsMenu(false));
  addEventListener("scroll", e => { if (actionsMenu && !actionsMenu.menu.contains(e.target)) closeActionsMenu(false); }, true);

  /**
   * A group's records with every field, and their shapes in WGS 84 when asked: by their ids 500 at a time, or every
   * record a condition matches a page at a time up to ALL_CAP, or the page's own. Answers the records, and `capped`
   * where the layer held more than were read.
   */
  async function groupFeatures(g, geometry = true) {
    if (g.local) return { features: g.local.features.slice(), capped: false };
    const out = [];
    if (g.ids) {
      const ids = g.ids.filter(x => /^-?\d+$/.test(String(x)));
      for (let i = 0; i < ids.length; i += 500) {
        const body = await Dash.api(`${g.layer.url}/query`, { f: "json", objectIds: ids.slice(i, i + 500).join(","), outFields: "*",
          returnGeometry: geometry ? "true" : "false", outSR: "4326" });
        out.push(...((body && body.features) || []));
      }
      return { features: out, capped: false };
    }
    const page = Math.min(2000, Number(g.layer.info && g.layer.info.maxRecordCount) || 2000);
    let capped = false;
    for (let offset = 0; offset < ALL_CAP; offset += page) {
      const body = await Dash.api(`${g.layer.url}/query`, { f: "json", ...(g.params || {}), where: g.where || "1=1", outFields: "*", returnGeometry: geometry ? "true" : "false",
        outSR: "4326", orderByFields: g.idField || undefined, resultOffset: String(offset), resultRecordCount: String(Math.min(page, ALL_CAP - offset)) });
      const got = (body && body.features) || [];
      out.push(...got);
      if (!(body && body.exceededTransferLimit) || !got.length) break;
      if (offset + page >= ALL_CAP) capped = true;
    }
    return { features: out, capped };
  }

  /** Says that only the first records of a layer were taken. */
  const cappedNote = capped => (capped ? " " + tn("Only the first {0} records were taken.", ALL_CAP.toLocaleString(document.documentElement.lang || undefined)) : "");

  async function runMapAction(how, g, m) {
    try {
      const { features, capped } = await groupFeatures(g);
      const geometries = features.map(f => f.geometry).filter(Boolean);
      if (!geometries.length) { say(t("These records have no shape to show on the map."), true); return; }
      const view = await sceneOf(m.id);
      if (view) {
        // On a scene the camera keeps its tilt and heading, as Portal's Zoom to does on one (step 93 part three).
        if (how === "zoom") await view.goTo({ target: (await sceneGeometries(geometries)).filter(Boolean), tilt: view.camera.tilt, heading: view.camera.heading });
        else { const mid = middleOf(geometries); if (mid) await view.goTo({ center: mid }); }
        heard((how === "zoom" ? tn("Zoomed {0} to the records.", m.name) : tn("Moved {0} to the records.", m.name)) + cappedNote(capped));
        return;
      }
      const ctx = await Dash.state.maps.get(m.id);
      if (!ctx) return;
      ctx[how](geometries);
      heard((how === "zoom" ? tn("Zoomed {0} to the records.", m.name) : tn("Moved {0} to the records.", m.name)) + cappedNote(capped));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  /**
   * Show on map: the records drawn on the map as a layer of their own, over the others, in the source widget's own
   * symbol where it chose one, else the map's (`showOnMap` on the map, 10,721 in the survey), until Clear from map takes
   * them away. Done again, it replaces what it drew.
   */
  async function showRecords(id, widget, g, m, symbol) {
    try {
      const { features } = await groupFeatures(g);
      const view = await sceneOf(m.id);
      if (view) {
        const mapActs = X.dataActionsOf(state.model, state.model.widgets[m.id]);
        const own = symbol || (mapActs && mapActs.symbol) || null;
        const gt = String((g.local ? g.local.geometryType : g.layer.info && g.layer.info.geometryType) || "");
        const chosen = own && (/Polygon/.test(gt) ? own.polygon : /Polyline/.test(gt) ? own.line : own.point);
        const key = `${id}|${m.id}`;
        const drawn = await sceneShapes(view, `xbShown|${id}`, features.map(f => f.geometry), [0, 183, 255], { symbol: chosen || null, fill: 0.3 });
        if (!drawn.length) { sceneUnshape(view, `xbShown|${id}`); say(t("These records have no shape to show on the map."), true); return; }
        shownOnMap.set(key, { view, key: `xbShown|${id}` });
        heard(drawn.length === 1 ? tn("One record is shown on {0}.", m.name) : tn("{0} records are shown on {1}.", drawn.length, m.name));
        return;
      }
      const ctx = await Dash.state.maps.get(m.id);
      if (!ctx) return;
      const drawn = ctx.geometriesToExtent(features.map(f => f.geometry).filter(Boolean)).features;
      if (!drawn.length) { say(t("These records have no shape to show on the map."), true); return; }
      const mapActs = X.dataActionsOf(state.model, state.model.widgets[m.id]);
      const own = symbol || (mapActs && mapActs.symbol) || null;
      const geometryType = String((g.local ? g.local.geometryType : g.layer.info && g.layer.info.geometryType) || "");
      const chosen = own && (/Polygon/.test(geometryType) ? own.polygon : /Polyline/.test(geometryType) ? own.line : own.point);
      const look = Dash.rendererStyle(chosen ? { renderer: { type: "simple", symbol: chosen } } : null, "#00b7ff");
      const key = `${id}|${m.id}`;
      clearShown(id, m, true);
      const layer = new ol.layer.Vector({ source: new ol.source.Vector({ features: drawn }), style: look.style, zIndex: 900 });
      ctx.map.addLayer(layer);
      shownOnMap.set(key, { ctx, layer });
      heard(drawn.length === 1 ? tn("One record is shown on {0}.", m.name) : tn("{0} records are shown on {1}.", drawn.length, m.name));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  function clearShown(id, m, quiet = false) {
    const key = `${id}|${m.id}`;
    const held = shownOnMap.get(key);
    if (!held) return;
    if (held.view) sceneUnshape(held.view, held.key); else held.ctx.map.removeLayer(held.layer);
    shownOnMap.delete(key);
    if (!quiet) heard(tn("The records were cleared from {0}.", m.name));
  }

  /**
   * Add marker (format §6.1): a marker for each record — a point at itself, a line and an area at their middle — over
   * every layer; one marker is panned to and several are framed, as Portal's are.
   */
  async function addMarkers(id, g, m) {
    try {
      const { features } = await groupFeatures(g);
      const sv = await sceneOf(m.id);
      if (sv) {
        const at = features.map(f => X.markerPoint(f.geometry)).filter(Boolean).map(p => ({ x: p[0], y: p[1], spatialReference: { wkid: 4326 } }));
        const drawn = await sceneShapes(sv, `xbMarked|${id}`, at, [212, 53, 28], { solid: true, size: 16 });
        if (!drawn.length) { sceneUnshape(sv, `xbMarked|${id}`); say(t("These records have no shape to show on the map."), true); return; }
        markedOnMap.set(`${id}|${m.id}`, { view: sv, key: `xbMarked|${id}` });
        await sv.goTo(drawn.length === 1 ? { center: drawn[0] } : { target: drawn, tilt: sv.camera.tilt }).catch(() => {});
        heard(drawn.length === 1 ? tn("A marker was added to {0}.", m.name) : tn("{0} markers were added to {1}.", drawn.length, m.name));
        return;
      }
      const ctx = await Dash.state.maps.get(m.id);
      if (!ctx) return;
      const proj = ctx.map.getView().getProjection();
      const points = features.map(f => X.markerPoint(f.geometry)).filter(Boolean).map(p => new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat(p, proj))));
      if (!points.length) { say(t("These records have no shape to show on the map."), true); return; }
      clearMarkers(id, m, true);
      const style = [new ol.style.Style({ image: new ol.style.Circle({ radius: 11, fill: new ol.style.Fill({ color: "#fff" }) }) }),
        new ol.style.Style({ image: new ol.style.RegularShape({ points: 3, radius: 9, rotation: Math.PI, displacement: [0, 2],
          fill: new ol.style.Fill({ color: "#d4351c" }), stroke: new ol.style.Stroke({ color: "#fff", width: 1.5 }) }) })];
      const layer = new ol.layer.Vector({ source: new ol.source.Vector({ features: points }), style, zIndex: 905 });
      ctx.map.addLayer(layer);
      markedOnMap.set(`${id}|${m.id}`, { ctx, layer });
      const view = ctx.map.getView();
      if (points.length === 1) view.animate({ center: points[0].getGeometry().getCoordinates(), duration: 300 });
      else view.fit(layer.getSource().getExtent(), { padding: [40, 40, 40, 40], maxZoom: 17, duration: 300 });
      heard(points.length === 1 ? tn("A marker was added to {0}.", m.name) : tn("{0} markers were added to {1}.", points.length, m.name));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  function clearMarkers(id, m, quiet = false) {
    const key = `${id}|${m.id}`;
    const held = markedOnMap.get(key);
    if (!held) return;
    if (held.view) sceneUnshape(held.view, held.key); else held.ctx.map.removeLayer(held.layer);
    markedOnMap.delete(key);
    if (!quiet) heard(tn("The markers were cleared from {0}.", m.name));
  }

  /**
   * Show pop-up: the records' pop-up on the map, as a click on them opens it — the layer's own pop-up where the map
   * draws the layer, every field where it does not (INFERRED (uuuuu)) — with Previous and Next for several, and the map
   * moved to the first. At most fifty, as a card of more is a list no one pages through.
   */
  async function showPopups(g, m) {
    try {
      const { features } = await groupFeatures(g);
      const view = await sceneOf(m.id);
      if (view) {
        // The layer's own pop-up where the scene holds the layer, every field where it does not, as on a web map.
        const [Graphic] = await sceneRequire(["esri/Graphic"]);
        const held = g.layer ? view.map.allLayers.toArray().find(l => l.type === "feature" && sameLayerUrl(sdkLayerUrl(l), g.layer.url)) : null;
        const template = held ? (held.popupTemplate || (typeof held.createPopupTemplate === "function" ? held.createPopupTemplate() : null)) : null;
        const some = features.slice(0, 50);
        const geoms = await sceneGeometries(some.map(f => f.geometry));
        const graphics = some.map((f, i) => new Graphic({ geometry: geoms[i], attributes: f.attributes || {}, layer: held || undefined,
          popupTemplate: template || { title: g.name ? D.stripTags(g.name) : "", content: [{ type: "fields", fieldInfos: Object.keys(f.attributes || {}).map(k => ({ fieldName: k, label: k })) }] } }));
        const first = graphics.find(x => x.geometry);
        if (!first) { say(t("These records have no shape to show on the map."), true); return; }
        const where = first.geometry.type === "point" ? first.geometry : first.geometry.extent.center;
        await view.goTo({ center: where }).catch(() => {});
        view.openPopup({ features: graphics, location: where });
        return;
      }
      const ctx = await Dash.state.maps.get(m.id);
      if (!ctx || typeof ctx.popup !== "function") return;
      const held = g.layer ? [...ctx.layers.values()].find(l => l.url && bareUrl(l.url) === bareUrl(g.layer.url)) : null;
      const proj = ctx.map.getView().getProjection();
      const hits = features.slice(0, 50).map(f => {
        const geometry = f.geometry ? ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:4326", featureProjection: proj }) : undefined;
        const feature = new ol.Feature({ ...(f.attributes || {}) });
        if (geometry) feature.setGeometry(geometry);
        return { f: feature, layer: held ? held.layer : null };
      });
      if (!hits.length) { say(t("These records have no shape to show on the map."), true); return; }
      const first = hits.find(x => x.f.getGeometry());
      if (first) ctx.map.getView().animate({ center: ol.extent.getCenter(first.f.getGeometry().getExtent()), duration: 300 });
      ctx.popup(hits, { fromSelection: true });
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  /** A dialog of the data actions' own, opened from the Actions button, which gets the focus back when it closes. */
  function actionDialog(title, back) {
    const dlg = document.createElement("dialog");
    dlg.className = "xbDaDialog";
    const uid = `xbDa${++actionDialogs}`;
    dlg.setAttribute("aria-labelledby", `${uid}-h`);
    dlg.innerHTML = `<div class="xbDaDialogHead"><h2 id="${uid}-h"></h2><button type="button" class="xbDaClose" aria-label="${h(t("Close"))}">×</button></div><div class="xbDaDialogBody"></div>`;
    dlg.querySelector("h2").textContent = title;
    dlg.querySelector(".xbDaClose").addEventListener("click", () => dlg.close());
    dlg.addEventListener("close", () => { dlg.remove(); if (back && back.isConnected) back.focus(); });
    $("xbApp").appendChild(dlg);
    dlg.showModal();
    return { dlg, body: dlg.querySelector(".xbDaDialogBody"), uid };
  }
  let actionDialogs = 0;

  /**
   * Statistics (format §6.1): for a field the reader chooses — any but the object id, a shape or a global id — the
   * count of values, and for a number their sum, least, greatest, mean and standard deviation. The layer is asked
   * for them where the records are many; the page counts them where they are its own or few.
   */
  function openStatistics(g, back) {
    const fields = X.statisticFields(groupFields(g));
    // The title is the action and the records it is of a line beneath it: "Statistics of All 4 shown" read oddly
    // (ux review 29); the field's label stands above its list, not against it.
    const { body, uid } = actionDialog(t("Statistics"), back);
    body.innerHTML = `<p class="xbDaOf">${h(g.label)}</p><p class="xbDaField"><label for="${uid}-f">${h(t("Field"))}</label>
      <select id="${uid}-f">${fields.map(f => `<option value="${h(f.name)}" translate="no">${h(f.alias || f.name)}</option>`).join("")}</select></p>
      <div class="xbDaStats" role="status" aria-live="polite"></div>`;
    const pick = body.querySelector("select"), out = body.querySelector(".xbDaStats");
    const lang = document.documentElement.lang || undefined;
    const NAMES = { count: t("Count"), sum: t("Sum"), min: t("Minimum"), max: t("Maximum"), avg: t("Mean"), stddev: t("Standard deviation") };
    let turn = 0;
    const show = async () => {
      const mine = ++turn;
      const f = fields.find(x => x.name === pick.value) || fields[0];
      out.textContent = t("Counting…");
      let stats;
      try {
        if (g.local || (g.ids && g.ids.length <= 2000)) {
          const { features } = await groupFeatures(g, false);
          stats = X.statisticsOf(features.map(r => (r.attributes || {})[f.name]));
          if (!X.numberField(f)) stats = { count: stats.count };
        } else {
          const kinds = X.numberField(f) ? X.STATISTICS : ["count"];
          const ask = { f: "json", outStatistics: JSON.stringify(kinds.map(k => ({ statisticType: k, onStatisticField: f.name, outStatisticFieldName: `xb_${k}` }))) };
          if (g.ids) ask.objectIds = g.ids.join(","); else Object.assign(ask, g.params || {}, { where: g.where || "1=1" });
          const body2 = await Dash.api(`${g.layer.url}/query`, ask);
          const a = ((body2 && body2.features) || [])[0];
          const row = (a && a.attributes) || {};
          stats = {};
          for (const k of kinds) { const key = Object.keys(row).find(x => x.toLowerCase() === `xb_${k}`); stats[k] = key === undefined ? null : row[key]; }
        }
      } catch (e) { if (mine === turn) out.textContent = tn("The statistics could not be read: {0}", e.message || e); return; }
      if (mine !== turn) return;
      const fmt = v => (v === null || v === undefined || !Number.isFinite(Number(v)) ? "—" : Number(v).toLocaleString(lang, { maximumFractionDigits: 4 }));
      out.innerHTML = `<dl>${Object.keys(stats).map(k => `<dt>${h(NAMES[k] || k)}</dt><dd dir="ltr">${h(fmt(stats[k]))}</dd>`).join("")}</dl>`;
    };
    pick.addEventListener("change", show);
    show();
    pick.focus();
  }

  /**
   * Related records (format §6.1): for each relationship of the layer, the records related to these, asked of the
   * layer's `queryRelatedRecords`, as a table under the relationship's name.
   */
  async function showRelated(g, back) {
    const { body } = actionDialog(tn("Related records of {0}", g.label), back);
    body.innerHTML = `<p class="xbDaStats" role="status" aria-live="polite">${h(t("Loading…"))}</p>`;
    const status = body.querySelector(".xbDaStats");
    try {
      const ids = g.ids || (await groupFeatures(g, false)).features.map(f => recordId(f.attributes, g.idField)).filter(Boolean);
      const service = String(g.layer.url).replace(/\/\d+\/?$/, "");
      const parts = [];
      let total = 0;
      for (const rel of (g.layer.info.relationships || [])) {
        const got = [];
        for (let i = 0; i < ids.length; i += 500) {
          const answer = await Dash.api(`${g.layer.url}/queryRelatedRecords`, { f: "json", objectIds: ids.slice(i, i + 500).join(","), relationshipId: rel.id, outFields: "*", returnGeometry: "false" });
          for (const grp of ((answer && answer.relatedRecordGroups) || [])) got.push(...(grp.relatedRecords || []));
        }
        let info = null;
        try { info = await Dash.api(`${service}/${rel.relatedTableId}`, { f: "json" }); } catch { info = null; }
        const fields = ((info && info.fields) || []).filter(f => f.type !== "esriFieldTypeGeometry");
        const names = fields.length ? fields.map(f => f.name) : Object.keys((got[0] && got[0].attributes) || {});
        const label = n => { const f = fields.find(x => x.name === n); return (f && f.alias) || n; };
        total += got.length;
        parts.push(`<h3 translate="no">${h(rel.name || (info && info.name) || "")}</h3>
          <p>${h(got.length === 1 ? t("One related record.") : tn("{0} related records.", got.length))}</p>
          ${got.length ? `<div class="xbDaScroll" tabindex="0" role="region" aria-label="${h(rel.name || "")}"><table class="dbTable"><thead><tr>${names.map(n => `<th scope="col" translate="no">${h(label(n))}</th>`).join("")}</tr></thead>
          <tbody>${got.map(r => `<tr>${names.map(n => `<td translate="no" dir="auto">${h(fieldShown(fields.find(x => x.name === n), (r.attributes || {})[n]))}</td>`).join("")}</tr>`).join("")}</tbody></table></div>` : ""}`);
      }
      body.innerHTML = `<p class="xbDaStats" role="status" aria-live="polite"></p>${parts.join("")}`;
      body.querySelector(".xbDaStats").textContent = total === 0 ? t("These records have no related records.") : total === 1 ? t("One related record.") : tn("{0} related records.", total);
    } catch (e) { status.textContent = tn("The related records could not be read: {0}", e.message || e); }
  }

  /** A value as a reader reads it: a date as a date, a coded value as its name, else itself. */
  function fieldShown(f, v) {
    if (v === null || v === undefined) return "";
    if (f && f.domain && f.domain.type === "codedValue") { const c = (f.domain.codedValues || []).find(x => x.code === v); if (c) return c.name; }
    if (f && f.type === "esriFieldTypeDate" && Number.isFinite(v)) return new Date(v).toLocaleString(document.documentElement.lang || undefined);
    if (typeof v === "number") return v.toLocaleString(document.documentElement.lang || undefined, { maximumFractionDigits: 6 });
    return String(v);
  }

  /**
   * Set filter (format §6.1): a condition the reader writes on the layer's fields, in SQL, that filters every widget
   * and map layer reading the same layer, as a Filter widget's does; tried on the layer before it is set, so one the
   * server refuses is said at its field and nothing changes. On a map layer of Map Layers it filters that layer on that
   * map (INFERRED (vvvvv)).
   */
  function openSetFilter(id, g, back) {
    const ds = g.use && (g.use.mainDataSourceId || g.use.dataSourceId);
    const sid = g.mapLayer ? `map:${g.mapLayer.mapId}:${g.mapLayer.held.op.id}` : `xbs:${id}:${ds}`;
    const { dlg, body, uid } = actionDialog(tn("Set filter on {0}", g.name || g.label), back);
    const fields = groupFields(g).filter(f => f.type !== "esriFieldTypeGeometry");
    body.innerHTML = `<form novalidate><p><label for="${uid}-w">${h(t("Show the records where"))}</label></p>
      <textarea id="${uid}-w" rows="3" dir="ltr" spellcheck="false" aria-describedby="${uid}-hint ${uid}-err"></textarea>
      <p class="xbHint" id="${uid}-hint">${h(t("A condition in SQL, such as POPULATION > 10000 or NAME LIKE 'A%'."))}</p>
      <p class="xbFieldError" id="${uid}-err" hidden></p>
      <details class="xbDaFields"><summary>${h(t("Fields"))}</summary><ul>${fields.map(f => `<li><button type="button" data-field="${h(f.name)}" translate="no">${h(f.name)}</button>${f.alias && f.alias !== f.name ? ` <span translate="no">${h(f.alias)}</span>` : ""}</li>`).join("")}</ul></details>
      <p class="xbDaButtons"><button type="submit" class="xbPrimary">${h(t("Apply"))}</button>
        <button type="button" data-clear${filterSet.has(sid) ? "" : " disabled"}>${h(t("Clear filter"))}</button>
        <button type="button" data-cancel>${h(t("Cancel"))}</button></p></form>`;
    const box = body.querySelector("textarea"), err = body.querySelector(`#${uid}-err`);
    box.value = filterSet.get(sid) || g.suggest || "";
    body.querySelector("[data-cancel]").addEventListener("click", () => dlg.close());
    body.querySelector(".xbDaFields").addEventListener("click", e => {
      const b = e.target.closest("[data-field]");
      if (!b) return;
      const at = box.selectionStart ?? box.value.length;
      box.value = box.value.slice(0, at) + b.dataset.field + box.value.slice(box.selectionEnd ?? at);
      box.focus();
      box.selectionStart = box.selectionEnd = at + b.dataset.field.length;
    });
    const wrong = text => {
      err.textContent = text; err.hidden = !text;
      if (text) box.setAttribute("aria-invalid", "true"); else box.removeAttribute("aria-invalid");
    };
    box.addEventListener("input", () => wrong(""));
    const apply = async where => {
      const name = g.name || (g.layer.info && g.layer.info.name) || "";
      if (g.mapLayer) {
        const { held, ctx } = g.mapLayer;
        if (!held.xbOwnDef) held.xbOwnDef = { def: (held.op.layerDefinition || {}).definitionExpression || "" };
        held.op.layerDefinition = { ...(held.op.layerDefinition || {}), definitionExpression: where ? joinWhere(held.xbOwnDef.def, where) : held.xbOwnDef.def };
        await ctx.refilter();
      } else await Dash.select(sid, where ? { where } : null, [], { quiet: true });
      if (where) filterSet.set(sid, where); else filterSet.delete(sid);
      return name;
    };
    body.querySelector("form").addEventListener("submit", async e => {
      e.preventDefault();
      const where = box.value.trim();
      if (!where) { wrong(t("Write a condition, or clear the filter.")); box.focus(); return; }
      let shown, all;
      try {
        const base = (g.layer && g.layer.definitionExpression) || "";
        [shown, all] = await Promise.all([
          Dash.api(`${g.layer.url}/query`, { f: "json", where: joinWhere(base, where), returnCountOnly: true }),
          Dash.api(`${g.layer.url}/query`, { f: "json", where: joinWhere(base), returnCountOnly: true })]);
      } catch (ex) { wrong(tn("The layer could not use this condition: {0}", failure(ex))); box.focus(); return; }
      const name = await apply(where);
      dlg.close();
      const lang = document.documentElement.lang || undefined;
      const n = Number(shown && shown.count), of = Number(all && all.count);
      heard(Number.isFinite(n) && Number.isFinite(of) ? (n === 0 ? tn("No record of {0} matches.", name) : tn("{0} of {1} records of {2} shown.", n.toLocaleString(lang), of.toLocaleString(lang), name)) : t("The filter is set."));
    });
    body.querySelector("[data-clear]").addEventListener("click", async () => {
      await apply("");
      dlg.close();
      heard(t("The filter is cleared."));
    });
    box.focus();
  }

  /**
   * View in table and Add to table (format §6.1): the records as a sheet of a Table on the page — those of the group
   * View in table is pressed on, or the layer's all for Add to table — named after the widget they came from, and shown.
   * Sent again from the same widget and group, the sheet is replaced rather than added (INFERRED (wwwww)).
   */
  function sendToTable(fromId, g, table) {
    const st = tableState(table.id);
    const key = `${fromId}|${g.level}|${g.label}`;
    const fromName = D.stripTags((state.model.widgets[fromId] || {}).label || "") || t("Records");
    const sheet = { key, extra: true, name: `${fromName} · ${g.label}`, group: g, groups: async () => [{ ...g, label: t("All rows of this sheet") }] };
    const at = st.sheets.findIndex(s => s.key === key);
    if (at >= 0) st.sheets[at] = sheet; else st.sheets.push(sheet);
    st.shown = st.sheets.indexOf(sheet);
    drawSheets(table.id);
    heard(tn("The records are shown in {0}.", table.name));
  }

  /** A Table widget's sheets: its own layers (`layersConfig`), then those sent to it, and the one shown. */
  function tableState(id) {
    if (!tableSheetsOf.has(id)) {
      const w = state.model.widgets[id];
      const own = X.tableSheets(state.model, w).map((s, i) => ({ key: `own|${i}`, own: true, extra: i > 0, index: i, name: s.name, use: s.use, fields: s.fields,
        groups: async () => {
          const src = X.layerSource(state.model, s.use);
          if (!src) return [];
          const layer = await Dash.layerFor(src);
          const idField = (layer.info && layer.info.objectIdField) || "OBJECTID";
          return [{ label: t("All data"), level: "all", layer, idField, where: joinWhere(layer.definitionExpression || ""), use: s.use, name: s.name }];
        } }));
      tableSheetsOf.set(id, { sheets: own, shown: 0 });
    }
    return tableSheetsOf.get(id);
  }

  /** The sheet a table shows now, where it is not its first, which the dashboard runtime draws. */
  function activeSheet(id) {
    const st = tableSheetsOf.get(id);
    return st ? st.sheets[st.shown] : null;
  }

  /** A table's sheets as tabs over it, where it has more than one: its first drawn by the dashboard runtime, others here. */
  function drawSheets(id, frame = document.querySelector(`.xbWidget[data-widget="${CSS.escape(id)}"]`)) {
    if (!frame) return;
    const st = tableState(id);
    let bar = frame.querySelector(":scope > .xbSheets"), own = frame.querySelector(":scope > .xbDash"), extra = frame.querySelector(":scope > .xbSheet");
    if (st.sheets.length < 2) { bar?.remove(); extra?.remove(); if (own) own.hidden = false; return; }
    const uid = `xbSh-${String(id).replace(/[^\w-]/g, "_")}`;
    if (!bar) {
      bar = document.createElement("div");
      bar.className = "xbSheets";
      bar.setAttribute("role", "tablist");
      bar.setAttribute("aria-label", tn("Sheets of {0}", D.stripTags(state.model.widgets[id].label || "") || t("Table")));
      frame.insertBefore(bar, own || null);
      bar.addEventListener("keydown", e => {
        const tabs = [...bar.querySelectorAll('[role="tab"]')];
        const i = tabs.indexOf(document.activeElement);
        if (i < 0) return;
        const rtl = getComputedStyle(bar).direction === "rtl";
        const step = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1, Home: -i, End: tabs.length - 1 - i }[e.key];
        if (step === undefined) return;
        e.preventDefault();
        const next = (i + step + tabs.length) % tabs.length;
        st.shown = next;
        drawSheets(id);
        bar.querySelectorAll('[role="tab"]')[next].focus();
      });
    }
    if (!extra) { extra = document.createElement("div"); extra.className = "xbSheet"; extra.setAttribute("role", "tabpanel"); frame.appendChild(extra); }
    bar.innerHTML = st.sheets.map((s, i) => `<span class="xbSheetTab"><button type="button" role="tab" id="${uid}-${i}" aria-selected="${i === st.shown}" aria-controls="${uid}-p" tabindex="${i === st.shown ? 0 : -1}" translate="no" dir="auto">${h(s.name || tn("Sheet {0}", i + 1))}</button>${s.own ? "" : `<button type="button" class="xbSheetClose" data-close="${i}" aria-label="${h(tn("Close {0}", s.name))}">×</button>`}</span>`).join("");
    const panel = st.shown === 0 ? own : extra;
    if (own) { own.hidden = st.shown !== 0; own.id = st.shown === 0 ? `${uid}-p` : ""; own.setAttribute("role", "tabpanel"); own.setAttribute("aria-labelledby", `${uid}-${st.shown}`); }
    extra.hidden = st.shown === 0;
    extra.id = st.shown === 0 ? "" : `${uid}-p`;
    extra.setAttribute("aria-labelledby", `${uid}-${st.shown}`);
    bar.onclick = e => {
      const close = e.target.closest("[data-close]");
      if (close) {
        const i = Number(close.dataset.close);
        const was = st.sheets[i];
        st.sheets.splice(i, 1);
        if (st.shown >= i) st.shown = Math.max(0, st.shown - 1);
        drawSheets(id);
        bar.querySelectorAll('[role="tab"]')[st.shown]?.focus();
        heard(tn("{0} was closed.", was.name));
        return;
      }
      const tab = e.target.closest('[role="tab"]');
      if (!tab) return;
      st.shown = [...bar.querySelectorAll('[role="tab"]')].indexOf(tab);
      drawSheets(id);
      bar.querySelectorAll('[role="tab"]')[st.shown]?.focus();
    };
    if (st.shown !== 0 && panel === extra) drawSheetRows(id, st.sheets[st.shown], extra);
  }

  /** A sheet that is not the table's first: its records, up to the table's 2,000, with its own fields or the layer's. */
  async function drawSheetRows(id, sheet, host) {
    const turn = (host.xbTurn = (host.xbTurn || 0) + 1);
    host.innerHTML = `<p class="dbCount">${h(t("Loading…"))}</p>`;
    let g, features;
    try {
      g = sheet.group || (await sheet.groups())[0];
      if (!g) { host.innerHTML = `<p class="dbCount">${h(t("This sheet's layer is not in the experience."))}</p>`; return; }
      ({ features } = await groupFeatures(g.local || g.ids ? g : { ...g, where: g.where }, false));
    } catch (e) { if (turn === host.xbTurn) host.innerHTML = `<p class="xbBox">${h(tn("The records could not be read: {0}", e.message || e))}</p>`; return; }
    if (turn !== host.xbTurn) return;
    const fields = groupFields(g).filter(f => f.type !== "esriFieldTypeGeometry");
    const chosen = sheet.fields && sheet.fields.length ? sheet.fields.filter(f => f.visible).map(f => ({ name: f.name, label: f.label })) : fields.map(f => ({ name: f.name, label: f.alias || f.name }));
    const rows = features.slice(0, 2000);
    host.innerHTML = `<p class="dbCount">${h(rows.length === 1 ? t("1 row") : tn("{0} rows", rows.length.toLocaleString(document.documentElement.lang || undefined)))}</p>
      <div class="xbDaScroll" tabindex="0" role="region" aria-label="${h(sheet.name || "")}"><table class="dbTable"><caption class="vh" translate="no">${h(sheet.name || "")}</caption>
      <thead><tr>${chosen.map(c => `<th scope="col" translate="no">${h(c.label)}</th>`).join("")}</tr></thead>
      <tbody>${rows.map(r => `<tr>${chosen.map(c => `<td translate="no" dir="auto">${h(fieldShown(fields.find(x => x.name === c.name), (r.attributes || {})[c.name]))}</td>`).join("")}</tr>`).join("")}</tbody></table></div>`;
  }

  /** Set location (format §6.1): a Near Me on the page searches around these records. */
  async function setNearLocation(g, near) {
    try {
      const { features } = await groupFeatures(g);
      const geometries = features.map(f => f.geometry).filter(Boolean);
      if (!geometries.length) { say(t("These records have no shape to show on the map."), true); return; }
      await nearSetters.get(near.id)(geometries);
      heard(tn("{0} searches around the records.", near.name));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  /** An attribute by its name in any case. */
  const attrOf = (a, k) => { const key = Object.keys(a || {}).find(x => x.toLowerCase() === String(k || "").toLowerCase()); return key === undefined ? null : a[key]; };
  /** A layer's address where an analysis tool here may be given it: a layer of this server's, else "". */
  const analysisLayer = url => {
    try { const u = new URL(url, location.href); return u.origin === location.origin && /\/(FeatureServer|MapServer)\/\d+$/.test(u.pathname) ? u.href : ""; } catch { return ""; }
  };

  /**
   * Directions from, Directions to and Plan route (step 58): one point record is the start or the destination, several
   * are the stops in their order, at most the ten Directions takes, each named by its layer's display field.
   */
  async function sendToDirections(g, dir, how) {
    try {
      const cap = how === "plan" ? 10 : 1;
      const total = g.ids ? g.ids.length : g.local ? g.local.features.length : 0;
      const part = g.ids ? { ...g, ids: g.ids.slice(0, cap) } : g.local ? { ...g, local: { ...g.local, features: g.local.features.slice(0, cap) } } : g;
      const { features } = await groupFeatures(part);
      const df = g.local ? "" : ((g.layer && g.layer.info && g.layer.info.displayField) || "");
      const places = features.filter(f => f.geometry && Number.isFinite(f.geometry.x) && Number.isFinite(f.geometry.y)).map(f => {
        const n = df ? attrOf(f.attributes, df) : null;
        return { x: f.geometry.x, y: f.geometry.y, name: n === null || n === undefined ? "" : String(n) };
      });
      if (!places.length) { say(t("These records have no shape to show on the map."), true); return; }
      directionSetters.get(dir.id)(how, places);
      heard(how === "from" ? tn("{0} starts from the record.", dir.name) : how === "to" ? tn("{0} goes to the record.", dir.name)
        : total > cap ? tn("{0} plans a route through the first {1} records.", dir.name, cap) : tn("{0} plans a route through the records.", dir.name));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  /** View elevation profile (step 58): the records' lines, joined end to end where there are several, profiled. */
  async function sendToProfile(g, prof) {
    try {
      const { features } = await groupFeatures(g);
      const lines = features.map(f => f.geometry).filter(x => x && Array.isArray(x.paths) && x.paths.length);
      if (!lines.length) { say(t("These records have no shape to show on the map."), true); return; }
      const ok = await profileSetters.get(prof.id)(lines);
      if (ok) heard(tn("{0} shows the profile of the records.", prof.name));
    } catch (e) { say(tn("The records could not be read: {0}", e.message || e), true); }
  }

  /** Edit (step 58): one record is opened in the Edit widget, several together where it edits several at once. */
  async function sendToEdit(g, ed) {
    const ids = (g.ids || []).filter(x => /^-?\d+$/.test(String(x)));
    if (!ids.length) return;
    const n = await editSetters.get(ed.id).open(g.layer.url, ids);
    if (!n) return;
    heard(ids.length === 1 ? tn("{0} opens the record.", ed.name) : n > 1 ? tn("{0} opens the {1} records to edit together.", ed.name, n)
      : tn("{0} opens the first record: it edits one record at a time.", ed.name));
  }

  /**
   * Set as analysis input (step 58): the layer, with the records' condition — their ids, or the condition of all of it
   * — is offered in every layer field of the Analysis widget's tools, and chosen in the open tool's first empty one.
   */
  function sendToAnalysis(g, an) {
    const url = analysisLayer(g.layer.url);
    const nums = (g.ids || []).filter(x => /^-?\d+$/.test(String(x))).slice(0, 1000);
    const filter = g.ids ? `${g.idField || (g.layer.info && g.layer.info.objectIdField) || "OBJECTID"} IN (${nums.join(",") || "-1"})` : (g.where || "1=1");
    const title = (g.layer.info && g.layer.info.name) || g.name || "";
    analysisSetters.get(an.id)({ url, filter, label: [D.stripTags(g.name || title || ""), g.label].filter(Boolean).join(": ") });
    heard(tn("{0} can now give the records to a tool.", an.name));
  }

  /** The records of a group as a file's text, in one of the export formats. */
  async function recordsText(g, format) {
    const fields = groupFields(g).filter(f => f && f.name && f.type !== "esriFieldTypeGeometry");
    if (format === "GeoJSON") {
      let parts = [];
      if (g.local) {
        const gj = new ol.format.GeoJSON();
        parts = g.local.features.map(f => {
          const geometry = f.geometry ? gj.writeGeometryObject(ESRI_JSON.readGeometry(f.geometry)) : null;
          return { type: "Feature", geometry, properties: { ...(f.attributes || {}) } };
        });
      } else if (g.ids) {
        const ids = g.ids.filter(x => /^-?\d+$/.test(String(x)));
        for (let i = 0; i < ids.length; i += 500) {
          const body = await Dash.api(`${g.layer.url}/query`, { f: "geojson", objectIds: ids.slice(i, i + 500).join(","), outFields: "*", returnGeometry: "true", outSR: "4326" });
          parts.push(...((body && body.features) || []));
        }
      } else {
        const page = Math.min(2000, Number(g.layer.info && g.layer.info.maxRecordCount) || 2000);
        for (let offset = 0; offset < ALL_CAP; offset += page) {
          const body = await Dash.api(`${g.layer.url}/query`, { f: "geojson", ...(g.params || {}), where: g.where || "1=1", outFields: "*", returnGeometry: "true", outSR: "4326",
            orderByFields: g.idField || undefined, resultOffset: String(offset), resultRecordCount: String(page) });
          const got = (body && body.features) || [];
          parts.push(...got);
          if (got.length < page) break;
        }
      }
      return { text: JSON.stringify({ type: /FeatureCollection/.source, features: parts }), type: "application/geo+json", count: parts.length };
    }
    const { features } = await groupFeatures(g);
    if (format === "CSV") return { text: X.recordsCsv(fields, features), type: "text/csv;charset=utf-8", count: features.length };
    const geometryType = (g.local ? g.local.geometryType : g.layer.info && g.layer.info.geometryType) || undefined;
    return { text: JSON.stringify({ geometryType, spatialReference: { wkid: 4326 }, fields: fields.map(f => ({ name: f.name, type: f.type, alias: f.alias })), features }),
      type: "application/json", count: features.length };
  }

  /** Export: the records as a file the browser saves, named after the widget. */
  async function exportRecords(g, format, name) {
    try {
      const { text, type, count } = await recordsText(g, format);
      const link = document.createElement("a");
      link.href = URL.createObjectURL(new Blob([text], { type }));
      link.download = X.exportName(name, format);
      document.body.appendChild(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(link.href), 4000);
      heard(count === 1 ? tn("One record exported as {0}.", format) : tn("{0} records exported as {1}.", count, format));
    } catch (e) { say(tn("The records could not be exported: {0}", e.message || e), true); }
  }

  /**
   * Save to My content (Portal's export to an ArcGIS item, format §6.1): the records as a CSV or GeoJSON item of the
   * reader's own, named after the widget and the time, through the portal's `addItem`. Only for a reader signed in.
   */
  async function saveAsItem(g, format, name) {
    const user = state.me && (state.me.username || state.me.name);
    if (!user) { say(t("Sign in to save records to your content."), true); return; }
    try {
      const { text, type, count } = await recordsText(g, format);
      const stamp = new Date().toLocaleString(document.documentElement.lang || undefined, { dateStyle: "medium", timeStyle: "short" });
      const title = `${D.stripTags(name || "") || t("Records")} (${stamp})`;
      const form = new FormData();
      form.set("f", "json");
      form.set("type", X.ITEM_FORMATS[format]);
      form.set("title", title);
      form.set("tags", "Experience");
      form.set("file", new Blob([text], { type }), X.exportName(name, format));
      const answer = await Dash.api(`${location.origin}/sharing/rest/content/users/${encodeURIComponent(user)}/addItem`, form);
      if (!answer || answer.success === false || answer.error) throw new Error((answer && answer.error && answer.error.message) || t("the portal refused it"));
      heard(count === 1 ? tn("One record was saved to your content as {0}.", title) : tn("{0} records were saved to your content as {1}.", count, title));
      say(tn("Saved to your content as {0}.", title));
    } catch (e) { say(tn("The records could not be saved: {0}", e.message || e), true); }
  }

  /** Records the page made itself, as Esri JSON in WGS 84, from features drawn on a map. */
  function localFeatures(olFeatures, proj, fieldsGiven = null) {
    const features = olFeatures.map(f => {
      const o = ESRI_JSON.writeFeatureObject(f, { dataProjection: "EPSG:4326", featureProjection: proj });
      for (const k of Object.keys(o.attributes || {})) if (k.startsWith("__") || k === "geometry") delete o.attributes[k];
      return o;
    });
    const types = new Map();
    for (const f of features) for (const [k, v] of Object.entries(f.attributes || {})) {
      if (v === null || v === undefined) continue;
      const t2 = typeof v === "number" ? "esriFieldTypeDouble" : "esriFieldTypeString";
      if (!types.has(k) || types.get(k) === "esriFieldTypeDouble" && t2 !== "esriFieldTypeDouble") types.set(k, t2);
    }
    const fields = fieldsGiven || [...types].map(([name, type]) => ({ name, alias: name, type }));
    const g = olFeatures.map(f => f.getGeometry()).find(Boolean);
    const kind = g ? g.getType() : "";
    const geometryType = /Polygon/.test(kind) ? "esriGeometryPolygon" : /LineString/.test(kind) ? "esriGeometryPolyline" : /MultiPoint/.test(kind) ? "esriGeometryMultipoint" : /Point/.test(kind) ? "esriGeometryPoint" : "";
    return { features, fields, geometryType };
  }

  /**
   * The map's pop-up has an Actions button for the feature it shows (Portal's map as a data action source, format §6.1):
   * the record is `current`, and its layer the map's.
   */
  function mapPopupActions(ctx, f, held) {
    const mapId = ctx.widget && ctx.widget.id;
    const w = mapId && state.model.widgets[mapId];
    if (!w || EDITING() || !X.dataActionsOf(state.model, w) || !held || !held.url || !held.info) return null;
    const idField = held.info.objectIdField || "OBJECTID";
    const id = recordId(f.getProperties(), idField);
    if (!id) return null;
    const layer = { url: held.url, info: held.info, popupInfo: held.op && held.op.popupInfo, definitionExpression: (held.op.layerDefinition || {}).definitionExpression || "" };
    const name = held.op.title || held.info.name || "";
    return actionsButton(mapId, w, async () => [{ label: t("This feature"), level: "current", layer, idField, ids: [id], name }], name || t("this feature"));
  }

  /** A Map Layers row's Actions button: the whole layer, as the map draws it. */
  function mapLayerActions(w, held, li, ctx) {
    if (EDITING() || !held || !held.url || !held.info || !X.dataActionsOf(state.model, w)) return;
    const idField = held.info.objectIdField || "OBJECTID";
    const name = held.op.title || held.info.name || "";
    const button = actionsButton(w.id, w, async () => {
      const def = held.xbOwnDef ? held.xbOwnDef.def : (held.op.layerDefinition || {}).definitionExpression || "";
      const layer = { url: held.url, info: held.info, popupInfo: held.op.popupInfo, definitionExpression: def };
      const now = (held.op.layerDefinition || {}).definitionExpression || "";
      return [{ label: t("All data"), level: "all", layer, idField, where: joinWhere(now), name, mapLayer: { held, ctx, mapId: ctx.widget.id } }];
    }, name);
    button.classList.add("xbDaInline");
    li.appendChild(button);
  }

  // Select in the map's tool bar (step 91): the Select widget's own panel, following that map.
  if (Dash && Dash.state) Dash.state.pageTools = { ...(Dash.state.pageTools || {}), select: (ctx, panel) => {
    const mapId = ctx.widget && ctx.widget.raw ? ctx.widget.raw.id : null;
    if (!mapId) return;
    DRAW["common/select"]({ id: `${mapId}-select`, uri: "widgets/common/select/", label: t("Select"), useMapWidgetIds: [mapId],
      // Portal's map Select offers every shape: rectangle, lasso, circle, line and point.
      config: { interactiveTools: { tools: X.SELECT_TOOLS ? [...X.SELECT_TOOLS] : ["rectangle", "polygon", "circle", "polyline", "point"] } } }, panel);
  } };
  // The map's pop-up asks this page for its Actions button (dashboard.js `popupActions`).
  if (Dash && Dash.state) Dash.state.popupActions = (ctx, f, held) => mapPopupActions(ctx, f, held);

  /** A legend, layer list, bookmarks or search following a map drawn here: the map's own panel, once the map is. */
  function drawMapPanel(id, frame) {
    const p = state.dash.panels.get(id);
    const host = document.createElement("div");
    host.className = "xbPanel";
    host.innerHTML = `<p class="dbToolNote">${h(t("Waiting for the map…"))}</p>`;
    frame.appendChild(host);
    if (p.kind === "search" && !p.mapId) { host.innerHTML = ""; drawSearch(state.model.widgets[id], null, host); return frame; }
    if (isScene(p.mapId)) { drawScenePanel(id, p, host); return frame; }
    whenMap(p.mapId).then(ok => {
      if (!ok) { host.innerHTML = `<p class="dbToolNote">${h(t("The map this widget follows is not drawn here."))}</p>`; return; }
      host.innerHTML = "";
      if (p.kind === "coordinates") drawCoordinates(state.model.widgets[id], p.mapId, host);
      else if (p.kind === "search" && X.searchOptions(state.model.widgets[id]).sources.length) drawSearch(state.model.widgets[id], p.mapId, host);
      else {
        const own = state.model.widgets[id];
        // Each layer of a Map Layers has its Actions button (ADR-361 §5.35 step 50).
        const layerActions = own && X.kindOf(own.uri) === "arcgis/map-layers" ? (held, li, ctx) => mapLayerActions(own, held, li, ctx) : null;
        Dash.drawPanel(p.kind, p.mapId, host, { bookmarks: p.bookmarks, measure: p.measure, basemaps: p.basemaps, layerActions });
      }
    });
    return frame;
  }

  /**
   * Coordinates (ADR-361 §5.19): where the pointer is over the map, and the map's centre when it is not — so a reader
   * who pans with the keyboard reads one too. Not a live region: it changes with every move of the pointer.
   */
  /**
   * Coordinates (format §5.11): where the pointer is over the map, or its centre when no pointer is, in the systems the
   * widget lists. Since §5.35 step 40: every system it lists — WGS 84, Web Mercator and UTM read here, any other
   * projected by this server's GeometryServer once the pointer rests — in its display units, decimals, separators and
   * order; a point placed on the map by a click (or Enter on the map, for its centre) is held until the reader lets it
   * go; and Copy puts what is shown on the clipboard. Elevation is shown on a web scene only, as ArcGIS shows it: a
   * Coordinates following a scene is sceneCoordinates (step 83).
   */
  async function drawCoordinates(w, mapId, host) {
    const ctx = await Dash.state.maps.get(mapId);
    if (!ctx || !ctx.map) return;
    const systems = X.coordinateSystems(w);
    const lang = document.documentElement.lang || "en";
    const view = ctx.map.getView();
    let system = systems[0];
    const box = document.createElement("div");
    box.className = "xbCoords";
    const where = document.createElement("span");
    where.className = "xbCoordsWhere";
    // A span, not <output>: that is a status region, and this changes with every move of the pointer (fourth ux review).
    const out = document.createElement("span");
    out.className = "xbCoordsAt";
    out.setAttribute("dir", "ltr");
    out.setAttribute("translate", "no");
    box.append(where, out);
    if (systems.length > 1) {
      const pick = document.createElement("select");
      pick.setAttribute("aria-label", t("Coordinate system"));
      pick.innerHTML = systems.map((s, i) => `<option value="${i}"${s.named ? ' translate="no"' : ""}>${h(s.named ? s.name : t(s.name))}</option>`).join("");
      pick.addEventListener("change", () => { system = systems[Number(pick.value)]; said.textContent = ""; sayWhenRead = !!pinned; show(last); if (pinned && out.textContent !== "…") { sayWhenRead = false; sayWith("Point placed: {0}", out.textContent); } });
      box.appendChild(pick);
    }
    const acts = document.createElement("span");
    acts.className = "xbCoordsActs";
    acts.innerHTML = `<button type="button" data-co="pin" aria-pressed="false">${h(t("Place a point"))}</button><button type="button" data-co="copy">${h(t("Copy"))}</button>`;
    const said = document.createElement("span");
    said.className = "xbCoordsSays";
    said.setAttribute("role", "status");
    box.append(acts, said);
    host.appendChild(box);
    const pinButton = acts.querySelector('[data-co="pin"]');
    const sayWith = (sentence, value) => {
      const sp = document.createElement("span");
      sp.setAttribute("translate", "no");
      sp.textContent = tn(sentence, `\u2066${value}\u2069`);
      said.replaceChildren(sp);
    };
    let sayWhenRead = false;
    // The point placed, drawn on the map as a ring until it is let go.
    const pinSource = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: pinSource, zIndex: 60, style: new ol.style.Style({ image: new ol.style.Circle({ radius: 7,
      fill: new ol.style.Fill({ color: "rgba(255,255,255,0.6)" }), stroke: new ol.style.Stroke({ color: "#b54900", width: 3 }) }) }) }));
    let last = null, pointer = false, frame = 0, pinning = null, pinned = null, asked = 0, rest = 0;
    const grid = new Map();
    /** The position in the system shown: degrees, metres in Web Mercator or UTM here; any other from the server. */
    const valueAt = at => {
      const ll = ol.proj.toLonLat(at, view.getProjection());
      if (system.how === "degrees" || (system.how === "mercator" && ["dd", "dms", "ddm"].includes(system.unit))) return ll;
      if (system.how === "mercator") return ol.proj.transform(at, view.getProjection(), "EPSG:3857");
      if (system.how === "utm") {
        const cm = system.utm.zone * 6 - 183, off = Math.abs(((ll[0] - cm + 540) % 360) - 180);
        if (off > 45) return "none";
        const u = X.toUtm(ll[1], ll[0], system.utm.zone); return u ? [u.easting, u.northing - (u.north ? 0 : 10000000) + (system.utm.south ? 10000000 : 0)] : "none";
      }
      return grid.get(`${system.wkid}:${ll[0].toFixed(7)},${ll[1].toFixed(7)}`) || null;
    };
    const fromServer = async (at, mine) => {
      const ll = ol.proj.toLonLat(at, view.getProjection());
      const key = `${system.wkid}:${ll[0].toFixed(7)},${ll[1].toFixed(7)}`;
      if (grid.has(key)) return;
      try {
        const r = await Dash.api(`${location.origin}/rest/services/Utilities/Geometry/GeometryServer/project`, { f: "json", inSR: 4326, outSR: system.wkid,
          geometries: JSON.stringify({ geometryType: "esriGeometryPoint", geometries: [{ x: ll[0], y: ll[1] }] }),
          ...(system.datum ? { transformation: system.datum.wkid, transformForward: String(system.datum.forward) } : {}) });
        const g = r && r.geometries && r.geometries[0];
        grid.set(key, g && Number.isFinite(g.x) ? [g.x, g.y] : "none");
      } catch { grid.set(key, "none"); }
      if (mine === asked) {
        show(last);
        if (sayWhenRead && out.textContent !== "…") { sayWhenRead = false; sayWith("Point placed: {0}", out.textContent); }
      }
    };
    const show = at => {
      last = at;
      where.textContent = pinned ? t("Placed point") : pointer ? t("Pointer") : t("Map center");
      if (!at) { out.textContent = ""; return; }
      const v = valueAt(at);
      if (v === "none") { out.textContent = tn("Not available in this system"); return; }
      if (!v) {
        out.textContent = "…";
        // The server is asked once the pointer rests, not at every move.
        clearTimeout(rest);
        const mine = ++asked;
        rest = setTimeout(() => fromServer(at, mine), pointer && !pinned ? 250 : 0);
        return;
      }
      out.textContent = X.coordinateLine(system, v, lang);
    };
    const centre = () => { if (pinned) return; pointer = false; show(view.getCenter()); };
    ctx.map.on("pointermove", e => {
      if (e.dragging || pinned) return;
      pointer = true;
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => show(e.coordinate));
    });
    ctx.map.getViewport().addEventListener("pointerleave", centre);
    ctx.map.on("moveend", () => { if (!pointer) centre(); });
    // Placing a point: the next click on the map, or Enter on it for its centre, places it; the button lets it go.
    const place = at => {
      pinned = at;
      pinSource.clear();
      pinSource.addFeature(new ol.Feature(new ol.geom.Point(at)));
      show(at);
      if (out.textContent === "…") { sayWhenRead = true; said.textContent = t("Point placed."); }
      else if (out.textContent === tn("Not available in this system")) { sayWhenRead = false; said.textContent = t("Point placed. It is outside this system."); }
      else { sayWhenRead = false; sayWith("Point placed: {0}", out.textContent); }
    };
    const release = quiet => {
      if (pinning) { ctx.map.un("singleclick", pinning); pinning = null; ctx.claimed = false; }
      pinned = null; sayWhenRead = false;
      pinSource.clear();
      pinButton.setAttribute("aria-pressed", "false");
      ctx.map.getTargetElement().style.cursor = "";
      if (!quiet) said.textContent = t("The placed point is removed.");
      centre();
    };
    pinButton.addEventListener("click", () => {
      if (pinButton.getAttribute("aria-pressed") === "true") { release(false); return; }
      pinButton.setAttribute("aria-pressed", "true");
      pinning = e => place(e.coordinate);
      ctx.claimed = true;
      ctx.map.on("singleclick", pinning);
      ctx.map.getTargetElement().style.cursor = "crosshair";
      said.textContent = t("Click the map to place a point, or press Enter on the map to place one at its centre.");
    });
    ctx.map.getTargetElement().addEventListener("keydown", e => {
      if (!pinning || e.target.closest("button, a, input, select, textarea")) return;
      if (e.key === "Enter") { e.preventDefault(); place(view.getCenter()); }
      else if (e.key === "Escape") { e.preventDefault(); release(false); pinButton.focus(); }
    });
    box.addEventListener("keydown", e => {
      if (e.key !== "Escape" || !(pinned || pinning) || e.target.closest("select")) return;
      e.preventDefault(); release(false); pinButton.focus();
    });
    acts.querySelector('[data-co="copy"]').addEventListener("click", async () => {
      const text = out.textContent;
      // K7: what is not a position is not copied.
      if (!text || text === "…" || text === tn("Not available in this system")) { said.textContent = t("There is nothing to copy yet."); return; }
      try { await navigator.clipboard.writeText(text); sayWith("Copied: {0}", text); }
      catch { said.textContent = t("The browser did not allow copying."); }
    });
    centre();
  }

  const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

  /** The first control after `el` in the page's order that is not inside `skip`. */
  function focusableAfter(el, skip) {
    for (const x of document.querySelectorAll(FOCUSABLE)) {
      if (skip.contains(x) || !x.getClientRects().length) continue;
      if (el.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_FOLLOWING && !el.contains(x)) return x;
    }
    return null;
  }

  /**
   * A controller's panel beside its button and inside the window: below or beside it at the size asked for, cut to
   * the room there, above it when there is more room above; on a phone a sheet along the bottom (third ux review).
   * `right` is always cleared, so a right-to-left page does not pin it to its edge; `bottom` holds it only above its
   * button and on a phone, where it grows upward.
   */
  function placePanel(panel, btn, bar, wanted, vertical) {
    const vw = window.innerWidth, vh = window.innerHeight, gap = 6, edge = 8;
    Object.assign(panel.style, { right: "auto", bottom: "auto", insetInlineEnd: "auto", insetBlockEnd: "auto" });
    if (vw < 600) {
      panel.classList.add("sheet");
      // Held to the bottom edge, not placed from a height measured before its widget has drawn (sixth ux review).
      Object.assign(panel.style, { left: "0px", width: "100vw", height: "auto", maxHeight: `min(${wanted.height}, 60vh)`, top: "auto", bottom: "0px" });
      return;
    }
    panel.style.width = `min(${wanted.width}, ${vw - 2 * edge}px)`;
    // Placed by the most it may be, not by its height now: its widget may not have drawn yet (sixth ux review).
    const cap = Math.min(parseFloat(wanted.height) || 420, vh - 2 * edge);
    const r = btn.getBoundingClientRect();
    const width = panel.offsetWidth;
    const rtl = getComputedStyle(bar).direction === "rtl";
    const left = vertical ? (rtl ? r.left - width - gap : r.right + gap) : (rtl ? r.right - width : r.left);
    panel.style.left = `${Math.max(edge, Math.min(left, vw - width - edge))}px`;
    panel.style.height = "auto";
    if (vertical) {
      const top = Math.max(edge, Math.min(r.top, vh - cap - edge));
      Object.assign(panel.style, { top: `${top}px`, bottom: "auto", maxHeight: `${Math.max(120, Math.min(cap, vh - edge - top))}px` });
      return;
    }
    const below = vh - edge - (r.bottom + gap), above = r.top - gap - edge;
    if (below >= cap || below >= above) Object.assign(panel.style, { top: `${r.bottom + gap}px`, bottom: "auto", maxHeight: `${Math.max(120, Math.min(cap, below))}px` });
    // Above its button, it grows upward from it.
    else Object.assign(panel.style, { top: "auto", bottom: `${vh - (r.top - gap)}px`, maxHeight: `${Math.max(120, Math.min(cap, above))}px` });
  }

  /** Whether a map widget's map has been made, waiting up to fifteen seconds for the dashboard runtime to start it. */
  async function whenMap(mapId) {
    if (!state.dash || !state.dash.drawn.has(mapId)) return false;
    for (let i = 0; i < 150; i++) {
      const made = Dash.state.maps.get(mapId);
      if (made) return !!(await made);
      await new Promise(r => setTimeout(r, 100));
    }
    return false;
  }

  /** A widget not drawn here yet: its name and kind in an outlined box (ADR-361 §5.4). Its config is left as it came. */
  function box(frame, widget, kind, why = "") {
    frame.classList.add("xbUnknown");
    const label = widget.label ? D.stripTags(widget.label) : X.kindName(kind);
    // A widget Studio draws that has nothing to show yet says what it is waiting for, not that Studio cannot draw it.
    const waiting = kind === "arcgis/arcgis-map" ? "No web map is chosen for this map yet."
      : ["common/table", "common/list", "common/chart", "arcgis/feature-info"].includes(kind) ? "No layer is chosen for this widget yet."
      : ["arcgis/legend", "arcgis/map-layers", "arcgis/bookmark", "common/search", "common/select", "arcgis/basemap-gallery", "arcgis/coordinates", "arcgis/measurement", "common/print", "arcgis/draw", "arcgis/near-me", "arcgis/swipe", "arcgis/my-location", "arcgis/coordinate-conversion"].includes(kind) ? "No map is chosen for this widget yet."
      : kind === "common/navigator" ? "No section is chosen for this navigator yet." : "";
    // To someone who may change the experience, a widget Studio does not draw names the road to one that does:
    // Esri's Developer Edition against this server (ADR-321, step 48). A reader is not sent to a builder.
    const road = !why && !waiting && state.manages && !state.designing
      ? `<a class="xbBoxRoad" href="${h(X.DEVELOPER_EDITION_GUIDE)}" target="_blank" rel="noopener">${h(t("How to show it with Esri's Experience Builder Developer Edition"))}<span class="xbSr"> ${h(t("(opens in a new tab)"))}</span></a>`
      : "";
    // To someone who may edit, the kind Studio does not show, its name kept as it is; to anyone else, only that this
    // part cannot be shown here (ux round 23, A-2.2–2.4).
    const says = why ? h(t("Could not be drawn: {0}", why)) : waiting ? h(t(waiting))
      : state.manages || state.designing ? h(tw("Studio can't show {0} yet.")).replace("{0}", `<bdi translate="no">${h(X.kindName(kind))}</bdi>`)
      : h(t("This part of the page can't be shown here."));
    frame.innerHTML = `<div class="xbBox"><strong translate="no">${h(label)}</strong><span>${says}</span>${road}</div>`;
    return frame;
  }

  for (const kind of ["layout/fixed", "layout/row", "layout/column", "layout/grid", "layout/flowrow", "layout/accordion"]) {
    DRAW[kind] = (w, frame) => {
      const inner = document.createElement("div");
      inner.className = "xbInner";
      frame.appendChild(drawLayout(X.widgetLayout(w, "DEFAULT", state.size, state.model.mainSize), inner, w));
    };
  }

  /**
   * A sidebar: two panes, side by side (`HORIZONTAL`) or stacked (`VERTICAL`); `size` is the collapsible pane's
   * (`collapseSide`), and the toggle folds it away. Drawn open: what `defaultState` means is not measured yet (format §6).
   */
  DRAW["layout/sidebar"] = (w, frame) => {
    const c = w.config || {};
    const across = c.direction !== "VERTICAL";
    const folding = c.collapseSide === "FIRST" ? "FIRST" : "SECOND";
    const wrap = document.createElement("div");
    wrap.className = `xbSidebar ${across ? "across" : "down"}`;
    for (const slot of ["FIRST", "SECOND"]) {
      const pane = document.createElement("div");
      pane.className = `xbPane ${slot === folding ? "folds" : "fills"}`;
      if (slot === folding) {
        const size = X.length(c.size) || "300px";
        pane.style.flex = `0 0 ${size}`;
        pane.id = `xbPane-${w.id}`;
      }
      pane.appendChild(drawLayout(X.widgetLayout(w, slot, state.size, state.model.mainSize), document.createElement("div")));
      wrap.appendChild(pane);
    }
    if (!c.toggleBtn || c.toggleBtn.visible !== false) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "xbToggle";
      btn.setAttribute("aria-controls", `xbPane-${w.id}`);
      btn.setAttribute("aria-expanded", "true");
      btn.setAttribute("aria-label", t("Hide the side panel"));
      btn.addEventListener("click", () => {
        const pane = wrap.querySelector(".folds");
        const open = pane.hidden;
        pane.hidden = !open;
        btn.setAttribute("aria-expanded", String(open));
        btn.setAttribute("aria-label", t(open ? "Hide the side panel" : "Show the side panel"));
      });
      wrap.appendChild(btn);
    }
    frame.appendChild(wrap);
  };

  /** An element holding the author's own words, marked with the experience's language where it is not the page's. */
  function authored(el) {
    if (el && !state.designing && state.locale && state.locale !== document.documentElement.lang) el.lang = state.locale;
    return el;
  }

  DRAW["common/text"] = (w, frame) => {
    const c = w.config || {};
    const div = document.createElement("div");
    div.className = "xbText";
    div.setAttribute("translate", "no");
    // The author's language, not the page's: English in an Arabic page keeps its full stop at its end.
    div.setAttribute("dir", "auto");
    const align = { start: "flex-start", center: "center", end: "flex-end" }[c.style && c.style.verticalAlign] || "flex-start";
    div.style.justifyContent = align;
    if (c.style && c.style.wrap === false) div.style.whiteSpace = "nowrap";
    const dyn = X.textExpressions(c.text || "");
    div.innerHTML = D.sanitizeHtml(dyn.html);
    if (dyn.items.length) dynamicText(div, dyn.items);
    authored(div);
    frame.appendChild(div);
    reachable(div, D.stripTags(w.label || "") || t("Text"));
  };

  /** The objects selected on a layer, by its address: what any widget has selected there (step 74). */
  async function selectedOn(url) {
    const want = bareUrl(url);
    for (const [id, sel] of Object.entries(Dash.state.selections || {})) {
      const picked = sel && Array.isArray(sel.objectIds) ? sel.objectIds.filter(v => v !== null && v !== undefined && v !== "") : [];
      if (!picked.length) continue;
      const src = Dash.state.model ? D.sourceOf(Dash.state.model, id) : null;
      const ds = src && Array.isArray(src.datasets) ? src.datasets.find(d => d && d.source) : null;
      try { if (ds && bareUrl((await Dash.layerFor(ds.source)).url) === want) return picked; } catch { /* not this one */ }
    }
    return [];
  }

  /**
   * A Text widget's dynamic content (ADR-361 §5.35 step 74), worked out as Portal's guide says: an attribute is the
   * first record of its view, in the view's order; a statistic is over the view's records; a view of the selected
   * records has nothing until something is selected, and then follows the selection; the filters on the source count.
   * Where there is no value the
   * expression's name is shown, which the guide makes its "no data" message. In the builder each shows its name.
   */
  function dynamicText(div, items) {
    const spans = [];
    const walker = document.createTreeWalker(div, NodeFilter.SHOW_TEXT);
    const found = [];
    while (walker.nextNode()) if (walker.currentNode.nodeValue.includes("\u2063xbexp")) found.push(walker.currentNode);
    for (const node of found) {
      const bits = node.nodeValue.split(/\u2063xbexp(\d+)\u2063/);
      const frag = document.createDocumentFragment();
      bits.forEach((b, i) => {
        if (i % 2 === 0) { if (b) frag.appendChild(document.createTextNode(b)); return; }
        const item = items[Number(b)];
        if (!item) return;
        const s = document.createElement("span");
        s.className = state.designing ? "xbExp design" : "xbExp";
        s.dataset.n = b;
        s.textContent = state.designing ? `{${item.name}}` : "";
        spans.push(s);
        frag.appendChild(s);
      });
      node.parentNode.replaceChild(frag, node);
    }
    if (state.designing || !spans.length) return;
    const lang = document.documentElement.lang || undefined;
    const write = (n, text, none) => { for (const s of spans) if (s.dataset.n === String(n)) { s.textContent = text; s.classList.toggle("none", !!none); } };
    const shown = (v, item, layer) => {
      const seq = X.expSeq(item.parts);
      const fp = seq.find(p => p.type === "FIELD");
      const fields = (layer && layer.info && Array.isArray(layer.info.fields)) ? layer.info.fields : [];
      const f = fp ? fields.find(x => String(x.name).toLowerCase() === X.expField(fp).toLowerCase()) : null;
      const lone = seq.length === 1 || (seq[0].type === "FUNCTION" && /^(MAX|MIN)$/i.test(seq[0].exp) && seq.length <= 4);
      if (f && lone && /Date/i.test(f.type || "") && Number.isFinite(Number(v))) return new Date(Number(v)).toLocaleString(lang);
      if (f && seq.length === 1 && f.domain && Array.isArray(f.domain.codedValues)) {
        const cv = f.domain.codedValues.find(c => String(c.code) === String(v));
        if (cv) return String(cv.name);
      }
      return typeof v === "number" ? X.expressionNumber(v, item.format, lang) : String(v);
    };
    const byView = new Map();
    items.forEach((item, n) => { if (spans.some(s => s.dataset.n === String(n))) { const k = item.dsid; if (!byView.has(k)) byView.set(k, []); byView.get(k).push(n); } });
    let turn = 0;
    const resolve = async () => {
      const mine = ++turn;
      for (const [dsid, ns] of byView) {
        const view = X.dataViewOf(state.model, dsid);
        const none = () => { for (const n of ns) write(n, items[n].name, true); };
        try {
          const src = X.layerSource(state.model, { dataSourceId: view.main, mainDataSourceId: view.main });
          if (!src) { none(); continue; }
          const layer = await Dash.layerFor(src);
          // The conditions on it: the layer's own, the view's, and those of Filter and Date Filter widgets — one on the
          // source reaching all its views, one on a view only that view, as Portal's guide says.
          const conds = [layer.definitionExpression, view.where];
          for (const [fid, sel] of Object.entries(Dash.state.selections || {})) {
            const m = /^xb[fd]:[^:]*:(.+)$/.exec(fid);
            if (!m || !sel || typeof sel.where !== "string" || !sel.where.trim()) continue;
            const fv = X.dataViewOf(state.model, m[1]);
            const same = fv.main !== m[1] ? m[1] === dsid
              : X.sourceKey(X.layerSource(state.model, { dataSourceId: m[1], mainDataSourceId: m[1] })) === X.sourceKey(src);
            if (same) conds.push(sel.where);
          }
          const all = conds.filter(x => typeof x === "string" && x.trim());
          const base = { f: "json", where: all.length ? all.map(x => `(${x})`).join(" AND ") : "1=1" };
          if (view.selection) {
            const ids = await selectedOn(layer.url);
            if (!ids.length) { if (mine === turn) none(); continue; }
            base.objectIds = ids.join(",");
          }
          const needs = ns.map(n => X.expressionNeeds(items[n].parts));
          let record = null, stats = {};
          if (needs.some(x => x.record)) {
            const q = { ...base, outFields: "*", returnGeometry: "false", resultRecordCount: "1" };
            if (view.orderBy.length) q.orderByFields = view.orderBy.join(",");
            const body = await Dash.api(`${layer.url}/query`, q);
            const f = body && Array.isArray(body.features) ? body.features[0] : null;
            record = f && f.attributes ? f.attributes : null;
          }
          const wanted = [];
          for (const x of needs) for (const s of x.stats) if (!wanted.some(a => a.key === s.key)) wanted.push(s);
          if (wanted.length) {
            const oid = (layer.info && layer.info.objectIdField) || "OBJECTID";
            const out = wanted.map((s, i) => ({ statisticType: s.type, onStatisticField: s.field || oid, outStatisticFieldName: `xb_s${i}`,
              ...(s.type.startsWith("percentile") ? { statisticParameters: { value: s.arg / 100 } } : {}) }));
            const body = await Dash.api(`${layer.url}/query`, { ...base, outStatistics: JSON.stringify(out) });
            const row = (body && Array.isArray(body.features) && body.features[0] && body.features[0].attributes) || {};
            wanted.forEach((s, i) => { const key = Object.keys(row).find(x => x.toLowerCase() === `xb_s${i}`); stats[s.key] = key === undefined ? null : row[key]; });
          }
          if (mine !== turn || !div.isConnected) return;
          ns.forEach(n => {
            const v = X.expressionValue(items[n].parts, record, stats, runArcadePart);
            if (v === null) write(n, items[n].name, true); else write(n, shown(v, items[n], layer), false);
          });
        } catch { if (mine === turn) none(); }
      }
    };
    resolve();
    // A selection or a filter changed: worked out again.
    const heard = () => { if (!div.isConnected) { window.removeEventListener("graticula-selection", heard); return; } resolve(); };
    window.addEventListener("graticula-selection", heard);
  }

  /**
   * A dynamic content's Arcade part (ADR-361 §5.35 step 79) run for one record as `$feature`, its attributes alone:
   * a number, a text or a true/false is its value, anything else none, and a script that fails is none.
   */
  function runArcadePart(script, record) {
    const A = window.GraticulaArcade;
    if (!A || !script.trim()) return undefined;
    try {
      const v = A.run(script, { $feature: new A.ArcFeature(new A.ArcDict(record), null, true) }).value;
      return typeof v === "number" || typeof v === "string" || typeof v === "boolean" ? v : undefined;
    } catch { return undefined; }
  }

  /**
   * A text that scrolls is reached by the keyboard (step 47, axe `scrollable-region-focusable`, WCAG 2.1.1): while
   * its words are longer than its box it takes the focus, as a region named by its widget, and gives it up when
   * they fit again. Not in the builder, where the widget is chosen rather than read, nor inside a link, which a
   * second stop inside would break.
   */
  const reachWatch = typeof ResizeObserver === "function" ? new ResizeObserver(es => { for (const e of es) reach(e.target); }) : null;
  function reach(el) {
    if (!el.isConnected) { reachWatch?.unobserve(el); return; }
    // Any overflow at all: a region that scrolls by a pixel is still one the keyboard must reach (axe, step 47).
    const over = el.scrollHeight > el.clientHeight || el.scrollWidth > el.clientWidth;
    if (over && !el.dataset.reached) {
      el.dataset.reached = "1";
      el.tabIndex = 0;
      el.setAttribute("role", "group");
      el.setAttribute("aria-label", el.dataset.reachName || "");
    } else if (!over && el.dataset.reached) {
      delete el.dataset.reached;
      for (const a of ["tabindex", "role", "aria-label"]) el.removeAttribute(a);
    }
  }
  function reachable(el, name) {
    if (state.designing || !reachWatch) return;
    el.dataset.reachName = name;
    requestAnimationFrame(() => { if (el.closest("a, button")) return; reach(el); reachWatch.observe(el); });
  }

  DRAW["common/image"] = (w, frame) => {
    const f = (w.config && w.config.functionConfig) || {};
    const p = f.imageParam || {};
    const src = D.safeUrl(X.resourceUrl(p.url || p.originalUrl, state.item.id), true);
    if (!src) { frame.innerHTML = `<div class="xbImage empty" role="img" aria-label="${h(t("No image chosen"))}"></div>`; return; }
    if (!ownUrl(src)) { offsite(frame, "An image from another site is shown here.", src); return; }
    const img = document.createElement("img");
    img.className = "xbImage";
    img.src = src;
    img.alt = f.altText || "";
    if (f.toolTip) img.title = f.toolTip;
    img.style.objectFit = /^fit$/i.test(f.imageFillMode || "") || (/^fit$/i.test(f.scale || "") && !/^fill$/i.test(f.imageFillMode || "")) ? "contain" : "cover";
    frame.appendChild(linked(img, f.linkParam));
  };

  DRAW["common/button"] = (w, frame) => {
    const f = (w.config && w.config.functionConfig) || {};
    const text = String(f.text || "") || D.stripTags(w.label || "");
    const el = linked(document.createElement("span"), f.linkParam, true);
    el.classList.add("xbButton");
    const icon = f.icon && f.icon.data && typeof f.icon.data.svg === "string" ? f.icon.data.svg : "";
    if (icon) {
      const img = document.createElement("img");
      img.className = "xbIcon";
      img.alt = "";
      img.src = "data:image/svg+xml," + encodeURIComponent(icon);
      if (f.icon.position === "RIGHT") el.append(document.createTextNode(text), img); else el.append(img, document.createTextNode(text));
    } else el.textContent = text;
    if (!text && icon) el.setAttribute("aria-label", D.stripTags(w.label || "") || t("Button"));
    else if (text) authored(el);
    frame.appendChild(el);
  };

  /**
   * A Filter widget (ADR-361 §5.11): a switch for each of its filters. A filter that is on narrows every map layer,
   * table, list and chart reading its layer; filters on one layer join as the widget says, AND unless OR.
   */
  DRAW["common/filter"] = async (w, frame) => {
    const items = X.filterItems(w);
    if (!items.length) { frame.innerHTML = `<p class="xbBox">${h(t("No filter is set up in this widget yet."))}</p>`; return; }
    const c = w.config || {};
    const on = filtersOn(w);
    const said = filterAnswers(w);
    // Buttons that stay pressed where the author chose them (`triggerType: BUTTON`, 1,444 of 7,976 in the survey), else
    // switches; side by side where the widget is `INLINE` (format §5.3).
    const buttons = c.triggerType === "BUTTON";
    const group = document.createElement("div");
    // POPPER (742): each filter a button that opens what it holds, opened in place rather than floating, because the
    // widget's box would cut off what floats out of it (INFERRED (pppp)); one open at a time.
    const popper = c.arrangeType === "POPPER";
    group.className = "xbFilter" + (c.arrangeType === "INLINE" ? " xbFilterInline" : "") + (popper ? " xbFilterPopper" : "");
    group.setAttribute("role", "group");
    group.setAttribute("aria-label", D.stripTags(w.label || "") || t("Filter"));
    frame.appendChild(group);
    const uidOf = f => `xbF-${String(w.id).replace(/[^\w-]/g, "_")}-${f.index}`;
    // A filter's icon, as a mask over the text's colour (or the author's): an image, so nothing in the SVG runs.
    const iconOf = f => {
      if (!f.icon) return null;
      const el = document.createElement("span");
      el.className = "xbFilterIcon";
      el.setAttribute("aria-hidden", "true");
      const url = `url("data:image/svg+xml,${encodeURIComponent(f.icon.svg)}")`;
      el.style.setProperty("--xb-icon", url);
      el.style.setProperty("--xb-icon-size", `${f.icon.size}px`);
      if (f.icon.color) el.style.color = f.icon.color;
      return el;
    };
    const controls = [];
    const openings = {};
    for (const f of items) {
      const row = document.createElement("div");
      row.className = "xbFilterItem";
      const what = f.name || f.sql || t("Filter");
      // A filter that can filter: it has a layer and SQL, stored or asked; one with neither is shown, and cannot be turned on.
      const usable = f.uses.length > 0 && (f.asks.length > 0 || !!X.filterItemSql(f, f.uses[0].mainDataSourceId || f.uses[0].dataSourceId, {}));
      let toggle;
      const why = usable ? null : `${uidOf(f)}-why`;
      if (buttons) {
        toggle = document.createElement("button");
        toggle.type = "button";
        toggle.className = "xbFilterButton";
        toggle.setAttribute("aria-pressed", String(on.has(f.index)));
        toggle.innerHTML = `<span translate="no">${h(what)}</span>`;
        const ic = iconOf(f);
        if (ic) toggle.prepend(ic);
        if (!usable) toggle.disabled = true;
        row.appendChild(toggle);
        toggle.classList.add("xbFilterToggle");
      } else {
        const label = document.createElement("label");
        label.className = "xbFilterSwitch";
        toggle = document.createElement("input");
        toggle.type = "checkbox";
        toggle.setAttribute("role", "switch");
        toggle.checked = on.has(f.index);
        toggle.disabled = !usable;
        const name = document.createElement("span");
        name.setAttribute("translate", "no");
        name.textContent = what;
        const track = document.createElement("span");
        track.className = "xbFilterTrack";
        track.setAttribute("aria-hidden", "true");
        label.append(toggle, track, ...[iconOf(f)].filter(Boolean), name);
        row.appendChild(label);
      }
      // A filter that cannot be turned on says why, rather than standing greyed out (fourth ux review).
      if (why) {
        row.insertAdjacentHTML("beforeend", `<p class="xbHint xbFilterWhy" id="${why}">${h(t("No condition is set up for this filter."))}</p>`);
        toggle.setAttribute("aria-describedby", why);
      }
      const isOn = () => (buttons ? toggle.getAttribute("aria-pressed") === "true" : toggle.checked);
      // In a POPPER, the filter's button says whether it is on, so a closed one still tells.
      let pop = null;
      const mark = () => {
        if (!pop) return;
        const state = pop.querySelector(".xbFilterState");
        // Its own word: "On" is "Açık" in Turkish, which on a button that opens reads as "open" (ux review 14).
        state.textContent = isOn() ? tw("Active") : "";
        state.hidden = !isOn();
        pop.classList.toggle("xbFilterPopOn", isOn());
      };
      const setOn = v => { if (buttons) toggle.setAttribute("aria-pressed", String(v)); else toggle.checked = v; if (v) on.add(f.index); else on.delete(f.index); mark(); };
      const changed = async () => {
        if (isOn()) on.add(f.index); else on.delete(f.index);
        mark();
        const left = await filtersApplied(w, group);
        if (left !== null) heard(tn(isOn() ? "“{0}” is on." : "“{0}” is off.", what) + left);
      };
      if (buttons) toggle.addEventListener("click", () => { toggle.setAttribute("aria-pressed", String(!isOn())); changed(); });
      else toggle.addEventListener("change", changed);
      if (popper) {
        // The buttons in a row of their own, each filter a popover under its button: a button that moved when it was
        // pressed left the pointer over another (ux review 14, F1), a panel under the whole row opened out of the
        // widget's view, and Tab went on along the row rather than into it (ux review 15). A popover is in the top
        // layer, where no widget clips it, and is next in the Tab order after the button that opened it.
        let bar = group.querySelector(":scope > .xbFilterPopBar");
        if (!bar) { bar = document.createElement("div"); bar.className = "xbFilterPopBar"; group.append(bar); }
        pop = document.createElement("button");
        pop.type = "button";
        pop.className = "xbFilterPop";
        const panelId = `${group.id || `xbFilter-${String(w.id).replace(/[^\w-]/g, "_")}`}-pop${f.index}`;
        pop.id = `${panelId}-btn`;
        pop.setAttribute("aria-expanded", "false");
        pop.setAttribute("aria-controls", panelId);
        const nm = document.createElement("span");
        nm.setAttribute("translate", "no"); nm.setAttribute("dir", "auto");
        nm.textContent = what;
        nm.id = `${panelId}-name`;
        const state = document.createElement("span");
        state.className = "xbFilterState";
        pop.append(...[iconOf(f)].filter(Boolean), nm, " ", state);
        row.classList.add("xbFilterPopBody");
        row.id = panelId;
        row.setAttribute("role", "group");
        row.setAttribute("aria-labelledby", nm.id);
        // One open at a time, light dismiss and Escape back on the button are the popover's own (`auto`).
        row.setAttribute("popover", "auto");
        pop.setAttribute("popovertarget", panelId);
        // Under its button, inside the window: placed when it opens and while the page moves under it.
        const place = () => {
          if (!row.matches(":popover-open")) return;
          const b = pop.getBoundingClientRect(), r = row.getBoundingClientRect(), g = bar.getBoundingClientRect();
          const scroller = group.getBoundingClientRect();
          // Its button scrolled out of its widget, or more than half out: a panel left floating over other content is
          // closed (ux reviews 16 and 17).
          const seen = Math.min(b.bottom, scroller.bottom) - Math.max(b.top, scroller.top);
          if (seen < b.height / 2) { row.hidePopover(); return; }
          const rtl = getComputedStyle(pop).direction === "rtl";
          const left = Math.max(8, Math.min(rtl ? b.right - r.width : b.left, window.innerWidth - r.width - 8));
          // Under (or over) the whole row, not the button: over the row below it hid the other filters (ux review 16).
          // Above, it is above the Reset row too, which it covered on a phone (ux review 17).
          const acts = group.querySelector(":scope > .xbFilterActs");
          const top = acts ? Math.min(g.top, acts.getBoundingClientRect().top) : g.top;
          const below = g.bottom + 4, above = top - 4 - r.height;
          row.style.left = `${left}px`;
          row.style.top = `${below + r.height <= window.innerHeight - 8 || above < 8 ? below : above}px`;
        };
        row.addEventListener("toggle", e => {
          const open = e.newState === "open";
          pop.setAttribute("aria-expanded", String(open));
          if (open) { place(); window.addEventListener("resize", place); window.addEventListener("scroll", place, true); }
          else { window.removeEventListener("resize", place); window.removeEventListener("scroll", place, true); }
        });
        row.addEventListener("focusout", e => { if (e.relatedTarget && !row.contains(e.relatedTarget) && e.relatedTarget !== pop && row.matches(":popover-open")) row.hidePopover(); });
        pop.addEventListener("focusout", e => { if (e.relatedTarget && !row.contains(e.relatedTarget) && row.matches(":popover-open")) row.hidePopover(); });
        bar.append(pop, row);
        mark();
      } else group.appendChild(row);
      controls.push({ f, setOn });
      if (!f.asks.length || !f.use) continue;
      // What the filter asks the reader, under its switch. An answer turns it on, as typing into a filter means to filter
      // by it, and emptying every answer turns it off again (INFERRED (aaaa)): a filter left on that filters nothing
      // would say the opposite of what the map shows (fourth ux review).
      const box = document.createElement("div");
      box.className = "xbFilterAsks";
      box.id = `${uidOf(f)}-asks`;
      if (f.collapse) {
        // Folded: a button that opens what the filter asks, as Experience Builder shows such a filter by its name alone.
        const more = document.createElement("button");
        more.type = "button";
        more.className = "xbFilterMore";
        more.setAttribute("aria-expanded", "false");
        more.setAttribute("aria-controls", box.id);
        more.textContent = t("Show what it asks");
        box.hidden = true;
        more.addEventListener("click", () => {
          const open = box.hidden;
          box.hidden = !open;
          more.setAttribute("aria-expanded", String(open));
          more.textContent = t(open ? "Hide what it asks" : "Show what it asks");
        });
        row.appendChild(more);
      }
      row.appendChild(box);
      toggle.setAttribute("aria-controls", box.id);
      let layer = null;
      try { layer = await Dash.layerFor(X.layerSource(state.model, f.use)); } catch { layer = null; }
      const fields = layer && layer.info && Array.isArray(layer.info.fields) ? layer.info.fields : [];
      const fieldOf = n => fields.find(x => String(x.name).toLowerCase() === String(n).toLowerCase()) || { name: n, alias: n };
      const distinct = async (field, narrow = "") => {
        if (!layer) return [];
        const where = [layer.definitionExpression, narrow].filter(Boolean).map(x => `(${x})`).join(" AND ") || "1=1";
        const body = await Dash.api(`${layer.url}/query`, { f: "json", where, outFields: field, returnDistinctValues: true,
          returnGeometry: false, orderByFields: field, resultRecordCount: 500 });
        return (body.features || []).map(ft => { const a = ft.attributes || {}; const k = Object.keys(a)[0]; return k === undefined ? null : a[k]; }).filter(v => v !== null && v !== "");
      };
      // The author's answers are what the controls open with (a day relative to today, so many days); what was answered
      // before the widget was drawn again stays.
      const opening = Object.fromEntries(f.asks.map(a => [a.key, X.askOpening(a)]));
      openings[f.index] = opening;
      const kept = said[f.index] || opening;
      box.innerHTML = (await askControls(f.asks, uidOf(f), fieldOf, distinct, kept)).join("");
      fillAsks(box, f.asks, kept);
      said[f.index] = answersOf(box, f.asks);
      let wait = 0;
      const answered = () => {
        said[f.index] = answersOf(box, f.asks);
        clearTimeout(wait);
        wait = setTimeout(async () => {
          // Not a number where one is asked: said at the field, and the filter left as it was until it reads.
          const wrong = askProblem(box);
          if (wrong) { heard(wrong.message); return; }
          await recascade(box, f.asks, uidOf(f), fieldOf, distinct);
          said[f.index] = answersOf(box, f.asks);
          const any = Object.values(said[f.index]).some(v => (Array.isArray(v) ? v.length : v && typeof v === "object" ? v.from || v.to || String(v.amount || "").trim() : String(v || "").trim()));
          const was = isOn();
          if (any !== was) setOn(any);
          const left = await filtersApplied(w, group);
          if (left === null) return;
          if (any) heard(tn("“{0}” filters by what you entered.", what) + left);
          else if (was) heard(tn("“{0}” is off.", what) + left);
        }, 400);
      };
      box.addEventListener("input", answered);
      box.addEventListener("change", answered);
    }
    // Reset (`resetAll`, 1,580) puts every filter back as the experience opened it, answers emptied; Turn all off
    // (`turnOffAll`, 334) turns every one off.
    if (c.resetAll || c.turnOffAll) {
      const acts = document.createElement("p");
      acts.className = "xbFilterActs";
      if (c.resetAll) acts.insertAdjacentHTML("beforeend", `<button type="button" data-filter-act="reset">${h(t("Reset"))}</button>`);
      if (c.turnOffAll) acts.insertAdjacentHTML("beforeend", `<button type="button" data-filter-act="off">${h(t("Turn all off"))}</button>`);
      // First, not last: below the filters they were scrolled out of a box sized to the page (fourth ux review).
      group.prepend(acts);
      acts.addEventListener("click", async e => {
        const b = e.target.closest("[data-filter-act]");
        if (!b) return;
        const reset = b.dataset.filterAct === "reset";
        for (const { f, setOn } of controls) setOn(reset ? f.auto : false);
        if (reset) {
          // Back to what the experience opened with: the author's answers, where it has them.
          for (const k of Object.keys(said)) delete said[k];
          for (const { f } of controls) {
            const box = group.querySelector(`#${CSS.escape(`${uidOf(f)}-asks`)}`);
            if (!box) continue;
            // Emptied whether or not the author answered: a filter that opened unanswered opens so again.
            for (const el of box.querySelectorAll("[data-ask]")) { if (el.type === "checkbox") el.checked = false; else if (el.dataset.part !== "unit") el.value = ""; }
            if (openings[f.index]) fillAsks(box, f.asks, openings[f.index]);
            // The author's answers read: a reason left from what the reader typed goes with it (ux review 21).
            askProblem(box);
            said[f.index] = answersOf(box, f.asks);
          }
        }
        const left = await filtersApplied(w, group);
        if (left !== null) heard(tn(reset ? "The filters are as they were when the page opened." : "Every filter is off: everything is shown again.") + left);
      });
    }
  };

  /**
   * A Query (ADR-361 §5.23, format §5.14): each query asks what its clauses ask — a text, a choice of the layer's own
   * values, several of them, or a range — and Apply lists what matches, a page at a time, outlined on the map that
   * shows the layer. Choosing a result zooms to it and flashes it. More than one query is a list to choose from first.
   */
  DRAW["arcgis/query"] = (w, frame) => {
    const items = X.queryItems(w).filter(q => q.use && X.layerSource(state.model, q.use));
    if (!items.length) { frame.innerHTML = `<p class="xbBox">${h(t("No query is set up in this widget yet."))}</p>`; return; }
    const wrap = document.createElement("div");
    wrap.className = "xbQuery";
    frame.appendChild(wrap);
    const c = w.config || {};
    const size = Math.max(1, Math.min(200, Number(c.defaultPageSize) || 25));
    const lazy = /^lazy/i.test(String(c.resultPagingStyle || ""));
    const list = () => {
      wrap.innerHTML = `<h3 class="xbQHead">${h(t("Choose a query"))}</h3><ul class="xbQList">${items.map((q, i) =>
        `<li><button type="button" data-q="${i}" translate="no">${h(q.name || tn("Query {0}", i + 1))}</button></li>`).join("")}</ul>`;
      wrap.querySelectorAll("[data-q]").forEach(b => b.addEventListener("click", () => openQuery(w, wrap, items[Number(b.dataset.q)], size, lazy, () => { list(); wrap.querySelector(`[data-q="${b.dataset.q}"]`)?.focus(); })));
    };
    // Side by side (`INLINE`, 18) or as buttons that open each (`POPPER`, 23): a row of the queries, the one chosen
    // under it. A popper is drawn as the row too, as a panel that closed when the reader drew a shape on the map would
    // lose the shape (INFERRED (uuuu)).
    if (items.length > 1 && /^(INLINE|POPPER)$/.test(String(c.arrangeType))) {
      const bar = document.createElement("div");
      bar.className = "xbQTabs";
      bar.setAttribute("role", "group");
      bar.setAttribute("aria-label", t("Queries"));
      bar.innerHTML = items.map((q, i) => `<button type="button" data-q="${i}" aria-pressed="false" translate="no">${h(q.name || tn("Query {0}", i + 1))}</button>`).join("");
      const pane = document.createElement("div");
      pane.className = "xbQPane";
      wrap.append(bar, pane);
      const choose = i => {
        const had = typeof pane.xbLeave === "function" ? pane.xbLeave() : 0;
        for (const b of bar.querySelectorAll("[data-q]")) b.setAttribute("aria-pressed", String(Number(b.dataset.q) === i));
        openQuery(w, pane, items[i], size, lazy, null);
        if (had) heard(tn("“{0}” is open. The last query's results were cleared.", items[i].name || t("Query {0}", i + 1)));
      };
      bar.addEventListener("click", e => { const b = e.target.closest("[data-q]"); if (b && b.getAttribute("aria-pressed") !== "true") choose(Number(b.dataset.q)); });
      choose(0);
      return;
    }
    if (items.length > 1) list(); else openQuery(w, wrap, items[0], size, lazy, null);
  };

  /** One query's form and results; `back` returns to the list of queries, when there is one. */
  async function openQuery(w, wrap, q, size, lazy, back) {
    const uid = `xbQ-${String(w.id).replace(/[^\w-]/g, "_")}-${q.index}`;
    wrap.innerHTML = (back ? `<button type="button" class="xbQBack">${h(t("All queries"))}</button>` : "")
      + `<h3 class="xbQHead" id="${uid}-h" tabindex="-1"><bdi translate="no">${h(q.name || D.stripTags(w.label || "") || tn("Query"))}</bdi></h3>`
      // Not when a field already says it: the label was read twice (ux review 1 of ADR-361 §5.35).
      + (q.label && !q.asks.some(a => String(a.label || "").replace(/\s*:\s*$/, "") === String(q.label).replace(/\s*:\s*$/, "")) ? `<p class="xbQLabel" translate="no"><bdi>${h(q.label)}</bdi></p>` : "")
      + (q.desc ? `<p class="xbHint" translate="no" dir="auto">${h(q.desc)}</p>` : "")
      + `<form class="xbQForm" novalidate aria-labelledby="${uid}-h"><p class="dbToolNote">${h(t("Loading the layer…"))}</p></form>`
      + `<p class="xbQSays" id="${uid}-says" role="status" aria-live="polite"></p><ul class="xbQResults${/^horizontal$/i.test(String((w.config || {}).resultListDirection)) ? " xbQResultsRow" : ""}" aria-label="${h(t("Results"))}" hidden></ul>`
      + `<div class="xbQPager" hidden><button type="button" data-page="-1">${h(t("Previous"))}</button> <span class="xbQAt"></span> <button type="button" data-page="1">${h(t(lazy ? "Show more" : "Next"))}</button></div>`
      + (q.exportable ? `<button type="button" class="xbQExport" hidden>${h(t("Download the results (CSV)"))}</button>` : "");
    if (back) wrap.querySelector(".xbQBack").addEventListener("click", () => { clearQueried(q); if (typeof leaveQuery === "function") leaveQuery(); back(); });
    let leaveQuery = null;
    // Opened from the list, the query's name has the focus, so where the reader is is said (tenth ux review, 2.4.3).
    if (back) wrap.querySelector(".xbQHead").focus();
    const form = wrap.querySelector("form"), says = wrap.querySelector(".xbQSays"), results = wrap.querySelector(".xbQResults"), pager = wrap.querySelector(".xbQPager");
    const exportBtn = wrap.querySelector(".xbQExport");
    let layer;
    try { layer = await Dash.layerFor(X.layerSource(state.model, q.use)); }
    catch (e) { form.innerHTML = `<p class="xbBox">${h(t("Could not be drawn: {0}", failure(e)))}</p>`; return; }
    const info = layer.info || {};
    const fields = Array.isArray(info.fields) ? info.fields : [];
    const fieldOf = n => fields.find(f => String(f.name).toLowerCase() === String(n).toLowerCase()) || { name: n, alias: n };
    const idField = info.objectIdField || (fields.find(f => f.type === "esriFieldTypeOID") || {}).name || "OBJECTID";
    const def = layer.definitionExpression ? `(${layer.definitionExpression})` : "";
    const distinct = async (field, narrow = "") => {
      const where = [layer.definitionExpression, narrow].filter(Boolean).map(x => `(${x})`).join(" AND ") || "1=1";
      const body = await Dash.api(`${layer.url}/query`, { f: "json", where, outFields: field, returnDistinctValues: true,
        returnGeometry: false, orderByFields: field, resultRecordCount: 500 });
      return (body.features || []).map(ft => { const a = ft.attributes || {}; const k = Object.keys(a)[0]; return k === undefined ? null : a[k]; }).filter(v => v !== null && v !== "");
    };
    // The form: one control a clause asks, labelled by what the author wrote, else by the field's alias.
    const rows = await askControls(q.asks, uid, fieldOf, distinct);
    // The spatial filter (ADR-361 §5.35 step 10): anywhere, the map's current area, or a shape drawn on the map.
    const sp = q.spatial;
    // Its filter by what is selected in other layers (step 27): each layer named, as the page reads it.
    let rel = null;
    if (sp && sp.relation) {
      const layers = [];
      for (const use of sp.relation.uses) {
        const src = X.layerSource(state.model, use);
        if (!src) continue;
        try { const l = await Dash.layerFor(src); layers.push({ name: l.title || (l.info && l.info.name) || use.dataSourceId, url: l.url, info: l.info || {} }); } catch { /* a layer that cannot be read is not offered */ }
      }
      if (layers.length) rel = { ...sp.relation, layers };
    }
    const shapeNames = { Point: "Draw a point", Polyline: "Draw a line", Polygon: "Draw a polygon", Rectangle: "Draw a rectangle", Circle: "Draw a circle" };
    const unitNames = { Meters: "Meters", Kilometers: "Kilometers", Feet: "Feet", Miles: "Miles", NauticalMiles: "Nautical miles", Yards: "Yards" };
    const where1 = (v, label, on) => `<label class="xbQWhere"><input type="radio" name="${uid}-where" value="${v}"${on ? " checked" : ""}> ${h(t(label))}</label>`;
    const spatialHtml = !sp ? "" : `<fieldset class="xbQField xbQSpatial"><legend>${h(t("Where"))}</legend>`
      + where1("", "Anywhere", true) + (sp.extent ? where1("extent", "In the map's current area", false) : "")
      + (sp.shapes.length ? where1("shape", "Inside a shape drawn on the map", false)
        + `<div class="xbQShape" hidden><p class="xbQTools" role="group" aria-label="${h(t("Draw a shape"))}">${sp.shapes.map(s => `<button type="button" data-shape="${s}" aria-pressed="false" aria-keyshortcuts="Escape">${h(t(shapeNames[s]))}</button>`).join("")}</p>`
        + `<p class="xbHint xbQShapeSays" aria-live="polite">${h(t("No shape is drawn yet."))}</p>`
        + (sp.buffer ? `<label class="xbQBufRow">${h(t("Distance around the shape"))} <input type="text"${NUMBER_ATTRS} class="xbQBuf" id="${uid}-buf" value="${h(localNumber(sp.buffer.distance))}" data-name="${h(t("Distance around the shape"))}" aria-describedby="${uid}-says"> <span>${h(t(unitNames[sp.buffer.unit] || sp.buffer.unit))}</span></label>` : "")
        + `</div>` : "")
      + (rel ? where1("related", "Related to what is selected in another layer", false)
        + `<div class="xbQRelated" hidden>`
        + (rel.layers.length > 1 ? `<label for="${uid}-rl">${h(t("Selected in"))}</label><select id="${uid}-rl" class="xbQRelLayer">${rel.layers.map((l, i) => `<option value="${i}" translate="no">${h(l.name)}</option>`).join("")}</select>`
          : `<p class="xbHint">${h(t("Selected in"))} <span translate="no"><bdi>${h(rel.layers[0].name)}</bdi></span></p>`)
        + (rel.rels.length > 1 ? `<label for="${uid}-rr">${h(t("Finds the features that"))}</label><select id="${uid}-rr" class="xbQRelRel">${rel.rels.map(r => `<option value="${r.key}">${h(t(REL_WORDS[r.key]))}</option>`).join("")}</select>`
          : `<p class="xbHint">${h(t("Finds the features that"))} ${h(t(REL_WORDS[rel.rels[0].key]))}</p>`)
        + (rel.buffer ? `<label class="xbQBufRow">${h(t("Distance around it"))} <input type="text"${NUMBER_ATTRS} class="xbQRelBuf" id="${uid}-rb" value="${h(localNumber(rel.buffer.distance))}" data-name="${h(t("Distance around it"))}" aria-describedby="${uid}-says"> <span>${h(t(unitNames[rel.buffer.unit] || rel.buffer.unit))}</span></label>` : "")
        + `</div>` : "")
      + `</fieldset>`;
    form.innerHTML = rows.join("") + spatialHtml + `<div class="xbQActions"><button type="submit" class="primary">${h(t("Apply"))}</button>`
      + `<button type="reset">${h(t("Reset"))}</button></div>`;
    // The author's answers are what the form opens with and goes back to on Reset; a list another answer narrows
    // (`cascade`) is drawn again as the answers change.
    const opening = Object.fromEntries(q.asks.map(a => [a.key, X.askOpening(a)]));
    fillAsks(form, q.asks, opening);
    let cascading = 0;
    if (q.asks.some(a => a.cascade)) {
      const again = () => { clearTimeout(cascading); cascading = setTimeout(() => recascade(form, q.asks, uid, fieldOf, distinct), 300); };
      form.addEventListener("input", again);
      form.addEventListener("change", again);
    }
    let shape = null, drawI = null, drawCtx = null;
    const shapeSays = form.querySelector(".xbQShapeSays");
    const spMap = async () => {
      for (const id of sp.maps) if (await whenMap(id)) { const c = await Dash.state.maps.get(id); if (c) return c; }
      const own = (await queryMaps(q))[0];
      if (own) return own;
      for (const id of Object.keys(state.model.widgets)) {
        if (X.kindOf(state.model.widgets[id].uri) === "arcgis/arcgis-map" && state.dash && state.dash.drawn.has(id)) { const c = await Dash.state.maps.get(id); if (c) return c; }
      }
      // A scene where no web map is drawn: the shape is drawn on its ground (step 93 part three).
      for (const id of [...(sp.maps || []), ...X.sceneTargets(state.model, q.use), ...scenes.keys()]) {
        const view = await sceneOf(id);
        if (view) return sceneDrawCtx(view);
      }
      return null;
    };
    // On a touch screen or a narrow window the instruction and a Stop button are on the map, as the Select widget's are
    // (ux review 3 of step 10): the form may be far below it.
    const qBar = document.createElement("div");
    qBar.className = "xbEditBar xbQBar";
    qBar.hidden = true;
    qBar.innerHTML = `<p class="xbEditBarSays" aria-hidden="true"></p><p class="xbEditActs"><button type="button" class="xbQStop">${h(t("Stop"))}</button></p>`;
    const stopDraw = () => {
      qBar.hidden = true;
      if (drawI && drawCtx) {
        const c = drawCtx;
        c.map.removeInteraction(drawI);
        c.map.getTargetElement().classList.remove("xbBoxing");
        setTimeout(() => { if (!drawI) c.claimed = false; }, CLICK_SETTLES);
      }
      drawI = null;
      for (const b of form.querySelectorAll("[data-shape]")) b.setAttribute("aria-pressed", "false");
    };
    const clearShape = () => {
      stopDraw();
      shape = null;
      if (drawCtx && drawCtx.xbQShape) drawCtx.xbQShape.getSource().clear();
      if (shapeSays) shapeSays.textContent = t("No shape is drawn yet.");
      bufAsked++;
    };
    if (sp) {
      form.querySelector(".xbQSpatial").addEventListener("change", e => {
        if (e.target.name !== `${uid}-where`) return;
        const box = form.querySelector(".xbQShape");
        if (box) box.hidden = e.target.value !== "shape";
        const relBox = form.querySelector(".xbQRelated");
        if (relBox) relBox.hidden = e.target.value !== "related";
        if (e.target.value !== "shape") stopDraw();
      });
      form.querySelector(".xbQSpatial").addEventListener("click", async e => {
        const b = e.target.closest("[data-shape]");
        if (!b) return;
        if (b.getAttribute("aria-pressed") === "true") { stopDraw(); shapeSays.textContent = shape ? t("A shape is drawn. Apply to search inside it.") : t("No shape is drawn yet."); return; }
        const c = await spMap();
        if (!c) { shapeSays.textContent = t("There is no map to draw on."); return; }
        stopDraw();
        drawCtx = c;
        if (!c.xbQShape) {
          c.xbQShape = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 62, style: new ol.style.Style({
            stroke: new ol.style.Stroke({ color: "#b35c00", width: 2, lineDash: [6, 4] }), fill: new ol.style.Fill({ color: "rgba(179,92,0,.1)" }),
            image: new ol.style.Circle({ radius: 7, stroke: new ol.style.Stroke({ color: "#b35c00", width: 2 }), fill: new ol.style.Fill({ color: "rgba(255,255,255,.8)" }) }) }) });
          c.map.addLayer(c.xbQShape);
        }
        const kind = b.dataset.shape;
        const drawn = g => {
          shape = g;
          c.xbQShape.getSource().clear();
          c.xbQShape.getSource().addFeature(new ol.Feature(g));
          setTimeout(() => { stopDraw(); b.focus({ preventScroll: true }); }, 0);
          shapeSays.textContent = t("A shape is drawn. Apply to search inside it.");
          showBuffer();
        };
        if (c.scene) {
          // On a scene the SDK's sketch draws the shape, a click at a time (step 93 part three).
          c.onDrawn = drawn;
          c.sketch.cancel();
          c.sketch.create({ Point: "point", Polyline: "polyline", Polygon: "polygon", Circle: "circle", Rectangle: "rectangle" }[kind] || "polygon");
          drawI = c.sketch;
        } else if (kind === "Rectangle") {
          // Dragged, as Select's rectangle is: one gesture for one tool across the widgets (ux review 2 of step 10).
          drawI = new ol.interaction.DragBox({ condition: ol.events.condition.always });
          const box = drawI;
          box.on("boxend", () => drawn(ol.geom.Polygon.fromExtent(box.getGeometry().getExtent())));
          c.map.getTargetElement().classList.add("xbBoxing");
        } else {
          const type = { Point: "Point", Polyline: "LineString", Polygon: "Polygon", Circle: "Circle" }[kind];
          drawI = new ol.interaction.Draw({ type });
          drawI.on("drawend", ev => {
            let g = ev.feature.getGeometry();
            if (kind === "Circle") g = ol.geom.Polygon.fromCircle(g, 64);
            drawn(g);
          });
        }
        c.map.addInteraction(drawI);
        c.claimed = true;
        b.setAttribute("aria-pressed", "true");
        shapeSays.textContent = drawHow(kind.toLowerCase(), "place");
        if (window.matchMedia("(pointer:coarse)").matches || window.innerWidth < 600) {
          if (qBar.parentElement !== c.map.getTargetElement()) c.map.getTargetElement().appendChild(qBar);
          qBar.querySelector(".xbEditBarSays").textContent = shapeSays.textContent;
          qBar.hidden = false;
        }
        const m = c.map.getTargetElement().getBoundingClientRect();
        if (m.bottom < 0 || m.top > window.innerHeight) c.map.getTargetElement().scrollIntoView({ block: "nearest", behavior: window.matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
      });
      qBar.querySelector(".xbQStop").addEventListener("click", () => {
        const pressed = form.querySelector('[data-shape][aria-pressed="true"]');
        stopDraw();
        shapeSays.textContent = shape ? t("A shape is drawn. Apply to search inside it.") : t("No shape is drawn yet.");
        pressed?.focus({ preventScroll: true });
      });
      document.addEventListener("keydown", e => {
        if (e.key !== "Escape" || !drawI || !wrap.isConnected) return;
        const at = document.activeElement;
        if (at && at !== document.body && !wrap.contains(at) && !(drawCtx && drawCtx.map.getTargetElement().contains(at))) return;
        const pressed = form.querySelector('[data-shape][aria-pressed="true"]');
        stopDraw();
        shapeSays.textContent = shape ? t("A shape is drawn. Apply to search inside it.") : t("No shape is drawn yet.");
        pressed?.focus();
      });
    }
    // The buffer around the drawn shape; null without a distance. The query's `distance` is ground distance as the
    // reader typed it: this server measures it on the ellipsoid on a Web Mercator layer (D-653, 2026-12-23). The shape
    // drawn to show it is GeometryServer's buffer, made on the plane, where a Web Mercator metre stretches with
    // latitude, so that one is scaled at the shape's latitude (INFERRED (yyy)).
    const bufferNow = (inLayer, drawn) => {
      const el = form.querySelector(".xbQBuf");
      const d = distanceOf(el);
      const buffer = d > 0 && sp.buffer ? X.bufferParams(d, sp.buffer.unit) : null;
      if (buffer && drawn && inLayer.inSR === "3857") {
        const lat = ol.proj.toLonLat(ol.extent.getCenter(shape.getExtent()), drawCtx.map.getView().getProjection())[1];
        buffer.distance /= Math.max(0.01, Math.cos(lat * Math.PI / 180));
      }
      return buffer;
    };
    let bufAsked = 0;
    const showBuffer = async () => {
      if (!sp || !sp.buffer || !shape || !drawCtx) return;
      const asked = ++bufAsked;
      const src = drawCtx.xbQShape.getSource();
      const clearBuf = () => { for (const f of src.getFeatures()) if (f.get("xbBuf")) src.removeFeature(f); };
      const inLayer = geometryInLayer(shape, drawCtx.map.getView().getProjection(), info);
      const buffer = bufferNow(inLayer, true);
      if (!buffer) { clearBuf(); return; }
      const view = drawCtx.map.getView().getProjection();
      const out = Number(String(view.getCode()).split(":")[1]) || 3857;
      let answer;
      try {
        answer = await Dash.api("/rest/services/Utilities/Geometry/GeometryServer/buffer", { f: "json",
          geometries: JSON.stringify({ geometryType: inLayer.geometryType, geometries: [JSON.parse(inLayer.geometry)] }),
          inSR: inLayer.inSR, outSR: String(out), distances: String(buffer.distance), unit: String(UNIT_CODES[buffer.units] || 9001), unionResults: "false" });
      } catch { answer = null; }
      if (asked !== bufAsked) return;
      clearBuf();
      const g = answer && Array.isArray(answer.geometries) && answer.geometries[0];
      if (!g || !g.rings) return;
      const f = new ol.Feature(ESRI_JSON.readGeometry({ ...g, spatialReference: { wkid: out } }));
      f.set("xbBuf", true);
      src.addFeature(f);
    };
    // The geometry the spatial filter adds to a query's request, or `{ missing }` when a shape is asked for and none is drawn.
    const spatialParams = async () => {
      const mode = sp ? (form.querySelector(`input[name="${uid}-where"]:checked`) || {}).value || "" : "";
      if (!mode) return {};
      if (mode === "related" && rel) {
        const l = rel.layers[Number((form.querySelector(".xbQRelLayer") || { value: 0 }).value) || 0];
        const own = await selectedShapes(l.url, l.info);
        if (!own.length) return { noSelection: l.name };
        // The selected shapes as one, read and sent in WGS 84 as they came (step 24): every area, else every line, else every point.
        const geoms = own.map(g => { try { return ESRI_JSON.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: "EPSG:4326" }); } catch { return null; } }).filter(Boolean);
        const polys = geoms.flatMap(g => (g.getType() === "Polygon" ? [g.getCoordinates()] : g.getType() === "MultiPolygon" ? g.getCoordinates() : []));
        const lines = geoms.flatMap(g => (g.getType() === "LineString" ? [g.getCoordinates()] : g.getType() === "MultiLineString" ? g.getCoordinates() : []));
        const points = geoms.flatMap(g => (g.getType() === "Point" ? [g.getCoordinates()] : g.getType() === "MultiPoint" ? g.getCoordinates() : []));
        const geometry = polys.length ? new ol.geom.MultiPolygon(polys) : lines.length ? new ol.geom.MultiLineString(lines) : points.length ? new ol.geom.MultiPoint(points) : null;
        if (!geometry) return { noSelection: l.name };
        const key = (form.querySelector(".xbQRelRel") || { value: rel.rels[0].key }).value;
        const spatialRel = (rel.rels.find(r => r.key === key) || rel.rels[0]).rel;
        const bufIn = form.querySelector(".xbQRelBuf");
        const d = distanceOf(bufIn);
        return { ...geometryInLayer(geometry, ol.proj.get("EPSG:4326"), info), spatialRel, ...(d > 0 && rel.buffer ? X.bufferParams(d, rel.buffer.unit) : {}) };
      }
      if (mode === "extent") {
        const c = await spMap();
        if (!c) return { noMap: true };
        const area = ol.geom.Polygon.fromExtent(c.map.getView().calculateExtent(c.map.getSize()));
        return { ...geometryInLayer(area, c.map.getView().getProjection(), info), spatialRel: "esriSpatialRelIntersects" };
      }
      if (!shape) return { missing: true };
      const inLayer = geometryInLayer(shape, drawCtx.map.getView().getProjection(), info);
      const gtype = inLayer.geometryType;
      // Within (`spatialRelations`) asks for features wholly inside an area; this server's Contains answers that (V-68).
      const buffer = bufferNow(inLayer);
      return { ...inLayer,
        spatialRel: sp.within && gtype === "esriGeometryPolygon" && !buffer ? "esriSpatialRelContains" : "esriSpatialRelIntersects",
        ...(buffer || {}) };
    };
    let geo = {};
    const msgs = X.queryMessages(state.model, w.id);
    leaveQuery = () => { if (sp) clearShape(); };
    // Left for another query of the same row: its outlines and its shape go with it.
    // Says how many results went with it, so the query chosen next can say they were cleared (ux review 21).
    wrap.xbLeave = () => { clearQueried(q); leaveQuery(); try { return where === null ? 0 : shown.length; } catch { return 0; } };
    const bufEl = form.querySelector(".xbQBuf");
    if (bufEl) {
      let wait = 0;
      bufEl.addEventListener("input", () => {
        if (bufEl.getAttribute("aria-invalid") && bufEl.value.trim() !== "" && distanceOf(bufEl) >= 0) {
          bufEl.removeAttribute("aria-invalid");
          says.textContent = "";
        }
        clearTimeout(wait);
        wait = setTimeout(showBuffer, 300);
      });
    }
    const answers = () => answersOf(form, q.asks);
    let where = null, total = 0, page = 0, shown = [];
    // The pop-up's title and fields where the query shows its results as the pop-up does (step 28).
    const pop = q.popupFields && layer.popupInfo ? layer.popupInfo : null;
    const popFields = pop && Array.isArray(pop.fieldInfos) ? pop.fieldInfos.filter(f => f && f.visible !== false && f.fieldName && !/^expression\//.test(f.fieldName))
      .map(f => ({ name: f.fieldName, label: f.label || fieldOf(f.fieldName).alias || f.fieldName })) : null;
    const titleOf = pop && typeof pop.title === "string" && pop.title ? pop.title : q.title;
    const title = attrs => X.queryTitle(titleOf, attrs) || String((attrs[info.displayField] ?? attrs[q.fields[0]] ?? "") || "") || t("Record {0}", attrs[idField]);
    const resultFields = () => {
      const list = popFields || q.fields.map(n => ({ name: n, label: fieldOf(n).alias || n }));
      const titled = String(titleOf || "").replace(/[{}]/g, "").trim().toLowerCase();
      const rest = list.filter(f => f.name.toLowerCase() !== titled);
      return q.expand === null ? rest.slice(0, 3) : rest;
    };
    const chosenR = new Set(); // the results chosen where several may be (`resultSelectMode: Multiple`)
    // Data actions on the results (ADR-361 §5.35 step 50): a button after the count, once there are results — on the
    // result chosen, on those shown, and on all the query found.
    const daBtn = !EDITING() && X.dataActionsOf(state.model, w, q.use) ? actionsButton(w.id, w, async () => {
      if (where === null || !total) return [];
      const base = { layer, idField, use: q.use, name: q.name || D.stripTags(w.label || "") };
      const idsOf = list => list.filter(Boolean).map(ft => recordId(ft.attributes, idField)).filter(Boolean);
      const current = results.querySelector("[aria-current]");
      const picked = idsOf(q.multiple ? [...chosenR].sort((x, y) => x - y).map(x => shown[x]) : current ? [shown[Number(current.dataset.r)]] : []);
      const out = [];
      if (picked.length) out.push({ ...base, label: picked.length === 1 ? t("The result chosen") : tn("The {0} results chosen", picked.length), level: "selected", ids: picked });
      const loaded = idsOf(shown);
      if (loaded.length) out.push({ ...base, label: loaded.length === 1 ? t("The result shown") : tn("The {0} results shown", loaded.length), level: "loaded", ids: loaded });
      out.push({ ...base, label: total === 1 ? t("The one result") : tn("All {0} results", total), level: "all", where: joinWhere(layer.definitionExpression || "", where), params: { ...geo }, suggest: where });
      return out;
    }, q.name || D.stripTags(w.label || "") || t("Query")) : null;
    if (daBtn) { daBtn.classList.add("xbDaInline"); daBtn.hidden = true; says.after(daBtn); }
    const run = async () => {
      says.textContent = t("Searching…");
      // The query's own order (`sortOptions`), then the object id, so a page holds the same rows every time.
      const order = q.sort.length ? [...q.sort.map(s => `${s.field} ${s.order}`), idField].join(",") : idField;
      const body = await Dash.api(`${layer.url}/query`, { f: "json", where, outFields: "*", returnGeometry: true, outSR: 4326,
        orderByFields: order, resultOffset: page * size, resultRecordCount: size, ...geo });
      const feats = body.features || [];
      shown = lazy && page > 0 ? shown.concat(feats) : feats;
      if (!(lazy && page > 0)) { chosenR.clear(); chooseQueried(q, [], idField, layer); }
      const fieldsShown = resultFields();
      results.innerHTML = shown.map((ft, i) => {
        const a = ft.attributes || {};
        const val = n => { const k = Object.keys(a).find(x => x.toLowerCase() === n.toLowerCase()); return k === undefined ? "" : a[k] ?? ""; };
        const more = fieldsShown.map(f => `<span><span class="k" translate="no" dir="auto">${h(f.label)}</span> <span translate="no">${h(val(f.name))}</span></span>`).join("");
        const pressed = q.multiple ? ` aria-pressed="${chosenR.has(i)}"` : "";
        // Closed until asked (`resultExpandByDefault: false`): a button that opens the result's fields.
        const fields = !more ? "" : q.expand === false
          ? `<button type="button" class="xbQDetails" data-d="${i}" aria-expanded="false" aria-controls="${uid}-r${i}">${h(t("Show details"))}</button><span class="xbQMore" id="${uid}-r${i}" hidden>${more}</span>`
          : `<span class="xbQMore">${more}</span>`;
        return `<li><button type="button" data-r="${i}"${pressed} translate="no">${h(title(a))}</button>${fields}</li>`;
      }).join("");
      exportBtn && (exportBtn.hidden = !total);
      if (daBtn) daBtn.hidden = !total;
      results.hidden = !shown.length;
      const pages = Math.ceil(total / size);
      pager.hidden = total <= size;
      pager.querySelector('[data-page="-1"]').hidden = lazy;
      pager.querySelector('[data-page="-1"]').disabled = page === 0;
      pager.querySelector('[data-page="1"]').disabled = page >= pages - 1;
      pager.querySelector(".xbQAt").textContent = lazy ? "" : t("Page {0} of {1}", page + 1, pages);
      const first = lazy ? 1 : page * size + 1, last = lazy ? shown.length : page * size + feats.length;
      says.textContent = !total ? t("No results.") : total <= size ? t(total === 1 ? "One result." : "Results: {0}.", total) : t("Showing {0}–{1} of {2} results.", first, last, total);
      // Shown on the maps unless the widget's messages leave showing out (`showOnMap`, format §6).
      await outline(q, !msgs.set || msgs.set.show ? shown.map(ft => ft.geometry).filter(Boolean) : []);
    };
    form.addEventListener("submit", async e => {
      e.preventDefault();
      // A number or a day the browser could not read is empty to the script: said, not run as "no bound" (3.3.1).
      for (const el of form.querySelectorAll("[aria-invalid]")) el.removeAttribute("aria-invalid");
      const wrong = askProblem(form);
      if (wrong) { says.textContent = wrong.message; wrong.el.focus(); return; }
      const bad = [...form.querySelectorAll("input")].find(el => el.validity && el.validity.badInput);
      if (bad) {
        bad.setAttribute("aria-invalid", "true");
        says.textContent = t(/^date/.test(bad.type) ? "Enter a date in {0}." : "Enter a number in {0}.", tw(bad.dataset.name || ""));
        bad.focus();
        return;
      }
      const bufIn = form.querySelector(".xbQBuf");
      const whereNow = sp ? (form.querySelector(`input[name="${uid}-where"]:checked`) || {}).value || "" : "";
      const relBuf = form.querySelector(".xbQRelBuf");
      if (relBuf && whereNow === "related" && relBuf.value.trim() !== "" && !(distanceOf(relBuf) >= 0)) {
        relBuf.setAttribute("aria-invalid", "true");
        says.textContent = t("Enter a distance of 0 or more.");
        relBuf.focus();
        return;
      }
      if (bufIn && whereNow === "shape" && bufIn.value.trim() !== "" && !(distanceOf(bufIn) >= 0)) {
        bufIn.setAttribute("aria-invalid", "true");
        says.textContent = t("Enter a distance of 0 or more.");
        bufIn.focus();
        return;
      }
      for (const from of form.querySelectorAll('[data-end="from"]')) {
        const to = form.querySelector(`[data-ask="${from.dataset.ask}"][data-end="to"]`);
        const read = el => "number" in el.dataset ? Number(numberOf(el)) : el.value;
        const a = read(from), b = to && read(to);
        if (from.value !== "" && to && to.value !== "" && a > b) {
          from.setAttribute("aria-invalid", "true");
          says.textContent = t("From is after To in {0}.", from.dataset.name || "");
          from.focus();
          return;
        }
      }
      let sql;
      try { sql = X.querySql(q, answers()); }
      catch (err) { says.textContent = t("The query could not be run: {0}", err.message); return; }
      geo = await spatialParams();
      if (geo.missing) {
        says.textContent = t("Draw a shape on the map first, or choose Anywhere.");
        form.querySelector("[data-shape]")?.focus();
        geo = {};
        return;
      }
      if (geo.noMap) { says.textContent = t("There is no map to take the area from."); geo = {}; return; }
      if (geo.noSelection) { says.textContent = tn("Nothing is selected in {0} yet: select there first.", geo.noSelection); geo = {}; return; }
      // An empty distance searches inside the shape only, and says so (ux review 3 of step 10).
      const bufNow = form.querySelector(".xbQBuf");
      if (bufNow && geo.geometry && !bufNow.closest(".xbQShape").hidden && bufNow.value.trim() === "" && shapeSays) shapeSays.textContent = t("No distance: searching inside the shape only.");
      where = joinWhere(layer.definitionExpression || "", outputWhere(q.use), sql);
      page = 0;
      try {
        const count = await Dash.api(`${layer.url}/query`, { f: "json", where, returnCountOnly: true, ...geo });
        total = Number(count.count) || 0;
        await run();
        // Its results are its output (step 51): by the condition, or where a shape limits them by their ids.
        if (q.output && X.outputReaders(state.model, q.output).length) {
          let outWhere = where;
          if (geo && geo.geometry) {
            try {
              const ids = await Dash.api(`${layer.url}/query`, { f: "json", where, returnIdsOnly: true, ...geo });
              outWhere = idsWhere(ids.objectIdFieldName || idField, (ids.objectIds || []).slice(0, 10000));
            } catch { outWhere = "1=0"; }
          }
          await publishOutput(q.output, outWhere);
        }
        // The results' own message: zoom or pan the maps to what was found.
        const found = shown.map(ft => ft.geometry).filter(Boolean);
        if (msgs.set && found.length && (msgs.set.zoom || msgs.set.pan)) {
          for (const ctx of await queryMaps(q)) { if (msgs.set.zoom) ctx.zoom(found); else ctx.pan(found); }
        }
      } catch (err) { says.textContent = t("The query could not be run: {0}", err.message); }
    });
    form.addEventListener("reset", () => {
      // After the form's own reset has emptied the controls.
      setTimeout(() => { fillAsks(form, q.asks, opening); if (q.asks.some(a => a.cascade)) recascade(form, q.asks, uid, fieldOf, distinct); }, 0);
      where = null; total = 0; shown = []; geo = {};
      if (sp) { clearShape(); const box = form.querySelector(".xbQShape"); if (box) box.hidden = true; const relBox = form.querySelector(".xbQRelated"); if (relBox) relBox.hidden = true; }
      results.innerHTML = ""; results.hidden = true; pager.hidden = true;
      if (exportBtn) exportBtn.hidden = true;
      if (daBtn) daBtn.hidden = true;
      says.textContent = t("Cleared.");
      clearQueried(q);
    });
    pager.addEventListener("click", async e => {
      const b = e.target.closest("[data-page]");
      if (!b || b.disabled || where === null) return;
      page += Number(b.dataset.page);
      try { await run(); } catch (err) { says.textContent = t("The query could not be run: {0}", err.message); }
      // The first new result has the focus after Show more; the list's first after a page turn.
      const at = lazy ? results.querySelector(`[data-r="${page * size}"]`) : results.querySelector("[data-r]");
      (at || b).focus();
    });
    results.addEventListener("click", async e => {
      const d = e.target.closest("[data-d]");
      if (d) {
        const box = document.getElementById(d.getAttribute("aria-controls"));
        const open = d.getAttribute("aria-expanded") !== "true";
        d.setAttribute("aria-expanded", String(open));
        d.textContent = t(open ? "Hide details" : "Show details");
        if (box) box.hidden = !open;
        return;
      }
      const b = e.target.closest("[data-r]");
      if (!b) return;
      const i = Number(b.dataset.r);
      const g = shown[i] && shown[i].geometry;
      let gs = g ? [g] : [];
      if (q.multiple) {
        // Several may be chosen: a result is a switch, and the maps go to all that are chosen.
        if (chosenR.has(i)) chosenR.delete(i); else chosenR.add(i);
        b.setAttribute("aria-pressed", String(chosenR.has(i)));
        says.textContent = tn(chosenR.size === 1 ? "One result chosen." : "{0} results chosen.", chosenR.size);
        gs = [...chosenR].map(x => shown[x] && shown[x].geometry).filter(Boolean);
      } else {
        for (const was of results.querySelectorAll("[aria-current]")) was.removeAttribute("aria-current");
        b.setAttribute("aria-current", "true");
      }
      // The chosen results are the layer's selection: drawn on its maps and shared with every table and list reading
      // it, as Select's are (ux review 21: choosing several changed nothing a reader could see).
      const chosenNow = q.multiple ? [...chosenR].sort((x, y) => x - y) : [i];
      await chooseQueried(q, chosenNow.map(x => shown[x]).filter(Boolean), idField, layer);
      if (!g || (q.multiple && !chosenR.has(i))) return;
      const pick = msgs.pick || { zoom: true, flash: true };
      for (const ctx of await queryMaps(q)) {
        if (pick.zoom) ctx.zoom(gs); else if (pick.pan) ctx.pan(gs);
        if (pick.flash) ctx.flash([g]);
      }
    });
    // Download (`allowExport`): every result as a CSV file, the fields the results show, up to 2,000 rows.
    exportBtn && exportBtn.addEventListener("click", async () => {
      if (where === null) return;
      const cols = [{ name: idField, label: idField }, ...resultFields().filter(f => f.name.toLowerCase() !== idField.toLowerCase())];
      let feats = [];
      try {
        const body = await Dash.api(`${layer.url}/query`, { f: "json", where, outFields: "*", returnGeometry: false, resultRecordCount: 2000, ...geo });
        feats = (body && body.features) || [];
      } catch (err) { says.textContent = t("The query could not be run: {0}", failure(err)); return; }
      const cell = v => { const s = v === null || v === undefined ? "" : String(v); return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
      const rowsCsv = [cols.map(c => cell(c.label)).join(","), ...feats.map(f => { const a = f.attributes || {}; return cols.map(c => {
        const k = Object.keys(a).find(x => x.toLowerCase() === c.name.toLowerCase()); return cell(k === undefined ? "" : a[k]); }).join(","); })];
      const blob = new Blob(["\uFEFF" + rowsCsv.join("\r\n")], { type: "text/csv;charset=utf-8" });
      const link = document.createElement("a");
      link.href = URL.createObjectURL(blob);
      link.download = `${(q.name || "query").replace(/[^\p{L}\p{N}_-]+/gu, "_")}.csv`;
      document.body.appendChild(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(link.href), 4000);
      says.textContent = tn(feats.length === 1 ? "One result downloaded." : "{0} results downloaded.", feats.length);
    });
  }

  /** The maps drawn here that show a query's layer. */
  async function queryMaps(q) {
    const out = [];
    for (const target of X.layerTargets(state.model, q.use)) {
      const mapId = String(target.targetId).split("#")[0];
      const m = state.model.widgets[mapId];
      if (!m || X.kindOf(m.uri) !== "arcgis/arcgis-map" || !(await whenMap(mapId))) continue;
      const ctx = await Dash.state.maps.get(mapId);
      if (ctx) out.push(ctx);
    }
    return out;
  }

  /** The scenes drawn here that show a query's layer (step 93 part three). */
  async function queryScenes(q) {
    const out = [];
    for (const id of X.sceneTargets(state.model, q.use)) { const view = await sceneOf(id); if (view && !out.includes(view)) out.push(view); }
    return out;
  }

  /** What a query found, outlined on its maps; a new answer replaces the last. */
  async function outline(q, geometries) {
    for (const view of await queryScenes(q)) await sceneShapes(view, "xbQueried", geometries, [122, 63, 242]);
    for (const ctx of await queryMaps(q)) {
      if (!ctx.xbQueried) {
        ctx.xbQueried = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 59, style: new ol.style.Style({
          image: new ol.style.Circle({ radius: 8, stroke: new ol.style.Stroke({ color: "#7a3ff2", width: 3 }) }),
          stroke: new ol.style.Stroke({ color: "#7a3ff2", width: 3 }), fill: new ol.style.Fill({ color: "rgba(122,63,242,.12)" }) }) });
        ctx.map.addLayer(ctx.xbQueried);
      }
      const src = ctx.xbQueried.getSource();
      src.clear();
      if (geometries.length) src.addFeatures(ctx.geometriesToExtent(geometries).features);
    }
  }
  const clearQueried = q => { outline(q, []); chooseQueried(q, [], "", null); publishOutput(q.output, ""); };

  /**
   * A producer's last result as its output (ADR-361 §5.35 step 51): what the widgets reading the output show, as a
   * condition on the layer it came from; nothing (`1=0`) when it has none. Only where something reads it.
   */
  async function publishOutput(out, where) {
    if (!out || !X.outputReaders(state.model, out).length) return;
    await Dash.select(`xbo:${out}`, { where: where || "1=0" }, [], { quiet: true, act: false });
    if (urlOutputs.has(out)) await urlOutputChosen(out, where);
  }
  /** The records of a list of ids, as a condition. */
  const idsWhere = (idField, ids) => (ids.length ? `${idField} IN (${ids.map(v => (typeof v === "number" || /^-?\d+$/.test(String(v)) ? String(v) : `'${String(v).replace(/'/g, "''")}'`)).join(",")})` : "1=0");
  /** What an output holds now, as a condition on its layer; "" where the use reads no output (step 51). */
  const outputWhere = use => {
    const out = X.outputOf(state.model, use);
    if (!out) return "";
    const sel = Dash.state.selections[`xbo:${out}`];
    return (sel && sel.where) || "1=0";
  };

  /**
   * The results chosen in a query, as the selection of its layer: outlined apart from the rest on the query's maps, and
   * handed to the tables and lists that read the layer as their own selection (format §5.4). None chosen clears both.
   */
  async function chooseQueried(q, feats, idField, layer) {
    const geometries = feats.map(f => f.geometry).filter(Boolean);
    for (const view of await queryScenes(q)) await sceneShapes(view, "xbQChosen", geometries, [0, 183, 255], { fill: 0.3 });
    for (const ctx of await queryMaps(q)) {
      if (!ctx.xbQChosen) {
        ctx.xbQChosen = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 61, style: new ol.style.Style({
          image: new ol.style.Circle({ radius: 9, fill: new ol.style.Fill({ color: selectionTint(ctx).fill }), stroke: new ol.style.Stroke({ color: selectionTint(ctx).stroke, width: 3 }) }),
          stroke: new ol.style.Stroke({ color: selectionTint(ctx).stroke, width: 4 }), fill: new ol.style.Fill({ color: selectionTint(ctx).fill }) }) });
        ctx.map.addLayer(ctx.xbQChosen);
      }
      const src = ctx.xbQChosen.getSource();
      src.clear();
      if (geometries.length) src.addFeatures(ctx.geometriesToExtent(geometries).features);
    }
    const s = X.layerSource(state.model, q.use);
    if (!s || s.itemId === undefined || s.layerId === undefined || typeof Dash.select !== "function") return;
    const ids = feats.map(f => {
      const a = f.attributes || {};
      const k = Object.keys(a).find(x => x.toLowerCase() === String(idField).toLowerCase());
      return k === undefined ? undefined : a[k];
    }).filter(v => v !== undefined && v !== null);
    const label = (layer && ((layer.info && layer.info.name) || layer.title)) || "";
    for (const id of X.layerReaders(state.model, s.itemId, s.layerId)) {
      try { await Dash.select(id, ids.length ? { objectIds: ids, idField, geometries, label } : null, geometries, { quiet: true, act: false }); }
      catch { /* a table that cannot take the selection keeps its own */ }
    }
  }

  /** A Filter widget's answers to what its filters ask, by filter index then clause key; empty when the page opens. */
  function filterAnswers(w) {
    if (!state.filterAnswers) state.filterAnswers = new Map();
    if (!state.filterAnswers.has(w.id)) state.filterAnswers.set(w.id, {});
    return state.filterAnswers.get(w.id);
  }

  /** The filters of a Filter widget that are on: at first those set to be on when the experience opens. */
  function filtersOn(w) {
    if (!state.filterOn.has(w.id)) state.filterOn.set(w.id, new Set(X.filterItems(w).filter(f => f.auto).map(f => f.index)));
    return state.filterOn.get(w.id);
  }

  /** Every Filter widget's selections, given to the dashboard runtime before anything is drawn, so nothing draws twice. */
  function presetFilters() {
    // A Filter widget's `filters` in the address (step 87), once: each item named is turned on, its asking clauses
    // answered by their place among them. An item the widget does not have is left out.
    if (state.url && !state.urlFiltersSet) {
      state.urlFiltersSet = true;
      for (const [id, p] of Object.entries(state.url.widgets)) {
        const w = state.model.widgets[id];
        if (!w || X.kindOf(w.uri) !== "common/filter" || !p.filters) continue;
        const items = X.filterItems(w);
        for (const u of p.filters) {
          const f = items.find(x => x.name.trim() === u.name);
          if (!f) continue;
          filtersOn(w).add(f.index);
          const answers = filterAnswers(w);
          for (const c of u.clauses) {
            const a = f.asks[c.index];
            if (!a) continue;
            (answers[f.index] = answers[f.index] || {})[a.key] = c.values.length === 1 && !/MULTI|CHECK/i.test(a.editor) ? c.values[0] : c.values;
          }
        }
      }
    }
    for (const w of Object.values(state.model.widgets)) {
      if (!w || X.kindOf(w.uri) !== "common/filter") continue;
      for (const s of X.filterSources(state.model, w).values()) {
        const where = X.filterWhere(w, s, filtersOn(w), filterAnswers(w));
        if (where) Dash.state.selections[s.id] = { where };
      }
    }
    // The address's `data_filter` (step 82), each on the layer it names, as long as the page is open.
    for (const [sid, f] of state.dash && state.dash.filters ? state.dash.filters : []) if (/^xbu:/.test(sid) && f.where) Dash.state.selections[sid] = { where: f.where };
    // A Query's or a Near Me's output holds nothing until its producer runs (step 51): what reads it is empty.
    for (const out of X.outputSources(state.model).keys()) if (X.outputReaders(state.model, out).length) Dash.state.selections[`xbo:${out}`] = { where: "1=0" };
    // A Date Filter's opening days filter from the start, on Apply or not: Apply waits for the reader's own changes.
    for (const w of Object.values(state.model.widgets)) {
      if (!w || X.kindOf(w.uri) !== "common/date-filter") continue;
      const o = X.dateFilterOptions(w);
      for (const l of X.dateFilterLayers(w)) {
        let where = "";
        try { where = X.dateWhere(l, o.from, o.range ? o.to : undefined); } catch { where = ""; }
        if (where) Dash.state.selections[`xbd:${w.id}:${l.ds}`] = { where };
      }
    }
  }

  /**
   * A Filter widget's switches changed: each of its layers' sources selects again, and what reads them is drawn again.
   * Answers what is left to say — how many records each layer now shows of how many, or that nothing matches — as a
   * sentence to follow the change's own (fourth ux review); empty when the counts could not be had.
   */
  async function applyFilters(w) {
    const parts = [];
    for (const s of X.filterSources(state.model, w).values()) {
      let where = "";
      try { where = X.filterWhere(w, s, filtersOn(w), filterAnswers(w)); } catch { where = ""; }
      let layer = null, shown = null, all = null;
      if (where) {
        // The condition is asked of the layer before it is applied: one the server refuses left every table reading
        // the layer empty, said as "no data" (ux review 21). Refused, the layer keeps what it showed and the reader
        // is told why.
        try {
          layer = await Dash.layerFor(X.layerSource(state.model, s.use));
          const base = layer.definitionExpression || "";
          [shown, all] = await Promise.all([
            Dash.api(`${layer.url}/query`, { f: "json", where: base ? `(${base}) AND (${where})` : where, returnCountOnly: true }),
            Dash.api(`${layer.url}/query`, { f: "json", where: base || "1=1", returnCountOnly: true })]);
        } catch (e) {
          if (!layer) { shown = all = null; }
          else {
            const name = (layer.info && layer.info.name) || "";
            throw new Error(tn("The server could not filter {0}: {1} What was shown before is still shown.", name, failure(e)));
          }
        }
      }
      await Dash.select(s.id, where ? { where } : null, [], { quiet: true });
      // Only a layer something filters is counted: the others show all they had.
      if (!where || !layer) continue;
      const n = Number(shown && shown.count), of = Number(all && all.count);
      if (!Number.isFinite(n) || !Number.isFinite(of)) continue;
      const name = (layer.info && layer.info.name) || "";
      parts.push(n === 0 ? tn("No record of {0} matches.", name) : tn("{0} of {1} records of {2} shown.", n.toLocaleString(document.documentElement.lang || undefined), of.toLocaleString(document.documentElement.lang || undefined), name));
    }
    return parts.length ? " " + parts.join(" ") : "";
  }

  /**
   * applyFilters for a Filter widget's own group: what is left to say, or null when the server refused a condition —
   * then the reason is shown at the top of the group and said, and the caller says nothing more (ux review 21).
   */
  async function filtersApplied(w, group) {
    let bad = group.querySelector(":scope > .xbFilterBad");
    try {
      const left = await applyFilters(w);
      if (bad) bad.remove();
      return left;
    } catch (e) {
      if (!bad) { bad = document.createElement("p"); bad.className = "xbFilterBad"; group.prepend(bad); }
      bad.textContent = e.message;
      heard(e.message);
      return null;
    }
  }

  /**
   * A Select widget (ADR-361 §5.12): the layers of the map it follows, each with how many of its features are selected;
   * a rectangle drawn on the map, or the map's view, selects what is in it. The selection is outlined on the map and
   * shared with every table and list reading the same layer, which shows it as its own and does what its own selection
   * does (§5.10). Every layer of the map is selectable unless the widget's `mapInfo` says otherwise (INFERRED (o)).
   */
  DRAW["common/select"] = (w, frame) => {
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    const sceneData = X.selectData(state.model, w);
    if (!sceneData && isScene(mapId)) return sceneWidget("select", w, frame);
    const data = X.selectData(state.model, w);
    if (data) return selectNoMap(w, frame, data);
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "common/select");
    const label = D.stripTags(w.label || "") || t("Select");
    const wrap = document.createElement("div");
    wrap.className = "xbSelect";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    // The drawing tools the widget offers (`interactiveTools.tools`), each a button that holds the map until pressed
    // again or Escape; then what the view holds, without drawing, and Clear (§5.35 step 8).
    const o = X.selectOptions(state.model, w);
    const TOOL = { rectangle: "Select by rectangle", polygon: "Select by polygon", circle: "Select by circle", polyline: "Select by line", point: "Select by point" };
    // The drawing toggles are one labelled group, the one-shot actions another (ux review of step 8).
    wrap.innerHTML = `<div class="xbSelectTools"><div class="xbSelectDraws" role="group" aria-label="${h(t("Draw to select"))}">
        ${o.tools.map(k => `<button type="button" class="${k === "rectangle" ? "xbSelectBox " : ""}xbSelectDraw" data-tool="${k}" aria-pressed="false" aria-keyshortcuts="Escape">${h(t(TOOL[k]))}</button>`).join("")}</div>
        <button type="button" class="xbSelectView">${h(t("Select what is in view"))}</button>
        <button type="button" class="xbSelectClear" disabled>${h(t("Clear selection"))}</button></div>
      <ul class="xbSelectLayers"><li>${h(t("Waiting for the map…"))}</li></ul>
      <p class="xbSelectSays" aria-live="polite"></p>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbSelectLayers").innerHTML = `<li>${h(t("The map this widget follows is not drawn here."))}</li>`; return; }
      selectTool(w, ctx, wrap);
    });
  };

  /**
   * A Print (ADR-361 §5.24, format §5.15): a title, a layout and a file format, and Print sends what the map it follows
   * shows — its extent, the layers switched on with the conditions they are drawn with, and the basemap in use — to
   * this server's print service. Each print is listed as a link to its file, newest first.
   */
  /** Why a request failed, in words a reader can act on: the browser's own "Failed to fetch" is neither (eleventh ux review). */
  const failure = e => (e instanceof TypeError ? t("The server could not be reached. Check the connection and try again.") : (e && e.message) || String(e));

  /**
   * An image service layer for a print (ADR-361 step 98): as `ArcGISImageServiceLayer`, with the raster function and the
   * mosaic rule the page draws it with — a Processing Template chosen, an image shown alone — read from its parameters.
   */
  function imagePrinted(id, title, url, opacity, params) {
    const rule = text => { try { const v = JSON.parse(text || "null"); return v && typeof v === "object" ? v : null; } catch { return null; } };
    const rendering = rule(params && params.RENDERINGRULE), mosaic = rule(params && params.MOSAICRULE);
    return { id, title, url, opacity, layerType: "ArcGISImageServiceLayer", ...(rendering ? { renderingRule: rendering } : {}), ...(mosaic ? { mosaicRule: mosaic } : {}) };
  }

  DRAW["common/print"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("print", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "common/print");
    const o = X.printOptions(w);
    const uid = `xbP-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const wrap = document.createElement("form");
    wrap.className = "xbPrint";
    wrap.noValidate = true;
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Print"));
    const fmtName = f => ({ pdf: "PDF", png32: "PNG (32-bit)", png8: "PNG (8-bit)", jpg: "JPG" })[f] || f;
    // The server's own layouts are said in the reader's language; an author's template keeps the name it was given.
    const layoutName = tp => (tp.own ? tp.label : t(tp.label));
    wrap.innerHTML = `<label for="${uid}-t">${h(t("Title"))}</label><input type="text" id="${uid}-t" class="xbPTitle" dir="auto" maxlength="200">
      <label for="${uid}-l">${h(t("Layout"))}</label><select id="${uid}-l" class="xbPLayout">${o.templates.map((tp, i) =>
        `<option value="${i}" dir="auto" translate="${tp.own ? "no" : "yes"}">${h(layoutName(tp))}</option>`).join("")}</select>
      <label for="${uid}-f">${h(t("File format"))}</label><select id="${uid}-f" class="xbPFormat">${o.formats.map(f =>
        `<option value="${f}"${f === o.format ? " selected" : ""}>${h(t(fmtName(f)))}</option>`).join("")}</select>
      <details class="xbPMore" hidden><summary>${h(t("More options"))}</summary><div class="xbPMoreBody"></div></details>
      <div class="xbPActions"><button type="submit" class="xbPGo">${h(t("Print"))}</button></div>
      <p class="xbPSays" role="status" aria-live="polite"></p>
      <h3 class="xbPHead" hidden>${h(t("Printed files"))}</h3><ul class="xbPResults" hidden></ul>
      <button type="button" class="xbPClear" hidden>${h(t("Clear printed files"))}</button>`;
    frame.appendChild(wrap);
    const title = wrap.querySelector(".xbPTitle"), says = wrap.querySelector(".xbPSays"), go = wrap.querySelector(".xbPGo");
    title.value = o.title;
    // The settings the chosen template lets the reader change (format §5.15, §5.35 group 2), drawn again when the
    // layout changes; a template that offers none shows no More options.
    const more = wrap.querySelector(".xbPMore"), moreBody = wrap.querySelector(".xbPMoreBody");
    const unitNames = { Miles: "Miles", Kilometers: "Kilometers", Meters: "Meters", Feet: "Feet" };
    const extentNames = { "CURRENT MAP EXTENT": "The map's current area", "CURRENT MAP SCALE": "The map's current scale", "SET MAP SCALE": "A scale I set" };
    const field = (key, label, input) => `<div class="xbPRow"><label for="${uid}-${key}">${h(t(label))}</label>${input}</div>`;
    // What the reader typed or chose, by setting: a layout chosen again keeps it where the new layout has the setting
    // too, rather than the template's value (fifth ux review).
    const typed = {};
    const drawMore = () => {
      const tp = o.templates[Number(wrap.querySelector(".xbPLayout").value)] || o.templates[0];
      const op = tp.options || {};
      // A map alone has no page to put an author, a copyright, a legend or a scale bar on (fifth ux review).
      const page = tp.layout !== "MAP_ONLY";
      const rows = [];
      if (op.author && page) rows.push(field("au", "Author", `<input type="text" id="${uid}-au" data-p="author" dir="auto" maxlength="200" value="${h(op.authorText)}">`));
      if (op.copyright && page) rows.push(field("co", "Copyright", `<input type="text" id="${uid}-co" data-p="copyright" dir="auto" maxlength="200" value="${h(op.copyrightText)}">`));
      // The layout's own named texts — a subtitle, notes — each labelled with the name the author gave it (step 59).
      if (page) (op.texts || []).forEach((x, i) => rows.push(`<div class="xbPRow"><label for="${uid}-ct${i}"><span translate="no" dir="auto">${h(x.name)}</span></label>`
        + `<input type="text" id="${uid}-ct${i}" data-p="ct:${h(x.name)}" dir="auto" maxlength="200" value="${h(x.value)}"></div>`));
      if (op.legend && page) rows.push(`<div class="xbPRow xbPCheck"><input type="checkbox" id="${uid}-lg" data-p="legend"${op.legendOn ? " checked" : ""}><label for="${uid}-lg">${h(t("Include the legend"))}</label></div>`);
      if (op.north && page) rows.push(`<div class="xbPRow xbPCheck"><input type="checkbox" id="${uid}-na" data-p="north"${op.northOn ? " checked" : ""}><label for="${uid}-na">${h(t("Include a north arrow"))}</label></div>`);
      if (op.unit && page) rows.push(field("un", "Scale bar units", `<select id="${uid}-un" data-p="unit">${Object.keys(unitNames).map(u => `<option value="${u}"${u === op.unitValue ? " selected" : ""}>${h(t(unitNames[u]))}</option>`).join("")}</select>`));
      if (op.extent) {
        rows.push(field("ex", "What to print", `<select id="${uid}-ex" data-p="extent">${Object.keys(extentNames).map(x => `<option value="${x}"${x === op.extentType ? " selected" : ""}>${h(t(extentNames[x]))}</option>`).join("")}</select>`));
        rows.push(`<div class="xbPRow xbPScale"${op.extentType === "SET MAP SCALE" ? "" : " hidden"}><label for="${uid}-sc">${h(t("Scale 1:"))}</label><input type="text"${NUMBER_ATTRS} id="${uid}-sc" data-p="scale" value="${h(op.scale ? localNumber(op.scale) : "")}" data-name="${h(t("Scale 1:"))}"></div>`);
      }
      if (op.quality) rows.push(field("dp", "Quality (DPI)", `<input type="number" id="${uid}-dp" data-p="dpi" min="48" max="300" step="1" inputmode="numeric" value="${op.dpi}" data-name="${h(t("Quality (DPI)"))}">`));
      if (op.size && tp.layout === "MAP_ONLY") {
        rows.push(field("wd", "Width (pixels)", `<input type="number" id="${uid}-wd" data-p="width" min="50" max="4000" step="1" inputmode="numeric" value="${op.width}" data-name="${h(t("Width (pixels)"))}">`));
        rows.push(field("ht", "Height (pixels)", `<input type="number" id="${uid}-ht" data-p="height" min="50" max="4000" step="1" inputmode="numeric" value="${op.height}" data-name="${h(t("Height (pixels)"))}">`));
      }
      if (op.sr) rows.push(field("sr", "Spatial reference (WKID)", `<input type="number" id="${uid}-sr" data-p="wkid" min="1" step="1" inputmode="numeric" value="${op.wkid}" data-name="${h(t("Spatial reference (WKID)"))}">`));
      moreBody.innerHTML = rows.join("");
      for (const el of moreBody.querySelectorAll("[data-p]")) {
        if (!(el.dataset.p in typed)) continue;
        if (el.type === "checkbox") el.checked = typed[el.dataset.p]; else el.value = typed[el.dataset.p];
      }
      const ex = moreBody.querySelector('[data-p="extent"]');
      if (ex) moreBody.querySelector(".xbPScale").hidden = ex.value !== "SET MAP SCALE";
      more.hidden = !rows.length;
    };
    const keep = e => { const el = e.target; if (el.dataset && el.dataset.p) typed[el.dataset.p] = el.type === "checkbox" ? el.checked : el.value; };
    moreBody.addEventListener("input", keep);
    moreBody.addEventListener("change", keep);
    // A setting refused says why under itself, and the field points to it (fifth ux review); fixed, both go.
    let refused = "";
    const unrefuse = el => {
      el.removeAttribute("aria-invalid");
      el.removeAttribute("aria-describedby");
      el.closest(".xbPRow")?.querySelector(".xbFieldError")?.remove();
      if (refused && says.textContent === refused) says.textContent = "";
    };
    const refuse = (el, text) => {
      el.setAttribute("aria-invalid", "true");
      const row = el.closest(".xbPRow");
      let note = row.querySelector(".xbFieldError");
      if (!note) { note = document.createElement("p"); note.className = "xbFieldError"; note.id = `${el.id}-e`; row.appendChild(note); }
      note.textContent = text;
      el.setAttribute("aria-describedby", note.id);
      refused = text;
    };
    drawMore();
    wrap.querySelector(".xbPLayout").addEventListener("change", drawMore);
    moreBody.addEventListener("change", e => {
      if (e.target.dataset.p === "extent") moreBody.querySelector(".xbPScale").hidden = e.target.value !== "SET MAP SCALE";
    });
    moreBody.addEventListener("input", e => { if (e.target.getAttribute("aria-invalid") && e.target.value !== "" && e.target.checkValidity()) unrefuse(e.target); });
    /** The reader's settings, or the first one that is not a number in its range, which is marked and said. */
    const settings = () => {
      const out = {};
      for (const el of moreBody.querySelectorAll("[data-p]")) {
        if (el.closest("[hidden]")) continue;
        if (el.type === "checkbox") { out[el.dataset.p] = el.checked; continue; }
        // The scale as the reader writes a number: "25.000" in Turkish is twenty-five thousand (ux review 21's rule).
        if (el.dataset.p === "scale") {
          const n = distanceOf(el);
          if (String(el.value).trim() === "" || !(n >= 1) || !Number.isInteger(n)) {
            const example = Number(25000).toLocaleString(document.documentElement.lang || undefined);
            const text = n >= 1 ? tn("Enter a whole number for the scale, for example {0}.", example) : tn("Enter a scale of 1 or more, for example {0}.", example);
            refuse(el, text);
            more.open = true;
            el.focus();
            return { bad: text };
          }
          out.scale = n;
          continue;
        }
        if (el.type === "number") {
          const n = Number(el.value);
          if (el.value === "" || el.validity.badInput || !el.checkValidity() || !Number.isFinite(n)) {
            const num = v => Number(v).toLocaleString(document.documentElement.lang || undefined);
            // Said for what the setting is where it has no upper bound; a range where it has one (fifth ux review).
            const text = el.dataset.p === "scale" ? tn("Enter a scale of 1 or more, for example {0}.", num(25000))
              : el.dataset.p === "wkid" ? tn("Enter the number of a spatial reference, for example {0}.", "4326")
                : tn("Enter a number from {0} to {1} in {2}.", num(el.min || 1), num(el.max), tw(el.dataset.name || ""));
            refuse(el, text);
            more.open = true;
            el.focus();
            return { bad: text };
          }
          out[el.dataset.p] = n;
          continue;
        }
        out[el.dataset.p] = el.value.trim();
      }
      return out;
    };
    let busy = false;
    wrap.querySelector(".xbPClear").addEventListener("click", () => {
      wrap.querySelector(".xbPResults").replaceChildren();
      for (const el of wrap.querySelectorAll(".xbPResults, .xbPHead, .xbPClear")) el.hidden = true;
      go.focus();
      says.textContent = t("Printed files cleared.");
    });
    wrap.addEventListener("submit", async e => {
      e.preventDefault();
      if (busy) return;
      const set = settings();
      if (set.bad) { says.textContent = set.bad; return; }
      const ok = await whenMap(mapId);
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx || !ctx.map.getSize()) { says.textContent = t("The map this widget follows is not drawn here."); return; }
      busy = true;
      go.setAttribute("aria-disabled", "true");
      says.textContent = t("Printing…");
      const tp = o.templates[Number(wrap.querySelector(".xbPLayout").value)] || o.templates[0];
      const format = wrap.querySelector(".xbPFormat").value;
      const name = title.value.trim();
      try {
        const size = ctx.map.getSize();
        const conditions = D.mapLayerConditions(Dash.state.model, mapId, Dash.state.selections, { wiring: Dash.state.wiring }) || {};
        // An image layer as the page draws it: with the raster function and the images its widgets chose (step 98).
        const layers = [...ctx.layers.values()].filter(l => l.layer && l.layer.getVisible() && l.url).map(l => l.image
          ? imagePrinted(l.op.id, l.op.title, l.url, l.layer.getOpacity(), l.image.getParams())
          : ({ id: l.op.id, title: l.op.title, url: l.url, opacity: l.layer.getOpacity(),
            where: D.and((l.op.layerDefinition || {}).definitionExpression || "", conditions[l.op.id] || ""),
            drawingInfo: (l.op.layerDefinition || {}).drawingInfo }));
        // And the images an explorer added to the map for the visit, above them.
        for (const x of ctx.listed || []) if (typeof x.print === "function" && x.getVisible()) layers.push(x.print());
        // What to print: the map's area, the map's scale around its centre, or a scale the reader set (`printExtentType`).
        const view = ctx.map.getView();
        const scaleNow = () => view.getResolution() * ol.proj.getPointResolution(view.getProjection(), 1, view.getCenter()) * view.getProjection().getMetersPerUnit() * 39.37 * 96;
        const scale = set.extent === "SET MAP SCALE" ? set.scale : set.extent === "CURRENT MAP SCALE" ? Math.round(scaleNow()) : 0;
        const json = X.printWebMap({ extent: view.calculateExtent(size), wkid: 102100, layers, dpi: set.dpi || o.dpi,
          baseMap: ctx.baseMap || (ctx.webmap && ctx.webmap.baseMap), title: name,
          width: set.width || size[0], height: set.height || size[1], author: set.author, copyright: set.copyright,
          unit: set.unit, legend: set.legend, north: set.north, scale, outWkid: set.wkid,
          overrides: tp.layout === "MAP_ONLY" ? null : (tp.options || {}).overrides,
          texts: tp.layout === "MAP_ONLY" ? [] : ((tp.options || {}).texts || []).map(x => ({ name: x.name, value: `ct:${x.name}` in set ? set[`ct:${x.name}`] : x.value })) });
        const body = await Dash.api(`${location.origin}/rest/services/Utilities/PrintingTools/GPServer/Export%20Web%20Map%20Task/execute`,
          { f: "json", Web_Map_as_JSON: JSON.stringify(json), Format: format.toUpperCase(), Layout_Template: tp.layout });
        const out = (Array.isArray(body && body.results) ? body.results : []).find(r => r && /^output_file$/i.test(r.paramName));
        const url = out && out.value && out.value.url;
        if (!url) throw new Error((body && body.error && body.error.message) || t("the print service returned no file"));
        // What the service left out, in its own words: a layer of another server, a basemap of tiles from elsewhere.
        const left = (Array.isArray(body && body.messages) ? body.messages : []).map(m => m && m.description).filter(x => typeof x === "string" && x.trim());
        const list = wrap.querySelector(".xbPResults");
        const li = document.createElement("li");
        const a = document.createElement("a");
        a.href = url;
        a.target = "_blank";
        a.rel = "noopener";
        // Separate nodes, so the page's translator says the layout and the format in the reader's language and leaves
        // the title as it was typed.
        const part = (text, own) => { const sp = document.createElement("span"); sp.textContent = text; if (own) { sp.setAttribute("translate", "no"); sp.setAttribute("dir", "auto"); } return sp; };
        const at = new Intl.DateTimeFormat(document.documentElement.lang || undefined, { timeStyle: "short" }).format(new Date());
        a.append(name ? part(name, true) : part(t("Untitled")), " — ", part(layoutName(tp), tp.own), ", ", part(t(fmtName(format))), ", ", part(at, true));
        const tab = part(t("(opens in a new tab)"));
        tab.className = "xbSr";
        a.append(" ", tab);
        li.appendChild(a);
        if (left.length) {
          const note = document.createElement("p");
          note.className = "xbHint xbPLeft";
          note.textContent = t("Not everything was drawn: {0}", left.join(" "));
          li.appendChild(note);
        }
        list.prepend(li);
        list.hidden = false;
        wrap.querySelector(".xbPHead").hidden = false;
        wrap.querySelector(".xbPClear").hidden = false;
        says.textContent = (name ? t("“{0}” is printed. It is the first in Printed files.", name) : t("The print is ready: it is the first in Printed files."))
          + (left.length ? " " + t("Not everything was drawn: {0}", left.join(" ")) : "");
      } catch (err) {
        says.textContent = t("Could not print: {0}", failure(err));
      } finally {
        busy = false;
        go.removeAttribute("aria-disabled");
      }
    });
  };

  /**
   * A Draw (ADR-361 §5.25, format §5.16): a tool for each shape it lists, which draws on the map it follows. A line
   * and an area are drawn point by point, freehand ones and a rectangle and a circle by dragging, and a text where it
   * is clicked; without a pointer, the map's centre is marked, and Enter on the map adds it (Shift+Enter finishes), as
   * Measurement does. Each drawing keeps the colour chosen and, where the widget measures, its measurement on the map
   * in the units and decimals the widget sets. Undo takes the last drawing away, Redo puts it back, Clear takes all
   * of them. The drawings are the reader's, for this visit: nothing is saved.
   */
  DRAW["arcgis/draw"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("draw", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/draw");
    const o = X.drawOptions(w, state.model);
    o.title = D.stripTags(w.label || "") || t("Drawings");
    const names = { point: "Point", polyline: "Line", polygon: "Polygon", rectangle: "Rectangle", circle: "Circle",
      freehandPolyline: "Freehand line", freehandPolygon: "Freehand polygon", text: "Text" };
    const uid = `xbDr-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const unitNames = { meters: "Meters", kilometers: "Kilometers", feet: "Feet", yards: "Yards", miles: "Miles", "nautical-miles": "Nautical miles",
      "square-meters": "Square meters", "square-kilometers": "Square kilometers", hectares: "Hectares", acres: "Acres", "square-feet": "Square feet",
      "square-yards": "Square yards", "square-miles": "Square miles", dd: "Decimal degrees", dms: "Degrees, minutes and seconds" };
    const unitLabels = { Point: "Coordinates in", Polyline: "Lengths in", Polygon: "Areas in" };
    // A kind measured in more than one unit the widget switches on lets the reader choose among them (§5.35 step 13).
    const unitPicks = !o.measure ? "" : ["Polyline", "Polygon", "Point"].filter(k => o.units[k].length > 1 && (k !== "Point" || o.tools.includes("point")))
      .map(k => `<span class="xbDrawUnit"><label for="${uid}-u-${k}">${h(t(unitLabels[k]))}</label><select id="${uid}-u-${k}" data-unit="${k}">${o.units[k].map(u =>
        `<option value="${u}">${h(t(unitNames[u]))}</option>`).join("")}</select></span>`).join("");
    const colours = [["#00796b", "Teal"], ["#c62828", "Red"], ["#1565c0", "Blue"], ["#e65100", "Orange"], ["#212121", "Black"]];
    // How a drawing is drawn, chosen before it is drawn or, for a drawing chosen to change, for it (§5.35 step 29): an
    // outline's width where a line or an area is drawn, a fill where an area is, a point's shape where a point is.
    const lines = o.tools.some(x => x !== "point" && x !== "text"), areas = o.tools.some(x => /^(polygon|rectangle|circle|freehandPolygon)$/.test(x));
    const pick = (key, label, list, words, chosen) => `<span class="xbDrawUnit"><label for="${uid}-${key}">${h(t(label))}</label><select id="${uid}-${key}" data-${key}>${list.map(v =>
      `<option value="${v}"${v === chosen ? " selected" : ""}>${h(t(words[v]))}</option>`).join("")}</select></span>`;
    const looks = (lines ? pick("width", "Line width", X.DRAW_WIDTHS, { 1: "Thin", 2: "Medium", 4: "Thick", 6: "Very thick" }, 2) : "")
      + (areas ? pick("fill", "Fill", X.DRAW_FILLS, { 0: "None", 0.15: "Light", 0.45: "Strong" }, 0.15) : "")
      + (o.tools.includes("point") ? pick("shape", "Point shape", X.DRAW_SHAPES, { circle: "Circle", square: "Square", triangle: "Triangle" }, "circle") : "");
    // What the widget lets the reader switch (`drawOptions`): snapping and the measurement while drawing, where they
    // are not fixed by a `Prescriptive` widget; a file of drawings out and in.
    const opts = [o.snap && !o.snap.fixed ? `<label class="xbDrawOpt"><input type="checkbox" data-opt="snap"${o.snap.on ? " checked" : ""}> ${h(t("Snap to the map's features and drawings"))}</label>` : "",
      o.tip && !o.tip.fixed ? `<label class="xbDrawOpt"><input type="checkbox" data-opt="tip"${o.tip.on ? " checked" : ""}> ${h(t("Show the measurement while drawing"))}</label>` : "",
      o.segments && !o.segments.fixed ? `<label class="xbDrawOpt"><input type="checkbox" data-opt="seg"${o.segments.on ? " checked" : ""}> ${h(t("Show each segment's length"))}</label>` : "",
      o.grid && !o.grid.fixed ? `<label class="xbDrawOpt"><input type="checkbox" data-opt="grid"${o.grid.on ? " checked" : ""}> ${h(t("Show a grid and snap to it"))}</label>` : "",
      o.guides && !o.guides.fixed ? `<label class="xbDrawOpt"><input type="checkbox" data-opt="guides"${o.guides.on ? " checked" : ""}> ${h(t("Snap straight on and at right angles"))}</label>` : ""].join("");
    const files = o.exporting || o.importing ? `<div class="xbDrawFile">${o.exporting ? `<button type="button" data-file="export" disabled>${h(t("Download the drawings (GeoJSON)"))}</button>` : ""}`
      + `${o.importing ? `<button type="button" data-file="import">${h(t("Add drawings from a file"))}</button><input type="file" id="${uid}-file" accept=".geojson,.json,application/geo+json" hidden>` : ""}</div>` : "";
    const wrap = document.createElement("div");
    wrap.className = "xbDraw" + (o.toolbar ? " xbDrawToolbar" : "");
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Draw"));
    // What the reader is told sits straight under the tools, where it is seen when a tool is pressed (ux review 6, D2).
    wrap.innerHTML = `<div class="xbDrawTools">${o.tools.map(x => `<button type="button" data-tool="${x}" aria-pressed="false">${h(t(names[x]))}</button>`).join("")}</div>
      <p class="xbDrawSays" role="status" aria-live="polite">${h(t("Choose a shape to draw on the map."))}</p>
      <div class="xbDrawText" hidden><label for="${uid}-text">${h(t("Text to place"))}</label><input id="${uid}-text" type="text" maxlength="200" autocomplete="off">
        <p class="xbFieldError" id="${uid}-text-why" hidden></p></div>
      <p class="xbDrawKeys" hidden><button type="button" data-key="add">${h(t("Add a point at the map's centre"))}</button>
        <button type="button" data-key="finish">${h(t("Finish"))}</button></p>
      <div class="xbDrawEdit"><button type="button" data-edit="change" aria-pressed="false" disabled>${h(t("Change a drawing"))}</button>
        <button type="button" data-edit="undo" disabled>${h(t("Undo"))}</button>
        <button type="button" data-edit="redo" disabled>${h(t("Redo"))}</button>
        <button type="button" data-edit="clear" disabled>${h(t("Clear"))}</button></div>
      <p class="xbDrawPick" hidden><button type="button" data-pick="prev">${h(t("Previous drawing"))}</button>
        <button type="button" data-pick="next">${h(t("Next drawing"))}</button>
        <button type="button" data-pick="centre">${h(t("Move this drawing to the map's centre"))}</button>
        <button type="button" data-pick="turnl">${h(t("Turn left"))}</button>
        <button type="button" data-pick="turnr">${h(t("Turn right"))}</button>
        <button type="button" data-pick="grow">${h(t("Make larger"))}</button>
        <button type="button" data-pick="shrink">${h(t("Make smaller"))}</button>
        <button type="button" data-pick="delete">${h(t("Delete this drawing"))}</button></p>
      <div class="xbDrawStyle"><span class="xbDrawUnit"><label for="${uid}-colour">${h(t("Colour"))}</label><select id="${uid}-colour" data-colour>${colours.map(([v, n]) =>
        `<option value="${v}">${h(t(n))}</option>`).join("")}</select></span>${looks}${unitPicks}</div><div class="xbDrawOpts"${opts ? "" : " hidden"}>${opts}</div>${files}`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbDrawSays").textContent = t("The map this widget follows is not drawn here."); return; }
      drawTool(o, ctx, wrap, unitNames, names);
    });
  };

  /**
   * The aids to drawing a shape on a map that Draw and Edit share (ADR-361 §5.35 steps 54–56): a grid to draw on and
   * snap to, guides straight on from the last side and at right angles to it, and each segment's length at its middle.
   * `opts`: what is on at first (`grid`, `guides`, `segments`), the layers' `z`, the label's look (`label`: size, colour,
   * halo, haloSize) and `lengthText(a, b)`, a segment's length as the widget words lengths.
   * The grid is drawn only while a shape is drawn or changed (`refresh(true)`), in steps of 1, 2 or 5 times a power of
   * ten of the map's units, at least 32 pixels apart, every fifth line darker; the pointer is taken to a crossing, or to
   * a line, within 10 pixels. A guide is a line through the sketch's last corner, straight on from the side before it
   * or at a right angle to it, drawn dashed while the pointer is held to it. `refresh` adds its interaction after the
   * snaps, so it is asked before them and a feature snapped to wins. A shape of more than 60 segments — a freehand one —
   * is not labelled segment by segment.
   */
  function sketchAids(ctx, opts) {
    const on = { grid: !!opts.grid, guides: !!opts.guides, segments: !!opts.segments };
    const z = opts.z || { grid: 55, segments: 63, guide: 64 }, look = opts.label || { size: 12, colour: "#000", halo: "#fff", haloSize: 2 };
    const FONT = "system-ui,sans-serif";
    let active = false, geom = null, step = 0, keys = [];
    const gridSource = new ol.source.Vector(), guideSource = new ol.source.Vector(), segSource = new ol.source.Vector();
    const segmentsOf = g => {
      const type = g ? g.getType() : "";
      const list = type === "LineString" ? X.drawSegments(g.getCoordinates(), false) : type === "Polygon" ? X.drawSegments((g.getCoordinates()[0] || []), true) : [];
      return list.length > 60 ? [] : list;
    };
    const segmentStyles = g => !on.segments ? [] : segmentsOf(g).map(sg => new ol.style.Style({ geometry: new ol.geom.Point(sg.mid),
      text: new ol.style.Text({ text: opts.lengthText(sg.a, sg.b), font: Math.max(10, look.size - 1) + "px " + FONT, fill: new ol.style.Fill({ color: look.colour }),
        stroke: new ol.style.Stroke({ color: look.halo, width: Math.max(2, look.haloSize * 2) }), overflow: true }) }));
    const gridLayer = new ol.layer.Vector({ source: gridSource, zIndex: z.grid, visible: false,
      style: f => new ol.style.Style({ stroke: new ol.style.Stroke({ color: f.get("major") ? "rgba(32,32,32,.38)" : "rgba(32,32,32,.16)", width: 1 }) }) });
    const guideLayer = new ol.layer.Vector({ source: guideSource, zIndex: z.guide,
      style: new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#1a1a1a", width: 1.5, lineDash: [6, 4] }) }) });
    const segmentLayer = new ol.layer.Vector({ source: segSource, zIndex: z.segments, declutter: true, style: f => segmentStyles(f.getGeometry()) });
    for (const l of [gridLayer, guideLayer, segmentLayer]) ctx.map.addLayer(l);
    const drawGrid = () => {
      gridSource.clear(); step = 0;
      const size = ctx.map.getSize(), view = ctx.map.getView();
      if (!on.grid || !active || !size) { gridLayer.setVisible(false); return; }
      const s = X.gridStep(view.getResolution()), ext = view.calculateExtent(size);
      if (!s || (ext[2] - ext[0]) / s > 400 || (ext[3] - ext[1]) / s > 400) { gridLayer.setVisible(false); return; }
      step = s;
      const lines = [];
      for (let x = Math.floor(ext[0] / s) * s; x <= ext[2]; x += s)
        lines.push(new ol.Feature({ geometry: new ol.geom.LineString([[x, ext[1]], [x, ext[3]]]), major: Math.round(x / s) % 5 === 0 }));
      for (let y = Math.floor(ext[1] / s) * s; y <= ext[3]; y += s)
        lines.push(new ol.Feature({ geometry: new ol.geom.LineString([[ext[0], y], [ext[2], y]]), major: Math.round(y / s) % 5 === 0 }));
      gridSource.addFeatures(lines);
      gridLayer.setVisible(true);
    };
    ctx.map.on("moveend", () => { if (on.grid && active) drawGrid(); });
    // The corners a sketch has fixed so far: a line's without the pointer's, an area's without the pointer's and the
    // closing one.
    const fixedCorners = () => {
      if (!geom) return [];
      const c = geom.getCoordinates();
      return geom.getType() === "Polygon" ? (c[0] || []).slice(0, -2) : geom.getType() === "LineString" ? c.slice(0, -1) : [];
    };
    const adjuster = new ol.interaction.Interaction({ handleEvent: e => {
      if (!e.coordinate || !/^(pointermove|pointerdown|pointerup|pointerdrag|click|singleclick|dblclick)$/.test(e.type)) return true;
      const res = ctx.map.getView().getResolution(), tol = 10 * res;
      guideSource.clear();
      let at = null;
      if (on.guides && geom) {
        const corners = fixedCorners();
        const g = corners.length >= 2 ? X.guidePoint(corners[corners.length - 2], corners[corners.length - 1], e.coordinate, tol) : null;
        if (g) {
          at = g.at;
          const far = 4000 * res;
          guideSource.addFeature(new ol.Feature(new ol.geom.LineString([[g.from[0] - g.dir[0] * far, g.from[1] - g.dir[1] * far], [g.from[0] + g.dir[0] * far, g.from[1] + g.dir[1] * far]])));
        }
      }
      if (!at && on.grid && step) {
        const [x, y] = e.coordinate, gx = Math.round(x / step) * step, gy = Math.round(y / step) * step;
        const nx = Math.abs(gx - x) <= tol, ny = Math.abs(gy - y) <= tol;
        if (nx || ny) at = [nx ? gx : x, ny ? gy : y];
      }
      if (at) { e.coordinate = at; e.pixel = ctx.map.getPixelFromCoordinate(at); }
      return true;
    } });
    return {
      segmentLayer, segmentStyles,
      set(key, value) { on[key] = !!value; if (key === "segments") segSource.changed(); },
      isOn: key => on[key],
      /** A shape being drawn or changed, or not (`now`); call after the snaps are put on. */
      refresh(now) {
        active = !!now;
        ctx.map.removeInteraction(adjuster);
        guideSource.clear();
        if ((on.grid || on.guides) && active) ctx.map.addInteraction(adjuster);
        drawGrid();
      },
      /** The geometry being drawn, followed by its segment labels and guides; null when it ends. */
      sketch(g) {
        ol.Observable.unByKey(keys); keys = [];
        segSource.clear(); guideSource.clear();
        geom = g || null;
        if (!geom) return;
        const f = new ol.Feature(geom);
        segSource.addFeature(f);
        keys.push(geom.on("change", () => f.changed()));
      },
    };
  }

  /** The Draw widget's tools on one drawn map. */
  function drawTool(o, ctx, wrap, unitWords, kindWords) {
    const source = new ol.source.Vector();
    const marks = new ol.source.Vector();
    const LOCALE = document.documentElement.lang || undefined;
    const projection = ctx.map.getView().getProjection();
    const unitOf = kind => { const s = wrap.querySelector(`[data-unit="${kind}"]`); return s ? s.value : o.units[kind][0] || (kind === "Point" ? "dd" : "metric"); };
    // What a drawing measures, in the units chosen and to the widget's decimals: a point's place, a line's length, an
    // area's size; a text has none.
    const SYMBOLS = ["{0} m", "{0} km", "{0} m²", "{0} km²", "{0} ha", "{0} ac", "{0} ft", "{0} ft²", "{0} yd", "{0} yd²", "{0} mi", "{0} mi²", "{0} nmi"];
    const inLanguage = text => {
      const m = /^(.+) (\S+)$/.exec(text);
      return m && SYMBOLS.includes("{0} " + m[2]) ? tn("{0} " + m[2], m[1]) : text;
    };
    // `always`: measured whatever the widget says, for the measurement shown while drawing (step 29).
    const measureGeom = (g, always) => {
      if (!o.measure && !always) return "";
      const type = g.getType();
      if (type === "Circle") return measureGeom(ol.geom.Polygon.fromCircle(g, 64), always);
      if (type === "Point") return X.drawPointText(ol.proj.toLonLat(g.getCoordinates(), projection), unitOf("Point"), o.decimals.point, LOCALE);
      if (type === "LineString") return inLanguage(D.measureText("length", ol.sphere.getLength(g, { projection }), unitOf("Polyline"), LOCALE, o.decimals.line));
      if (type === "Polygon") return inLanguage(D.measureText("area", ol.sphere.getArea(g, { projection }), unitOf("Polygon"), LOCALE, o.decimals.area));
      return "";
    };
    const measured = f => f.get("kind") === "text" ? "" : measureGeom(f.getGeometry(), false);
    const FONT = "system-ui,sans-serif";
    // The grid, the guides and each segment's length (steps 54–55), shared with Edit: lengths in the unit and decimals
    // the widget gives lengths in.
    const aids = sketchAids(ctx, { grid: !!(o.grid && o.grid.on), guides: !!(o.guides && o.guides.on), segments: !!(o.segments && o.segments.on),
      z: { grid: 55, segments: 63, guide: 64 }, label: o.label,
      lengthText: (a, b) => inLanguage(D.measureText("length", ol.sphere.getLength(new ol.geom.LineString([a, b]), { projection }), unitOf("Polyline"), LOCALE, o.decimals.line)) });
    const fillOf = (hex, a) => { const n = parseInt(hex.slice(1), 16); return `rgba(${(n >> 16) & 255},${(n >> 8) & 255},${n & 255},${a})`; };
    // The drawing chosen to change, drawn with a white band and a dashed dark line round it (step 29).
    let chosen = null;
    // Each drawing in the colour it was drawn in, with its measurement — or its text — on the map, in the widget's
    // font size, colour and halo (`measurementsInfo`, format §5.16).
    const styleOf = f => {
      const ink = f.get("colour") || "#00796b";
      const kind = f.get("kind");
      // A placed text is drawn on a layer of its own that is never thinned (textStyle); here it is a clear box that
      // keeps the measurements off it (ux review 7, D10).
      if (kind === "text") {
        const on = f === chosen;
        return new ol.style.Style({ text: new ol.style.Text({ text: f.get("text") || "", font: ["600", Math.max(14, o.label.size + 2) + "px", FONT].join(" "),
          fill: new ol.style.Fill({ color: "rgba(0,0,0,0)" }), overflow: true,
          ...(on ? { backgroundStroke: new ol.style.Stroke({ color: "#1a1a1a", width: 1.5, lineDash: [4, 3] }), padding: [4, 6, 4, 6] } : {}) }) });
      }
      const label = measured(f);
      const width = Number(f.get("width")) || 2, alpha = f.get("fill") == null ? 0.15 : Number(f.get("fill"));
      const paint = new ol.style.Fill({ color: ink }), ring = new ol.style.Stroke({ color: "#fff", width: 2 });
      const shape = f.get("shape");
      const image = shape === "square" ? new ol.style.RegularShape({ points: 4, radius: 8, angle: Math.PI / 4, fill: paint, stroke: ring, declutterMode: "none" })
        : shape === "triangle" ? new ol.style.RegularShape({ points: 3, radius: 9, fill: paint, stroke: ring, declutterMode: "none" })
        : new ol.style.Circle({ radius: 6, fill: paint, stroke: ring, declutterMode: "none" });
      const main = new ol.style.Style({ stroke: new ol.style.Stroke({ color: ink, width }), fill: new ol.style.Fill({ color: fillOf(ink, alpha) }), image,
        text: label ? new ol.style.Text({ text: label, font: o.label.size + "px " + FONT, fill: new ol.style.Fill({ color: o.label.colour }),
          stroke: o.label.haloSize ? new ol.style.Stroke({ color: o.label.halo, width: o.label.haloSize * 2 }) : undefined,
          offsetY: f.getGeometry().getType() === "Point" ? -16 : 0, overflow: true }) : undefined });
      const parts = aids.segmentStyles(f.getGeometry());
      if (f !== chosen) return parts.length ? [main, ...parts] : main;
      return [...parts, new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: width + 8 }), image: new ol.style.Circle({ radius: 13, fill: new ol.style.Fill({ color: "rgba(255,255,255,.9)" }), declutterMode: "none" }) }),
        main, new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#1a1a1a", width: 1.5, lineDash: [6, 4] }),
          image: new ol.style.Circle({ radius: 13, stroke: new ol.style.Stroke({ color: "#1a1a1a", width: 1.5, lineDash: [4, 3] }), declutterMode: "none" }) })];
    };
    const markStyle = new ol.style.Style({ image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: "#00796b" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) });
    const textStyle = f => f.get("kind") !== "text" ? null : new ol.style.Style({ text: new ol.style.Text({ text: f.get("text") || "",
      font: ["600", Math.max(14, o.label.size + 2) + "px", FONT].join(" "), fill: new ol.style.Fill({ color: f.get("colour") || "#00796b" }),
      stroke: new ol.style.Stroke({ color: "#fff", width: 3 }), overflow: true }) });
    ctx.map.addLayer(new ol.layer.Vector({ source, zIndex: 60, style: textStyle, declutter: false }));
    const shapesLayer = new ol.layer.Vector({ source, zIndex: 61, style: styleOf, declutter: true });
    ctx.map.addLayer(shapesLayer);
    ctx.map.addLayer(new ol.layer.Vector({ source: marks, zIndex: 62, style: markStyle }));
    // The drawings listed among the map's layers (`layerListMode: show`, §5.35 step 54), under the widget's label, to
    // be hidden and shown there; the list draws itself again when a layer comes or goes.
    if (o.listed) {
      const mine = ctx.map.getLayers().getArray().filter(l => l instanceof ol.layer.Vector && l.getSource() === source);
      ctx.listed = ctx.listed || [];
      ctx.listed.push({ title: o.title, getVisible: () => shapesLayer.getVisible(),
        setVisible: v => { for (const l of mine) l.setVisible(v); aids.segmentLayer.setVisible(v); } });
      document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
    }
    const says = wrap.querySelector(".xbDrawSays"), keys = wrap.querySelector(".xbDrawKeys");
    const sayAll = (...sentences) => says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
      const sp = document.createElement("span");
      sp.textContent = x;
      return i ? [" ", sp] : [sp];
    }));
    const textRow = wrap.querySelector(".xbDrawText"), textIn = textRow.querySelector("input");
    const colourIn = wrap.querySelector("[data-colour]");
    const widthIn = wrap.querySelector("[data-width]"), fillIn = wrap.querySelector("[data-fill]"), shapeIn = wrap.querySelector("[data-shape]");
    const change = wrap.querySelector('[data-edit="change"]'), pickRow = wrap.querySelector(".xbDrawPick");
    const exportB = wrap.querySelector('[data-file="export"]'), fileIn = wrap.querySelector('input[type="file"]');
    // How the next drawing is drawn, or the chosen one is to be.
    const looksNow = () => ({ colour: colourIn.value, width: widthIn ? Number(widthIn.value) : 2, fill: fillIn ? Number(fillIn.value) : 0.15, shape: shapeIn ? shapeIn.value : "circle" });
    let snapOn = !!(o.snap && o.snap.on), tipOn = !!(o.tip && o.tip.on);
    // The measurement while drawing, beside the pointer; what is drawn is said in the status line as before, so this
    // is for the eye only.
    const tipEl = document.createElement("div");
    tipEl.className = "xbDrawTip"; tipEl.hidden = true; tipEl.setAttribute("aria-hidden", "true");
    const tip = new ol.Overlay({ element: tipEl, offset: [14, -14], positioning: "bottom-left", stopEvent: false });
    ctx.map.addOverlay(tip);
    // The sketch's listeners, taken off when it ends: its geometry becomes the kept drawing (ux review 22, D1).
    const sketchKeys = [];
    // A row shown on demand is scrolled into the widget's own box — not the page, which would move the map under the pointer.
    const reveal = el => {
      const a = el.getBoundingClientRect(), b = wrap.getBoundingClientRect();
      if (a.bottom > b.bottom) wrap.scrollTop += a.bottom - b.bottom + 4;
      else if (a.top < b.top) wrap.scrollTop -= b.top - a.top + 4;
    };
    const unSketch = () => { ol.Observable.unByKey(sketchKeys.splice(0)); };
    // Snapping to the drawings and to the features of the layers the map shows, where the reader has it on.
    let snaps = [];
    // The grid and the guides follow a tool or Change being taken up and put down (step 55), after the snaps.
    const refreshAids = () => aids.refresh(!!(draw || changing));
    const finishKey = keys.querySelector('[data-key="finish"]');
    const undo = wrap.querySelector('[data-edit="undo"]'), redo = wrap.querySelector('[data-edit="redo"]'), clear = wrap.querySelector('[data-edit="clear"]');
    const target = ctx.map.getTargetElement();
    let cross = target.querySelector(":scope > .dbCrosshair");
    if (!cross) { cross = document.createElement("div"); cross.className = "dbCrosshair"; cross.hidden = true; cross.setAttribute("aria-hidden", "true"); target.appendChild(cross); }
    // `sketch`: a line or polygon has begun; `added`: the points the keys added to it, said one by one (twelfth ux review).
    let draw = null, tool = null, first = null, sketch = false, added = 0, last = null, byKey = false;
    const coarse = () => window.matchMedia("(pointer:coarse)").matches;
    const textWhy = textRow.querySelector(".xbFieldError");
    // The centre's mark is shown only while the keys can use it: with the focus on the map or on its buttons, so it
    // does not sit on the labels of what a pointer drew (ux review 6, D7).
    const showCross = () => { cross.hidden = !draw || byPointer() || !(target.contains(document.activeElement) || (keys.contains(document.activeElement) && (sketch || first))); };
    const later = () => setTimeout(showCross, 0);
    const byPointer = pointerLast(target, later, keys);
    target.addEventListener("focusin", later); target.addEventListener("focusout", later);
    // What the centre button does, by the tool and by how far the shape has got.
    const addLabel = () => {
      keys.querySelector('[data-key="add"]').textContent = t(tool === "text" ? "Place the text at the map's centre"
        : tool === "rectangle" ? (first ? "Set the opposite corner at the map's centre" : "Set a corner at the map's centre")
        : tool === "circle" ? (first ? "Set the edge at the map's centre" : "Set the centre at the map's centre")
        : "Add a point at the map's centre");
    };
    // An empty text is refused at its field, with the reason under it (ux review 6, D3).
    const unrefuse = () => { textIn.removeAttribute("aria-invalid"); textIn.removeAttribute("aria-describedby"); textWhy.hidden = true; textWhy.textContent = ""; };
    // What was done, newest last, for Undo, and what Undo took back, for Redo; anything new done forgets the second.
    // A step adds drawings, removes them, or changes one's shape or look (step 29: Undo had only taken the last
    // drawing away).
    const done = [], undone = [];
    let seq = 0, changing = false, picker = null, mover = null, shaper = null, before = null;
    const record = op => { done.push(op); undone.length = 0; };
    const has = f => source.hasFeature(f);
    const flip = (op, back) => {
      for (const f of op.add || []) { if (back) { if (has(f)) source.removeFeature(f); } else if (!has(f)) source.addFeature(f); }
      for (const f of op.remove || []) { if (back) { if (!has(f)) source.addFeature(f); } else if (has(f)) source.removeFeature(f); }
      if (op.geom) op.f.setGeometry((back ? op.before : op.after).clone());
      if (op.props) op.f.setProperties(back ? op.before : op.after);
    };
    const count = () => source.getFeatures().length;
    // The drawings in the order they were drawn: a source keeps them in no order of its own.
    const order = () => source.getFeatures().slice().sort((a, b) => (a.get("n") || 0) - (b.get("n") || 0));
    const refreshSnap = () => {
      for (const s of snaps) ctx.map.removeInteraction(s);
      snaps = [];
      if (!snapOn || (!draw && !changing)) return;
      const theirs = [...(ctx.layers ? ctx.layers.entries() : [])].filter(([id, l]) => l.layer && l.layer.getVisible() && (!snapNamed || snapLayers.has(String(id))))
        .map(([, l]) => (l.source && l.source !== true ? l.source : null) || l.features).filter(Boolean);
      for (const s of [source, ...theirs]) { const it = new ol.interaction.Snap({ source: s, pixelTolerance: 10 }); ctx.map.addInteraction(it); snaps.push(it); }
    };
    // The layers snapped to (`defaultSnappingLayers`, step 54): where the widget names some, only those at first, and
    // each of the map's layers a switch unless the settings are fixed. The reader's own drawings are always snapped to.
    const snapLayers = new Set(o.snapLayers || []);
    const snapNamed = snapLayers.size > 0;
    if (o.snap && snapNamed && !o.snap.fixed) {
      const named = [...ctx.layers.entries()].filter(([, l]) => l.layer && (l.source || l.features) && !l.added);
      const box = wrap.querySelector(".xbDrawOpts");
      if (named.length) {
        box.insertAdjacentHTML("beforeend", `<fieldset class="xbDrawSnapLayers"><legend>${h(t("Layers to snap to"))}</legend>${named.map(([id, l]) =>
          `<label class="xbDrawOpt"><input type="checkbox" data-snaplayer="${h(id)}"${snapLayers.has(String(id)) ? " checked" : ""}> <bdi translate="no">${h(l.op.title || id)}</bdi></label>`).join("")}</fieldset>`);
        box.hidden = false;
      }
    }
    const pointwise = name => name === "polyline" || name === "polygon" || name === "freehandPolyline" || name === "freehandPolygon";
    const edits = () => {
      const none = !count();
      // A button about to be disabled under the focus hands it to the tools, so the focus is not dropped on the page.
      const off = !done.length && !sketch;
      if ((off && document.activeElement === undo) || (none && (document.activeElement === clear || document.activeElement === change || pickRow.contains(document.activeElement)))
        || (!undone.length && document.activeElement === redo) || (none && exportB && document.activeElement === exportB))
        (wrap.querySelector('[data-tool][aria-pressed="true"]') || wrap.querySelector("[data-tool]"))?.focus();
      if (none && changing) leaveChange();
      undo.disabled = off; clear.disabled = none; redo.disabled = !undone.length; change.disabled = none;
      if (exportB) exportB.disabled = none;
      const several = count() > 1;
      const solid = chosen && chosen.get("kind") !== "text" && chosen.getGeometry().getType() !== "Point";
      const round = chosen && chosen.getGeometry().getType() === "Circle";
      for (const b of pickRow.querySelectorAll("button")) b.disabled = !chosen || ((b.dataset.pick === "prev" || b.dataset.pick === "next") && !several)
        || (/^(turnl|turnr|grow|shrink)$/.test(b.dataset.pick) && !solid) || (/^turn/.test(b.dataset.pick) && round);
    };
    // A drawing as the reader is told of it: its place in the order drawn, its kind, and its measurement or words.
    const describe = f => {
      const all = order(), kind = tw(kindWords[f.get("kind")] || kindWords.point);
      const what = f.get("kind") === "text" ? f.get("text") : measured(f);
      return what ? t("Drawing {0} of {1}: {2}, {3}.", all.indexOf(f) + 1, all.length, kind, what) : t("Drawing {0} of {1}: {2}.", all.indexOf(f) + 1, all.length, kind);
    };
    // The drawing chosen to change: drawn as chosen, its look shown in the pickers, and said.
    const choose = (f, say = true) => {
      chosen = f || null;
      if (picker) { picker.getFeatures().clear(); if (chosen) picker.getFeatures().push(chosen); }
      source.changed();
      if (chosen) {
        colourIn.value = chosen.get("colour") || colourIn.value;
        if (widthIn) widthIn.value = String(chosen.get("width") || 2);
        if (fillIn) fillIn.value = String(chosen.get("fill") == null ? 0.15 : chosen.get("fill"));
        if (shapeIn) shapeIn.value = chosen.get("shape") || "circle";
        // Brought into view where it is off it, so a drawing chosen with the keys is seen.
        const view = ctx.map.getView(), ext = chosen.getGeometry().getExtent();
        if (!ol.extent.containsExtent(view.calculateExtent(ctx.map.getSize()), ext)) view.animate({ center: ol.extent.getCenter(ext), duration: 250 });
      }
      edits();
      if (say) says.textContent = chosen ? describe(chosen) : t("No drawing is chosen. Click one on the map, or use Previous and Next.");
    };
    const changedSay = f => { const m = measured(f); return m ? t("Changed: {0}.", m) : t("Drawing changed."); };
    const leaveChange = () => {
      if (!changing) return;
      for (const it of [picker, mover, shaper]) if (it) ctx.map.removeInteraction(it);
      picker = mover = shaper = null; changing = false; chosen = null; before = null;
      if (pickRow.contains(document.activeElement)) change.focus();
      change.setAttribute("aria-pressed", "false"); pickRow.hidden = true;
      source.changed(); refreshSnap(); refreshAids();
      setTimeout(() => { if (!draw && !changing) ctx.claimed = false; }, 400);
    };
    const startChange = () => {
      stop(); tipEl.hidden = true;
      changing = true; ctx.claimed = true;
      change.setAttribute("aria-pressed", "true"); pickRow.hidden = false;
      picker = new ol.interaction.Select({ layers: [shapesLayer], style: null, hitTolerance: 6 });
      picker.on("select", e => choose(e.selected[0] || null));
      mover = new ol.interaction.Translate({ features: picker.getFeatures() });
      shaper = new ol.interaction.Modify({ features: picker.getFeatures(), pixelTolerance: 8 });
      const begin = e => { const f = e.features.item(0); before = f ? f.getGeometry().clone() : null; };
      const end = e => {
        const f = e.features.item(0);
        if (!f || !before) return;
        record({ geom: true, f, before, after: f.getGeometry().clone() });
        before = null; edits(); says.textContent = changedSay(f);
      };
      mover.on("translatestart", begin); mover.on("translateend", end);
      shaper.on("modifystart", begin); shaper.on("modifyend", end);
      for (const it of [picker, mover, shaper]) ctx.map.addInteraction(it);
      refreshSnap(); refreshAids();
      const all = order();
      choose(all[all.length - 1], false);
      sayAll(t(coarse() ? "Tap a drawing to choose it, then drag it to move it or its corners to reshape it."
        : "Click a drawing to choose it, then drag it to move it or its corners to reshape it; or choose one with Previous and Next."), describe(chosen));
      // D3: the controls this shows are brought into the widget's view.
      reveal(pickRow); reveal(says);
    };
    const stop = () => {
      if (draw) { ctx.map.removeInteraction(draw); draw = null; setTimeout(() => { if (!draw && !changing) ctx.claimed = false; }, 400); }
      refreshSnap(); refreshAids(); tipEl.hidden = true;
      first = null; sketch = false; added = 0; last = null; marks.clear(); cross.hidden = true;
      if (keys.contains(document.activeElement) || textRow.contains(document.activeElement)) wrap.querySelector(`[data-tool="${tool}"]`)?.focus();
      keys.hidden = true; textRow.hidden = true; tool = null; unrefuse(); unSketch(); aids.sketch(null);
      for (const b of wrap.querySelectorAll("[data-tool]")) b.setAttribute("aria-pressed", "false");
    };
    const add = (geometry, kind) => {
      const type = geometry.getType();
      // A line or an area with no size is not a drawing: said, and not kept (twelfth ux review).
      if ((type === "LineString" && !ol.sphere.getLength(geometry)) || (type === "Polygon" && !ol.sphere.getArea(geometry))) {
        says.textContent = t("The shape has no size, so it was not drawn. Pan the map between its points.");
        edits();
        return;
      }
      const f = new ol.Feature(geometry);
      f.setProperties({ kind, ...looksNow(), n: ++seq });
      if (kind === "text") f.set("text", textIn.value.trim());
      source.addFeature(f);
      record({ add: [f] });
      setTimeout(showCross, 0);
      const text = measured(f);
      says.textContent = kind === "text" ? t("Text placed. Drawings on the map: {0}.", count())
        : text ? t("Drawn: {0}. Drawings on the map: {1}.", text, count()) : t("Drawn. Drawings on the map: {0}.", count());
      edits();
      if (!o.continuous) stop();
    };
    const pointByPoint = "Click on the map to add points and double-click to finish; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.";
    const freehand = "Drag on the map to draw freely; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.";
    const touchHow = {
      point: "Tap the map to add a point.", polyline: "Tap the map to add points, then tap Finish.", polygon: "Tap the map to add points, then tap Finish.",
      freehandPolyline: "Drag on the map to draw freely.", freehandPolygon: "Drag on the map to draw freely.",
      rectangle: "Drag on the map to draw it.", circle: "Drag on the map from its centre.", text: "Type the text, then tap the map where it goes.",
    };
    const howTo = {
      point: "Click on the map to add a point, or press Enter on the map to add one at its centre.",
      polyline: pointByPoint, polygon: pointByPoint, freehandPolyline: freehand, freehandPolygon: freehand,
      rectangle: "Drag on the map to draw it; or press Enter on the map at one corner, pan to the opposite corner and press Enter again.",
      circle: "Drag on the map from its centre; or press Enter on the map at the centre, pan to the edge and press Enter again.",
      text: "Type the text, then click on the map where it goes, or press Enter on the map to place it at the centre.",
    };
    // A text needs its words before its place: said, and the field given the focus.
    const textReady = () => {
      if (tool !== "text" || textIn.value.trim()) return true;
      textIn.setAttribute("aria-invalid", "true");
      textWhy.textContent = t("Type the text to place first.");
      textWhy.hidden = false;
      textIn.setAttribute("aria-describedby", textWhy.id);
      says.textContent = t("Type the text to place first.");
      textIn.focus();
      return false;
    };
    textIn.addEventListener("input", unrefuse);
    const start = name => {
      leaveChange();
      stop();
      tool = name;
      wrap.querySelector(`[data-tool="${name}"]`).setAttribute("aria-pressed", "true");
      const type = { point: "Point", polyline: "LineString", polygon: "Polygon", rectangle: "Circle", circle: "Circle",
        freehandPolyline: "LineString", freehandPolygon: "Polygon", text: "Point" }[name];
      draw = new ol.interaction.Draw({ type, ...(name === "rectangle" ? { geometryFunction: ol.interaction.Draw.createBox() } : {}),
        ...(name.startsWith("freehand") || name === "rectangle" || name === "circle" ? { freehand: true } : {}),
        // A text is placed only once it has its words.
        ...(name === "text" ? { condition: e => ol.events.condition.noModifierKeys(e) && textReady() } : {}) });
      draw.on("drawstart", ev => {
        sketch = true; edits();
        const g = ev.feature.getGeometry();
        // Each segment's length while drawing, and the guides from its last side (steps 54–55).
        if (name !== "point" && name !== "text") aids.sketch(g);
        // The measurement while drawing, at the newest point, where the reader has it on.
        if (name !== "point" && name !== "text") {
          const at = () => g.getType() === "Polygon" ? (g.getCoordinates()[0] || []).slice(-2)[0] || g.getFirstCoordinate() : g.getLastCoordinate();
          const show = () => {
            // An area is measured once it has three corners; before that it has none (D7).
            const thin = g.getType() === "Polygon" && ((g.getCoordinates()[0] || []).length < 4 || !(Math.abs(g.getArea()) > 0));
            const text = tipOn && !thin ? measureGeom(g, true) : "";
            tipEl.textContent = text; tipEl.hidden = !text;
            if (text) tip.setPosition(at());
          };
          sketchKeys.push(g.on("change", show)); show();
        }
        if (name !== "polyline" && name !== "polygon") return;
        const points = () => { const c = g.getCoordinates(); return name === "polygon" ? Math.max(0, (c[0] || []).length - 2) : Math.max(0, c.length - 1); };
        sketchKeys.push(g.on("change", () => {
          if (byKey) return;
          const n = points();
          if (n > added) {
            added = n;
            says.textContent = t(coarse() ? "Point {0} added. Tap Finish to end." : "Point {0} added. Double-click, or press Finish, to end.", added);
          } else if (n < added) added = n;
        }));
      });
      draw.on("drawabort", () => { unSketch(); aids.sketch(null); sketch = false; added = 0; last = null; tipEl.hidden = true; edits(); });
      draw.on("drawend", ev => {
        unSketch(); aids.sketch(null); sketch = false; added = 0; last = null; tipEl.hidden = true;
        const g = ev.feature.getGeometry();
        // A circle is kept as the polygon it looks like, so it is measured, and could be printed, as one.
        add(g.getType() === "Circle" ? ol.geom.Polygon.fromCircle(g, 64) : g, name);
      });
      ctx.map.addInteraction(draw);
      refreshSnap(); refreshAids();
      ctx.claimed = true;
      keys.hidden = false;
      textRow.hidden = name !== "text";
      finishKey.hidden = !pointwise(name);
      addLabel();
      showCross();
      says.textContent = t(coarse() ? touchHow[name] : howTo[name]);
      // D3: the keys this shows (Finish among them) are brought into the widget's view.
      requestAnimationFrame(() => { reveal(keys); reveal(says); });
      if (name === "text") textIn.focus();
    };
    // The map's centre, used as the next point of what is being drawn.
    const centre = () => {
      if (!draw) return;
      const c = ctx.map.getView().getCenter();
      if (tool === "point") return add(new ol.geom.Point(c), "point");
      if (tool === "text") return textReady() && add(new ol.geom.Point(c), "text");
      if (pointwise(tool)) {
        if (last && last[0] === c[0] && last[1] === c[1]) { says.textContent = t("Pan the map before adding the next point: it would be on the last one."); return; }
        byKey = true;
        try { draw.appendCoordinates([c]); } finally { byKey = false; }
        last = c; added += 1; sketch = true; edits();
        says.textContent = t("Point {0} added. Press Shift+Enter on the map, or Finish, to end.", added);
        return;
      }
      if (!first) {
        first = c;
        marks.clear(); marks.addFeature(new ol.Feature(new ol.geom.Point(c)));
        says.textContent = t(tool === "circle" ? "Centre set. Pan to the edge and press Enter again." : "First corner set. Pan to the opposite corner and press Enter again.");
        addLabel();
        return;
      }
      const a = first;
      first = null; marks.clear(); addLabel();
      const g = tool === "circle" ? ol.geom.Polygon.fromCircle(new ol.geom.Circle(a, Math.hypot(c[0] - a[0], c[1] - a[1])), 64)
        : ol.geom.Polygon.fromExtent(ol.extent.boundingExtent([a, c]));
      if (!ol.extent.getArea(g.getExtent())) { says.textContent = t("Pan the map before pressing Enter again: the shape has no size yet."); first = a; marks.addFeature(new ol.Feature(new ol.geom.Point(a))); return; }
      add(g, tool);
    };
    // Escape takes back what is being drawn; with nothing begun, it lets the shape go.
    const cancel = () => {
      if (!draw) return false;
      if (!sketch && !first) { stop(); says.textContent = t("Choose a shape to draw on the map."); return true; }
      draw.abortDrawing(); first = null; sketch = false; added = 0; last = null; marks.clear(); edits(); addLabel();
      says.textContent = t("Drawing cancelled.");
      return true;
    };
    target.addEventListener("keydown", e => {
      if (changing && !e.target.closest("button, a, input, select")) {
        // Delete takes the chosen drawing away, Escape stops changing (step 29).
        if (/^(Delete|Backspace)$/.test(e.key) && chosen) { e.preventDefault(); removeChosen(); }
        else if (e.key === "Escape") { e.preventDefault(); leaveChange(); says.textContent = t("Choose a shape to draw on the map."); }
        return;
      }
      if (!draw || e.target.closest("button, a, input, select")) return;
      if (e.key === "Escape" && cancel()) { e.preventDefault(); return; }
      if (e.key !== "Enter") return;
      e.preventDefault();
      if (e.shiftKey && pointwise(tool)) draw.finishDrawing(); else centre();
    });
    // Enter in the text field places the text at the map's centre, as the button beside it does.
    textIn.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); centre(); } });
    wrap.addEventListener("keydown", e => {
      if (e.key !== "Escape") return;
      if (cancel()) e.preventDefault();
      else if (changing && !e.target.closest("select")) { e.preventDefault(); leaveChange(); change.focus(); says.textContent = t("Choose a shape to draw on the map."); }
    });
    const removeChosen = () => {
      const all = order(), i = all.indexOf(chosen), f = chosen;
      record({ remove: [f] });
      source.removeFeature(f);
      const rest = order();
      if (rest.length) { choose(rest[Math.min(i, rest.length - 1)], false); sayAll(t("Deleted. Drawings on the map: {0}.", rest.length), describe(chosen)); }
      else { sayAll(t("Deleted. Drawings on the map: {0}.", rest.length)); chosen = null; edits(); }
    };
    // A drawing chosen in Undo's or Redo's wake that is no longer on the map is chosen no longer.
    const settle = () => { if (chosen && !has(chosen)) choose(null, false); else source.changed(); };
    // The look chosen again changes the chosen drawing, as a step Undo takes back.
    wrap.addEventListener("change", e => {
      if (e.target.matches("[data-opt]")) {
        if (e.target.dataset.opt === "snap") { snapOn = e.target.checked; refreshSnap(); refreshAids(); }
        else if (e.target.dataset.opt === "seg") { aids.set("segments", e.target.checked); source.changed(); }
        else if (e.target.dataset.opt === "grid") { aids.set("grid", e.target.checked); refreshAids(); }
        else if (e.target.dataset.opt === "guides") { aids.set("guides", e.target.checked); refreshAids(); }
        else { tipOn = e.target.checked; if (!tipOn) tipEl.hidden = true; }
        return;
      }
      if (e.target.dataset.snaplayer) {
        if (e.target.checked) snapLayers.add(e.target.dataset.snaplayer); else snapLayers.delete(e.target.dataset.snaplayer);
        refreshSnap(); refreshAids();
        return;
      }
      if (!e.target.matches("[data-colour], [data-width], [data-fill], [data-shape]") || !changing || !chosen) return;
      const was = { colour: chosen.get("colour"), width: chosen.get("width"), fill: chosen.get("fill"), shape: chosen.get("shape") };
      const now = looksNow();
      record({ props: true, f: chosen, before: was, after: now });
      chosen.setProperties(now);
      edits();
      says.textContent = t("Drawing changed.");
    });
    // A unit chosen again relabels every drawing, and the reader hears the newest in it.
    wrap.addEventListener("change", e => {
      if (!e.target.matches("[data-unit]")) return;
      source.changed();
      const kind = e.target.dataset.unit;
      const type = { Polyline: "LineString", Polygon: "Polygon", Point: "Point" }[kind];
      const all = source.getFeatures().filter(f => f.get("kind") !== "text" && f.getGeometry().getType() === type);
      const newest = all[all.length - 1];
      const unit = tw(unitWords[e.target.value] || e.target.value);
      says.textContent = newest
        ? tn({ Polyline: "Unit for lengths: {0}. The last: {1}.", Polygon: "Unit for areas: {0}. The last: {1}.", Point: "Unit for coordinates: {0}. The last: {1}." }[kind], unit, measured(newest))
        : tn({ Polyline: "Unit for lengths: {0}.", Polygon: "Unit for areas: {0}.", Point: "Unit for coordinates: {0}." }[kind], unit);
    });
    wrap.addEventListener("click", e => {
      const b = e.target.closest("button");
      if (!b || b.disabled) return;
      if (b.dataset.tool) { if (b.getAttribute("aria-pressed") === "true") { stop(); says.textContent = t("Choose a shape to draw on the map."); } else start(b.dataset.tool); }
      else if (b.dataset.edit === "change") { if (changing) { leaveChange(); says.textContent = t("Choose a shape to draw on the map."); } else startChange(); }
      else if (b.dataset.pick === "prev" || b.dataset.pick === "next") {
        const all = order(), i = all.indexOf(chosen), n = all.length;
        choose(all[((i < 0 ? 0 : i) + (b.dataset.pick === "next" ? 1 : n - 1)) % n]);
      } else if (b.dataset.pick === "centre" && chosen) {
        // Moved by the keys: pan the map to where it goes, then move it to the centre (the way the tools draw).
        const g = chosen.getGeometry(), was = g.clone(), c = ctx.map.getView().getCenter(), m = ol.extent.getCenter(g.getExtent());
        g.translate(c[0] - m[0], c[1] - m[1]);
        record({ geom: true, f: chosen, before: was, after: g.clone() });
        edits(); says.textContent = changedSay(chosen);
      } else if (/^(turnl|turnr|grow|shrink)$/.test(b.dataset.pick) && chosen) {
        // Turned 15° about its middle, or made a quarter larger or a fifth smaller, as a step Undo takes back (step 54).
        const g = chosen.getGeometry(), was = g.clone(), m = ol.extent.getCenter(g.getExtent());
        if (b.dataset.pick === "turnl") g.rotate(Math.PI / 12, m);
        else if (b.dataset.pick === "turnr") g.rotate(-Math.PI / 12, m);
        else g.scale(b.dataset.pick === "grow" ? 1.25 : 0.8, undefined, m);
        record({ geom: true, f: chosen, before: was, after: g.clone() });
        edits(); says.textContent = changedSay(chosen);
      } else if (b.dataset.pick === "delete" && chosen) removeChosen();
      else if (b.dataset.file === "export") {
        const all = order().map(f => { const c = f.clone(); c.unset("n"); return c; });
        const text = new ol.format.GeoJSON().writeFeatures(all, { dataProjection: "EPSG:4326", featureProjection: projection, decimals: 7 });
        const a = document.createElement("a");
        a.href = URL.createObjectURL(new Blob([text], { type: "application/geo+json" }));
        a.download = "drawings.geojson";
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(a.href), 1000);
        says.textContent = t("Drawings downloaded: {0}.", all.length);
      } else if (b.dataset.file === "import") fileIn.click();
      else if (b.dataset.key === "add") centre();
      else if (b.dataset.key === "finish") draw && draw.finishDrawing();
      else if (b.dataset.edit === "undo" && sketch && draw && pointwise(tool)) {
        // While a line or an area is being drawn, Undo takes back its last point, as a sketch does.
        draw.removeLastPoint();
        added = Math.max(0, added - 1); last = null;
        says.textContent = t("Point removed.");
      } else if (b.dataset.edit === "undo") {
        const op = done.pop();
        if (op) { flip(op, true); undone.push(op); }
        settle();
        says.textContent = t("Undone. Drawings on the map: {0}.", count());
        edits();
      } else if (b.dataset.edit === "redo") {
        const op = undone.pop();
        if (op) { flip(op, false); done.push(op); }
        settle();
        says.textContent = t("Redone. Drawings on the map: {0}.", count());
        edits();
      } else if (b.dataset.edit === "clear") {
        // Clear is a step too, so Undo brings the drawings back.
        const all = order();
        if (all.length) { done.push({ remove: all }); undone.length = 0; }
        source.clear();
        chosen = null;
        says.textContent = t("Cleared.");
        edits();
      }
    });
    // A file of drawings, GeoJSON as Download writes it or as another program does: each point, line and area in it
    // is drawn, with the look it carries where Draw has that look, at most 1,000 of them; the map is fitted to them.
    if (fileIn) fileIn.addEventListener("change", async () => {
      const file = fileIn.files && fileIn.files[0];
      fileIn.value = "";
      if (!file) return;
      if (file.size > 5 * 1024 * 1024) { says.textContent = t("“{0}” is too large: a file of drawings can be at most 5 MB.", file.name); return; }
      let read;
      try { read = new ol.format.GeoJSON().readFeatures(await file.text(), { dataProjection: "EPSG:4326", featureProjection: projection }); }
      catch { says.textContent = t("“{0}” is not a GeoJSON file.", file.name); return; }
      const made = [];
      for (const f of read) {
        const g = f.getGeometry();
        if (!g) continue;
        const type = g.getType();
        const parts = type === "MultiPolygon" ? g.getPolygons() : type === "MultiLineString" ? g.getLineStrings() : type === "MultiPoint" ? g.getPoints() : [g];
        for (const part of parts) {
          if (made.length >= 1000) break;
          const props = X.drawingFromFile(f.getProperties(), part.getType());
          if (!props) continue;
          const nf = new ol.Feature(part);
          nf.setProperties({ ...props, n: ++seq });
          made.push(nf);
        }
      }
      if (!made.length) { says.textContent = t("“{0}” has no drawing that can be read.", file.name); return; }
      if (changing) leaveChange();
      source.addFeatures(made);
      record({ add: made });
      edits();
      const ext = ol.extent.createEmpty();
      for (const f of made) ol.extent.extend(ext, f.getGeometry().getExtent());
      ctx.map.getView().fit(ext, { padding: [40, 40, 40, 40], maxZoom: 17, duration: 250 });
      says.textContent = t("Drawings added from “{0}”: {1}.", file.name, made.length);
    });
  }

  /**
   * A Near Me (ADR-361 §5.26, format §5.17): a location — a point chosen on the map, or the map's centre — and a
   * distance, and each layer it searches lists what is within that distance of it, nearest first, with how far each
   * is; or, where the widget searches the map's area, what is in view. What is found is drawn on the map in the
   * layer's colour with the area searched, and choosing a result zooms to it.
   */
  DRAW["arcgis/near-me"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("near-me", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/near-me");
    const m = state.model.widgets[mapId] || {};
    const o = X.nearMeOptions(w, ((m.useDataSources || [])[0] || {}).dataSourceId);
    const layers = o.layers.filter(l => X.layerSource(state.model, l.use));
    if (!layers.length) { frame.innerHTML = `<p class="xbBox">${h(t("No layer is chosen for this widget to search yet."))}</p>`; return; }
    const uid = `xbN-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const unitName = { meters: "Meters", kilometers: "Kilometers", feet: "Feet", miles: "Miles", yards: "Yards" };
    const wrap = document.createElement("div");
    wrap.className = "xbNear";
    moreBelow(wrap);
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Near me"));
    wrap.innerHTML = (o.heading ? `<h3 class="xbNearHead"><bdi translate="no">${h(o.heading)}</bdi></h3>` : "")
      + (o.prompt ? `<p class="xbHint" translate="no" dir="auto"${o.promptStyle ? ` style="${h(o.promptStyle)}"` : ""}>${h(o.prompt)}</p>` : "")
      + `<div class="xbNearWhere">${o.area ? `<button type="button" data-near="area">${h(t("Search this map area"))}</button>` : ""}
          ${o.tools.includes("point") ? `<button type="button" data-near="pick" aria-pressed="false">${h(t("Choose a point on the map"))}</button>` : ""}
          ${o.tools.includes("polyline") ? `<button type="button" data-near="line" aria-pressed="false" aria-keyshortcuts="Enter Shift+Enter Escape">${h(t("Draw a line on the map"))}</button>` : ""}
          ${o.tools.includes("polygon") ? `<button type="button" data-near="polygon" aria-pressed="false" aria-keyshortcuts="Enter Shift+Enter Escape">${h(t("Draw an area on the map"))}</button>` : ""}
          ${o.tools.includes("point") ? `<button type="button" data-near="centre">${h(t("Use the map's centre"))}</button>` : ""}
          ${o.tools.includes("point") ? `<button type="button" data-near="here">${h(t("Use my location"))}</button>` : ""}
          <button type="button" class="xbNearFinish" hidden>${h(t("Finish"))}</button></div>`
      + (o.address ? `<form class="xbNearAddr" hidden novalidate><label for="${uid}-a">${h(t("Search from an address"))}</label>
          <span class="xbNearAddrRow"><input type="text" id="${uid}-a" dir="auto" autocomplete="street-address"><button type="submit">${h(t("Search"))}</button></span>
          <p class="xbNearError" id="${uid}-ae" hidden></p></form>` : "")
      + (o.changeDistance ? `<div class="xbNearDist"><label for="${uid}-d">${h(t("Distance"))}</label>
          <input type="text"${NUMBER_ATTRS} id="${uid}-d" value="${h(o.distance ? localNumber(o.distance) : "")}">
          <p class="xbNearError" id="${uid}-de" hidden></p>
          <label for="${uid}-u">${h(t("Distance unit"))}</label><select id="${uid}-u">${Object.keys(unitName).map(u =>
            `<option value="${u}"${u === o.unit ? " selected" : ""}>${h(t(unitName[u]))}</option>`).join("")}</select></div>` : "")
      + `<p class="xbNearSays" role="status" aria-live="polite"></p><div class="xbNearResults"></div>
         <button type="button" class="xbNearClear" hidden>${h(t("Clear results"))}</button>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbNearSays").textContent = t("The map this widget follows is not drawn here."); return; }
      nearTool(o, layers, ctx, wrap, uid, w);
    });
  };

  /** The Near Me widget's search on one drawn map. */
  function nearTool(o, layers, ctx, wrap, uid, w) {
    const says = wrap.querySelector(".xbNearSays"), results = wrap.querySelector(".xbNearResults"), clear = wrap.querySelector(".xbNearClear");
    const pick = wrap.querySelector('[data-near="pick"]');
    // The first way to give a location, for the focus to go back to.
    const firstWay = () => wrap.querySelector('[data-near="centre"], [data-near="pick"], [data-near="line"], [data-near="polygon"], [data-near="area"]');
    const lang = document.documentElement.lang || undefined;
    const src = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: src, zIndex: 58, style: f => {
      const colour = f.get("colour") || "#7a3ff2";
      if (f.get("leg")) return new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#0b62a4", width: 3, lineDash: [4, 6] }) });
      if (f.get("route")) return [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 7 }) }), new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#0b62a4", width: 4 }) })];
      // The author's search-area symbol and sketch colour where the widget has them (step 64).
      const a = o.areaStyle;
      if (f.get("area")) return a ? new ol.style.Style({ stroke: a.stroke && a.width ? new ol.style.Stroke({ color: a.stroke, width: a.width, lineDash: a.dash || undefined }) : undefined, fill: a.fill ? new ol.style.Fill({ color: a.fill }) : undefined })
        : new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#1565d8", width: 2, lineDash: [6, 4] }), fill: new ol.style.Fill({ color: "rgba(21,101,216,.06)" }) });
      const sk = o.sketch || "#1565d8";
      if (f.get("here")) return new ol.style.Style({ image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color: sk }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }),
        stroke: new ol.style.Stroke({ color: sk, width: 3 }), fill: new ol.style.Fill({ color: [...ol.color.asArray(sk).slice(0, 3), 0.1] }) });
      return new ol.style.Style({ image: new ol.style.Circle({ radius: 8, stroke: new ol.style.Stroke({ color: colour, width: 3 }) }), stroke: new ol.style.Stroke({ color: colour, width: 3 }) });
    } }));
    const distanceIn = () => {
      const d = wrap.querySelector(`#${uid}-d`), u = wrap.querySelector(`#${uid}-u`);
      // As the reader writes a number: "1,5" in Turkish is one and a half (ux review 21's rule, step 33).
      return { value: d ? (String(d.value).trim() === "" ? NaN : distanceOf(d)) : o.distance, unit: u ? u.value : o.unit, input: d };
    };
    const fieldError = wrap.querySelector(`#${uid}-de`);
    const unsay = () => {
      const d = wrap.querySelector(`#${uid}-d`);
      if (d) { d.removeAttribute("aria-invalid"); d.removeAttribute("aria-describedby"); }
      if (fieldError) { fieldError.hidden = true; fieldError.textContent = ""; }
    };
    wrap.querySelector(`#${uid}-d`)?.addEventListener("input", unsay);
    // A distance said as Near Me says it: at most two decimals, none that are only zeros.
    const lengthText = (metres, unit) => {
      const [symbol, size] = D.LENGTH_UNITS[unit] || D.LENGTH_UNITS.kilometers;
      return `${(metres / size).toLocaleString(lang, { maximumFractionDigits: 2 })} ${symbol}`;
    };
    // The status, a node for each part, so an author's layer name is left as written and the rest is translated.
    const say = parts => says.replaceChildren(...parts.map(p => {
      if (typeof p === "string") return p;
      const sp = document.createElement("span");
      sp.setAttribute("translate", "no"); sp.setAttribute("dir", "auto");
      sp.textContent = p.own;
      return sp;
    }));
    let found = [], layerAt = [], lastWhere = null;
    // Set location from another widget's records (ADR-361 §5.35 step 50): one point is a point; several shapes, or one
    // line or area, are the shape searched around.
    nearSetters.set(w.id, async geometries => {
      const proj = view.getProjection();
      const read = geometries.map(g => { try { return ESRI_JSON.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: proj }); } catch { return null; } }).filter(Boolean);
      if (read.length === 1 && read[0].getType() === "Point") { await search({ point: read[0].getCoordinates() }); return; }
      const polys = read.flatMap(g => (g.getType() === "Polygon" ? [g.getCoordinates()] : g.getType() === "MultiPolygon" ? g.getCoordinates() : []));
      const lines = read.flatMap(g => (g.getType() === "LineString" ? [g.getCoordinates()] : g.getType() === "MultiLineString" ? g.getCoordinates() : []));
      const points = read.flatMap(g => (g.getType() === "Point" ? [g.getCoordinates()] : g.getType() === "MultiPoint" ? g.getCoordinates() : []));
      const shape = polys.length ? (polys.length === 1 ? new ol.geom.Polygon(polys[0]) : new ol.geom.MultiPolygon(polys))
        : lines.length ? (lines.length === 1 ? new ol.geom.LineString(lines[0]) : new ol.geom.MultiLineString(lines)) : new ol.geom.MultiPoint(points);
      await search({ shape });
    });
    // Data actions on what was found, a group a layer.
    if (!EDITING() && X.dataActionsOf(state.model, w)) {
      const daBtn = actionsButton(w.id, w, async () => found.map((rows, li) => {
        const layer = layerAt[li];
        if (!rows || !rows.length || !layer) return null;
        const idField = (layer.info && layer.info.objectIdField) || "OBJECTID";
        return { label: tn("Found in {0}", layers[li].label), level: "loaded", layer, idField, use: layers[li].use, name: layers[li].label,
          ids: rows.map(r => recordId(r.attributes, idField)).filter(Boolean) };
      }).filter(Boolean), D.stripTags(w.label || "") || t("Near me"));
      daBtn.classList.add("xbDaInline");
      says.after(daBtn);
    }
    const view = ctx.map.getView();
    const reset = () => { src.clear(); results.replaceChildren(); clear.hidden = true; found = []; layerAt = []; for (const l of layers) publishOutput(l.output, ""); };
    const search = async where => {
      const dist = distanceIn();
      // Around a point, a distance is needed; around a line or an area, none means what it touches.
      const around = where.point || where.shape;
      const tooFar = around && dist.value * (X.NEAR_UNITS[dist.unit] || X.NEAR_UNITS.kilometers)[1] > NEAR_MAX;
      const bad = where.point ? !(dist.value > 0) : where.shape ? !(dist.value >= 0) : false;
      if (around && (bad || tooFar)) {
        const notNumber = dist.input && String(dist.input.value).trim() !== "" && !Number.isFinite(dist.value);
        const text = notNumber ? t("Enter a number, such as 2 or 0.5.") : tooFar ? t("Enter a distance of at most {0}.", lengthText(NEAR_MAX, dist.unit))
          : where.shape ? t("Enter a distance of 0 or more.") : t("Enter a distance greater than 0.");
        if (dist.input && fieldError) {
          fieldError.textContent = text;
          fieldError.hidden = false;
          dist.input.setAttribute("aria-invalid", "true");
          dist.input.setAttribute("aria-describedby", fieldError.id);
          dist.input.focus();
          says.textContent = "";
        } else says.textContent = text;
        return;
      }
      unsay();
      reset();
      lastWhere = where;
      says.textContent = t("Searching…");
      const metres = (Number(dist.value) || 0) * (X.NEAR_UNITS[dist.unit] || X.NEAR_UNITS.kilometers)[1];
      // The location is sent in the layer's own reference: the server does not reproject a geometry it is given.
      const inLayer = info => {
        const sr = (info && (info.sourceSpatialReference || (info.extent && info.extent.spatialReference) || info.spatialReference)) || {};
        const wkid = Number(sr.latestWkid || sr.wkid) || 4326;
        const code = wkid === 102100 || wkid === 102113 || wkid === 900913 ? 3857 : wkid;
        const proj = ol.proj.get(`EPSG:${code}`) || ol.proj.get("EPSG:4326");
        const id = Number(String(proj.getCode()).split(":")[1]);
        if (where.point) {
          const c = ol.proj.transform(where.point, view.getProjection(), proj);
          return [{ x: c[0], y: c[1], spatialReference: { wkid: id } }, "esriGeometryPoint", id];
        }
        if (where.shape) {
          const g = where.shape.clone().transform(view.getProjection(), proj);
          // Several records set as the location (step 50) are one shape of their kind.
          if (g.getType() === "MultiPoint") return [{ points: g.getCoordinates(), spatialReference: { wkid: id } }, "esriGeometryMultipoint", id];
          if (g.getType() === "MultiLineString") return [{ paths: g.getCoordinates(), spatialReference: { wkid: id } }, "esriGeometryPolyline", id];
          if (g.getType() === "MultiPolygon") return [{ rings: g.getCoordinates(false).flat(), spatialReference: { wkid: id } }, "esriGeometryPolygon", id];
          return g.getType() === "LineString" ? [{ paths: [g.getCoordinates()], spatialReference: { wkid: id } }, "esriGeometryPolyline", id]
            // Shell clockwise, as ArcGIS reads rings: an area drawn the other way round was refused as a hole.
            : [{ rings: g.getCoordinates(false), spatialReference: { wkid: id } }, "esriGeometryPolygon", id];
        }
        const e = ol.proj.transformExtent(view.calculateExtent(ctx.map.getSize()), view.getProjection(), proj);
        return [{ xmin: e[0], ymin: e[1], xmax: e[2], ymax: e[3], spatialReference: { wkid: id } }, "esriGeometryEnvelope", id];
      };
      // The latitudes the search reaches: the point's, or the shape's extent's.
      const reachLats = () => {
        if (where.point) return [ol.proj.toLonLat(where.point, view.getProjection())[1]];
        const e = ol.proj.transformExtent(where.shape.getExtent(), view.getProjection(), "EPSG:4326");
        return [e[1], e[3]];
      };
      if (where.point) {
        const ll = ol.proj.toLonLat(where.point, view.getProjection());
        src.addFeature(new ol.Feature({ geometry: ol.geom.Polygon.circular(ll, metres, 64).transform("EPSG:4326", view.getProjection()), area: true }));
        src.addFeature(new ol.Feature({ geometry: new ol.geom.Point(where.point), here: true }));
      }
      if (where.shape) src.addFeature(new ol.Feature({ geometry: where.shape, here: true }));
      let total = 0;
      const counts = [], failures = [];
      for (const [li, l] of layers.entries()) {
        let rows = [], values = null;
        try {
          const layer = await Dash.layerFor(X.layerSource(state.model, l.use));
          const info = layer.info || {};
          const [geometry, geometryType, inSR] = inLayer(info);
          const params = { f: "json", where: layer.definitionExpression || "1=1", geometry: JSON.stringify(geometry), geometryType, inSR: String(inSR),
            spatialRel: "esriSpatialRelIntersects", outFields: "*", returnGeometry: "true", outSR: "4326", resultRecordCount: "1000" };
          // A layer in Web Mercator measured a distance in its own metres, true ones only at the equator — at Ankara 3.5 km
          // reached 2.7 (§5.35 step 33). This server measures on the ellipsoid since D-653 (2026-12-23); the stretch and
          // the cut below stay for a server that does not, and cost this one only rows it leaves out again.
          const stretch = around && metres > 0 && [3857, 102100, 102113, 900913].includes(Number(inSR)) ? X.mercatorStretch(reachLats()) : 1;
          if (around && metres > 0) { params.distance = String(metres * stretch); params.units = "esriSRUnit_Meter"; }
          const body = await Dash.api(`${layer.url}/query`, params);
          const name = l.displayField || info.displayField || info.objectIdField || "OBJECTID";
          rows = (body.features || []).map(f => {
            let distance = 0;
            if (around && ESRI_JSON && f.geometry) {
              const g = ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:4326", featureProjection: view.getProjection() });
              // From a point, to the feature's nearest point; from a line or an area, between their nearest points,
              // found by going once each way — what an area holds is at none.
              const from = where.point || where.shape.getClosestPoint(ol.extent.getCenter(g.getExtent()));
              const near = g.getClosestPoint(from);
              const inside = where.shape && where.shape.getType() === "Polygon" && where.shape.intersectsCoordinate(near);
              const back = where.shape ? where.shape.getClosestPoint(near) : from;
              distance = inside ? 0 : ol.sphere.getDistance(ol.proj.toLonLat(back, view.getProjection()), ol.proj.toLonLat(near, view.getProjection()));
            }
            return { name: f.attributes ? f.attributes[name] : "", geometry: f.geometry, distance, attributes: f.attributes || {} };
          });
          if (stretch > 1) rows = rows.filter(r => r.distance <= metres + 0.5);
          rows = X.nearSorted(rows, l);
          // A summary (step 22) is the server's statistics over every feature found, not only the first thousand; where
          // they cannot be asked for, the features that came are added up instead.
          if (l.type === "summary" && l.summary.length && stretch > 1 && (body.features || []).length < 1000) values = X.nearSummaryOf(rows, l.summary);
          else if (l.type === "summary" && l.summary.length) {
            try {
              const sp = { ...params, outFields: "", returnGeometry: "false", outStatistics: JSON.stringify(X.nearSummaryStatistics(l.summary)) };
              delete sp.resultRecordCount; delete sp.outSR;
              const sb = await Dash.api(`${layer.url}/query`, sp);
              const a = ((sb.features || [])[0] || {}).attributes || {};
              const at = i => (a[`s${i}`] !== undefined ? a[`s${i}`] : a[`S${i}`]);
              values = l.summary.map((f, i) => (at(i) === null || at(i) === undefined ? (f.stat === "COUNT" ? 0 : null) : Number(at(i))));
            } catch { values = X.nearSummaryOf(rows, l.summary); }
          }
        } catch (e) {
          failures.push([l.label, failure(e)]);
          const box = document.createElement("details");
          box.className = "xbNearLayer";
          box.open = true;
          const sum = document.createElement("summary");
          const lab = document.createElement("span");
          lab.setAttribute("translate", "no"); lab.setAttribute("dir", "auto");
          lab.textContent = l.label;
          sum.append(lab);
          const p = document.createElement("p");
          p.className = "xbNearError";
          p.textContent = t("This layer could not be searched: {0}", failure(e));
          box.append(sum, p);
          results.append(box);
          continue;
        }
        found[li] = rows;
        layerAt[li] = await Dash.layerFor(X.layerSource(state.model, l.use));
        // What the layer lists is its output (step 51).
        if (l.output) {
          const idField = (layerAt[li].info || {}).objectIdField || "OBJECTID";
          publishOutput(l.output, idsWhere(idField, rows.map(r => recordId(r.attributes, idField)).filter(v => v !== null && v !== undefined && v !== "")));
        }
        total += rows.length;
        counts.push([l.label, rows.length]);
        if (l.highlight && ESRI_JSON) for (const r of rows) if (r.geometry) {
          const g = ESRI_JSON.readGeometry(r.geometry, { dataProjection: "EPSG:4326", featureProjection: view.getProjection() });
          src.addFeature(new ol.Feature({ geometry: g, colour: l.colour }));
        }
        const box = document.createElement("details");
        box.className = "xbNearLayer";
        // The nearest one is the answer a closest analysis gives: it is shown, not folded away.
        box.open = l.open || l.type === "closest" || layers.length === 1;
        const sum = document.createElement("summary");
        const lab = document.createElement("span");
        lab.setAttribute("translate", "no"); lab.setAttribute("dir", "auto");
        lab.textContent = l.label;
        sum.append(lab);
        if (l.count) { const n = document.createElement("span"); n.className = "xbNearCount"; n.textContent = ` (${rows.length.toLocaleString(lang)})`; sum.append(n); }
        box.append(sum);
        // The list of a set of rows, each a button that goes to its feature; `ri` is the row's place in `rows`.
        const listOf = set => {
          const ul = document.createElement("ul");
          set.forEach(r => {
            const ri = rows.indexOf(r);
            const li2 = document.createElement("li");
            const b = document.createElement("button");
            b.type = "button";
            b.dataset.l = String(li); b.dataset.r = String(ri);
            const nm = document.createElement("span");
            nm.setAttribute("translate", "no"); nm.setAttribute("dir", "auto");
            nm.textContent = r.name === null || r.name === undefined || r.name === "" ? "—" : String(r.name);
            b.append(nm);
            if (around && l.approx) {
              const sep = document.createElement("span"); sep.className = "xbSr"; sep.textContent = ",";
              const d = document.createElement("span"); d.className = "xbNearDistance";
              // Searched from points (the records a page's address selects), a result at one is at no distance, not in a shape (ux review 30, D5).
              const fromPoints = where.shape && typeof where.shape.getType === "function" && /Point/.test(where.shape.getType());
              d.textContent = where.shape && !(r.distance > 0) && !fromPoints ? t("inside the shape") : lengthText(r.distance || 0, dist.unit);
              b.append(sep, " ", d);
            }
            li2.append(b);
            // Its details, as Near Me opens a result (§5.35 step 33): the pop-up's fields, and the way there.
            const more = document.createElement("button");
            more.type = "button";
            more.className = "xbNearMore";
            more.dataset.ml = String(li); more.dataset.mr = String(ri);
            more.setAttribute("aria-expanded", "false");
            more.setAttribute("aria-controls", `${uid}-d${li}-${ri}`);
            // Which result's details: its name, said after "Details" by a screen reader among a list of them.
            nm.id = `${uid}-n${li}-${ri}`;
            more.setAttribute("aria-describedby", nm.id);
            more.textContent = t("Details");
            const panel = document.createElement("div");
            panel.className = "xbNearDetails";
            panel.id = `${uid}-d${li}-${ri}`;
            panel.hidden = true;
            li2.append(more, panel);
            ul.append(li2);
          });
          return ul;
        };
        // Groups by a field (`groupFeatures`), and again by a second: a heading each with its count, then its rows.
        const grouped = (groups, level) => {
          const frag = document.createDocumentFragment();
          for (const g of groups) {
            const head = document.createElement(`h${Math.min(6, (o.heading ? 4 : 3) + level)}`);
            head.className = "xbNearGroup";
            head.dataset.level = String(level);
            const name = document.createElement("span");
            if (g.label === null) name.textContent = t("No value");
            else { name.setAttribute("translate", "no"); name.setAttribute("dir", "auto"); name.textContent = g.label; }
            const n = document.createElement("span"); n.className = "xbNearCount"; n.textContent = ` (${g.rows.length.toLocaleString(lang)})`;
            head.append(name, n);
            frag.append(head, g.groups ? grouped(g.groups, level + 1) : listOf(g.rows));
          }
          return frag;
        };
        if (rows.length && l.type === "summary") {
          // What the features found add up to, each with the author's label; a count where nothing else is asked.
          const dl = document.createElement("dl");
          dl.className = "xbNearSummary";
          const pairs = l.summary.length ? l.summary.map((f, i) => [f.label, values[i] === null || !Number.isFinite(values[i]) ? "—"
            : new Intl.NumberFormat(lang, f.stat === "COUNT" ? {} : f.format).format(values[i]) + f.suffix, true])
            : [[t("Features found"), rows.length.toLocaleString(lang), false]];
          for (const [label, value, authored] of pairs) {
            const dt = document.createElement("dt");
            if (authored) { dt.setAttribute("translate", "no"); dt.setAttribute("dir", "auto"); }
            dt.textContent = label;
            const dd = document.createElement("dd");
            const v = document.createElement("bdi");
            v.setAttribute("translate", "no");
            v.textContent = value;
            dd.append(v);
            dl.append(dt, dd);
          }
          box.append(dl);
        } else if (rows.length) {
          const groups = X.nearGroups(rows, l.group);
          box.append(groups ? grouped(groups, 0) : listOf(rows));
          if (l.exportFields.length) {
            const p = document.createElement("p");
            p.className = "xbNearExport";
            const b = document.createElement("button");
            b.type = "button";
            b.dataset.csv = String(li);
            b.textContent = t("Download these results (CSV)");
            p.append(b);
            box.append(p);
          }
        } else {
          const p = document.createElement("p");
          p.className = "xbHint";
          p.textContent = t(o.noResults || "No results found.");
          if (o.noneStyle) p.style.cssText = o.noneStyle;
          box.append(p);
        }
        results.append(box);
      }
      clear.hidden = false;
      const parts = [];
      if (counts.length) {
        if (!total) {
          parts.push(t(o.noResults || "No results found."));
          // Said once, in the status line, not again in empty groups (ux review 22, N3).
          results.replaceChildren();
          if (where.point || where.shape) parts.push(" ", t("Try a larger distance."));
          const area = src.getFeatures().find(f => f.get("area"));
          if (area) view.fit(area.getGeometry().getExtent(), { padding: [32, 32, 32, 32], duration: 300 });
        }
        else if (counts.length === 1) parts.push(where.point || (where.shape && metres > 0) ? t("Found: {0}, within {1}.", total.toLocaleString(lang), lengthText(metres, dist.unit))
          : where.shape ? t("Found where the shape is: {0}.", total.toLocaleString(lang)) : t("Found in this map area: {0}.", total.toLocaleString(lang)));
        else {
          // Each analysis is counted by itself: one feature can be the answer of two.
          parts.push(where.point || (where.shape && metres > 0) ? t("Within {0}:", lengthText(metres, dist.unit)) : where.shape ? t("Where the shape is:") : t("In this map area:"));
          counts.forEach(([label, n], i) => parts.push(" ", { own: label }, `: ${n.toLocaleString(lang)}`, i === counts.length - 1 ? "." : ","));
        }
      }
      for (const [label, why] of failures) parts.push(parts.length ? " " : "", t("Could not search {0}: {1}", label, why));
      say(parts);
      // Nothing found: the status line says it in the author's no-results style, the one place it is said (ux D2c).
      if (counts.length && !total && o.noneStyle && says.firstChild) {
        const sp = document.createElement("span");
        sp.style.cssText = o.noneStyle;
        sp.textContent = says.firstChild.textContent;
        says.firstChild.replaceWith(sp);
      }
    };
    /** A result's details opened or closed: its pop-up's fields, or the layer's, and a button for the way there. */
    function nearDetails(b) {
      const li = Number(b.dataset.ml), ri = Number(b.dataset.mr);
      const panel = document.getElementById(b.getAttribute("aria-controls"));
      const open = b.getAttribute("aria-expanded") !== "true";
      b.setAttribute("aria-expanded", String(open));
      b.textContent = t(open ? "Hide details" : "Details");
      if (!panel) return;
      panel.hidden = !open;
      if (!open || panel.childElementCount) return;
      const r = (found[li] || [])[ri], layer = layerAt[li];
      if (!r || !layer) return;
      const info = layer.info || {};
      const pop = layer.popupInfo && Array.isArray(layer.popupInfo.fieldInfos) ? layer.popupInfo.fieldInfos.filter(f => f && f.visible !== false && f.fieldName && !/^expression\//.test(f.fieldName)) : null;
      const fields = pop && pop.length ? pop.map(f => ({ name: f.fieldName, label: f.label || f.fieldName, format: f.format || null }))
        : (Array.isArray(info.fields) ? info.fields : []).filter(f => f && !/Geometry|OID|GlobalID|Blob|Raster/.test(String(f.type))).map(f => ({ name: f.name, label: f.alias || f.name, format: null }));
      const a = r.attributes || {};
      const value = n => { const k = Object.keys(a).find(x => x.toLowerCase() === String(n).toLowerCase()); return k === undefined ? null : a[k]; };
      const dl = document.createElement("dl");
      for (const f of fields) {
        const v = value(f.name);
        if (v === null || v === undefined || v === "") continue;
        const dt = document.createElement("dt"); dt.setAttribute("translate", "no"); dt.setAttribute("dir", "auto"); dt.textContent = f.label;
        const dd = document.createElement("dd"); dd.setAttribute("translate", "no"); dd.setAttribute("dir", "auto");
        dd.textContent = typeof Dash.displayValue === "function" ? String(Dash.displayValue(info, f.name, v, f.format, f.label) ?? "") : String(v);
        dl.append(dt, dd);
      }
      if (!dl.childElementCount) { const p = document.createElement("p"); p.className = "xbHint"; p.textContent = t("This feature has no details to show."); panel.append(p); }
      else panel.append(dl);
      if (lastWhere && (lastWhere.point || lastWhere.shape) && r.geometry) {
        const go = document.createElement("button");
        go.type = "button";
        go.dataset.route = `${li}:${ri}`;
        go.textContent = t("Directions from the search location");
        const out = document.createElement("p");
        out.className = "xbNearRoute";
        out.setAttribute("role", "status");
        panel.append(go, out);
      }
    }

    /**
     * The way from where the search was made to a result, by the organisation's route service (§5.35 step 33): its
     * length and time under the button, and the route drawn on the map in the result's colour.
     */
    async function nearRoute(b) {
      const [li, ri] = b.dataset.route.split(":").map(Number);
      const r = (found[li] || [])[ri], out = b.nextElementSibling;
      if (!r || !lastWhere || !out) return;
      const proj = view.getProjection();
      const g = ESRI_JSON.readGeometry(r.geometry, { dataProjection: "EPSG:4326", featureProjection: proj });
      const fromAt = lastWhere.point || lastWhere.shape.getClosestPoint(ol.extent.getCenter(g.getExtent()));
      const toAt = g.getClosestPoint(fromAt);
      const ends = [fromAt, toAt].map(c => { const ll = ol.proj.toLonLat(c, proj); return { x: ll[0], y: ll[1], name: "" }; });
      const hs = await helpersOf();
      const url = X.routeServiceUrl(null, (hs.route && hs.route.url) || "", location.origin);
      if (!url) { out.textContent = t("This organization has no route service. An administrator can choose one under Network services."); return; }
      b.setAttribute("aria-disabled", "true");
      out.textContent = t("Finding the route…");
      let answer = null;
      try {
        answer = await Dash.api(`${url}/solve`, { f: "json", stops: JSON.stringify(X.routeStops(ends)), returnDirections: "false", returnRoutes: "true", outSR: "4326" }, { method: "POST" });
      } catch { answer = null; }
      b.removeAttribute("aria-disabled");
      const route = answer && X.routeSteps(answer);
      if (!route || !route.paths.length) { out.replaceChildren(...[t("No route was found to this feature."), t("The place may be too far from a street.")].flatMap((x, i) => { const sp = document.createElement("span"); sp.textContent = x; return i ? [" ", sp] : [sp]; })); return; }
      for (const f of src.getFeatures().filter(f => f.get("route"))) src.removeFeature(f);
      const line = new ol.Feature({ geometry: new ol.geom.MultiLineString(route.paths).transform("EPSG:4326", proj), route: true, colour: "#0b62a4" });
      src.addFeature(line);
      // The route service counts from the street nearest each end; the walk to and from it is drawn dashed and counted
      // (ux review 22, N1).
      const first = route.paths[0][0], lastPath = route.paths[route.paths.length - 1], end = lastPath[lastPath.length - 1];
      const fromLl = [ends[0].x, ends[0].y], toLl = [ends[1].x, ends[1].y];
      const walk = X.geodesicMetres(fromLl, first) + X.geodesicMetres(end, toLl);
      for (const [p, q] of [[fromLl, first], [end, toLl]]) {
        if (X.geodesicMetres(p, q) < 1) continue;
        src.addFeature(new ol.Feature({ geometry: new ol.geom.LineString([p, q]).transform("EPSG:4326", proj), route: true, leg: true }));
      }
      const seen = ol.extent.clone(line.getGeometry().getExtent());
      ol.extent.extendCoordinate(seen, fromAt); ol.extent.extendCoordinate(seen, toAt);
      view.fit(seen, { padding: [48, 48, 48, 48], maxZoom: 17, duration: 300 });
      const unit = distanceIn().unit;
      const m = Math.max(1, Math.round(route.minutes + walk / 1000 / 5 * 60));
      out.textContent = t("The route is {0} long and takes about {1} min.", lengthText(route.km * 1000 + walk, unit), m.toLocaleString(lang));
    }

    /** A layer's results as a CSV file, with the fields the widget names and the distance where it names it. */
    function nearCsv(li) {
      const l = layers[li], rows = found[li] || [];
      if (!l || !rows.length) return;
      const unit = distanceIn().unit;
      const [symbol, size] = D.LENGTH_UNITS[unit] || D.LENGTH_UNITS.kilometers;
      const info = (layerAt[li] && layerAt[li].info) || {};
      const fieldOf = n => (Array.isArray(info.fields) ? info.fields : []).find(f => String(f.name).toLowerCase() === n.toLowerCase());
      const cols = l.exportFields.map(n => (n === "esriCTApproxDistance" ? { distance: true, label: `${t("Distance")} (${symbol})` } : { name: n, label: (fieldOf(n) || {}).alias || n, date: /Date/.test(String((fieldOf(n) || {}).type || "")) }));
      const cell = v => { const s = v === null || v === undefined ? "" : String(v); return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
      const lines = [cols.map(c => cell(c.label)).join(","), ...rows.map(r => cols.map(c => {
        if (c.distance) return cell(Math.round((r.distance / size) * 100) / 100);
        const a = r.attributes || {};
        const k = Object.keys(a).find(x => x.toLowerCase() === c.name.toLowerCase());
        const v = k === undefined ? null : a[k];
        return cell(c.date && v !== null && v !== undefined && Number.isFinite(Number(v)) ? new Date(Number(v)).toISOString() : v);
      }).join(","))];
      const blob = new Blob(["\uFEFF" + lines.join("\r\n")], { type: "text/csv;charset=utf-8" });
      const link = document.createElement("a");
      link.href = URL.createObjectURL(blob);
      link.download = `${(l.label || "near-me").replace(/[^\p{L}\p{N}_-]+/gu, "_")}.csv`;
      document.body.appendChild(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(link.href), 4000);
      says.textContent = tn(rows.length === 1 ? "One result downloaded." : "{0} results downloaded.", rows.length);
    }

    let picking = null, sketching = null;
    const finish = wrap.querySelector(".xbNearFinish");
    finish.addEventListener("click", () => { if (sketching) sketching.draw.finishDrawing(); });
    // The map's centre marked while the keys draw (ux review 7, N2), as Draw marks it.
    const mapEl = ctx.map.getTargetElement();
    let cross = mapEl.querySelector(":scope > .dbCrosshair");
    if (!cross) { cross = document.createElement("div"); cross.className = "dbCrosshair"; cross.hidden = true; cross.setAttribute("aria-hidden", "true"); mapEl.appendChild(cross); }
    const showCross = () => { cross.hidden = !sketching || byPointer() || !(mapEl.contains(document.activeElement) || finish.contains(document.activeElement)); };
    const byPointer = pointerLast(mapEl, () => setTimeout(showCross, 0), finish);
    mapEl.addEventListener("focusin", () => setTimeout(showCross, 0)); mapEl.addEventListener("focusout", () => setTimeout(showCross, 0));
    const stopPick = () => {
      if (picking) { ctx.map.un("singleclick", picking); picking = null; setTimeout(() => { if (!picking && !sketching) ctx.claimed = false; }, 0); }
      if (sketching) {
        if (finish.contains(document.activeElement)) wrap.querySelector(`[data-near="${sketching.kind}"]`)?.focus();
        ctx.map.removeInteraction(sketching.draw); sketching = null; setTimeout(() => { if (!picking && !sketching) ctx.claimed = false; }, 400);
      }
      finish.hidden = true; showCross();
      for (const b of wrap.querySelectorAll('[data-near="pick"], [data-near="line"], [data-near="polygon"]')) b.setAttribute("aria-pressed", "false");
      ctx.map.getTargetElement().style.cursor = "";
    };
    // A line or an area drawn as the location, as Draw draws one: a click a point and a double-click to finish, or,
    // without a pointer, Enter on the map for its centre and Shift+Enter to finish (§5.35 step 15).
    const sketch = kind => {
      stopPick();
      const b = wrap.querySelector(`[data-near="${kind}"]`);
      b.setAttribute("aria-pressed", "true");
      const draw = new ol.interaction.Draw({ type: kind === "line" ? "LineString" : "Polygon" });
      sketching = { kind, draw, points: 0, byKey: false };
      const coarse = window.matchMedia("(pointer:coarse)").matches;
      // Each point a click or a tap adds is said, as the keys' are (ux review 7, N1).
      draw.on("drawstart", ev => {
        const g = ev.feature.getGeometry(), mine = sketching;
        g.on("change", () => {
          if (!mine || mine !== sketching || mine.byKey) return;
          const c = g.getCoordinates();
          const n = kind === "polygon" ? Math.max(0, (c[0] || []).length - 2) : Math.max(0, c.length - 1);
          if (n > mine.points) { mine.points = n; says.textContent = t(coarse ? "Point {0} added. Tap Finish to end." : "Point {0} added. Double-click, or press Finish, to end.", n); }
          else if (n < mine.points) mine.points = n;
        });
      });
      draw.on("drawend", ev => {
        const g = ev.feature.getGeometry();
        stopPick();
        if ((g.getType() === "LineString" && !ol.sphere.getLength(g)) || (g.getType() === "Polygon" && !ol.sphere.getArea(g))) {
          says.textContent = t("The shape has no size, so it was not drawn. Pan the map between its points.");
          b.focus();
          return;
        }
        b.focus();
        search({ shape: g });
      });
      ctx.map.addInteraction(draw);
      ctx.claimed = true;
      finish.hidden = false;
      showCross();
      says.textContent = t(coarse ? "Tap the map to add points, then tap Finish."
        : kind === "line" ? "Click on the map to add the line's points and double-click to finish; or press Enter on the map to add its centre, and Shift+Enter to finish."
        : "Click on the map to add the area's corners and double-click to finish; or press Enter on the map to add its centre, and Shift+Enter to finish.");
    };
    // An address, looked up with the organisation's geocoder; the field is shown only where there is one.
    const addr = wrap.querySelector(".xbNearAddr");
    if (addr) {
      helpersOf().then(hs => {
        const url = X.geocoderUrl(hs.geocode, location.origin);
        if (!url) return;
        addr.hidden = false;
        const input = addr.querySelector("input"), err = addr.querySelector(".xbNearError");
        const refuse = text => { err.textContent = text; err.hidden = false; input.setAttribute("aria-invalid", "true"); input.setAttribute("aria-describedby", err.id); input.focus(); says.textContent = ""; };
        input.addEventListener("input", () => { err.hidden = true; err.textContent = ""; input.removeAttribute("aria-invalid"); input.removeAttribute("aria-describedby"); });
        addr.addEventListener("submit", async e => {
          e.preventDefault();
          stopPick();
          const text = input.value.trim();
          if (!text) { refuse(t("Enter an address to search from.")); return; }
          says.textContent = t("Searching…");
          let body;
          try { body = await Dash.api(`${url}/findAddressCandidates`, { f: "json", SingleLine: text, outSR: "4326", maxLocations: 1 }); }
          catch (e2) { refuse(t("The address could not be looked up: {0}", failure(e2))); return; }
          const c = ((body.candidates || [])[0] || {}).location || {};
          if (!Number.isFinite(c.x) || !Number.isFinite(c.y)) { refuse(t("No place was found for {0}.", text)); return; }
          search({ point: ol.proj.fromLonLat([c.x, c.y], view.getProjection()) });
        });
      });
    }
    wrap.addEventListener("click", e => {
      const b = e.target.closest("button");
      if (!b) return;
      if (b.dataset.near === "line" || b.dataset.near === "polygon") {
        if (sketching && sketching.kind === b.dataset.near) { stopPick(); says.textContent = t("Drawing cancelled."); return; }
        sketch(b.dataset.near);
      } else if (b.dataset.near === "pick") {
        if (picking) { stopPick(); says.textContent = t("Choosing a point is stopped."); return; }
        stopPick();
        pick.setAttribute("aria-pressed", "true");
        ctx.map.getTargetElement().style.cursor = "crosshair";
        says.textContent = t("Click on the map, or press Enter on it to search from its centre.");
        mapIntoView(ctx.map);
        picking = ev => { stopPick(); search({ point: ev.coordinate }); };
        ctx.claimed = true;
        ctx.map.on("singleclick", picking);
      } else if (b.dataset.near === "centre") { stopPick(); search({ point: view.getCenter() }); }
      else if (b.dataset.near === "here") {
        stopPick();
        if (!navigator.geolocation) { says.textContent = t("This browser cannot tell where you are. Choose a point on the map instead."); return; }
        b.setAttribute("aria-busy", "true");
        says.textContent = t("Finding your location…");
        navigator.geolocation.getCurrentPosition(pos => {
          b.removeAttribute("aria-busy");
          search({ point: ol.proj.fromLonLat([pos.coords.longitude, pos.coords.latitude], view.getProjection()) });
        }, err => {
          b.removeAttribute("aria-busy");
          says.textContent = err && err.code === 1 ? t("Your browser did not share your location. Choose a point on the map instead.")
            : t("Your location could not be found. Choose a point on the map instead.");
        }, { enableHighAccuracy: false, timeout: 15000, maximumAge: 60000 });
      }
      else if (b.dataset.ml !== undefined) nearDetails(b);
      else if (b.dataset.route !== undefined) nearRoute(b);
      else if (b.dataset.csv !== undefined) nearCsv(Number(b.dataset.csv));
      else if (b.dataset.near === "area") { stopPick(); search({}); }
      else if (b.dataset.l !== undefined) {
        const r = (found[Number(b.dataset.l)] || [])[Number(b.dataset.r)];
        for (const x of results.querySelectorAll("[aria-current]")) x.removeAttribute("aria-current");
        b.setAttribute("aria-current", "true");
        if (r && r.geometry) { ctx.zoom([r.geometry]); ctx.flash([r.geometry]); }
      } else if (b === clear) {
        stopPick(); reset();
        says.textContent = t("Results cleared.");
        firstWay()?.focus();
      }
    });
    wrap.addEventListener("keydown", e => { if (e.key === "Escape" && (picking || sketching)) { const was = sketching; stopPick(); says.textContent = was ? t("Drawing cancelled.") : t("Choosing a point is stopped."); } });
    // Without a pointer: Enter on the map searches from its centre, or adds it to the line or the area being drawn;
    // Shift+Enter finishes that; Escape on it stops, as Draw does.
    ctx.map.getTargetElement().addEventListener("keydown", e => {
      if ((!picking && !sketching) || e.target.closest("button, a, input, select")) return;
      if (e.key === "Escape") {
        e.preventDefault();
        const was = sketching;
        stopPick();
        says.textContent = was ? t("Drawing cancelled.") : t("Choosing a point is stopped.");
        (was ? wrap.querySelector(`[data-near="${was.kind}"]`) : pick)?.focus();
      } else if (e.key === "Enter" && sketching) {
        e.preventDefault();
        if (e.shiftKey) { sketching.draw.finishDrawing(); return; }
        sketching.byKey = true;
        try { sketching.draw.appendCoordinates([view.getCenter()]); } finally { if (sketching) sketching.byKey = false; }
        sketching.points += 1;
        says.textContent = t("Point {0} added. Press Shift+Enter on the map to finish.", sketching.points);
      } else if (e.key === "Enter") { e.preventDefault(); stopPick(); search({ point: view.getCenter() }); }
    });
    // The tool the widget opens with (`activeToolWhenWidgetOpens`), pressed but not given the focus.
    if (o.opening) wrap.querySelector(`[data-near="${o.opening === "polyline" ? "line" : o.opening === "polygon" ? "polygon" : "pick"}"]`)?.click();
    // Records the page's address selected (step 76): searched from once, when the widget is first drawn after them.
    if (o.fromUrl && urlShapes && !urlNearDone.has(w.id)) { urlNearDone.add(w.id); nearSetters.get(w.id)(urlShapes); }
  }

  /**
   * A Swipe (ADR-361 §5.27, format §5.18): the layers it names on one side of a divider and those on the other, one
   * map, each drawn only on its own side. The divider is dragged on the map, or moved with the slider in the panel,
   * which is the way without dragging (WCAG 2.5.7); a button turns the swipe off, and every layer is drawn whole.
   * Left and right are the map's, not the reading direction's: a map is not mirrored in Arabic, so neither is the
   * slider that moves its divider (INFERRED (ee)). Since §5.35 step 36: two web maps, one each side; the divider
   * across the map, top and bottom; and the advanced style's scroll, one layer swiped in over the last.
   */
  DRAW["arcgis/swipe"] = (w, frame) => {
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    // On a scene (step 89): between it and the map's other web scene or web map, as Portal's swipes a scene.
    if (isScene(mapId)) return sceneSwipe(w, frame, mapId);
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/swipe");
    const m = state.model.widgets[mapId] || {};
    const drawnItem = X.webMapOf(state.model, m);
    const sources = (m.useDataSources || []).map(u => u && u.dataSourceId).filter(Boolean);
    const drawnSource = sources.find(id => (state.model.dataSources[id] || {}).itemId === drawnItem) || sources[0];
    const o = X.swipeOptions(w, mapId, drawnSource);
    // Between two web maps: the one drawn and the other of the map's two, in the order the widget names.
    let other = null;
    if (!o.oneMap) {
      const order = o.order.filter(id => sources.includes(id));
      const both = [...order, ...sources.filter(id => !order.includes(id))].slice(0, 2);
      const otherSource = both.find(id => id !== drawnSource);
      const item = otherSource && (state.model.dataSources[otherSource] || {}).itemId;
      if (!item) { frame.innerHTML = `<p class="xbBox">${h(t("This swipe compares two web maps, and its map has only one."))}</p>`; return; }
      // The other is a web scene: the two are swiped in 3D, once the map shows its scene (step 89).
      if ((state.model.dataSources[otherSource] || {}).type === "WEB_SCENE") {
        frame.innerHTML = `<p class="xbBox">${h(t("This swipe compares the map with a 3D scene, and is drawn on the scene."))} <button type="button" class="xbSwipeToScene">${h(t("Show the 3D scene"))}</button></p>`;
        frame.querySelector(".xbSwipeToScene").addEventListener("click", () => {
          state.activeSources = { ...(state.activeSources || {}), [mapId]: otherSource };
          render();
          requestAnimationFrame(() => { const b = document.querySelector(`.xbWidget[data-widget="${CSS.escape(w.id)}"] .xbSwipeOn`); if (b) b.focus(); });
        });
        return;
      }
      other = { item, drawnFirst: both[0] === drawnSource };
    }
    const scroll = o.scroll;
    if (o.oneMap && !scroll && !o.leading.length && !o.trailing.length) { frame.innerHTML = `<p class="xbBox">${h(t("No layer is chosen for this swipe yet."))}</p>`; return; }
    if (scroll && !scroll.length) { frame.innerHTML = `<p class="xbBox">${h(t("No layer is chosen for this swipe yet."))}</p>`; return; }
    const uid = `xbSw-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const wrap = document.createElement("div");
    wrap.className = "xbSwipe";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Swipe"));
    const [first, second] = o.vertical ? [t("Above the divider"), t("Below the divider")] : [t("Left of the divider"), t("Right of the divider")];
    const named = (alias, plain) => (alias ? `<bdi translate="no">${h(alias)}</bdi> <span class="xbHint">(<span>${h(plain)}</span>)</span>` : h(plain));
    wrap.innerHTML = `<button type="button" class="xbSwipeOn" aria-pressed="${o.on}">${h(t("Swipe"))}</button>
      <label for="${uid}-p">${h(scroll ? t("Swipe through the layers") : t("Divider position"))}</label>
      <input type="range" id="${uid}-p" dir="ltr" min="0" max="${scroll ? 100 * scroll.length : 100}" step="1" value="${scroll ? 100 : o.vertical ? 100 - Math.round(o.position) : Math.round(o.position)}">
      ${scroll ? `<p class="xbSwipeNow" aria-hidden="true"></p>
        <p class="xbSwipeSteps"><button type="button" data-sw="prev">${h(t("Previous layer"))}</button> <button type="button" data-sw="next">${h(t("Next layer"))}</button></p>` : ""}
      <details class="xbSwipeDetails"${o.details ? " open" : ""}><summary>${h(t("Layers"))}</summary>
      ${scroll ? `<ol class="xbSwipeL xbSwipeScroll"></ol>`
        : `<div class="xbSwipeSides" dir="ltr"><div dir="auto"><h3>${named(o.leadingName, first)}</h3><ul class="xbSwipeL"></ul></div>
        <div dir="auto"><h3>${named(o.trailingName, second)}</h3><ul class="xbSwipeR"></ul></div></div>`}</details>
      <p class="xbSwipeSays" role="status" aria-live="polite"></p>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbSwipeSays").textContent = t("The map this widget follows is not drawn here."); return; }
      let entries;
      if (other) {
        wrap.querySelector(".xbSwipeSays").textContent = t("Drawing the second web map…");
        let added = null;
        try { added = await Dash.otherWebMap(ctx.map, other.item); } catch { added = null; }
        if (!added) { wrap.querySelector(".xbSwipeSays").textContent = t("The second web map could not be drawn."); return; }
        wrap.querySelector(".xbSwipeSays").textContent = "";
        const own = [...(ctx.baseNow || []).map(layer => ({ layer, title: "", base: true })),
          ...[...ctx.layers.values()].filter(l => l.layer).map(l => ({ layer: l.layer, title: l.op.title || (l.info && l.info.name) || "", base: false }))];
        const mine = (list, side) => list.map(a => ({ side, layer: a.layer, name: a.base ? t("Basemap") : a.title, base: a.base }));
        const drawnTitle = (await Dash.itemOf(X.webMapOf(state.model, state.model.widgets[mapId])).catch(() => ({}))).title || "";
        entries = [...mine(own, other.drawnFirst ? "first" : "second"), ...mine(added.layers, other.drawnFirst ? "second" : "first")];
        // Each side named by its web map, where the author gave the side no name.
        const heads = wrap.querySelectorAll(".xbSwipeSides h3");
        const titles = other.drawnFirst ? [drawnTitle, added.title] : [added.title, drawnTitle];
        heads.forEach((hd, i) => { if (!(i ? o.trailingName : o.leadingName) && titles[i]) hd.innerHTML = named(titles[i], i ? second : first); });
      } else if (scroll) entries = scroll.map((id, i) => ({ side: "scroll", order: i, id, ...(ctx.layers.get(id) || {}) }))
        .map(e => ({ ...e, name: (e.op && (e.op.title || (e.info && e.info.name))) || e.id }));
      else entries = [...o.leading.map(id => ["first", id]), ...o.trailing.map(id => ["second", id])].map(([side, id]) => {
        const l = ctx.layers.get(id) || {};
        return { side, id, layer: l.layer, name: (l.op && (l.op.title || (l.info && l.info.name))) || id };
      });
      swipeTool(o, ctx, wrap, uid, entries);
    });
  };

  /** The Swipe's divider on one drawn map, for its layers on each side (`first` is left or above). */
  function swipeTool(o, ctx, wrap, uid, entries) {
    const on = wrap.querySelector(".xbSwipeOn"), range = wrap.querySelector(`#${uid}-p`), says = wrap.querySelector(".xbSwipeSays");
    const lang = document.documentElement.lang || undefined;
    const scroll = o.scroll;
    let at = scroll ? 100 : o.position, active = o.on;
    const keys = [];
    const lists = { first: wrap.querySelector(".xbSwipeL"), second: wrap.querySelector(".xbSwipeR"), scroll: wrap.querySelector(".xbSwipeL") };
    // The layers swiped are turned on while the swipe is (`toggleLayerVisibility`), and back as they were after.
    const was = new Map();
    const showAll = yes => {
      if (!o.showLayers) return;
      for (const e of entries) {
        if (!e.layer || e.base) continue;
        if (yes) { if (!was.has(e.layer)) was.set(e.layer, e.layer.getVisible()); if (!e.off) e.layer.setVisible(true); }
        else if (was.has(e.layer)) { e.layer.setVisible(was.get(e.layer)); was.delete(e.layer); }
      }
    };
    for (const [i, e] of entries.entries()) {
      const list = lists[e.side];
      if (list && !(e.base && entries.filter(x => x.side === e.side && x.base).indexOf(e) > 0)) {
        const li = document.createElement("li");
        if (o.allowOff && e.layer && !e.base) {
          // The reader may take a layer out of the swipe (`isAllowDeactivateLayers`).
          const box = document.createElement("input");
          box.type = "checkbox"; box.checked = true; box.id = `${uid}-v${i}`;
          const lab = document.createElement("label");
          lab.htmlFor = box.id;
          const nm = document.createElement("span"); nm.setAttribute("translate", "no"); nm.setAttribute("dir", "auto"); nm.textContent = e.name;
          lab.append(nm);
          box.addEventListener("change", () => {
            e.off = !box.checked;
            e.layer.setVisible(box.checked);
            says.textContent = box.checked ? tn("{0} is shown.", e.name) : tn("{0} is hidden.", e.name);
          });
          li.append(box, " ", lab);
        } else {
          const name = document.createElement("span");
          if (!e.base) { name.setAttribute("translate", "no"); name.setAttribute("dir", "auto"); }
          name.textContent = e.name;
          li.append(name);
        }
        if (!e.layer) { const n = document.createElement("span"); n.className = "xbHint"; n.textContent = ` ${t("(not on this map)")}`; li.append(n); }
        list.append(li);
      }
      if (!e.layer) continue;
      // The layer is clipped to its side for as long as the swipe is on; the clip is undone once it is drawn. In a
      // scroll, the layers before the one being swiped are drawn whole and those after it not at all.
      keys.push(e.layer.on("prerender", ev => {
        if (!active) return;
        const size = ctx.map.getSize();
        if (!size) return;
        let side = e.side, cut = at;
        if (scroll) {
          const now = X.scrollAt(at, entries.length);
          if (e.order < now.index) return;
          side = "first"; cut = e.order > now.index ? 0 : now.at;
        }
        const along = o.vertical ? size[1] : size[0];
        const p = along * cut / 100;
        const [a0, a1] = side === "first" ? [0, p] : [p, along];
        const rect = o.vertical ? [[0, a0], [size[0], a0], [size[0], a1], [0, a1]] : [[a0, 0], [a1, 0], [a1, size[1]], [a0, size[1]]];
        const c = ev.context;
        if (c && typeof c.save === "function") {
          const px = rect.map(q => ol.render.getRenderPixel(ev, q));
          c.save();
          c.beginPath();
          c.moveTo(px[0][0], px[0][1]); for (const q of px.slice(1)) c.lineTo(q[0], q[1]);
          c.closePath();
          c.clip();
        } else if (c && typeof c.scissor === "function") {
          // A layer drawn with WebGL is cut with a scissor instead, from the canvas's bottom left.
          const ratio = c.canvas.width / size[0];
          c.enable(c.SCISSOR_TEST);
          if (o.vertical) c.scissor(0, Math.round((size[1] - a1) * ratio), c.canvas.width, Math.max(0, Math.round((a1 - a0) * ratio)));
          else c.scissor(Math.round(a0 * ratio), 0, Math.max(0, Math.round((a1 - a0) * ratio)), c.canvas.height);
        }
      }));
      keys.push(e.layer.on("postrender", ev => {
        if (!active) return;
        const c = ev.context;
        if (c && typeof c.restore === "function") c.restore();
        else if (c && typeof c.disable === "function") c.disable(c.SCISSOR_TEST);
      }));
    }
    // The divider on the map: a line, and a handle that is dragged. The slider in the panel is its keyboard.
    const bar = document.createElement("div");
    bar.className = "xbSwipeBar ol-unselectable";
    if (o.vertical) bar.classList.add("xbSwipeAcross");
    if (o.divider) bar.style.setProperty("--xb-swipe-line", o.divider);
    if (o.handle) bar.style.setProperty("--xb-swipe-handle", o.handle);
    bar.innerHTML = `<span class="xbSwipeHandle" aria-hidden="true"></span>`;
    ctx.map.getViewport().appendChild(bar);
    const handle = bar.querySelector(".xbSwipeHandle");
    const now = wrap.querySelector(".xbSwipeNow");
    const pct = n => (Math.round(n) / 100).toLocaleString(lang, { style: "percent" });
    const place = () => {
      const s = scroll ? X.scrollAt(at, entries.length) : null;
      const cut = s ? s.at : at;
      bar.hidden = !active;
      bar.style.left = o.vertical ? "" : `${cut}%`;
      bar.style.top = o.vertical ? `${cut}%` : "";
      const vp = ctx.map.getViewport(), size = o.vertical ? vp.clientHeight : vp.clientWidth, half = 18, px = size * cut / 100;
      const shift = !size ? 0 : px < half ? half - px : px > size - half ? size - half - px : 0;
      handle.style.setProperty("--xb-swipe-shift", shift + "px");
      const across = o.vertical && !s;
      range.value = String(across ? 100 - Math.round(at) : Math.round(at));
      if (s) {
        const e = entries[s.index];
        const text = tn("Layer {0} of {1}, {2}, drawn to {3} of the map", s.index + 1, entries.length, e ? e.name : "", pct(cut));
        range.setAttribute("aria-valuetext", text);
        if (now) now.textContent = text;
        wrap.querySelectorAll(".xbSwipeScroll li").forEach((li, i) => li.classList.toggle("on", i === s.index));
      } else range.setAttribute("aria-valuetext", o.vertical ? t("Divider at {0} of the map, from the bottom", pct(100 - at)) : t("Divider at {0} of the map, from the left", pct(at)));
      range.disabled = !active;
      for (const b of wrap.querySelectorAll("[data-sw]")) b.disabled = !active;
      on.setAttribute("aria-pressed", String(active));
      ctx.map.render();
    };
    showAll(active);
    place();
    range.addEventListener("input", () => { at = o.vertical && !scroll ? 100 - Number(range.value) : Number(range.value); place(); });
    if (o.vertical && !scroll) range.setAttribute("aria-orientation", "vertical");
    wrap.addEventListener("click", e => {
      const b = e.target.closest("[data-sw]");
      if (!b || !scroll) return;
      const s = X.scrollAt(at, entries.length);
      // To the start of the next layer, or back to the start of this one, or of the one before when at its start.
      at = b.dataset.sw === "next" ? Math.min(100 * entries.length, (s.index + 1) * 100) : s.at > 0 ? s.index * 100 : Math.max(0, (s.index - 1) * 100);
      place();
      says.textContent = range.getAttribute("aria-valuetext");
    });
    on.addEventListener("click", () => {
      active = !active;
      showAll(active);
      place();
      says.textContent = active ? (scroll ? t("Swipe is on. Move the slider to swipe each layer in over the last.") : t("Swipe is on. Each layer is drawn on its own side of the divider."))
        : t("Swipe is off. Every layer is drawn whole.");
    });
    let dragging = null;
    handle.addEventListener("pointerdown", e => {
      e.preventDefault(); e.stopPropagation();
      dragging = e.pointerId;
      handle.setPointerCapture(e.pointerId);
    });
    handle.addEventListener("pointermove", e => {
      if (dragging !== e.pointerId) return;
      e.stopPropagation();
      const r = ctx.map.getViewport().getBoundingClientRect();
      const cut = Math.max(0, Math.min(100, o.vertical ? (e.clientY - r.top) / r.height * 100 : (e.clientX - r.left) / r.width * 100));
      at = scroll ? X.scrollAt(at, entries.length).index * 100 + cut : cut;
      place();
    });
    const drop = e => { if (dragging === e.pointerId) { dragging = null; handle.releasePointerCapture(e.pointerId); } };
    handle.addEventListener("pointerup", drop);
    handle.addEventListener("pointercancel", drop);
    // The map's own drag does not begin on the handle.
    for (const ev of ["pointerdown", "mousedown", "touchstart", "click", "dblclick"]) handle.addEventListener(ev, e => e.stopPropagation());
  }

  /**
   * A Swipe on a web scene (step 89): the map's other web scene or web map drawn in a second view over the scene, cut
   * at the divider, with the two cameras kept together, so each side is one of them, as Portal's swipe between web
   * maps or web scenes. Portal's swipe between the layers of one map, and its scroll, take no scene; nor do these.
   */
  function sceneSwipe(w, frame, mapId) {
    const m = state.model.widgets[mapId] || {};
    const sources = X.mapSources(state.model, m);
    const drawn = X.webSceneOf(state.model, m);
    const drawnSource = (sources.find(x => x.itemId === drawn && x.type === "WEB_SCENE") || {}).id;
    const o = X.swipeOptions(w, mapId, drawnSource);
    const note = text => { frame.innerHTML = `<p class="xbBox">${h(text)}</p>`; return frame; };
    if (o.oneMap || o.scroll) return note(t("On a 3D scene, a swipe compares two maps or scenes, not the layers of one."));
    const order = o.order.filter(id => sources.some(x => x.id === id));
    const both = [...order, ...sources.map(x => x.id).filter(id => !order.includes(id))].slice(0, 2);
    const other = sources.find(x => x.id === both.find(id => id !== drawnSource));
    if (!other) return note(t("This swipe compares two maps or scenes, and its map has only one."));
    const drawnFirst = both[0] === drawnSource;
    const uid = `xbSw-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const wrap = document.createElement("div");
    wrap.className = "xbSwipe";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Swipe"));
    const [first, second] = o.vertical ? [t("Above the divider"), t("Below the divider")] : [t("Left of the divider"), t("Right of the divider")];
    const named = (alias, plain) => (alias ? `<bdi translate="no">${h(alias)}</bdi> <span class="xbHint">(<span>${h(plain)}</span>)</span>` : h(plain));
    wrap.innerHTML = `<button type="button" class="xbSwipeOn" aria-pressed="${o.on}">${h(t("Swipe"))}</button>
      <label for="${uid}-p">${h(t("Divider position"))}</label>
      <input type="range" id="${uid}-p" dir="ltr" min="0" max="100" step="1" value="${o.vertical ? 100 - Math.round(o.position) : Math.round(o.position)}">
      <details class="xbSwipeDetails"${o.details ? " open" : ""}><summary>${h(t("Layers"))}</summary>
      <div class="xbSwipeSides" dir="ltr"><div dir="auto"><h3>${named(o.leadingName, first)}</h3><ul class="xbSwipeL"></ul></div>
      <div dir="auto"><h3>${named(o.trailingName, second)}</h3><ul class="xbSwipeR"></ul></div></div></details>
      <p class="xbSwipeSays" role="status" aria-live="polite"></p>`;
    frame.appendChild(wrap);
    const says = wrap.querySelector(".xbSwipeSays");
    whenScene(mapId).then(async view => {
      if (!view) { says.textContent = t("The map this widget follows is not drawn here."); return; }
      says.textContent = other.type === "WEB_SCENE" ? t("Drawing the second scene…") : t("Drawing the second web map…");
      let top = null;
      try {
        const { WebTileLayer } = await loadSceneSdk();
        const [WebScene, WebMap, SceneView] = await sceneRequire(["esri/WebScene", "esri/WebMap", "esri/views/SceneView"]);
        const Kind = other.type === "WEB_SCENE" ? WebScene : WebMap;
        const map = new Kind({ portalItem: { id: other.itemId, portal: { url: `${location.origin}/studio` } } });
        await map.load();
        const bases = map.basemap ? map.basemap.baseLayers : null;
        for (const layer of bases ? bases.toArray() : []) {
          if (layer.type === "open-street-map") bases.splice(bases.indexOf(layer), 1, new WebTileLayer({ urlTemplate: "https://tile.openstreetmap.org/{level}/{col}/{row}.png",
            title: layer.title || "OpenStreetMap", visible: layer.visible, opacity: layer.opacity, copyright: "Map data © OpenStreetMap contributors" }));
        }
        const host = document.createElement("div");
        host.className = "xbSceneTop";
        // The second view is seen, not used: the keyboard and the screen reader stay on the scene itself.
        host.setAttribute("aria-hidden", "true");
        view.container.parentElement.append(host);
        top = new SceneView({ container: host, map, camera: view.camera.clone(), popupEnabled: false });
        top.ui.components = [];
        await top.when();
        sceneTops.set(mapId, top);
        for (const el of host.querySelectorAll("[tabindex], canvas, button, a, input")) el.setAttribute("tabindex", "-1");
      } catch (e) {
        says.textContent = other.type === "WEB_SCENE" ? t("The second scene could not be drawn.") : t("The second web map could not be drawn.");
        if (top) top.destroy();
        return;
      }
      says.textContent = "";
      // The camera moved in either view is the other's: whichever the reader is moving leads.
      let lead = null;
      const follow = from => { if (lead !== from || !from.viewpoint) return; for (const v of [view, top]) if (v !== from) v.viewpoint = from.viewpoint; };
      for (const v of [view, top]) {
        v.watch(["interacting", "animation"], () => { lead = v; follow(v); });
        v.watch("viewpoint", () => follow(v));
      }
      // Each side's layers, by the item's title where the author gave the side no name.
      const listOf = (mp, ul) => {
        const names = [...mp.layers.toArray().map(l => l.title || ""), t("Basemap")].filter(Boolean);
        for (const n of names) { const li = document.createElement("li"); const sp = document.createElement("span"); sp.setAttribute("dir", "auto"); sp.setAttribute("translate", "no"); sp.textContent = n; li.append(sp); ul.append(li); }
      };
      listOf(drawnFirst ? view.map : top.map, wrap.querySelector(".xbSwipeL"));
      listOf(drawnFirst ? top.map : view.map, wrap.querySelector(".xbSwipeR"));
      const titleOf = mp => (mp.portalItem && mp.portalItem.title) || "";
      const titles = drawnFirst ? [titleOf(view.map), titleOf(top.map)] : [titleOf(top.map), titleOf(view.map)];
      wrap.querySelectorAll(".xbSwipeSides h3").forEach((hd, i) => { if (!(i ? o.trailingName : o.leadingName) && titles[i]) hd.innerHTML = named(titles[i], i ? second : first); });
      sceneSwipeTool(o, view, top, drawnFirst, wrap, uid);
    }).catch(e => { says.textContent = t("Could not be drawn: {0}", (e && e.message) || ""); });
    return frame;
  }

  /** The divider of a Swipe on a scene: the second view cut to its side, the slider its keyboard and the handle its drag. */
  function sceneSwipeTool(o, view, top, drawnFirst, wrap, uid) {
    const on = wrap.querySelector(".xbSwipeOn"), range = wrap.querySelector(`#${uid}-p`), says = wrap.querySelector(".xbSwipeSays");
    const lang = document.documentElement.lang || undefined;
    const stage = view.container.parentElement, cover = top.container;
    let at = o.position, active = o.on;
    const bar = document.createElement("div");
    bar.className = "xbSwipeBar";
    if (o.vertical) bar.classList.add("xbSwipeAcross");
    if (o.divider) bar.style.setProperty("--xb-swipe-line", o.divider);
    if (o.handle) bar.style.setProperty("--xb-swipe-handle", o.handle);
    bar.innerHTML = `<span class="xbSwipeHandle" aria-hidden="true"></span>`;
    stage.append(bar);
    const handle = bar.querySelector(".xbSwipeHandle");
    const pct = n => (Math.round(n) / 100).toLocaleString(lang, { style: "percent" });
    const place = () => {
      // The second view shows on its side of the divider only; with the swipe off, not at all.
      const keep = `${at}%`, cut = `${100 - at}%`;
      cover.style.clipPath = !active ? "inset(0 0 100% 0)" : o.vertical
        ? (drawnFirst ? `inset(${keep} 0 0 0)` : `inset(0 0 ${cut} 0)`)
        : (drawnFirst ? `inset(0 0 0 ${keep})` : `inset(0 ${cut} 0 0)`);
      bar.hidden = !active;
      bar.style.left = o.vertical ? "" : `${at}%`;
      bar.style.top = o.vertical ? `${at}%` : "";
      const size = o.vertical ? stage.clientHeight : stage.clientWidth, half = 18, px = size * at / 100;
      handle.style.setProperty("--xb-swipe-shift", (!size ? 0 : px < half ? half - px : px > size - half ? size - half - px : 0) + "px");
      range.value = String(o.vertical ? 100 - Math.round(at) : Math.round(at));
      range.setAttribute("aria-valuetext", o.vertical ? t("Divider at {0} of the map, from the bottom", pct(100 - at)) : t("Divider at {0} of the map, from the left", pct(at)));
      range.disabled = !active;
      on.setAttribute("aria-pressed", String(active));
    };
    place();
    if (o.vertical) range.setAttribute("aria-orientation", "vertical");
    range.addEventListener("input", () => { at = o.vertical ? 100 - Number(range.value) : Number(range.value); place(); });
    on.addEventListener("click", () => {
      active = !active;
      place();
      says.textContent = active ? t("Swipe is on. Each map is drawn on its own side of the divider.") : t("Swipe is off. Only the scene is drawn.");
    });
    let dragging = null;
    handle.addEventListener("pointerdown", e => { e.preventDefault(); e.stopPropagation(); dragging = e.pointerId; handle.setPointerCapture(e.pointerId); });
    handle.addEventListener("pointermove", e => {
      if (dragging !== e.pointerId) return;
      e.stopPropagation();
      const r = stage.getBoundingClientRect();
      at = Math.max(0, Math.min(100, o.vertical ? (e.clientY - r.top) / r.height * 100 : (e.clientX - r.left) / r.width * 100));
      place();
    });
    const drop = e => { if (dragging === e.pointerId) { dragging = null; handle.releasePointerCapture(e.pointerId); } };
    handle.addEventListener("pointerup", drop);
    handle.addEventListener("pointercancel", drop);
    for (const ev of ["pointerdown", "mousedown", "touchstart", "click", "dblclick"]) handle.addEventListener(ev, e => e.stopPropagation());
  }

  /**
   * A My Location (ADR-361 §5.28, format §5.19): a button that asks the browser where the reader is, marks it on the map
   * with how sure the browser is, and goes there at the widget's scale. Where the widget follows the reader, the mark
   * moves as they do and the map with it. Nothing is sent to the server, and nothing is kept.
   */
  DRAW["arcgis/my-location"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("my-location", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/my-location");
    const o = X.myLocationOptions(w);
    const wrap = document.createElement("div");
    wrap.className = "xbLoc";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("My location"));
    wrap.innerHTML = `<div class="xbLocActs"><button type="button" class="xbLocGo" aria-pressed="false">${h(t("Show my location"))}</button>
      <button type="button" class="xbLocFollow" hidden>${h(t("Follow me again"))}</button>
      ${o.track && o.track.manual ? `<button type="button" class="xbLocTrack" aria-disabled="true" aria-describedby="xbLocTw-${h(w.id || "")}">${h(t("Record a track"))}</button>` : ""}</div>
      ${o.track && o.track.manual ? `<p class="xbHint xbLocTrackWhy" id="xbLocTw-${h(w.id || "")}">${h(t("Show your location first."))}</p>` : ""}
      <p class="xbLocAcc"></p><p class="xbLocSays" role="status" aria-live="polite"></p>
      ${o.track ? `<div class="xbLocTrackBox" hidden><p class="xbLocTrackSays"></p>
        <p class="xbLocTrackActs"><button type="button" data-loc="csv">${h(t("Download the track (CSV)"))}</button>
        <button type="button" data-loc="clear">${h(t("Clear the track"))}</button></p></div>` : ""}`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbLocSays").textContent = t("The map this widget follows is not drawn here."); return; }
      locationTool({ ...o, widget: w }, ctx, wrap);
    });
  };

  /** My Location on one drawn map. */
  function locationTool(o, ctx, wrap) {
    const go = wrap.querySelector(".xbLocGo"), says = wrap.querySelector(".xbLocSays"), acc = wrap.querySelector(".xbLocAcc");
    const again = wrap.querySelector(".xbLocFollow");
    const lang = document.documentElement.lang || undefined;
    const src = new ol.source.Vector();
    const trackSrc = new ol.source.Vector();
    const trackLayer = new ol.layer.Vector({ source: trackSrc, zIndex: 71, style: [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 6 }) }),
      new ol.style.Style({ stroke: new ol.style.Stroke({ color: o.colour, width: 3, lineDash: [8, 6] }) })] });
    ctx.map.addLayer(trackLayer);
    // The track listed among the map's layers, to be hidden and shown there (`showRuntimeLayers`, step 61), as
    // Directions' route and Draw's drawings are.
    if (o.runtime && o.track) {
      ctx.listed = ctx.listed || [];
      ctx.listed.push({ title: t("Track"), getVisible: () => trackLayer.getVisible(), setVisible: v => trackLayer.setVisible(v) });
      document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
    }
    ctx.map.addLayer(new ol.layer.Vector({ source: src, zIndex: 72, style: f => f.get("accuracy")
      ? new ol.style.Style({ fill: new ol.style.Fill({ color: "rgba(0,122,194,.12)" }), stroke: new ol.style.Stroke({ color: o.colour, width: 1 }) })
      : f.get("heading") !== undefined
        // Which way the reader faces (§5.35 step 35): a pointer just beyond the mark, turned with the map.
        ? new ol.style.Style({ image: new ol.style.RegularShape({ points: 3, radius: 9, displacement: [0, 15], rotateWithView: true, rotation: f.get("heading") * Math.PI / 180,
            fill: new ol.style.Fill({ color: o.colour }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) })
        : new ol.style.Style({ image: new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: o.colour }), stroke: new ol.style.Stroke({ color: "#fff", width: 3 }) }) }) }));
    const view = ctx.map.getView();
    let watch = null, first = true, last = null, lastAt = null, paused = false, moving = false;
    let heading = null, lastFix = null;
    // The track: the points kept, which line each is on, and whether it is being recorded.
    const trackBtn = wrap.querySelector(".xbLocTrack"), trackBox = wrap.querySelector(".xbLocTrackBox");
    // Record a track waits for a location, and says so: it stays where the keys and a screen reader find it, with the
    // reason under it, rather than being a disabled button no one can reach (ux review 22, L1).
    const trackReady = ready => {
      if (!trackBtn) return;
      const why = wrap.querySelector(".xbLocTrackWhy");
      if (ready) { trackBtn.removeAttribute("aria-disabled"); trackBtn.removeAttribute("aria-describedby"); }
      else { trackBtn.setAttribute("aria-disabled", "true"); if (why) trackBtn.setAttribute("aria-describedby", why.id); }
      if (why) why.hidden = ready;
    };
    const trackWaits = () => !!trackBtn && trackBtn.getAttribute("aria-disabled") === "true";
    let points = [], line = 0, recording = false;
    // The status is said once for each thing that happens; how accurate the location is changes with every fix, so it
    // is written beside it, where it is read when the reader looks and not said each time.
    const say = (...sentences) => says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
      const sp = document.createElement("span");
      sp.textContent = x;
      return i ? [" ", sp] : [sp];
    }));
    const metres = n => D.measureText("length", n, "metric", lang);
    const off = text => {
      if (watch !== null) navigator.geolocation.clearWatch(watch);
      watch = null; last = null; paused = false;
      if (recording) record(false);
      trackReady(false);
      src.clear();
      go.setAttribute("aria-pressed", "false");
      again.hidden = true;
      acc.textContent = "";
      if (text !== undefined) say(text);
    };
    const go2 = (c, res, duration) => {
      moving = true;
      view.animate({ center: c, resolution: res, duration }, () => { moving = false; });
    };
    // A reader who moves the map is looking somewhere else: following waits until they ask for it again.
    const looked = () => {
      if (moving || paused || watch === null || !o.follow || first) return;
      paused = true;
      again.hidden = false;
      say(t("Following is paused while you look around."), t("Choose Follow me again to go back to your location."));
    };
    view.on("change:center", looked);
    view.on("change:resolution", looked);
    const found = pos => {
      if (go.getAttribute("aria-pressed") !== "true") return;
      const c = ol.proj.fromLonLat([pos.coords.longitude, pos.coords.latitude], view.getProjection());
      last = c; lastAt = new Date();
      // A heading the device reports while moving is the way it moves; else the compass's, where it has one.
      if (o.compass && Number.isFinite(pos.coords.heading) && pos.coords.speed > 0.5) heading = pos.coords.heading;
      lastFix = pos;
      drawn();
      if (first) {
        // The widget's scale, as a resolution in the map's units: a scale of 1:n is n × 0.0254 / 96 metres to a pixel.
        const mpu = view.getProjection().getMetersPerUnit() || 1;
        if (o.zoom) go2(c, Math.min(view.getResolution() || Infinity, o.scale * 0.0254 / 96 / mpu), 400);
        else if (o.follow) go2(c, view.getResolution(), 400);
        say(o.mark ? t("Your location is shown on the map.") : t("Your location is found."), o.follow ? t("The map follows you as you move.") : "",
          o.track && !o.track.manual ? t("Your track is being recorded.") : "");
        trackReady(true);
        if (o.track && !o.track.manual) record(true);
      } else if (o.follow && !paused) go2(c, view.getResolution(), 200);
      first = false;
      if (recording) keep(pos);
    };
    // The mark, its accuracy and its heading, from the last fix, and the line under the mark that says them.
    const drawn = () => {
      const pos = lastFix;
      if (!pos) return;
      const ll = [pos.coords.longitude, pos.coords.latitude], c = ol.proj.fromLonLat(ll, view.getProjection());
      src.clear();
      if (o.mark && o.accuracy && pos.coords.accuracy > 0) src.addFeature(new ol.Feature({ geometry: ol.geom.Polygon.circular(ll, pos.coords.accuracy, 64).transform("EPSG:4326", view.getProjection()), accuracy: true }));
      if (o.mark && heading !== null) src.addFeature(new ol.Feature({ geometry: new ol.geom.Point(c), heading }));
      if (o.mark) src.addFeature(new ol.Feature({ geometry: new ol.geom.Point(c) }));
      const way = heading === null ? null : X.headingName(heading);
      // Two sentences in one line: each translated now, as the page would match the two as one.
      acc.textContent = [pos.coords.accuracy > 0 ? tn("Accurate to about {0}.", metres(pos.coords.accuracy)) : "", way ? facing(way) : ""].filter(Boolean).join(" ");
    };
    const facing = way => ({
      north: () => tn("Facing north ({0}°).", way.degrees), "north-east": () => tn("Facing north-east ({0}°).", way.degrees),
      east: () => tn("Facing east ({0}°).", way.degrees), "south-east": () => tn("Facing south-east ({0}°).", way.degrees),
      south: () => tn("Facing south ({0}°).", way.degrees), "south-west": () => tn("Facing south-west ({0}°).", way.degrees),
      west: () => tn("Facing west ({0}°).", way.degrees), "north-west": () => tn("Facing north-west ({0}°).", way.degrees),
    })[way.name]();
    // The compass: Chrome's absolute orientation, or Safari's heading; a relative orientation says nothing of north.
    let turned = 0;
    const compass = e => {
      const deg = Number.isFinite(e.webkitCompassHeading) ? e.webkitCompassHeading : e.absolute && Number.isFinite(e.alpha) ? 360 - e.alpha : null;
      if (deg === null || go.getAttribute("aria-pressed") !== "true") return;
      if (lastFix && Number.isFinite(lastFix.coords.heading) && lastFix.coords.speed > 0.5) return;
      heading = deg;
      // A compass reading comes many times a second; the mark is redrawn at most five.
      const now = Date.now();
      if (now - turned > 200) { turned = now; drawn(); }
    };
    if (o.compass) {
      window.addEventListener("deviceorientationabsolute", compass);
      window.addEventListener("deviceorientation", compass);
    }
    // The track's points: each a fix the widget's distance or time has passed since the last, on the line it is on.
    const keep = pos => {
      const next = { lat: pos.coords.latitude, lon: pos.coords.longitude, at: pos.timestamp || Date.now(), alt: pos.coords.altitude,
        speed: pos.coords.speed, heading: heading, accuracy: pos.coords.accuracy, line };
      const prev = [...points].reverse().find(p => p.line === line) || null;
      if (!X.trackTakes(o.track, prev, next)) return;
      points.push(next);
      trackDrawn();
    };
    const trackDrawn = () => {
      trackSrc.clear();
      const lines = new Map();
      for (const p of points) { if (!lines.has(p.line)) lines.set(p.line, []); lines.get(p.line).push(ol.proj.fromLonLat([p.lon, p.lat], view.getProjection())); }
      for (const cs of lines.values()) trackSrc.addFeature(new ol.Feature(cs.length > 1 ? new ol.geom.LineString(cs) : new ol.geom.Point(cs[0])));
      let length = 0;
      for (let i = 1; i < points.length; i++) if (points[i].line === points[i - 1].line) length += X.geodesicMetres([points[i - 1].lon, points[i - 1].lat], [points[i].lon, points[i].lat]);
      if (!trackBox) return;
      trackBox.hidden = points.length === 0;
      trackBox.querySelector(".xbLocTrackSays").textContent = tn(points.length === 1 ? "The track has one point." : "The track has {0} points.", points.length)
        + " " + tn("Its length is {0}.", metres(length));
    };
    const record = on => {
      recording = on;
      if (on) { line += 1; if (lastFix) keep(lastFix); }
      if (trackBtn) {
        trackBtn.classList.toggle("on", on);
        trackBtn.textContent = on ? t("Stop the track") : t("Record a track");
      }
    };
    // Data actions on the reader's location and track (ADR-361 §5.35 step 50): the page's own records.
    if (!EDITING() && o.widget && X.dataActionsOf(state.model, o.widget)) {
      const TYPES = { OBJECTID: "esriFieldTypeOID", location_timestamp: "esriFieldTypeDate", LineID: "esriFieldTypeInteger" };
      const fields = o.fields.map(f => ({ name: f, alias: f, type: TYPES[f] || "esriFieldTypeDouble" }));
      const asRecord = (p, i) => ({ geometry: { x: p.lon, y: p.lat, spatialReference: { wkid: 4326 } }, attributes: Object.fromEntries(o.fields.map(f => [f, ({
        OBJECTID: i + 1, location_timestamp: p.at, Latitude: p.lat, Longitude: p.lon, altitude: p.alt ?? null, speed: p.speed ?? null,
        Orientation: p.heading ?? null, Accuracy: p.accuracy ?? null, LineID: p.line ?? null })[f]])) });
      const daBtn = actionsButton(o.widget.id, o.widget, async () => {
        const out = [];
        if (lastFix) {
          const c = lastFix.coords;
          out.push({ label: t("Your location"), level: "current", name: t("My location"),
            local: { features: [asRecord({ lat: c.latitude, lon: c.longitude, at: lastFix.timestamp || Date.now(), alt: c.altitude, speed: c.speed, heading, accuracy: c.accuracy, line: null }, 0)], fields, geometryType: "esriGeometryPoint" } });
        }
        if (points.length) out.push({ label: points.length === 1 ? t("The track's one point") : tn("The track's {0} points", points.length), level: "loaded", name: t("Track"),
          local: { features: points.map(asRecord), fields, geometryType: "esriGeometryPoint" } });
        return out;
      }, D.stripTags(o.widget.label || "") || t("My location"));
      daBtn.classList.add("xbDaInline");
      wrap.querySelector(".xbLocActs").appendChild(daBtn);
    }
    if (trackBtn) trackBtn.addEventListener("click", () => {
      if (trackWaits()) { say(t("Show your location first.")); return; }
      record(!trackBtn.classList.contains("on"));
      say(recording ? t("Your track is being recorded.") : t("The track is stopped. It stays on the map until you clear it."));
    });
    if (trackBox) trackBox.addEventListener("click", e => {
      const b = e.target.closest("button");
      if (!b) return;
      if (b.dataset.loc === "clear") {
        points = []; trackDrawn();
        say(t("The track is cleared."));
        (trackBtn && !trackWaits() ? trackBtn : go).focus();
      } else if (b.dataset.loc === "csv") {
        const iso = at => new Date(at).toISOString();
        const value = (p, i, f) => ({ OBJECTID: i + 1, location_timestamp: iso(p.at), Latitude: Math.round(p.lat * 1e7) / 1e7, Longitude: Math.round(p.lon * 1e7) / 1e7, altitude: p.alt, speed: p.speed,
          Orientation: p.heading === null || p.heading === undefined ? null : Math.round(p.heading * 10) / 10, Accuracy: p.accuracy, LineID: p.line })[f];
        const cell = v => (v === null || v === undefined || (typeof v === "number" && !Number.isFinite(v)) ? "" : String(v));
        const lines = [o.fields.join(","), ...points.map((p, i) => o.fields.map(f => cell(value(p, i, f))).join(","))];
        const link = document.createElement("a");
        link.href = URL.createObjectURL(new Blob(["\uFEFF" + lines.join("\r\n")], { type: "text/csv;charset=utf-8" }));
        link.download = "track.csv";
        document.body.appendChild(link); link.click(); link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 4000);
        say(tn(points.length === 1 ? "The track's one point is downloaded." : "The track's {0} points are downloaded.", points.length));
      }
    });
    const failed = err => {
      // While following, a fix that is late or lost for a moment once the reader has been found is not the end of it:
      // the browser keeps looking, and the mark says when it was last right. Before the first fix it is the end.
      if (watch !== null && !first && err && err.code !== 1) {
        acc.textContent = t("Last found at {0}.", new Intl.DateTimeFormat(lang, { timeStyle: "short" }).format(lastAt || new Date()));
        return;
      }
      const text = !err ? t("This browser cannot share its location on this page.")
        : err.code === 1 ? t("Your location was not shared. Allow this site to use your location in the browser's settings, then try again.")
          : err.code === 3 ? t("Finding your location took too long. Try again.")
            : t("Your location could not be found. Try again.");
      off(text);
    };
    const start = () => {
      if (!("geolocation" in navigator) || !window.isSecureContext) { failed(null); return; }
      first = true; paused = false;
      go.setAttribute("aria-pressed", "true");
      say(t("Finding your location…"));
      const opts = { enableHighAccuracy: true, timeout: o.timeout * 1000, maximumAge: 10000 };
      // Safari asks the reader before it shares the compass, and only from a press.
      if (o.compass && typeof DeviceOrientationEvent !== "undefined" && typeof DeviceOrientationEvent.requestPermission === "function") DeviceOrientationEvent.requestPermission().catch(() => {});
      if (o.follow) watch = navigator.geolocation.watchPosition(found, failed, opts);
      else navigator.geolocation.getCurrentPosition(found, failed, opts);
    };
    go.addEventListener("click", () => {
      if (go.getAttribute("aria-pressed") === "true") off(t("Your location is no longer shown."));
      else start();
    });
    again.addEventListener("click", () => {
      paused = false;
      again.hidden = true;
      if (last) go2(last, view.getResolution(), 300);
      say(t("The map follows you again."));
      go.focus();
    });
    if (o.start) start();
  }

  /** The forms Coordinate Conversion's hint shows, each kept on one line. */
  const CONVERSION_EXAMPLES = [["39.9208", "32.8541"].join(", "), ["39° 55′ 15″ N", "32° 51′ 15″ E"].join(", "), ["36S", "487531", "4418977"].join(" "), ["36SVK", "87531", "18977"].join("")];

  /** What each of Coordinate Conversion's notations is called. */
  const CONVERSION_NAMES = { dd: "Decimal degrees", ddm: "Degrees and decimal minutes", dms: "Degrees, minutes and seconds",
    utm: "UTM", mgrs: "MGRS", usng: "USNG", xy: "Longitude and latitude", address: "Address" };

  /**
   * A Coordinate Conversion (ADR-361 §5.29, format §5.20): a place typed in any notation it reads, chosen on the map,
   * or the map's centre, written in each notation the widget shows, with a button to copy each. A typed place is
   * marked and gone to at the widget's scale; one chosen on the map is marked where it is.
   */
  DRAW["arcgis/coordinate-conversion"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("coordinate-conversion", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/coordinate-conversion");
    const o = X.conversionOptions(w);
    const uid = `xbCc-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const wrap = document.createElement("div");
    wrap.className = "xbConv";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Coordinate conversion"));
    wrap.innerHTML = `<form class="xbConvIn" novalidate><label for="${uid}-c">${h(t("Coordinate"))}</label>
        <div class="xbConvRow"><input type="text" id="${uid}-c" dir="ltr" autocomplete="off" spellcheck="false" aria-describedby="${uid}-h">
        <button type="submit">${h(t("Go to"))}</button></div>
        <p class="xbNearError" id="${uid}-e" hidden></p>
        <p class="xbHint" id="${uid}-h">${h(o.input === "xy" ? t("Longitude and latitude in degrees, UTM or MGRS, for example:") : t("Latitude and longitude in degrees, UTM or MGRS, for example:"))} <span class="xbConvEx" dir="ltr" translate="no">${(o.input === "xy" ? [CONVERSION_EXAMPLES[0].split(", ").reverse().join(", "), ...CONVERSION_EXAMPLES.slice(1)] : CONVERSION_EXAMPLES).map(x => `<span class="xbConvEx1">${h(x)}</span>`).join(" · ")}</span><span class="xbConvAddrHint" hidden> ${h(t("An address can be typed too."))}</span></p>
        <div class="xbConvChoices" hidden></div></form>
      <div class="xbNearWhere"><button type="button" data-cc="pick" aria-pressed="false">${h(t("Choose a point on the map"))}</button>
        <button type="button" data-cc="centre">${h(t("Use the map's centre"))}</button></div>
      <p class="xbConvSays" role="status" aria-live="polite"></p>
      <dl class="xbConvOut" hidden>${o.formats.map(f => `<div><dt id="${uid}-${f}">${o.labels[f] ? `<bdi translate="no">${h(o.labels[f])}</bdi>` : h(t(CONVERSION_NAMES[f]))}</dt>
        <dd><span class="xbConvVal" data-cc-out="${f}" ${f === "address" ? 'dir="auto"' : 'dir="ltr"'} translate="no"></span>
        <button type="button" data-cc-copy="${f}" aria-describedby="${uid}-${f}">${h(t("Copy"))}</button></dd></div>`).join("")}</dl>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbConvSays").textContent = t("The map this widget follows is not drawn here."); return; }
      conversionTool(o, ctx, wrap, uid);
    });
  };

  /**
   * A Search with sources of its own (ADR-361 §5.35 step 81, format §5.4): a field that suggests while typing — a
   * combobox, the suggestions a list the arrow keys walk — from the widget's sources, each a layer of the experience
   * or the organisation's geocoder (INFERRED (iiii)); a source chosen where it has more than one; Enter or Search
   * lists the results, and a result chosen is gone to on the map and marked. Recent searches and the reader's
   * location where the widget offers them. A Search with no source of its own is the map's search panel, as before.
   */
  function drawSearch(w, mapId, host) {
    const all = X.searchOptions(w);
    // No map: an address has nowhere to be shown, so only the layers are offered.
    const o = mapId ? all : { ...all, sources: all.sources.filter(x => x.kind === "layer"), myLocation: false };
    const uid = `xbSr-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const lang = document.documentElement.lang || undefined;
    const labels = o.sources.map(s => s.label).filter(Boolean);
    const hintOf = s => (s && s.hint) || o.hint || (o.sources.length === 1 && o.sources[0].hint) || "";
    host.innerHTML = `<form class="xbSearch" role="search" novalidate>
        <label for="${uid}-i">${h(D.stripTags(w.label || "") || t("Search"))}</label>
        ${o.sources.length > 1 ? `<p class="xbSearchFrom"><label for="${uid}-s">${h(t("Search in"))}</label>
          <select id="${uid}-s"><option value="">${h(t("All sources"))}</option>${o.sources.map((s, i) => `<option value="${i}" translate="no">${h(s.label || t("Source {0}", i + 1))}</option>`).join("")}</select></p>` : ""}
        <div class="xbSearchRow"><input id="${uid}-i" type="search" autocomplete="off" spellcheck="false" role="combobox" aria-autocomplete="list"
          aria-expanded="false" aria-controls="${uid}-l" aria-describedby="${uid}-h"><button type="submit">${h(t("Search"))}</button></div>
        <p class="xbHint" id="${uid}-h" dir="auto"></p>
        <ul class="xbSearchList" id="${uid}-l" role="listbox" aria-label="${h(t("Suggestions"))}" hidden></ul>
        ${o.myLocation ? `<p><button type="button" class="xbSearchHere">${h(t("Use my location"))}</button></p>` : ""}
      </form>
      <p class="xbSearchSays" role="status" aria-live="polite"></p>
      <ul class="xbSearchResults" aria-label="${h(t("Results"))}" hidden></ul>`;
    const form = host.querySelector("form"), input = host.querySelector(`#${uid}-i`), list = host.querySelector(`#${uid}-l`);
    const from = host.querySelector(`#${uid}-s`), hint = host.querySelector(`#${uid}-h`), says = host.querySelector(".xbSearchSays");
    const results = host.querySelector(".xbSearchResults");
    const setHint = () => {
      const s = from && from.value !== "" ? o.sources[Number(from.value)] : null;
      hint.textContent = hintOf(s) || (labels.length ? t("Searches {0}.", joinNames(labels)) : "");
      hint.hidden = !hint.textContent;
    };
    setHint();
    if (from) from.addEventListener("change", () => { setHint(); close(); });
    // With no map there is nowhere to go: only the layers are searched, and a result filters what reads them (step 86).
    const filters = !mapId || o.filtering;
    const chosenSources = () => (from && from.value !== "" ? [o.sources[Number(from.value)]] : o.sources).filter(s => mapId || s.kind === "layer");
    let geocoder;
    const geocoderOf = async () => { if (geocoder === undefined) geocoder = X.geocoderUrl((await helpersOf()).geocode, location.origin) || ""; return geocoder; };
    const ctxOf = () => (mapId ? Dash.state.maps.get(mapId) : null);
    const inView = async () => {
      const ctx = await ctxOf();
      if (!ctx) return {};
      const e = ol.proj.transformExtent(ctx.map.getView().calculateExtent(ctx.map.getSize()), ctx.map.getView().getProjection(), "EPSG:4326");
      return { geometry: JSON.stringify({ xmin: e[0], ymin: e[1], xmax: e[2], ymax: e[3], spatialReference: { wkid: 4326 } }), geometryType: "esriGeometryEnvelope", inSR: "4326", spatialRel: "esriSpatialRelIntersects" };
    };
    /** What the sources find for `text`, `max` from each: `{ name, from, geometry?, magicKey?, url? }`. */
    async function find(text, max, suggesting) {
      const hits = [];
      let failed = 0, unanswered = 0;
      for (const s of chosenSources()) {
        try {
          if (s.kind === "layer") {
            const layer = await Dash.layerFor(X.layerSource(state.model, s.use));
            const where = X.directionsWhere(s, text);
            if (!where) continue;
            const def = layer.definitionExpression || "";
            const shown = s.display.length ? s.display : s.fields;
            const idField = (layer.info && layer.info.objectIdField) || ((layer.info && layer.info.fields) || []).find(f => f.type === "esriFieldTypeOID")?.name || "";
            const body = await Dash.api(`${layer.url}/query`, { f: "json", where: def ? `(${def}) AND (${where})` : where,
              outFields: [...new Set([...shown, ...s.fields].map(f => f.name).concat(idField ? [idField] : []))].join(","), returnGeometry: !suggesting && !!mapId, outSR: "4326",
              resultRecordCount: max, ...(s.inExtent ? await inView() : {}) });
            const label = s.label || (layer.info && layer.info.name) || "";
            for (const ft of (body.features || []).slice(0, max)) {
              const a = ft.attributes || {};
              const value = n => { const k = Object.keys(a).find(x => x.toLowerCase() === n.toLowerCase()); return k === undefined || a[k] === null ? "" : String(a[k]); };
              hits.push({ name: shown.map(f => value(f.name)).filter(Boolean).join(", ") || text, from: label, geometry: ft.geometry || null, source: s,
                idField, oid: idField ? a[Object.keys(a).find(x => x.toLowerCase() === idField.toLowerCase())] : undefined, layerName: label });
            }
          } else {
            const g = await geocoderOf();
            if (!g) { unanswered += 1; continue; }
            const extra = { ...(s.countryCode ? { countryCode: s.countryCode } : {}), ...(s.inExtent ? { searchExtent: (await inView()).geometry } : {}) };
            if (suggesting && s.suggest) {
              const body = await Dash.api(`${g}/suggest`, { f: "json", text, maxSuggestions: max, ...extra });
              for (const sg of (body.suggestions || []).slice(0, max)) if (sg && sg.text) hits.push({ name: String(sg.text), from: s.label || "", magicKey: sg.magicKey || "", source: s });
            } else {
              const body = await Dash.api(`${g}/findAddressCandidates`, { f: "json", SingleLine: text, outSR: "4326", maxLocations: max, ...extra });
              for (const c of (body.candidates || []).slice(0, max)) {
                const at = c.location || {};
                if (Number.isFinite(at.x) && Number.isFinite(at.y)) hits.push({ name: String(c.address || text), from: s.label || "", geometry: { x: at.x, y: at.y, spatialReference: { wkid: 4326 } }, source: s });
              }
            }
          }
        } catch { failed += 1; }
      }
      return { hits, failed, unanswered };
    }
    // The pin where a result is.
    let pinLayer = null;
    // The layers this Search has filtered, so a new search, or an emptied field, shows all of them again.
    const filtered = new Set();
    const unfilter = async () => {
      for (const sid of filtered) { try { await Dash.select(sid, null, [], { quiet: true }); } catch { /* a reader gone */ } }
      filtered.clear();
    };
    async function filterTo(hit) {
      if (!filters || !hit.source || hit.source.kind !== "layer" || hit.oid === undefined || hit.oid === null || !hit.idField) return false;
      await unfilter();
      const sid = X.searchFilterId(w.id, hit.source.use);
      try { await Dash.select(sid, { where: `${hit.idField} = ${Number(hit.oid)}` }, [], { quiet: true }); filtered.add(sid); return true; }
      catch { return false; }
    }
    async function goTo(hit) {
      const narrowed = await filterTo(hit);
      if (!mapId) {
        input.value = hit.name;
        remember(hit.name);
        says.textContent = narrowed ? t("Found: {0}. What reads {1} shows it alone; empty the field to show all.", `\u2068${hit.name}\u2069`, `\u2068${hit.layerName || ""}\u2069`)
          : t("Found: {0}.", `\u2068${hit.name}\u2069`);
        return;
      }
      let geometry = hit.geometry;
      if (!geometry && hit.source && hit.source.kind === "geocoder") {
        const g = await geocoderOf();
        try {
          const body = await Dash.api(`${g}/findAddressCandidates`, { f: "json", SingleLine: hit.name, magicKey: hit.magicKey || "", outSR: "4326", maxLocations: 1,
            ...(hit.source.countryCode ? { countryCode: hit.source.countryCode } : {}) });
          const at = ((body.candidates || [])[0] || {}).location || {};
          if (Number.isFinite(at.x) && Number.isFinite(at.y)) geometry = { x: at.x, y: at.y, spatialReference: { wkid: 4326 } };
        } catch { geometry = null; }
      } else if (!geometry && hit.source) {
        const { hits } = await find(hit.name, 1, false);
        geometry = hits[0] && hits[0].geometry;
      }
      if (!geometry) { says.textContent = t("{0} could not be found on the map.", `\u2068${hit.name}\u2069`); return; }
      const ctx = await ctxOf();
      if (!ctx) return;
      ctx.zoom([geometry]);
      ctx.flash([geometry]);
      if (!pinLayer) {
        pinLayer = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 73, style: new ol.style.Style({ image: new ol.style.Circle({ radius: 7,
          fill: new ol.style.Fill({ color: "#c81d6d" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) }) });
        ctx.map.addLayer(pinLayer);
      }
      pinLayer.getSource().clear();
      const { extent } = ctx.geometriesToExtent([geometry]);
      if (!ol.extent.isEmpty(extent)) pinLayer.getSource().addFeature(new ol.Feature(new ol.geom.Point(ol.extent.getCenter(extent))));
      input.value = hit.name;
      remember(hit.name);
      says.textContent = narrowed ? t("Found: {0}. What reads {1} shows it alone; empty the field to show all.", `\u2068${hit.name}\u2069`, `\u2068${hit.layerName || ""}\u2069`)
        : t("Found: {0}.", `\u2068${hit.name}\u2069`);
    }
    // Recent searches (`isShowRecentSearches`), this visit's, offered on an empty field.
    const recentKey = `graticula-xb-recent-${(state.item && state.item.id) || ""}-${w.id}`;
    const recentList = () => { try { return JSON.parse(sessionStorage.getItem(recentKey) || "[]").filter(x => typeof x === "string"); } catch { return []; } };
    const remember = text => {
      if (!o.recent) return;
      try { sessionStorage.setItem(recentKey, JSON.stringify([text, ...recentList().filter(x => x !== text)].slice(0, o.recent))); } catch { /* private mode */ }
    };
    // The suggestion list: a listbox the arrow keys walk, the field keeping the focus (aria-activedescendant).
    let shown = [], active = -1;
    function close() {
      list.hidden = true; list.replaceChildren(); shown = []; active = -1;
      input.setAttribute("aria-expanded", "false"); input.removeAttribute("aria-activedescendant");
    }
    function open(items, head) {
      shown = items; active = -1;
      list.replaceChildren(...items.map((it, i) => {
        const li = document.createElement("li");
        li.id = `${uid}-o${i}`;
        li.setAttribute("role", "option");
        li.setAttribute("aria-selected", "false");
        const nm = document.createElement("span"); nm.setAttribute("translate", "no"); nm.setAttribute("dir", "auto"); nm.textContent = it.name;
        li.append(nm);
        if (it.from) { const f = document.createElement("span"); f.className = "xbSearchFrom"; f.setAttribute("translate", "no"); f.textContent = it.from; li.append(" ", f); }
        li.addEventListener("mousedown", e => e.preventDefault());
        li.addEventListener("click", () => { close(); it.recent ? search(it.name) : goTo(it); });
        return li;
      }));
      list.setAttribute("aria-label", head);
      list.hidden = !items.length;
      input.setAttribute("aria-expanded", items.length ? "true" : "false");
    }
    const mark = i => {
      active = i;
      [...list.children].forEach((li, j) => li.setAttribute("aria-selected", j === i ? "true" : "false"));
      if (i >= 0) { input.setAttribute("aria-activedescendant", `${uid}-o${i}`); list.children[i].scrollIntoView({ block: "nearest" }); }
      else input.removeAttribute("aria-activedescendant");
    };
    let wait = 0, turn = 0, kept = null;
    input.addEventListener("input", () => {
      clearTimeout(wait);
      const typed = input.value.trim();
      if (!typed) { close(); offerRecent(); if (filtered.size) { unfilter(); says.textContent = t("All records are shown again."); } return; }
      if (typed.length < 2) { close(); return; }
      const mine = ++turn;
      wait = setTimeout(async () => {
        const { hits } = await find(typed, o.suggestions, true);
        if (mine !== turn || input.value.trim() !== typed) return;
        open(hits, t("Suggestions")); kept = { typed, hits };
        if (hits.length) says.textContent = hits.length === 1 ? t("1 suggestion below the field.") : t("{0} suggestions below the field.", hits.length.toLocaleString(lang));
      }, 300);
    });
    const offerRecent = () => {
      const r = o.recent ? recentList() : [];
      if (!r.length || input.value.trim()) return false;
      open(r.map(name => ({ name, recent: true })), t("Recent searches"));
      // Said as suggestions are, so a reader who cannot see the list knows it is there (ux round 86, B9).
      says.textContent = r.length === 1 ? t("1 recent search below the field.") : t("{0} recent searches below the field.", r.length.toLocaleString(lang));
      return true;
    };
    input.addEventListener("focus", offerRecent);
    input.addEventListener("blur", () => setTimeout(() => { if (!host.contains(document.activeElement) || document.activeElement !== input) close(); }, 150));
    input.addEventListener("keydown", e => {
      if (e.key === "ArrowDown" || e.key === "ArrowUp") {
        // A list closed by Escape opens again on the arrow keys, as a combobox's does (ux round 86, B9).
        if (list.hidden) {
          const typed = input.value.trim();
          const again = !typed ? offerRecent() : kept && kept.typed === typed && kept.hits.length ? (open(kept.hits, t("Suggestions")), true) : false;
          if (!again) return;
          e.preventDefault();
          mark(e.key === "ArrowDown" ? 0 : shown.length - 1);
          return;
        }
        e.preventDefault();
        const n = shown.length;
        mark(e.key === "ArrowDown" ? (active + 1) % n : (active <= 0 ? n - 1 : active - 1));
      } else if (e.key === "Enter" && active >= 0) {
        e.preventDefault();
        const it = shown[active];
        close();
        it.recent ? search(it.name) : goTo(it);
      } else if (e.key === "Escape" && !list.hidden) {
        e.preventDefault(); e.stopPropagation(); close();
      }
    });
    async function search(text) {
      clearTimeout(wait); turn += 1;
      close();
      results.hidden = true; results.replaceChildren();
      if (!text) { says.textContent = t("Type what to look for."); input.focus(); return; }
      const c = X.parseCoordinate(text);
      if (c) { goTo({ name: text, geometry: { x: c[1], y: c[0], spatialReference: { wkid: 4326 } } }); return; }
      says.textContent = t("Searching…");
      const { hits, failed, unanswered } = await find(text, o.results, false);
      const n = chosenSources().length;
      if (!hits.length) {
        says.textContent = unanswered && unanswered + failed === n ? t("This organization has no address search yet. Type a coordinate.")
          : failed && failed + unanswered === n ? t("{0} could not be looked up just now.", `\u2068${text}\u2069`)
          : t("Nothing was found for {0}.", `\u2068${text}\u2069`);
        return;
      }
      if (hits.length === 1 || o.autoSelect) { goTo(hits[0]); if (hits.length === 1) return; }
      results.replaceChildren(...hits.map(it => {
        const li = document.createElement("li");
        const b = document.createElement("button");
        b.type = "button";
        const nm = document.createElement("span"); nm.setAttribute("translate", "no"); nm.setAttribute("dir", "auto"); nm.textContent = it.name;
        b.append(nm);
        if (it.from) { const f = document.createElement("span"); f.className = "xbSearchFrom"; f.setAttribute("translate", "no"); f.textContent = it.from; b.append(" ", f); }
        b.addEventListener("click", () => goTo(it));
        li.append(b);
        return li;
      }));
      results.hidden = false;
      if (!o.autoSelect) says.textContent = t("{0} results. Choose one to go to it.", hits.length.toLocaleString(lang));
    }
    form.addEventListener("submit", e => { e.preventDefault(); search(input.value.trim()); });
    // Portal's `#<search widget>=text:<words>` (step 82): typed and searched once the page opens.
    // `search_status` (step 87): the source it names chosen — one of several ticked is the choice the list allows —
    // and its text searched.
    const status = state.url && state.url.widgets[w.id] && state.url.widgets[w.id].searchStatus;
    if (status && from && !host.dataset.urlStatus) {
      const ids = status.source ? [status.source] : status.sources || [];
      const k = ids.length === 1 ? o.sources.findIndex(x => x.id && x.id === ids[0]) : -1;
      if (k >= 0) { from.value = String(k); setHint(); }
    }
    const asked = state.url && state.url.widgets[w.id] && (state.url.widgets[w.id].text || (status && status.text));
    if (asked && !state.designing && !host.dataset.urlSearched) { host.dataset.urlSearched = "1"; input.value = asked; search(asked); }
    const here = host.querySelector(".xbSearchHere");
    if (here) here.addEventListener("click", () => {
      if (!navigator.geolocation) { says.textContent = t("Your location could not be found."); return; }
      says.textContent = t("Finding your location…");
      navigator.geolocation.getCurrentPosition(pos => goTo({ name: t("My location"), geometry: { x: pos.coords.longitude, y: pos.coords.latitude, spatialReference: { wkid: 4326 } } }),
        err => { says.textContent = err && err.code === 1 ? t("Your browser did not allow this page to read your location.") : t("Your location could not be found."); },
        { enableHighAccuracy: false, timeout: 10000, maximumAge: 60000 });
    });
  }

  /**
   * A shadow at the edge of a scrolling box where more is beyond it (minor finding, review 29: Coordinate Conversion's
   * results were cut off mid-label in a short cell with nothing to say more was there). `data-more` is `start`, `end`
   * or `both`; the style draws it.
   */
  function moreCue(el) {
    const mark = () => {
      const up = el.scrollTop > 2, down = el.scrollTop + el.clientHeight < el.scrollHeight - 2;
      if (up || down) el.dataset.more = up && down ? "both" : up ? "start" : "end"; else delete el.dataset.more;
    };
    el.addEventListener("scroll", mark, { passive: true });
    if (typeof ResizeObserver === "function") new ResizeObserver(mark).observe(el);
    if (typeof MutationObserver === "function") new MutationObserver(mark).observe(el, { childList: true, subtree: true, attributes: true, attributeFilter: ["hidden"] });
    mark();
  }

  /**
   * The one colour a map's selections are outlined in (minor finding, review 29: a map's selection was #00a3ff, a
   * query's and an address's #00797a): the map's own `selectionHighlightColor` where it names one, else a teal that
   * holds 3:1 against a light basemap. dashboard.js draws the map's selection with the same pair.
   */
  function selectionTint(ctx) {
    const plan = ctx && ctx.widget && ctx.widget.raw ? ctx.widget.raw.selectLayers : null;
    return plan && plan.colour ? { stroke: plan.colour, fill: plan.fill || "rgba(0,121,122,.15)" } : { stroke: "#00797a", fill: "rgba(0,121,122,.15)" };
  }

  /** Coordinate Conversion on one drawn map. */
  function conversionTool(o, ctx, wrap, uid) {
    moreCue(wrap);
    const says = wrap.querySelector(".xbConvSays"), out = wrap.querySelector(".xbConvOut"), input = wrap.querySelector(`#${uid}-c`);
    const err = wrap.querySelector(`#${uid}-e`), pick = wrap.querySelector('[data-cc="pick"]');
    const lang = document.documentElement.lang || undefined;
    const view = ctx.map.getView();
    const src = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: src, zIndex: 72, style: new ol.style.Style({ image: new ol.style.Circle({ radius: 7,
      fill: new ol.style.Fill({ color: "#c81d6d" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) }) }));
    const unsay = () => { input.removeAttribute("aria-invalid"); input.setAttribute("aria-describedby", `${uid}-h`); err.hidden = true; err.textContent = ""; };
    input.addEventListener("input", unsay);
    const say = (...sentences) => says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
      const sp = document.createElement("span");
      sp.textContent = x;
      return i ? [" ", sp] : [sp];
    }));
    // The organisation's first geocoder on this server, which answers the address both ways (§5.35 step 34): the
    // widget names Esri's World geocoder, which this server does not reach, as Directions' sources are answered.
    let geocoder;
    const geocoderOf = async () => {
      if (geocoder === undefined) { const hs = await helpersOf(); geocoder = X.geocoderUrl(hs.geocode, location.origin); }
      return geocoder;
    };
    const addrHint = wrap.querySelector(".xbConvAddrHint"), choices = wrap.querySelector(".xbConvChoices");
    // Without a geocoder there is no address to show or copy, so the row is not drawn (minor finding, review 29: it
    // offered to copy "This organization has no geocoder.").
    geocoderOf().then(g => {
      if (g && addrHint) addrHint.hidden = false;
      const row = !g && out.querySelector('[data-cc-out="address"]');
      if (row) row.closest("div").remove();
    });
    let shownAt = 0;
    const addressOf = async (lat, lon, el, at) => {
      const g = await geocoderOf();
      if (at !== shownAt) return;
      if (!g) { el.textContent = tn("This organization has no geocoder."); el.dataset.empty = "true"; return; }
      delete el.dataset.empty;
      el.textContent = tn("Finding the address…");
      let a = null;
      try { a = await Dash.api(`${g}/reverseGeocode`, { f: "json", location: JSON.stringify({ x: lon, y: lat, spatialReference: { wkid: 4326 } }), outSR: "4326" }); } catch { a = null; }
      if (at !== shownAt) return;
      const ad = a && a.address;
      const text = ad ? (o.address.full ? ad.LongLabel || ad.Match_addr : ad.ShortLabel || ad.Address || ad.Match_addr) || ad.Match_addr : "";
      // The value is the place's own words (translate="no"), so what Studio says in its place is translated here.
      el.textContent = text || tn("No address was found here.");
      if (!text) el.dataset.empty = "true";
    };
    const show = (lat, lon, go, how, named) => {
      const c = ol.proj.fromLonLat([lon, lat], view.getProjection());
      src.clear();
      src.addFeature(new ol.Feature(new ol.geom.Point(c)));
      const all = X.coordinateFormats(lat, lon, "en", o.patterns);
      const at = ++shownAt;
      for (const el of out.querySelectorAll("[data-cc-out]")) {
        if (el.dataset.ccOut === "address") { if (named) el.textContent = named; else addressOf(lat, lon, el, at); }
        else el.textContent = all[el.dataset.ccOut] || "—";
      }
      out.hidden = false;
      if (go) {
        const mpu = view.getProjection().getMetersPerUnit() || 1;
        view.animate({ center: c, resolution: o.scale * 0.0254 / 96 / mpu, duration: 400 });
      }
      // What was read is said back, so a place read the wrong way round is heard — and the map may be out of sight.
      // Isolated left to right, so a right-to-left sentence does not turn the coordinate's parts round.
      const where = `\u2066${all.dd}\u2069`;
      say(how === "address" ? t("Found: {0}.", `\u2068${named}\u2069`) : how === "typed" ? t("Read as {0}.", where) : how === "centre" ? t("The map's centre is {0}.", where) : t("Chosen on the map: {0}.", where),
        go ? t("Marked on the map, and the map moved there.") : t("Marked on the map."));
    };
    const blank = () => { out.hidden = true; src.clear(); says.textContent = ""; shownAt++; };
    const unchoose = () => { choices.hidden = true; choices.replaceChildren(); };
    const refuse = text => {
      blank();
      err.textContent = text;
      err.hidden = false;
      input.setAttribute("aria-invalid", "true");
      input.setAttribute("aria-describedby", `${uid}-e ${uid}-h`);
      input.focus();
    };
    let picking = null;
    const stopPick = () => {
      if (picking) { ctx.map.un("singleclick", picking); picking = null; setTimeout(() => { if (!picking) ctx.claimed = false; }, 0); }
      pick.setAttribute("aria-pressed", "false");
      ctx.map.getTargetElement().style.cursor = "";
    };
    const fromMap = (coord, how) => { const [lon, lat] = ol.proj.toLonLat(coord, view.getProjection()); show(lat, ((lon + 540) % 360) - 180, false, how); };
    let asking = 0;
    wrap.querySelector(".xbConvIn").addEventListener("submit", async e => {
      e.preventDefault();
      stopPick();
      unchoose();
      const typed = input.value.trim();
      const p = X.parseCoordinate(input.value, o.input === "xy");
      if (p) { unsay(); show(p[0], p[1], true, "typed"); return; }
      const g = typed && /\p{L}/u.test(typed) ? await geocoderOf() : null;
      if (!g) { refuse(typed ? t("This is not a coordinate Studio reads. Use one of the forms shown below.") : t("Enter a coordinate.")); return; }
      // Not a coordinate, and the organisation has a geocoder: an address (§5.35 step 34).
      const mine = ++asking;
      unsay();
      says.textContent = t("Looking up the address…");
      let found = [];
      try {
        const a = await Dash.api(`${g}/findAddressCandidates`, { f: "json", SingleLine: typed, maxLocations: String(o.address.most), outSR: "4326", outFields: "Match_addr,LongLabel,ShortLabel" });
        found = (Array.isArray(a && a.candidates) ? a.candidates : []).filter(c => c && c.location && Number(c.score) >= o.address.score).slice(0, o.address.most);
      } catch { found = null; }
      if (mine !== asking) return;
      if (found === null) { refuse(t("The address could not be looked up. Try again, or type a coordinate.")); return; }
      if (!found.length) { refuse(t("No address matches “{0}”. Type a coordinate, or another address.", typed)); return; }
      const nameOf = c => (o.address.full ? (c.attributes && c.attributes.LongLabel) || c.address : (c.attributes && c.attributes.ShortLabel) || c.address) || c.address || "";
      if (found.length === 1) { show(found[0].location.y, found[0].location.x, true, "address", nameOf(found[0])); return; }
      says.textContent = tn("{0} addresses match. Choose one.", found.length);
      const head = document.createElement("p");
      head.className = "xbConvChoicesHead";
      head.id = `${uid}-ch`;
      head.textContent = t("Addresses that match:");
      const ul = document.createElement("ul");
      ul.setAttribute("aria-labelledby", head.id);
      for (const c of found) {
        const li = document.createElement("li"), b = document.createElement("button");
        b.type = "button";
        b.setAttribute("translate", "no");
        b.dir = "auto";
        b.textContent = nameOf(c);
        b.addEventListener("click", () => { unchoose(); show(c.location.y, c.location.x, true, "address", nameOf(c)); input.focus(); });
        li.append(b);
        ul.append(li);
      }
      choices.replaceChildren(head, ul);
      choices.hidden = false;
      ul.querySelector("button").focus();
    });
    choices.addEventListener("keydown", e => {
      if (e.key === "Escape") { e.preventDefault(); unchoose(); says.textContent = ""; input.focus(); return; }
      if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
      const all = [...choices.querySelectorAll("button")], i = all.indexOf(document.activeElement);
      if (i < 0) return;
      e.preventDefault();
      all[(i + (e.key === "ArrowDown" ? 1 : all.length - 1)) % all.length].focus();
    });
    wrap.addEventListener("click", async e => {
      const b = e.target.closest("button");
      if (!b) return;
      if (b.dataset.cc === "pick") {
        if (picking) { stopPick(); says.textContent = t("Choosing a point is stopped."); return; }
        pick.setAttribute("aria-pressed", "true");
        ctx.map.getTargetElement().style.cursor = "crosshair";
        says.textContent = t("Click on the map, or press Enter on it to use its centre.");
        mapIntoView(ctx.map);
        picking = ev => { stopPick(); fromMap(ev.coordinate, "picked"); };
        ctx.claimed = true;
        ctx.map.on("singleclick", picking);
      } else if (b.dataset.cc === "centre") { stopPick(); fromMap(view.getCenter(), "centre"); }
      else if (b.dataset.ccCopy) {
        const cell = out.querySelector(`[data-cc-out="${b.dataset.ccCopy}"]`);
        if (!cell || cell.dataset.empty || !cell.textContent.trim() || cell.textContent === tn("Finding the address…")) { says.textContent = t("There is no address to copy."); return; }
        const text = cell.textContent;
        const named = o.labels[b.dataset.ccCopy];
        try { await navigator.clipboard.writeText(text); says.textContent = named ? t("Copied: {0}", named) : tn("Copied: {0}", tw(CONVERSION_NAMES[b.dataset.ccCopy])); }
        catch (x) { says.textContent = t("Could not copy. Select the text and copy it yourself."); }
      }
    });
    wrap.addEventListener("keydown", e => { if (e.key === "Escape" && picking) { stopPick(); says.textContent = t("Choosing a point is stopped."); } });
    ctx.map.getTargetElement().addEventListener("keydown", e => {
      if (!picking || e.target.closest("button, a, input, select")) return;
      if (e.key === "Escape") { e.preventDefault(); stopPick(); says.textContent = t("Choosing a point is stopped."); pick.focus(); }
      else if (e.key === "Enter") { e.preventDefault(); stopPick(); fromMap(view.getCenter(), "centre"); }
    });
  }

  /**
   * An Add Data (ADR-361 §5.30, format §5.21): the reader adds layers to the page's map for as long as the page is open
   * — found by a search of this portal, given by an address on this server, or read from a file on their computer.
   * Nothing is saved, nothing goes to the server but the requests that read the layer, and a file never leaves the
   * browser. With more than one map on the page, the reader chooses which one (INFERRED (gg)).
   */
  DRAW["common/add-data"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("add-data", w, frame);
    const named = Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [];
    const maps = Object.entries(state.model.widgets || {})
      .filter(([id, m]) => m && X.kindOf(m.uri) === "arcgis/arcgis-map" && state.dash && state.dash.drawn.has(id))
      .sort((a, b) => (named.includes(b[0]) ? 1 : 0) - (named.includes(a[0]) ? 1 : 0));
    if (!maps.length) return box(frame, w, "common/add-data");
    const o = X.addDataOptions(w);
    const uid = `xbAdd${++addDataCount}`;
    const wrap = document.createElement("div");
    wrap.className = "xbAdd";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Add data"));
    const ways = [["search", t("Search")], ["url", t("URL")], ["file", t("File")]].filter(([k]) => o[k]);
    const scopeName = s => s.label || t(X.ADD_SCOPES[s.type]);
    wrap.innerHTML = `${maps.length > 1 ? `<p class="xbAddTo"><label for="${uid}-m">${h(t("Add to map"))}</label>
        <select id="${uid}-m">${maps.map(([id, m]) => `<option value="${h(id)}" translate="no">${h(D.stripTags(m.label || "") || id)}</option>`).join("")}</select></p>` : ""}
      ${ways.length > 1 ? `<div class="xbAddTabs" role="tablist" aria-label="${h(t("Ways to add data"))}">${ways.map(([k, name], i) =>
        `<button type="button" role="tab" id="${uid}-t-${k}" aria-controls="${uid}-p-${k}" aria-selected="${i ? "false" : "true"}"${i ? ' tabindex="-1"' : ""}>${h(name)}</button>`).join("")}</div>` : ""}
      ${o.search ? `<div class="xbAddPanel" id="${uid}-p-search" data-way="search"><form class="xbAddSearch">
        <p><label for="${uid}-s">${h(t("Search in"))}</label> <select id="${uid}-s">${o.scopes.map((s, i) => `<option value="${i}">${h(scopeName(s))}</option>`).join("")}</select></p>
        <p class="xbAddRow"><label class="xbSr" for="${uid}-q">${h(t("Search for layers"))}</label><input id="${uid}-q" type="search" placeholder="${h(t("Name or tag"))}">
        <button type="submit">${h(t("Search"))}</button></p></form></div>` : ""}
      ${o.url ? `<div class="xbAddPanel" id="${uid}-p-url" data-way="url"><form novalidate>
        <p><label for="${uid}-u">${h(t("Address of a layer or file on this server"))}</label></p>
        <p class="xbAddRow"><input id="${uid}-u" type="url" dir="ltr" aria-describedby="${uid}-uh" spellcheck="false"><button type="submit">${h(t("Add"))}</button></p>
        <p class="xbHint" id="${uid}-uh">${h(t("A feature layer or service, or a GeoJSON, CSV, KML or GPX file."))}</p>
        <p class="xbFieldError" id="${uid}-ue" hidden></p></form></div>` : ""}
      ${o.file ? `<div class="xbAddPanel" id="${uid}-p-file" data-way="file">
        <p><button type="button" class="xbAddPick" data-picks="${uid}-f" aria-describedby="${uid}-fh">${h(t("Choose a file"))}</button>
          <input id="${uid}-f" type="file" accept=".geojson,.json,.csv,.kml,.gpx,.zip" hidden tabindex="-1"></p>
        <p class="xbHint" id="${uid}-fh">${h(t("GeoJSON, CSV, KML, GPX or a zipped shapefile, up to 20 MB. The file is read here and is not uploaded."))}</p></div>` : ""}
      <p class="xbAddSays" role="status" aria-live="polite"></p>
      ${o.search ? `<ul class="xbAddFound" aria-label="${h(t("Layers found"))}"${ways[0][0] === "search" ? "" : " hidden"}></ul><p class="xbAddMore" hidden><button type="button">${h(t("Show more"))}</button></p>` : ""}
      <h3 class="xbAddHead" tabindex="-1">${h(t("Added"))}</h3>
      <p class="xbAddNone">${h(o.placeholder || t("Nothing has been added yet."))}</p>
      <ul class="xbAddList"></ul>`;
    // With more than one way, each is a tab's panel and only the first is shown.
    if (ways.length > 1) for (const [i, [k]] of ways.entries()) {
      const panel = wrap.querySelector(`[data-way="${k}"]`);
      panel.setAttribute("role", "tabpanel");
      panel.setAttribute("aria-labelledby", uid + "-t-" + k);
      panel.hidden = i > 0;
    }
    frame.appendChild(wrap);
    addDataTool({ ...o, widget: w }, maps.map(([id]) => id), wrap, uid);
  };
  let addDataCount = 0;

  /** The colours added layers are drawn in, in turn, where they bring no drawing of their own. */
  const ADD_COLOURS = ["#c2410c", "#0f766e", "#7c3aed", "#b91c1c", "#1d4ed8", "#4d7c0f"];

  /**
   * A feature layer's features, read a page at a time up to 10,000, in a map's projection: Add data's and Analysis's.
   * Null when not even the first page could be read; what was read when a later page fails.
   */
  async function readPages(url, info, proj) {
    const features = [];
    const page = Math.min(2000, Number(info && info.maxRecordCount) || 2000);
    for (let offset = 0; offset < 10000; offset += page) {
      let body;
      try { body = await Dash.api(`${url}/query`, { f: "json", where: "1=1", outFields: "*", returnGeometry: "true", outSR: "4326", resultOffset: String(offset), resultRecordCount: String(page) }); }
      catch { if (!features.length) return null; break; }
      features.push(...ESRI_JSON.readFeatures(body, { dataProjection: "EPSG:4326", featureProjection: proj }));
      if (!body.exceededTransferLimit || !(body.features || []).length) break;
    }
    return features;
  }

  /**
   * An Analysis (ADR-361 §5.35 step 5, format §5.32): the tools the author chose, each a task of a geoprocessing service of
   * this server, asked as a form made from the task's parameters and run as a job. A layer it makes goes on the map
   * the widget follows, and is listed under Results until the reader removes it; nothing is kept past the visit but
   * the layer the server made. A tool on another server is listed and not run: this page may not reach one.
   */
  DRAW["arcgis/analysis"] = (w, frame) => {
    const tools = X.analysisTools(w, location.origin);
    const uid = `xbAn${++analysisCount}`;
    const mapIds = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : []).filter(id => (state.dash && state.dash.drawn.has(id)) || isScene(id));
    const wrap = document.createElement("div");
    wrap.className = "xbAn";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Analysis"));
    frame.appendChild(wrap);
    if (!tools.length) {
      wrap.innerHTML = `<p class="xbHint">${h(t("No tool is chosen for this analysis yet."))}</p>`;
      return;
    }
    const lang = document.documentElement.lang || undefined;
    const count = n => new Intl.NumberFormat(lang).format(n);
    const own = s => `\u2066${s}\u2069`;
    const why = tool => (!tool.custom ? t("This tool is ArcGIS's own and is not offered on this server.")
      : !tool.url ? t("This tool has no address.")
      : !tool.here ? t("This tool is on another server, which this page may not reach.") : "");
    wrap.innerHTML = `<div class="xbAnBody"></div>
      <p class="xbAnSays" role="status" aria-live="polite"></p>
      <h3 class="xbAnHead" tabindex="-1" hidden>${h(t("Results"))}</h3>
      <ul class="xbAnResults" hidden></ul>`;
    const body = wrap.querySelector(".xbAnBody"), says = wrap.querySelector(".xbAnSays");
    const head = wrap.querySelector(".xbAnHead"), list = wrap.querySelector(".xbAnResults");
    const say = (...sentences) => says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
      const sp = document.createElement("span");
      sp.textContent = x;
      return i ? [" ", sp] : [sp];
    }));
    const ctxOf = async () => {
      if (!mapIds.length) return null;
      // A scene: its feature layers are the inputs and a result is added to it (step 93 part three).
      const view = await sceneOf(mapIds[0]);
      if (view) return sceneAnalysisCtx(view);
      return (await whenMap(mapIds[0])) ? Dash.state.maps.get(mapIds[0]) : null;
    };
    let run = null;      // { url, job } while a job runs, which Cancel stops
    let made = 0;
    // Layers other widgets set as the input (Set as analysis input, step 58): offered in every layer field, newest last.
    const given = [];
    let fillLayers = null;  // the open tool's layer fields, filled again
    analysisSetters.set(w.id, layer => {
      const at = given.findIndex(x => x.url === layer.url && x.filter === layer.filter);
      if (at >= 0) given.splice(at, 1);
      given.push(layer);
      if (fillLayers) fillLayers(given.length - 1);
      say(t("{0} can be given to a tool.", own(layer.label)));
    });
    const resultRuns = new Map();   // a result's name -> how many times it came back

    // ---------------------------------------------------------------- the list of tools
    const showList = focusId => {
      body.innerHTML = `<ul class="xbAnTools">${tools.map((tool, i) => {
        const note = why(tool) || tool.description;
        return `<li><button type="button" class="xbAnTool" data-tool="${i}"${note ? ` aria-describedby="${uid}-d${i}"` : ""}${why(tool) ? ' aria-disabled="true"' : ""}>
            <svg viewBox="0 0 24 24" aria-hidden="true">${X.iconOf("arcgis/analysis")}</svg><span translate="no" dir="auto">${h(tool.label || tool.name)}</span></button>
          ${note ? `<p class="xbHint" id="${uid}-d${i}"${why(tool) ? "" : AN_AUTHORED}>${h(note)}</p>` : ""}</li>`;
      }).join("")}</ul>`;
      for (const b of body.querySelectorAll("[data-tool]")) b.addEventListener("click", () => {
        const tool = tools[Number(b.dataset.tool)];
        if (why(tool)) { say(t("{0} cannot be run here.", own(tool.label || tool.name)), why(tool)); return; }
        showTool(Number(b.dataset.tool));
      });
      if (focusId !== undefined) body.querySelector(`[data-tool="${focusId}"]`)?.focus();
    };

    // ---------------------------------------------------------------- one tool's form
    const showTool = i => {
      const tool = tools[i];
      const fid = p => `${uid}-${i}-${String(p).replace(/[^\w-]/g, "_")}`;
      const optional = x => (x.required ? "" : ` <span class="xbHint">${h(t("(may be left empty)"))}</span>`);
      const label = x => `<label for="${fid(x.name)}"><span translate="no" dir="auto">${h(x.label)}</span>${optional(x)}</label>`;
      const err = x => `<p class="xbFieldError" id="${fid(x.name)}-err" hidden></p>`;
      const req = x => (x.required ? ' aria-required="true"' : "");
      const field = x => {
        const id = fid(x.name);
        if (x.kind === "boolean") return `<div class="xbAnField"><label class="xbCheck"><input type="checkbox" id="${id}" data-in="${h(x.name)}"${x.start ? " checked" : ""}> <span translate="no" dir="auto">${h(x.label)}</span></label></div>`;
        if (x.kind === "choice") return `<div class="xbAnField">${label(x)}<select id="${id}" data-in="${h(x.name)}"${req(x)}>${x.required ? "" : `<option value="">${h(t("None"))}</option>`}${x.choices.map(c =>
          `<option value="${h(c)}" translate="no"${c === x.start ? " selected" : ""}>${h(c)}</option>`).join("")}</select>${err(x)}</div>`;
        if (x.kind === "multi") return `<fieldset class="xbAnField" id="${id}" data-in="${h(x.name)}"><legend><span translate="no" dir="auto">${h(x.label)}</span>${optional(x)}</legend>${x.choices.map((c, k) =>
          `<label class="xbCheck"><input type="checkbox" value="${h(c)}" id="${id}-${k}"${x.start.includes(c) ? " checked" : ""}> <span translate="no" dir="auto">${h(c)}</span></label>`).join("")}${err(x)}</fieldset>`;
        if (x.kind === "distance") return `<fieldset class="xbAnField xbAnDist" id="${id}" data-in="${h(x.name)}"><legend><span translate="no" dir="auto">${h(x.label)}</span>${optional(x)}</legend>
            <input type="text" inputmode="decimal" id="${id}-n" aria-label="${h(t("Distance"))}"${req(x)} value="${h(x.start.distance)}">
            <select id="${id}-u" aria-label="${h(t("Unit"))}">${X.GP_UNITS.map(u => `<option value="${u}"${u === x.start.units ? " selected" : ""}>${h(t(X.GP_UNIT_NAMES[u]))}</option>`).join("")}</select>${err(x)}</fieldset>`;
        if (x.kind === "layer") return `<div class="xbAnField">${label(x)}<select id="${id}" data-in="${h(x.name)}" data-layer${req(x)}><option value="">${h(t("Loading the map's layers…"))}</option></select>${err(x)}</div>`;
        const type = x.kind === "date" ? "date" : x.kind === "address" ? "url" : "text";
        const extra = AN_FIELD_EXTRA[x.kind] || AN_FIELD_EXTRA.text;
        return `<div class="xbAnField">${label(x)}<input type="${type}" id="${id}" data-in="${h(x.name)}"${extra}${req(x)} value="${h(x.start)}">${err(x)}</div>`;
      };
      // A layer the tool makes is named by the reader, as a web tool asks in ArcGIS; the server names one left empty.
      const layerOuts = tool.outputs.filter(o => o.type === "GPFeatureRecordSetLayer");
      body.innerHTML = `<form class="xbAnForm" novalidate>
          ${tools.length > 1 ? `<button type="button" class="xbAnBack">${h(t("All tools"))}</button>` : ""}
          <h3 class="xbAnTitle" tabindex="-1"><bdi translate="no">${h(tool.label || tool.name)}</bdi></h3>
          ${tool.description ? `<p class="xbHint" translate="no" dir="auto">${h(tool.description)}</p>` : ""}
          ${tool.inputs.map(field).join("")}
          ${layerOuts.map(o => `<div class="xbAnField"><label for="${fid(o.name)}">${h(t("Name for the new layer:"))} <span translate="no" dir="auto">${h(o.label)}</span> <span class="xbHint">${h(t("(may be left empty)"))}</span></label>
            <input type="text" id="${fid(o.name)}" data-out="${h(o.name)}" maxlength="40" dir="auto" autocomplete="off" spellcheck="false"></div>`).join("")}
          ${tool.help ? `<p><a href="${h(tool.help)}" target="_blank" rel="noopener">${h(t("Help for this tool"))}<span class="xbSr"> ${h(t("(opens in a new tab)"))}</span></a></p>` : ""}
          <div class="xbAnActs"><button type="submit" class="xbAnRun">${h(t("Run"))}</button><button type="button" class="xbAnStop" hidden>${h(t("Cancel"))}</button></div>
        </form>`;
      const form = body.querySelector("form"), go = form.querySelector(".xbAnRun"), stop = form.querySelector(".xbAnStop");
      form.querySelector(".xbAnBack")?.addEventListener("click", () => { if (!run) showList(i); });
      // The map's layers that have an address of this server: those a tool can be given.
      // With those other widgets set (step 58), in a group of their own; the newest is chosen in the first empty field.
      fillLayers = null;
      if (form.querySelector("[data-layer]")) ctxOf().then(ctx => {
        const choices = ctx ? [...ctx.layers.values()].filter(l => l.url && /\/(FeatureServer|MapServer)\/\d+$/.test(new URL(l.url, location.href).pathname)
          && new URL(l.url, location.href).origin === location.origin) : [];
        fillLayers = choose => {
          if (!form.isConnected) { fillLayers = null; return; }
          let placed = choose === undefined;
          for (const sel of form.querySelectorAll("[data-layer]")) {
            const was = sel.value;
            const mapPart = choices.map(l => `<option value="${h(new URL(l.url, location.href).href)}" translate="no">${h((l.op && l.op.title) || l.url)}</option>`).join("");
            const givenPart = given.length ? `<optgroup label="${h(t("Set from other widgets"))}">${given.map((x, gi) => `<option value="given:${gi}" translate="no">${h(x.label)}</option>`).join("")}</optgroup>` : "";
            sel.innerHTML = choices.length || given.length
              ? `<option value="">${h(t("Choose a layer"))}</option>${mapPart}${givenPart}`
              : `<option value="">${h(t(ctx ? "The map has no layer a tool can be given." : "No map is drawn here to choose a layer from."))}</option>`;
            sel.value = [...sel.options].some(op => op.value === was) ? was : "";
            if (!placed && !sel.value) { sel.value = `given:${choose}`; placed = true; sel.dispatchEvent(new Event("input", { bubbles: true })); }
          }
        };
        fillLayers();
      });
      const fieldOf = x => form.querySelector(`[data-in="${CSS.escape(x.name)}"]`);
      const rawOf = x => {
        const el = fieldOf(x);
        if (!el) return "";
        if (x.kind === "boolean") return el.checked;
        if (x.kind === "multi") return [...el.querySelectorAll("input:checked")].map(b => b.value);
        if (x.kind === "distance") return { distance: el.querySelector(`#${fid(x.name)}-n`).value, units: el.querySelector(`#${fid(x.name)}-u`).value };
        if (x.kind === "layer" && /^given:\d+$/.test(el.value)) return given[Number(el.value.slice(6))] || "";
        return el.value;
      };
      const messages = { required: "Enter a value: it is required.", number: "Enter a number.", integer: "Enter a whole number.",
        address: "Enter an address that starts with https://.", date: "Enter a date." };
      form.addEventListener("input", e => {
        const holder = e.target.closest("[data-in]") || e.target;
        const box = holder.closest(".xbAnField");
        const er = box && box.querySelector(".xbFieldError");
        if (er && !er.hidden) { er.hidden = true; for (const el of box.querySelectorAll("[aria-invalid]")) el.removeAttribute("aria-invalid"); }
      });
      stop.addEventListener("click", async () => {
        if (!run) return;
        stop.setAttribute("aria-disabled", "true");
        say(t("Cancelling…"));
        await Dash.api(`${run.url}/jobs/${encodeURIComponent(run.job)}/cancel`, { f: "json" }, { method: "POST" }).catch(() => null);
      });
      form.addEventListener("submit", async e => {
        e.preventDefault();
        if (run || go.getAttribute("aria-disabled") === "true") return;
        const params = { f: "json" };
        let first = null, wrong = 0;
        for (const x of tool.inputs) {
          const r = X.gpValue(x, rawOf(x));
          const box = fieldOf(x) && fieldOf(x).closest(".xbAnField");
          const er = box && box.querySelector(".xbFieldError");
          const target = x.kind === "distance" ? form.querySelector(`#${fid(x.name)}-n`) : x.kind === "multi" ? form.querySelector(`#${fid(x.name)}-0`) : fieldOf(x);
          if (r.error) {
            if (er) { er.textContent = t(messages[r.error]); er.hidden = false; er.id = `${fid(x.name)}-err`; }
            if (target) { target.setAttribute("aria-invalid", "true"); target.setAttribute("aria-describedby", `${fid(x.name)}-err`); }
            wrong += 1;
            if (!first) first = { x, target, message: t(messages[r.error]) };
          } else if (r.value !== "") params[x.name] = r.value;
        }
        if (first) {
          say(wrong === 1 ? t("Not run: {0}.", own(first.x.label)) : // No count in it: a number of fields takes a plural form some languages have more of (ux round 2, Arabic).
          t("Not run: more than one field needs a change. The first is {0}.", own(first.x.label)), first.message);
          (first.target || go).focus();
          return;
        }
        for (const o of form.querySelectorAll("[data-out]")) if (o.value.trim()) params[o.dataset.out] = o.value.trim();
        go.setAttribute("aria-disabled", "true");
        const name = tool.label || tool.name;
        say(t("Running {0}…", own(name)));
        try {
          let results;
          if (tool.sync) {
            const answer = await Dash.api(`${tool.url}/execute`, params, { method: "POST" });
            results = (Array.isArray(answer && answer.results) ? answer.results : []).map(r => ({ name: r.paramName, value: r.value }));
          } else {
            const job = await Dash.api(`${tool.url}/submitJob`, params, { method: "POST" });
            if (!job || !job.jobId) throw new Error(t("the server did not start the job"));
            run = { url: tool.url, job: job.jobId };
            stop.hidden = false;
            stop.removeAttribute("aria-disabled");
            const ends = ["esriJobSucceeded", "esriJobFailed", "esriJobCancelled", "esriJobTimedOut"];
            const until = Date.now() + 35 * 60 * 1000;
            let status = null;
            while (Date.now() < until && wrap.isConnected) {
              await new Promise(done => setTimeout(done, 1500));
              status = await Dash.api(`${tool.url}/jobs/${encodeURIComponent(job.jobId)}`, { f: "json" }).catch(() => status);
              if (status && ends.includes(status.jobStatus)) break;
            }
            if (!wrap.isConnected) return;
            if (!status || !ends.includes(status.jobStatus)) { say(t("{0} has not ended after 35 minutes; the page stopped asking.", own(name))); return; }
            if (status.jobStatus === "esriJobCancelled") { // Not "nothing was made": a job can end on the server before the cancel reaches it (ux round 2).
              say(t("{0} was cancelled. Anything it made before it stopped is in your content.", own(name))); return; }
            if (status.jobStatus !== "esriJobSucceeded") {
              const last = [...(status.messages || [])].reverse().find(m => m && m.type === "esriJobMessageTypeError");
              say(t("{0} did not succeed.", own(name)), last && last.description ? String(last.description) : t("The server did not say why."));
              return;
            }
            results = [];
            for (const param of Object.keys(status.results || {})) {
              const r = await Dash.api(`${tool.url}/jobs/${encodeURIComponent(job.jobId)}/results/${encodeURIComponent(param)}`, { f: "json" }).catch(() => null);
              if (r) results.push({ name: param, value: r.value });
            }
          }
          let shown = 0, onMap = 0;
          for (const r of results) {
            const out = tool.outputs.find(o => o.name === r.name) || { name: r.name, label: r.name, toMap: true };
            const n = await showResult(tool, out, r.value, params[r.name] || "");
            shown += 1;
            if (n > 0) onMap += 1;
          }
          say(t("{0} has finished.", own(name)), !shown ? t("It gave nothing back.")
            : onMap ? (onMap === 1 ? t("1 layer is on the map and listed under Results.") : t("{0} layers are on the map and listed under Results.", count(onMap)))
            : t("Its results are listed under Results."));
        } catch (err) {
          say(t("{0} was not run.", own(name)), failure(err));
        } finally {
          run = null;
          stop.hidden = true;
          go.removeAttribute("aria-disabled");
          if (wrap.contains(document.activeElement) === false || document.activeElement === stop) go.focus();
        }
      });
      form.querySelector(".xbAnTitle").focus();
    };

    // ---------------------------------------------------------------- results
    /** One result: a layer goes on the map (or waits for Add to the map), a value is said. The features drawn, or 0. */
    const showResult = async (tool, out, value, given) => {
      const li = document.createElement("li");
      // The tool, and the output where it is not the tool's own name again; a second run of it is numbered.
      const toolName = tool.label || tool.name;
      const base = out.label && out.label !== toolName ? `${toolName} — ${out.label}` : toolName;
      const runs = (resultRuns.get(base) || 0) + 1;
      resultRuns.set(base, runs);
      let title = runs > 1 ? `${base} (${count(runs)})` : base;
      li.innerHTML = `<span class="xbAnName" translate="no" dir="auto"></span> <span class="xbAnValue"></span> <span class="xbAnActs"></span>`;
      li.querySelector(".xbAnName").textContent = title;
      const val = li.querySelector(".xbAnValue"), acts = li.querySelector(".xbAnActs");
      list.prepend(li);
      list.hidden = false;
      head.hidden = false;
      const url = value && typeof value === "object" && typeof value.url === "string" ? value.url : "";
      const features = value && typeof value === "object" && Array.isArray(value.features) ? value : null;
      if (!url && !features) {
        val.textContent = value === null || value === undefined || value === "" ? t("Nothing was given back.") : typeof value === "object" ? JSON.stringify(value) : String(value);
        val.setAttribute("translate", "no");
        val.setAttribute("dir", "auto");
        return 0;
      }
      // A layer is named by its own name — the one the reader gave, or the server's — before the tool that made it.
      const named = info => {
        const layerName = String(given || (info && info.name) || "").trim();
        if (layerName) { title = `${layerName} — ${toolName}`; li.querySelector(".xbAnName").textContent = title; }
      };
      /** The result on a web map: its features read into a layer of the page's. `{ n, fit, drop }`, or null. */
      const placeOnMap = async ctx => {
        const proj = ctx.map.getView().getProjection();
        let info = null, read;
        if (url) {
          try { info = await Dash.api(url, { f: "json" }); } catch { val.textContent = t("The new layer could not be read."); return null; }
          read = info && info.geometryType ? await readPages(url, info, proj) : [];
        } else {
          read = ESRI_JSON.readFeatures(features, { dataProjection: features.spatialReference && features.spatialReference.wkid === 4326 ? "EPSG:4326" : "EPSG:3857", featureProjection: proj });
        }
        if (!read) { val.textContent = t("The new layer could not be read."); return null; }
        named(info);
        if (!read.length) { val.textContent = t("It has no features to draw."); return null; }
        const source = new ol.source.Vector({ features: read });
        const look = Dash.rendererStyle(info && info.drawingInfo, ADD_COLOURS[made % ADD_COLOURS.length]);
        const layer = new ol.layer.Vector({ source, style: look.style, zIndex: 40 });
        ctx.map.addLayer(layer);
        const id = `analysis-${uid}-${++made}`;
        ctx.layers.set(id, { op: { id, title }, layer, info, url: url || null, added: true, features: source });
        document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
        return {
          n: read.length,
          fit: () => {
            const e = source.getExtent();
            if (!ol.extent.isEmpty(e)) ctx.map.getView().fit(e, { padding: [40, 40, 40, 40], maxZoom: 17, duration: 300 });
          },
          drop: () => {
            ctx.map.removeLayer(layer);
            ctx.layers.delete(id);
            document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
          },
        };
      };
      /**
       * The result on a scene (step 93 part three): the service's own layer where the tool made one, drawn by the SDK
       * with the service's symbols; its features in a layer of their own where it gave them back. `{ n, fit, drop }`, or null.
       */
      const placeOnScene = async view => {
        const [FeatureLayer, GraphicsLayer, Graphic] = await sceneRequire(["esri/layers/FeatureLayer", "esri/layers/GraphicsLayer", "esri/Graphic"]);
        let layer, n = 0;
        try {
          if (url) {
            const info = await Dash.api(url, { f: "json" });
            named(info);
            if (!info || !info.geometryType) { val.textContent = t("It has no features to draw."); return null; }
            layer = new FeatureLayer({ url: new URL(url, location.href).href, title, elevationInfo: { mode: "on-the-ground" } });
            await layer.load();
            n = await layer.queryFeatureCount();
          } else {
            named(null);
            const sr = features.spatialReference || { wkid: 4326 };
            const rgb = hexRgb(ADD_COLOURS[made % ADD_COLOURS.length]);
            const list = features.features || [];
            const geoms = await sceneGeometries(list.map(f => (f && f.geometry ? { ...f.geometry, spatialReference: f.geometry.spatialReference || sr } : null)));
            layer = new GraphicsLayer({ title, elevationInfo: { mode: "on-the-ground" } });
            list.forEach((f, i) => { if (geoms[i]) layer.add(new Graphic({ geometry: geoms[i], attributes: (f && f.attributes) || {}, symbol: sceneSymbol(geoms[i].type, rgb, { solid: true, fill: 0.35 }) })); });
            n = layer.graphics.length;
          }
        } catch { val.textContent = t("The new layer could not be read."); return null; }
        if (!n) { val.textContent = t("It has no features to draw."); return null; }
        made++;
        view.map.add(layer);
        return {
          n,
          fit: () => { view.goTo(layer.type === "graphics" ? layer.graphics.toArray() : layer.fullExtent, { animate: !window.matchMedia("(prefers-reduced-motion: reduce)").matches }).catch(() => {}); },
          drop: () => view.map.remove(layer),
        };
      };
      const draw = async () => {
        const ctx = await ctxOf();
        if (!ctx) { val.textContent = t("No map is drawn here to show it on."); return 0; }
        const placed = ctx.scene ? await placeOnScene(ctx.scene) : await placeOnMap(ctx);
        if (!placed) return 0;
        const { n, fit, drop } = placed;
        val.textContent = n === 1 ? t("1 feature") : t("{0} features", count(n));
        acts.innerHTML = `<button type="button" data-act="zoom"></button><button type="button" data-act="remove"></button>`;
        const zoom = acts.querySelector('[data-act="zoom"]'), remove = acts.querySelector('[data-act="remove"]');
        zoom.textContent = t("Zoom to");
        remove.textContent = t("Remove");
        zoom.setAttribute("aria-label", t("Zoom to {0}", title));
        remove.setAttribute("aria-label", t("Remove {0}", title));
        zoom.addEventListener("click", fit);
        remove.addEventListener("click", () => {
          drop();
          const next = li.nextElementSibling || li.previousElementSibling;
          li.remove();
          list.hidden = head.hidden = !list.children.length;
          say(t("Removed {0}.", own(title)));
          // The next result's own button, else the tool's Run, else the first control of the widget.
          ((next && (next.querySelector('[data-act="remove"]') || next.querySelector("button"))) || body.querySelector(".xbAnRun") || body.querySelector("button"))?.focus();
        });
        fit();
        return n;
      };
      if (out.toMap && mapIds.length) return draw();
      if (!mapIds.length) { val.textContent = t("A new layer. No map is drawn here to show it on."); return 0; }
      val.textContent = t("A new layer.");
      acts.innerHTML = `<button type="button" data-act="add"></button>`;
      const add = acts.querySelector("button");
      add.textContent = t("Add to the map");
      add.setAttribute("aria-label", t("Add {0} to the map", title));
      add.addEventListener("click", async () => {
        acts.replaceChildren();
        const n = await draw();
        if (n) { say(t("Added {0}.", own(title))); acts.querySelector('[data-act="zoom"]')?.focus(); }
      });
      return 0;
    };

    if (tools.length === 1) {
      if (why(tools[0])) { showList(); say(why(tools[0])); }
      else { showTool(0); document.activeElement && wrap.contains(document.activeElement) && document.activeElement.blur(); }
    } else showList();
  };
  let analysisCount = 0;
  /** What a field of the Analysis form carries besides its value, by kind; an author's text is read in its own direction. */
  const AN_FIELD_EXTRA = { integer: ' inputmode="numeric"', number: ' inputmode="decimal"', address: ' placeholder="https://" dir="ltr"', text: ' dir="auto"' };
  const AN_AUTHORED = ' translate="no" dir="auto"';

  /** Add Data on the page's maps. */
  function addDataTool(o, mapIds, wrap, uid) {
    const says = wrap.querySelector(".xbAddSays"), list = wrap.querySelector(".xbAddList"), none = wrap.querySelector(".xbAddNone");
    const head = wrap.querySelector(".xbAddHead"), pickMap = wrap.querySelector(`#${uid}-m`);
    const lang = document.documentElement.lang || undefined;
    const count = n => new Intl.NumberFormat(lang).format(n);
    const name = s => `\u2066${s}\u2069`;
    const say = (...sentences) => says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
      const sp = document.createElement("span");
      sp.textContent = x.no || x;
      if (x.no) sp.className = "xbSaysNo";
      return i ? [" ", sp] : [sp];
    }));
    /** A sentence saying something was not done, shown as such (ux review 22, A6). */
    const no = x => (x ? { no: x } : x);
    const sayNo = (...sentences) => say(...sentences.map(no));
    let added = 0;
    const onMap = new Map();   // key -> { li, from } for what this widget added and has not removed
    const recount = () => { head.textContent = onMap.size ? t("Added ({0})", count(onMap.size)) : t("Added"); };
    /** Whether a key is on the map already; if so, says so and puts focus on its Zoom to. */
    const already = (key, title) => {
      const held = key && onMap.get(key);
      if (!held) return false;
      say(t("{0} is already on the map.", name(title)));
      held.li.querySelector('[data-act="zoom"]').focus();
      return true;
    };
    const ctxOf = async () => {
      const id = pickMap ? pickMap.value : mapIds[0];
      return (await whenMap(id)) ? Dash.state.maps.get(id) : null;
    };

    // Tabs: one way of adding shown at a time; arrows move between them, as a tab list's keys do.
    const tabs = [...wrap.querySelectorAll('[role="tab"]')];
    const choose = tab => {
      for (const x of tabs) {
        const on = x === tab;
        x.setAttribute("aria-selected", String(on));
        x.tabIndex = on ? 0 : -1;
        wrap.querySelector(`#${x.getAttribute("aria-controls")}`).hidden = !on;
      }
      says.replaceChildren();
      const searching = tab.id.endsWith("-t-search");
      for (const el of wrap.querySelectorAll(".xbAddFound, .xbAddMore")) el.hidden = !searching || (el.classList.contains("xbAddMore") && !el.dataset.more);
    };
    for (const tab of tabs) {
      tab.addEventListener("click", () => choose(tab));
      tab.addEventListener("keydown", e => {
        const i = tabs.indexOf(tab), rtl = getComputedStyle(wrap).direction === "rtl";
        const step = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1, Home: -i, End: tabs.length - 1 - i }[e.key];
        if (step === undefined) return;
        e.preventDefault();
        const next = tabs[(i + step + tabs.length) % tabs.length];
        choose(next);
        next.focus();
      });
    }

    /** The layer drawn on the map and listed, from features already in the map's projection. */
    const place = async (title, features, look, extra = {}) => {
      const ctx = await ctxOf();
      if (!ctx) { sayNo(t("The map is not drawn here.")); return null; }
      if (!features.length) { sayNo(t("{0} has nothing to draw.", name(title))); return null; }
      const source = new ol.source.Vector({ features });
      const layer = new ol.layer.Vector({ source, style: look, zIndex: 40 });
      ctx.map.addLayer(layer);
      const id = `added-${++added}`;
      ctx.layers.set(id, { op: { id, title }, layer, info: extra.info || null, url: extra.url || null, added: true, features: source });
      document.dispatchEvent(new CustomEvent("xb:layer-added", { detail: ctx.layers.get(id) }));
      document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
      const li = document.createElement("li");
      li.dataset.added = id;
      if (extra.key) onMap.set(extra.key, { li, from: extra.from || null });
      // §5.35 step 75: an added layer saved to the reader's own content, for a reader signed in.
      const itemWay = o.toItem && !EDITING() && !!(state.me && state.me.authenticated);
      li.innerHTML = `<span class="xbAddName" translate="no" dir="auto"></span> <span class="xbHint"></span>
        <span class="xbAddActs"><button type="button" data-act="zoom"></button>${o.rename ? '<button type="button" data-act="rename"></button>' : ""}<button type="button" data-act="remove"></button></span>
        ${o.exports.length || itemWay ? `<details class="xbAddExport"><summary></summary><span class="xbAddExportWays">${o.exports.map(f =>
          `<button type="button" data-export="${h(f)}"><span translate="no">${h(f)}</span></button>`).join("")}${itemWay ? '<button type="button" data-item=""></button>' : ""}</span></details>` : ""}`;
      li.querySelector(".xbAddName").textContent = title;
      // Data actions on what was added (ADR-361 §5.35 step 50): all of it, as the page holds it.
      if (!EDITING() && o.widget && X.dataActionsOf(state.model, o.widget)) {
        const daBtn = actionsButton(o.widget.id, o.widget, async () => [{ label: tn("All of {0}", title), level: "all", name: title,
          local: localFeatures(source.getFeatures(), ctx.map.getView().getProjection(), extra.info && Array.isArray(extra.info.fields) ? extra.info.fields : null) }], title);
        daBtn.classList.add("xbDaInline");
        li.querySelector(".xbAddActs").appendChild(daBtn);
      }
      li.querySelector(".xbHint").textContent = features.length === 1 ? t("1 feature") : t("{0} features", count(features.length));
      const zoom = li.querySelector('[data-act="zoom"]'), remove = li.querySelector('[data-act="remove"]');
      const renameButton = li.querySelector('[data-act="rename"]'), exportBox = li.querySelector(".xbAddExport");
      zoom.textContent = t("Zoom to");
      remove.textContent = t("Remove");
      if (renameButton) renameButton.textContent = t("Rename");
      if (exportBox) exportBox.querySelector("summary").textContent = t("Export");
      // Each button names the layer it acts on, and is named again when the layer is renamed.
      const named = () => {
        zoom.setAttribute("aria-label", t("Zoom to {0}", title));
        remove.setAttribute("aria-label", t("Remove {0}", title));
        if (renameButton) renameButton.setAttribute("aria-label", t("Rename {0}", title));
        if (exportBox) {
          exportBox.querySelector("summary").setAttribute("aria-label", t("Export {0}", title));
          for (const b of exportBox.querySelectorAll("[data-export]")) b.setAttribute("aria-label", t("Export {0} as {1}", title, b.dataset.export));
          // A rename makes a new copy worth saving again (ux D4b); one still being saved keeps its state.
          for (const b of exportBox.querySelectorAll("[data-item]")) {
            if (b.getAttribute("aria-busy") === "true") continue;
            b.textContent = t("Save to My content"); b.setAttribute("aria-label", t("Save {0} to My content", title));
            b.removeAttribute("aria-disabled");
          }
        }
      };
      named();
      // Renaming (§5.35 step 38): the name becomes a field in place; Enter or leaving it keeps the new name, Escape the
      // old. The name is the reader's for this visit, as the layer is: nothing is saved.
      if (renameButton) renameButton.addEventListener("click", () => {
        const span = li.querySelector(".xbAddName");
        const input = document.createElement("input");
        input.type = "text";
        input.className = "xbAddRename";
        input.value = title;
        input.setAttribute("dir", "auto");
        input.setAttribute("aria-label", t("New name for {0}", title));
        const cancel = document.createElement("button");
        cancel.type = "button";
        cancel.className = "xbAddRenameCancel";
        cancel.textContent = t("Cancel");
        const hint = document.createElement("span");
        hint.className = "xbSr";
        hint.id = `${id}-rh`;
        hint.textContent = t("Enter keeps the name, Escape cancels.");
        input.setAttribute("aria-describedby", hint.id);
        span.replaceWith(input);
        input.after(cancel, hint);
        renameButton.hidden = true;
        input.focus();
        input.select();
        let done = false;
        const finish = keep => {
          if (done) return;
          done = true;
          const next = input.value.trim();
          const changed = keep && next && next !== title;
          if (changed) {
            title = next;
            span.textContent = title;
            const held = ctx.layers.get(id);
            if (held) held.op.title = title;
            named();
          }
          input.replaceWith(span);
          cancel.remove();
          hint.remove();
          renameButton.hidden = false;
          renameButton.focus();
          say(changed ? t("Renamed to {0}.", name(title)) : t("The name is unchanged."));
        };
        input.addEventListener("keydown", e => {
          if (e.key === "Enter") { e.preventDefault(); finish(true); }
          else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); finish(false); }
        });
        // Leaving the field keeps the name, unless it is left for Cancel.
        input.addEventListener("blur", e => { if (e.relatedTarget !== cancel) finish(true); });
        cancel.addEventListener("pointerdown", e => e.preventDefault());
        cancel.addEventListener("click", () => finish(false));
      });
      if (exportBox) exportBox.addEventListener("click", e => {
        const b = e.target.closest("[data-export]");
        if (b) exportLayer(b.dataset.export, title, source, ctx.map.getView().getProjection());
        const it = e.target.closest("[data-item]");
        if (it) saveLayerItem(it, title, source, ctx.map.getView().getProjection());
      });
      const fit = () => {
        const e = source.getExtent();
        if (!ol.extent.isEmpty(e)) ctx.map.getView().fit(e, { padding: [40, 40, 40, 40], maxZoom: 17, duration: 300 });
      };
      zoom.addEventListener("click", fit);
      remove.addEventListener("click", () => {
        ctx.map.removeLayer(layer);
        ctx.layers.delete(id);
        document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
        const next = li.nextElementSibling || li.previousElementSibling;
        li.remove();
        if (extra.key) onMap.delete(extra.key);
        recount();
        if (extra.from && ![...onMap.values()].some(x => x.from === extra.from)) freed(extra.from);
        none.hidden = !!list.children.length;
        say(t("Removed {0}.", name(title)));
        (next ? next.querySelector('[data-act="remove"]') : head).focus();
      });
      list.append(li);
      recount();
      none.hidden = true;
      fit();
      return features.length;
    };

    /** Features read from a file or address, by its kind. */
    const readText = async (kind, text, title, key = null, from = null) => {
      const ctx = await ctxOf();
      if (!ctx) { sayNo(t("The map is not drawn here.")); return; }
      const proj = ctx.map.getView().getProjection();
      const colour = ADD_COLOURS[added % ADD_COLOURS.length];
      let features;
      if (kind === "csv") {
        const read = X.csvPoints(text);
        if (!read) { sayNo(t("{0} has no latitude and longitude columns.", name(title)), t("Name them latitude and longitude, or lat and lon.")); return; }
        features = read.rows.map(r => { const f = new ol.Feature({ ...r.attrs }); f.setGeometry(new ol.geom.Point(ol.proj.fromLonLat([r.lon, r.lat], proj))); return f; });
        const n = await place(title, features, window.GraticulaEsriSymbols.plainStyle(ol, colour), { key, from });
        if (n) say(t("Added {0}.", name(title)), n === 1 ? t("It has 1 feature.") : t("It has {0} features.", count(n)),
          read.skipped ? (read.skipped === 1 ? t("1 row had no location and was left out.") : t("{0} rows had no location and were left out.", count(read.skipped))) : "");
        return;
      }
      const format = kind === "kml" ? new ol.format.KML({ extractStyles: false, showPointNames: false })
        : kind === "gpx" ? new ol.format.GPX() : new ol.format.GeoJSON();
      try { features = format.readFeatures(text, { dataProjection: "EPSG:4326", featureProjection: proj }); }
      catch { sayNo(t("{0} could not be read as {1}.", name(title), kind.toUpperCase())); return; }
      const n = await place(title, features.filter(f => f.getGeometry()), window.GraticulaEsriSymbols.plainStyle(ol, colour), { key, from });
      if (n) say(t("Added {0}.", name(title)), n === 1 ? t("It has 1 feature.") : t("It has {0} features.", count(n)));
    };

    /** A feature layer of this server: its features, read a page at a time up to 10,000, drawn by its own renderer. */
    const addLayer = async (url, fallbackTitle, from = null) => {
      if (already(url, fallbackTitle || url)) return 0;
      const ctx = await ctxOf();
      if (!ctx) { sayNo(t("The map is not drawn here.")); return; }
      let info;
      try { info = await Dash.api(url, { f: "json" }); } catch (e) { sayNo(t("{0} could not be read.", name(fallbackTitle || url)), e.status === 403 || e.status === 498 || e.status === 499 ? t("You may not have access to it.") : ""); return; }
      const title = (info && info.name) || fallbackTitle || url;
      if (!info || !info.geometryType) { sayNo(t("{0} is not a layer with features to draw.", name(title))); return; }
      say(t("Reading {0}…", name(title)));
      const features = await readPages(url, info, ctx.map.getView().getProjection());
      if (!features) { sayNo(t("{0} could not be read.", name(title))); return; }
      const look = Dash.rendererStyle(info.drawingInfo, ADD_COLOURS[added % ADD_COLOURS.length]);
      const n = await place(title, features, look.style, { info, url, key: url, from });
      if (n) say(t("Added {0}.", name(title)), n === 1 ? t("It has 1 feature.") : t("It has {0} features.", count(n)), n >= 10000 ? t("Only the first 10,000 are drawn.") : "");
      return n || 0;
    };

    /** A service of this server: each of its feature layers. */
    const addService = async (url, fallbackTitle, from = null) => {
      let info;
      try { info = await Dash.api(url, { f: "json" }); } catch { sayNo(t("{0} could not be read.", name(fallbackTitle || url))); return; }
      const layers = (info && Array.isArray(info.layers) ? info.layers : []).filter(l => l && !(Array.isArray(l.subLayerIds) && l.subLayerIds.length)).slice(0, 10);
      if (!layers.length) { sayNo(t("{0} has no layers to add.", name(fallbackTitle || url))); return; }
      let n = 0;
      for (const l of layers) n += await addLayer(`${url}/${l.id}`, l.name, from);
      return n;
    };

    /** A file's text, read here, by its name's extension. */
    const addFile = async file => {
      const kind = { geojson: "geojson", json: "geojson", csv: "csv", kml: "kml", gpx: "gpx", zip: "zip" }[(/\.([a-z]+)$/i.exec(file.name) || [])[1]?.toLowerCase()];
      if (!kind) { sayNo(t("{0} is not a GeoJSON, CSV, KML, GPX or zipped shapefile.", name(file.name))); return; }
      if (file.size > 20 * 1024 * 1024) { sayNo(t("{0} is larger than 20 MB.", name(file.name))); return; }
      const title = file.name.replace(/\.[^.]+$/, "");
      const key = `file:${file.name}:${file.size}:${file.lastModified}`;
      if (already(key, title)) return;
      say(t("Reading {0}…", name(title)));
      if (kind === "zip") { await addShapefiles(file, title, key); return; }
      await readText(kind, await file.text(), title, key);
    };

    /**
     * A zipped shapefile (§5.35 step 38), read here: each shapefile in the zip is a layer, its rows its features'
     * attributes. Degrees, Web Mercator and UTM are read here; any other system the .prj names, by its EPSG code or
     * its definition, is projected by this server's GeometryServer.
     */
    const addShapefiles = async (file, title, key) => {
      const all = new Uint8Array(await file.arrayBuffer());
      const entries = X.zipEntries(all);
      if (!entries) { sayNo(t("{0} could not be read as a zip.", name(file.name))); return; }
      const sets = X.shapefilesIn(entries);
      if (!sets.length) { sayNo(t("{0} has no shapefile in it.", name(file.name)), t("A shapefile is a .shp file, with its .dbf and .prj beside it.")); return; }
      const unzip = async e => {
        const packed = all.subarray(e.start, e.start + e.packed);
        if (e.method === 0) return packed;
        if (e.method !== 8 || typeof DecompressionStream === "undefined") throw new Error("compression");
        return new Uint8Array(await new Response(new Blob([packed]).stream().pipeThrough(new DecompressionStream("deflate-raw"))).arrayBuffer());
      };
      const ctx = await ctxOf();
      if (!ctx) { sayNo(t("The map is not drawn here.")); return; }
      const proj = ctx.map.getView().getProjection();
      let total = 0;
      const lines = [];
      for (const set of sets) {
        const layerTitle = sets.length === 1 ? title : set.name;
        let geoms, table = null, system = null, hasPrj = !!set.prj;
        try {
          geoms = X.shpGeometries(await unzip(set.shp));
          if (set.dbf) {
            const bytes = await unzip(set.dbf);
            const named = set.cpg ? X.dbfEncoding(new TextDecoder().decode(await unzip(set.cpg))) : null;
            // No code page named: UTF-8 where the table's bytes are valid UTF-8, else Windows-1252 (INFERRED (ccccc)).
            let encoding = named;
            if (!encoding) { try { new TextDecoder("utf-8", { fatal: true }).decode(bytes); encoding = "utf-8"; } catch { encoding = "windows-1252"; } }
            const decoder = new TextDecoder(encoding);
            table = X.dbfTable(bytes, b => decoder.decode(b));
          }
          if (hasPrj) system = X.prjSystem(new TextDecoder().decode(await unzip(set.prj)));
        } catch { lines.push(no(t("{0} could not be read.", name(layerTitle)))); continue; }
        if (!geoms) { lines.push(no(t("{0} could not be read.", name(layerTitle)))); continue; }
        if (!system) {
          if (hasPrj) { lines.push(no(t("{0} is in a coordinate system this page cannot read.", name(layerTitle))), no(t("Save it in WGS 84 and add it again."))); continue; }
          if (!X.looksLikeDegrees(geoms)) { lines.push(no(t("{0} has no .prj file and its coordinates are not degrees.", name(layerTitle)))); continue; }
          system = { degrees: true };
        }
        let data = "EPSG:4326";
        if (system.mercator) data = "EPSG:3857";
        else if (system.utm) geoms = geoms.map(g => X.mapCoordinates(g, ([e, n]) => { const [lat, lon] = X.fromUtm(system.utm, !system.south, e, n); return [lon, lat]; }));
        else if (system.epsg || system.wkt) {
          geoms = await projectHere(geoms, system.epsg || JSON.stringify({ wkt: system.wkt }));
          if (!geoms) { lines.push(no(t("{0} could not be projected by the server.", name(layerTitle)))); continue; }
        }
        const rows = table ? table.rows : [];
        const collection = { type: /FeatureCollection/.source, features: geoms.map((g, i) => (g && rows[i] !== null ? { type: "Feature", geometry: g, properties: rows[i] || {} } : null)).filter(Boolean) };
        const features = new ol.format.GeoJSON().readFeatures(collection, { dataProjection: data, featureProjection: proj });
        const n = await place(layerTitle, features, window.GraticulaEsriSymbols.plainStyle(ol, ADD_COLOURS[added % ADD_COLOURS.length]), { key: sets.length === 1 ? key : `${key}:${set.name}` });
        if (n) { total += n; lines.push(t("Added {0}.", name(layerTitle)), n === 1 ? t("It has 1 feature.") : t("It has {0} features.", count(n))); }
      }
      if (lines.length) say(...lines);
      return total;
    };

    /**
     * Coordinates in another system — an EPSG code, or `{"wkt": …}` — projected to degrees by this server's
     * GeometryServer, a few thousand at a time.
     */
    const projectHere = async (geoms, inSR) => {
      const flat = [];
      for (const g of geoms) if (g) X.mapCoordinates(g, p => { flat.push(p); return p; });
      const out = [];
      try {
        for (let i = 0; i < flat.length; i += 2000) {
          const r = await Dash.api(`${location.origin}/rest/services/Utilities/Geometry/GeometryServer/project`, { f: "json", inSR, outSR: 4326,
            geometries: JSON.stringify({ geometryType: "esriGeometryMultipoint", geometries: [{ points: flat.slice(i, i + 2000) }] }) });
          const pts = r && r.geometries && r.geometries[0] && r.geometries[0].points;
          if (!Array.isArray(pts)) return null;
          out.push(...pts);
        }
      } catch { return null; }
      let k = 0;
      return geoms.map(g => (g ? X.mapCoordinates(g, () => out[k++]) : null));
    };

    /** An added layer written as a file the reader downloads, in degrees (§5.35 step 38). */
    const layerFile = (format, source, proj) => {
      const features = source.getFeatures();
      const opts = { dataProjection: "EPSG:4326", featureProjection: proj };
      let text, type, ext;
      if (format === "CSV") {
        text = X.featuresCsv(features.map(f => {
          const g = f.getGeometry(), attrs = { ...f.getProperties() };
          delete attrs[f.getGeometryName()];
          return { point: g && g.getType() === "Point" ? ol.proj.toLonLat(g.getCoordinates(), proj) : null, attrs };
        }));
        type = "text/csv;charset=utf-8"; ext = "csv";
      } else if (format === "GeoJSON") { text = new ol.format.GeoJSON().writeFeatures(features, opts); type = "application/geo+json"; ext = "geojson"; }
      else if (format === "KML") { text = new ol.format.KML().writeFeatures(features, opts); type = "application/vnd.google-earth.kml+xml"; ext = "kml"; }
      else { text = JSON.stringify({ ...new ol.format.EsriJSON().writeFeaturesObject(features, opts), spatialReference: { wkid: 4326 } }); type = "application/json"; ext = "json"; }
      return { text, type, ext, features };
    };
    const exportLayer = (format, layerTitle, source, proj) => {
      const { text, type, ext, features } = layerFile(format, source, proj);
      const link = document.createElement("a");
      link.href = URL.createObjectURL(new Blob([text], { type }));
      link.download = `${layerTitle.replace(/[^\p{L}\p{N}_-]+/gu, "_") || "layer"}.${ext}`;
      document.body.appendChild(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(link.href), 4000);
      const shapesLost = format === "CSV" && features.some(f => { const g = f.getGeometry(); return g && g.getType() !== "Point"; });
      say(t("{0} exported as {1}.", name(layerTitle), format), shapesLost ? t("A CSV keeps only points' locations; use GeoJSON or KML to keep the shapes.") : "");
    };
    /**
     * Esri's export "to an item" (§5.35 step 75): the layer as a GeoJSON item in the reader's own content, through the
     * portal's addItem, keeping every shape and its attributes. INFERRED (jjjjjjj): GeoJSON is the type; Esri does not
     * say which item an Add Data export makes.
     */
    const saveLayerItem = async (button, layerTitle, source, proj) => {
      const user = state.me && (state.me.username || state.me.name);
      if (!user) { sayNo(t("Sign in to save a layer to your content.")); return; }
      if (button.getAttribute("aria-disabled") === "true") {
        if (button.dataset.saved) say(t("{0} is already in My content. Rename the layer to save another copy.", name(layerTitle)));
        return;
      }
      button.setAttribute("aria-disabled", "true");   // not disabled: that would drop the focus it holds
      button.setAttribute("aria-busy", "true");
      delete button.dataset.saved;
      wrap.classList.add("xbAddBusy");
      say(t("Saving {0}…", name(layerTitle)));
      let saved = false;
      try {
        const { text, type, features } = layerFile("GeoJSON", source, proj);
        const form = new FormData();
        form.set("f", "json");
        form.set("type", "GeoJson");
        form.set("title", layerTitle);
        form.set("tags", "Experience");
        form.set("file", new Blob([text], { type }), X.exportName(layerTitle, "GeoJSON"));
        const answer = await Dash.api(`${location.origin}/sharing/rest/content/users/${encodeURIComponent(user)}/addItem`, form);
        if (!answer || answer.success === false || answer.error) throw new Error((answer && answer.error && answer.error.message) || t("the portal refused it"));
        saved = true;
        say(features.length === 1 ? t("{0} was saved to My content with one feature.", name(layerTitle)) : t("{0} was saved to My content with {1} features.", name(layerTitle), count(features.length)));
      } catch (e) { sayNo(t("{0} could not be saved: {1}", name(layerTitle), e.message || String(e))); }
      finally {
        button.removeAttribute("aria-busy");
        wrap.classList.remove("xbAddBusy");
        // Saved stays saved until the layer is renamed: a second click would make a second, identical item (ux D4b).
        if (saved) { button.dataset.saved = "true"; button.textContent = t("Saved to My content"); button.setAttribute("aria-label", t("{0} is saved to My content", layerTitle)); }
        else button.removeAttribute("aria-disabled");
      }
    };

    const fileInput = wrap.querySelector(`#${uid}-f`);
    if (fileInput) {
      // The browser's own picker says "Choose File / No file chosen" in its own language, not the page's (minor finding,
      // review 30): it is hidden behind a button in the page's words.
      const picker = wrap.querySelector(`[data-picks="${uid}-f"]`);
      if (picker) picker.addEventListener("click", () => fileInput.click());
      fileInput.addEventListener("change", async () => { const f = fileInput.files && fileInput.files[0]; if (f) await addFile(f); fileInput.value = ""; });
      const panel = fileInput.closest(".xbAddPanel");
      panel.addEventListener("dragover", e => { e.preventDefault(); panel.classList.add("xbAddDrop"); });
      panel.addEventListener("dragleave", () => panel.classList.remove("xbAddDrop"));
      panel.addEventListener("drop", async e => { e.preventDefault(); panel.classList.remove("xbAddDrop"); const f = e.dataTransfer && e.dataTransfer.files[0]; if (f) await addFile(f); });
    }

    const urlForm = wrap.querySelector('[data-way="url"] form');
    if (urlForm) {
      const input = urlForm.querySelector(`#${uid}-u`), err = urlForm.querySelector(`#${uid}-ue`);
      const refuse = text => { err.textContent = text; err.hidden = false; input.setAttribute("aria-invalid", "true"); input.setAttribute("aria-describedby", [uid + "-ue", uid + "-uh"].join(" ")); input.focus(); };
      input.addEventListener("input", () => { err.hidden = true; input.removeAttribute("aria-invalid"); input.setAttribute("aria-describedby", `${uid}-uh`); });
      urlForm.addEventListener("submit", async e => {
        e.preventDefault();
        const at = X.addDataUrl(input.value, location.origin);
        if (at.kind === "invalid") return refuse(t("Enter an address that starts with https://."));
        if (at.kind === "elsewhere") return refuse(t("Only addresses on this server can be added. This page may not read from other servers."));
        if (at.kind === "unknown") return refuse(t("This address is not a feature layer, a service, or a GeoJSON, CSV, KML or GPX file."));
        if (at.kind === "layer") return addLayer(at.url);
        if (at.kind === "service") return addService(at.url);
        const title = decodeURIComponent(new URL(at.url).pathname.split("/").pop() || "").replace(/\.[^.]+$/, "") || at.url;
        if (already(at.url, title)) return;
        say(t("Reading {0}…", name(title)));
        let text;
        try { const r = await fetch(at.url, { credentials: "same-origin" }); if (!r.ok) throw new Error(String(r.status)); text = await r.text(); }
        catch { sayNo(t("{0} could not be read.", name(title))); return; }
        if (text.length > 20 * 1024 * 1024) { sayNo(t("{0} is larger than 20 MB.", name(title))); return; }
        await readText(at.kind, text, title, at.url);
      });
    }

    const searchForm = wrap.querySelector('[data-way="search"] form');
    const buttons = new Map();   // item id -> its Add button, while it is listed
    /** An item's Add button once nothing it added is on the map any more. */
    function freed(from) {
      const b = buttons.get(from);
      if (b) { b.removeAttribute("aria-disabled"); b.textContent = t("Add"); b.setAttribute("aria-label", t("Add {0}", b.dataset.label)); }
    }
    if (searchForm) {
      const found = wrap.querySelector(".xbAddFound"), more = wrap.querySelector(".xbAddMore"), scope = searchForm.querySelector(`#${uid}-s`), q = searchForm.querySelector(`#${uid}-q`);
      const typeName = { "Feature Service": "Feature service", GeoJson: "GeoJSON", CSV: "CSV", KML: "KML" };
      let me = null, query = null, next = -1, total = 0;
      const row = item => {
        const li = document.createElement("li");
        li.innerHTML = `<span class="xbAddName" translate="no" dir="auto"></span> <span class="xbHint"></span> <button type="button"></button>`;
        li.querySelector(".xbAddName").textContent = item.title || item.id;
        li.querySelector(".xbHint").textContent = t(typeName[item.type] || item.type || "");
        const add = li.querySelector("button");
        const label = item.title || item.id;
        const isOn = () => [...onMap.values()].some(x => x.from === item.id);
        add.dataset.label = label;
        const shown = on => {
          add.textContent = on ? t("Added to the map") : t("Add");
          add.setAttribute("aria-label", on ? t("{0} is added to the map", label) : t("Add {0}", label));
          if (on) add.setAttribute("aria-disabled", "true"); else add.removeAttribute("aria-disabled");
        };
        shown(isOn());
        buttons.set(item.id, add);
        add.addEventListener("click", async () => {
          if (add.getAttribute("aria-disabled") === "true") return;
          add.setAttribute("aria-disabled", "true");
          let n = 0;
          if (item.type === "Feature Service" && item.url) {
            const at = X.addDataUrl(item.url, location.origin);
            if (at.kind === "layer") n = await addLayer(at.url, item.title, item.id);
            else if (at.kind === "service") n = await addService(at.url, item.title, item.id);
            else sayNo(t("{0} is on another server and cannot be added here.", name(label)));
          } else {
            const kind = { GeoJson: "geojson", CSV: "csv", KML: "kml" }[item.type];
            say(t("Reading {0}…", name(label)));
            try {
              const r = await fetch(`${location.origin}/sharing/rest/content/items/${encodeURIComponent(item.id)}/data`, { credentials: "same-origin", headers: token ? { Authorization: "Bearer " + token } : {} });
              if (!r.ok) throw new Error(String(r.status));
              await readText(kind, await r.text(), label, `item:${item.id}`, item.id);
            } catch { sayNo(t("{0} could not be read.", name(label))); }
          }
          // Added, the button says so and stays off until what it added is removed; otherwise it can be tried again.
          shown(!!(isOn() || n));
        });
        return li;
      };
      const fetchPage = async start => {
        let body;
        try { body = await Dash.api(`${location.origin}/sharing/rest/search`, { f: "json", q: query, num: "20", start: String(start), sortField: "title" }); }
        catch { sayNo(t("The search could not be made.")); return null; }
        const items = body && Array.isArray(body.results) ? body.results : [];
        total = Math.max(Number(body && body.total) || 0, items.length);
        next = Number(body && body.nextStart) || -1;
        return items;
      };
      const tell = () => {
        const shown = found.children.length;
        more.dataset.more = next > 0 && shown < total ? "1" : "";
        more.hidden = !more.dataset.more;
        if (!shown) say(t("No layers were found."));
        else if (shown < total) say(t("Showing {0} of {1} layers.", count(shown), count(total)), t("Type a name to narrow the list."));
        else say(shown === 1 ? t("1 layer found.") : t("{0} layers found.", count(shown)));
      };
      searchForm.addEventListener("submit", async e => {
        e.preventDefault();
        if (!me) { try { me = await Dash.api(`${location.origin}/sharing/rest/community/self`, { f: "json" }); } catch { me = {}; } }
        const s = o.scopes[Number(scope.value) || 0];
        query = X.addDataQuery(s, q.value, me || {}, o.types);
        found.replaceChildren();
        buttons.clear();
        more.hidden = true; more.dataset.more = "";
        if (query === null) {
          say(!me || !me.username ? t("Sign in to search {0}.", (s.label || t(X.ADD_SCOPES[s.type]))) : t("You are not in any group."));
          return;
        }
        say(t("Searching…"));
        const items = await fetchPage(1);
        if (!items) return;
        found.append(...items.map(row));
        tell();
      });
      more.querySelector("button").addEventListener("click", async () => {
        const first = found.children.length;
        const items = await fetchPage(next);
        if (!items) return;
        found.append(...items.map(row));
        tell();
        // Focus goes to the first row shown, so the reader carries on where the list grew.
        const b = found.children[first] && found.children[first].querySelector("button");
        if (b && !b.disabled) b.focus(); else more.hidden || more.querySelector("button").focus();
      });
    }
  }

  /**
   * A Directions (ADR-361 §5.31, format §5.22): stops typed as a coordinate or the name of something drawn on the map,
   * or chosen on the map; a route solved by this organisation's route service (ADR-322), drawn on the map with its
   * length and time; and its steps, each going to its part of the route. Nothing is saved.
   */
  /**
   * A widget that works on a 3D scene (ADR-361 §5.35 step 84): `draw(view, wrap)` once the scene it follows is made.
   * The map is the one it names — at the widget's level or, as some Fly Controllers write it, in its config — or the
   * page's only scene when it names none. Over a web map it says it needs a scene.
   */
  function onScene(w, frame, kind, draw) {
    const c = w.config || {};
    const named = [w.useMapWidgetIds, c.useMapWidgetIds].find(l => Array.isArray(l) && l.length);
    const scenesHere = Object.keys(state.model.widgets).filter(isScene);
    const mapId = named ? named[0] : scenesHere.length === 1 ? scenesHere[0] : null;
    if (!mapId || !state.model.widgets[mapId]) return box(frame, w, kind);
    const wrap = document.createElement("div");
    wrap.className = "xbPanel xbScenePart";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t(X.kindName(kind)));
    frame.appendChild(wrap);
    const note = text => { wrap.innerHTML = `<p class="dbToolNote">${h(text)}</p>`; };
    if (!isScene(mapId)) { note(t("This widget works on a 3D scene, and the map it follows shows a web map.")); return frame; }
    note(t("Waiting for the map…"));
    whenScene(mapId).then(view => {
      if (!view) { note(t("The map this widget follows is not drawn here.")); return; }
      wrap.innerHTML = "";
      return draw(view, wrap, note);
    }).catch(e => note(t("Could not be drawn: {0}", (e && e.message) || "")));
    return frame;
  }

  /**
   * A 3D Toolbox (step 84): a button for each tool it enables, which opens the SDK's own widget for it under the row —
   * Daylight, Shadow Cast, Line of Sight, Weather, Slice — with the settings the toolbox gives it. One tool is open at a
   * time; pressing it again closes it.
   */
  DRAW["arcgis/3d-toolbox"] = (w, frame) => onScene(w, frame, "arcgis/3d-toolbox", (view, wrap, note) => {
    const o = X.toolboxOptions(w);
    if (!o.tools.length) { note(t("This toolbox has no tools turned on.")); return; }
    const NAMES = { daylight: "Daylight", shadowcast: "Shadow cast", lineofsight: "Line of sight", weather: "Weather", slice: "Slice" };
    const MODULES = { daylight: "esri/widgets/Daylight", shadowcast: "esri/widgets/ShadowCast", lineofsight: "esri/widgets/LineOfSight", weather: "esri/widgets/Weather", slice: "esri/widgets/Slice" };
    wrap.innerHTML = `<div class="xbTools3d${o.vertical ? " vertical" : ""}${o.icons ? " icons" : ""}" role="group" aria-label="${h(t("3D tools"))}">${o.tools.map(tool =>
      `<button type="button" aria-pressed="false" data-tool3d="${tool.id}">${h(t(NAMES[tool.id]))}</button>`).join("")}</div><div class="xbTool3dPane"></div>`;
    const pane = wrap.querySelector(".xbTool3dPane");
    let open = null, turn = 0, watching = null;
    const set = (target, values) => { for (const [k, v] of Object.entries(values)) { try { target[k] = v; } catch { /* a setting this SDK does not have */ } } };
    const show = async id => {
      // Only the last press counts: a tool whose module arrives after another was pressed is not drawn (ux round 86, A-4).
      const mine = ++turn;
      if (open) { try { open.destroy(); } catch { /* already gone */ } open = null; }
      if (watching) { watching.remove(); watching = null; }
      pane.innerHTML = "";
      for (const b of wrap.querySelectorAll("[data-tool3d]")) b.setAttribute("aria-pressed", String(b.dataset.tool3d === id));
      if (!id) return;
      const tool = o.tools.find(x => x.id === id);
      const [Widget] = await sceneRequire([MODULES[id]]);
      if (mine !== turn) return;
      const el = document.createElement("div");
      pane.append(el);
      const widget = open = new Widget({ view, container: el });
      el.xbSdk = widget; // what the page's own checks read the tool's settings from
      if (id === "daylight") {
        // Today's date and time first where the toolbox starts from them, so the widget opens on them (step 94).
        if (tool.now && view.environment && view.environment.lighting) set(view.environment.lighting, { date: new Date() });
        set(widget, { playSpeedMultiplier: tool.speed, dateOrSeason: tool.season ? "season" : "date", timeSliderSteps: tool.steps,
          visibleElements: { playButtons: tool.playButtons, datePicker: tool.datePicker, timezone: tool.timezone, shadowsToggle: tool.shadows, sunLightingToggle: true } });
        // A season of its own only where the widget shows seasons: set on a date, it moves the sun to that season of 1970
        // (measured).
        if (tool.currentSeason && tool.season) set(widget.viewModel, { currentSeason: tool.currentSeason });
        // Played as it opens (`dateTimeAutoPlay`), as long as the reader has not asked for less motion.
        if (tool.autoplay && tool.playButtons && !window.matchMedia("(prefers-reduced-motion: reduce)").matches) set(widget.viewModel, { dayPlaying: true });
      }
      if (id === "shadowcast") {
        set(widget, { visibleElements: { datePicker: tool.datePicker, timezone: tool.timezone } });
        set(widget.viewModel, { visualizationType: tool.visualization, ...(tool.now ? { date: new Date() } : {}) });
      }
      if (id === "slice") {
        set(widget, { tiltEnabled: tool.tilt, excludeGroundSurface: !tool.ground });
        // The slice the author placed, as the SDK writes one (INFERRED (zzzzzzz)); one that cannot be read is left out.
        if (tool.analyses.length) {
          try {
            const [SliceAnalysis] = await sceneRequire(["esri/analysis/SliceAnalysis"]);
            const { type: _kind, ...given } = tool.analyses[0];
            const placed = new SliceAnalysis(given);
            if (placed.shape) set(widget, { analysis: placed });
          } catch { /* a slice of a form this SDK does not read */ }
        }
      }
      if (id === "weather") {
        // The weather the toolbox starts on, with its own values, and each other weather's own values when the reader
        // turns to it (`<type>Config`, step 94).
        const at = type => ({ type, ...(tool.values[type] || {}) });
        set(view.environment, { weather: at(tool.weather) });
        const [reactiveUtils] = await sceneRequire(["esri/core/reactiveUtils"]);
        if (mine !== turn) return;
        let last = tool.weather;
        watching = reactiveUtils.watch(() => view.environment.weather && view.environment.weather.type, type => {
          if (!type || type === last) return;
          last = type;
          if (tool.values[type]) set(view.environment, { weather: at(type) });
        });
      }
    };
    for (const b of wrap.querySelectorAll("[data-tool3d]")) b.addEventListener("click", () => {
      show(b.getAttribute("aria-pressed") === "true" ? null : b.dataset.tool3d).catch(e => { pane.textContent = t("Could not be drawn: {0}", (e && e.message) || ""); });
    });
    const first = o.tools.find(x => x.open);
    if (first) show(first.id);
  });

  /**
   * A Fly Controller (step 84): *Rotate* turns the view around its centre, a full turn after another with the pause the
   * widget sets; *Fly a path* flies along a line the reader draws — by clicking on the scene, or by adding the view's
   * centre, so a keyboard draws one too. *Stop* ends either. Nothing is saved.
   */
  DRAW["arcgis/fly-controller"] = (w, frame) => onScene(w, frame, "arcgis/fly-controller", async (view, wrap, note) => {
    const o = X.flyOptions(w);
    if (!o.ways.length) { note(t("This fly controller has no way of flying turned on.")); return; }
    const rotate = o.ways.find(x => x.name === "ROTATE"), path = o.ways.find(x => x.name === "PATH");
    wrap.innerHTML = `<div class="xbFly${o.vertical ? " vertical" : ""}" role="group" aria-label="${h(t("Fly"))}">`
      + (rotate ? `<button type="button" data-fly="rotate" aria-pressed="false">${h(t("Rotate"))}</button>` : "")
      + (path ? `<button type="button" data-fly="draw" aria-pressed="false">${h(t("Draw a path"))}</button><button type="button" data-fly="centre" hidden>${h(t("Add the view's centre"))}</button><button type="button" data-fly="path" disabled>${h(t("Fly the path"))}</button>` : "")
      + `<button type="button" data-fly="stop" disabled>${h(t("Stop"))}</button></div>`;
    // The status line above the buttons: where the widget's box is short, the buttons are what is scrolled to, not it
    // (ux round 86, A-5).
    wrap.insertAdjacentHTML("afterbegin", `<p class="xbHint xbFlySays" role="status"></p>`);
    const says = wrap.querySelector(".xbFlySays");
    const btn = name => wrap.querySelector(`[data-fly="${name}"]`);
    const [Graphic, GraphicsLayer] = path ? await sceneRequire(["esri/Graphic", "esri/layers/GraphicsLayer"]) : [];
    const line = path ? new GraphicsLayer({ listMode: "hide", title: "" }) : null;
    if (line) view.map.add(line);
    let raf = 0, flying = "", drawing = false, points = [], clicks = null, run = 0;
    const calm = () => {
      if (btn("rotate")) btn("rotate").setAttribute("aria-pressed", String(flying === "rotate"));
      // A button disabled while it has the focus drops it to the page (ux round 86, A-1): the focus goes to where the
      // reader would start again.
      if (!flying && !drawing && document.activeElement === btn("stop")) btn(rotate ? "rotate" : "draw").focus();
      btn("stop").disabled = !flying && !drawing;
      if (btn("path")) btn("path").disabled = points.length < 2 || drawing;
    };
    const stop = () => { cancelAnimationFrame(raf); raf = 0; run++; flying = ""; if (drawing) endDraw(); calm(); };
    // The path in the experience's own colour, not one written in (ux round 86, B10).
    const ink = (getComputedStyle(wrap).getPropertyValue("--primary") || "").trim() || "#1565d8";
    const drawLine = () => {
      line.removeAll();
      if (points.length >= 2) line.add(new Graphic({ geometry: { type: "polyline", paths: [points.map(p => [p.x, p.y])], spatialReference: view.spatialReference },
        symbol: { type: "simple-line", color: ink, width: 3 } }));
      for (const p of points) line.add(new Graphic({ geometry: { type: "point", x: p.x, y: p.y, spatialReference: view.spatialReference }, symbol: { type: "simple-marker", color: ink, size: 8, outline: { color: [255, 255, 255, 1], width: 1 } } }));
    };
    const endDraw = () => {
      drawing = false;
      if (clicks) { clicks.remove(); clicks = null; }
      btn("draw").setAttribute("aria-pressed", "false");
      btn("centre").hidden = true;
      says.textContent = points.length >= 2 ? t("The path has {0} points. Press Fly the path.", points.length) : t("A path needs two points or more.");
      calm();
    };
    const add = p => { if (p) { points.push({ x: p.x, y: p.y }); drawLine(); says.textContent = t("Points: {0}.", points.length); } };
    if (rotate) btn("rotate").addEventListener("click", () => {
      if (flying === "rotate") { stop(); says.textContent = t("Stopped."); return; }
      stop();
      flying = "rotate";
      const centre = view.center.clone();
      // Less motion asked for: a step of 30° every two seconds instead of a turn that never rests (ux round 86, A-11).
      const still = calmReader();
      const rate = 6 * rotate.speed * (rotate.clockwise ? 1 : -1);
      let jumped = 0;
      let last = performance.now(), turned = 0, resume = 0;
      const step = now => {
        if (flying !== "rotate") return;
        const dt = Math.min(0.1, (now - last) / 1000);
        last = now;
        if (still) {
          if (now - jumped >= 2000) { jumped = now; view.goTo({ center: centre, heading: view.camera.heading + 30 * Math.sign(rate) }, { animate: false }).catch(() => {}); }
        } else if (now >= resume) {
          turned += Math.abs(rate * dt);
          view.goTo({ center: centre, heading: view.camera.heading + rate * dt }, { animate: false }).catch(() => {});
          if (turned >= 360) { turned = 0; resume = now + rotate.pause * 1000; }
        }
        raf = requestAnimationFrame(step);
      };
      raf = requestAnimationFrame(step);
      says.textContent = t("Rotating around the view's centre.");
      calm();
    });
    if (path) {
      btn("draw").addEventListener("click", () => {
        if (drawing) { endDraw(); return; }
        stop();
        drawing = true;
        points = [];
        drawLine();
        btn("draw").setAttribute("aria-pressed", "true");
        btn("centre").hidden = false;
        clicks = view.on("click", e => { e.stopPropagation(); add(e.mapPoint); });
        says.textContent = t("Click on the scene to add points, or add the view's centre. Press Draw a path again to finish.");
        calm();
      });
      btn("centre").addEventListener("click", () => add(view.center));
      btn("path").addEventListener("click", async () => {
        stop();
        flying = "path";
        const mine = ++run;
        calm();
        const order = path.backward ? [...points].reverse() : points;
        // The height the reader flies at is the one the view had when Fly the path was pressed.
        const scale = view.scale;
        says.textContent = t("Flying the path.");
        for (let i = 0; i < order.length && run === mine; i++) {
          const here = order[i], next = order[Math.min(i + 1, order.length - 1)], prev = order[Math.max(i - 1, 0)];
          const heading = (Math.atan2(next.x - here.x || here.x - prev.x, next.y - here.y || here.y - prev.y) * 180 / Math.PI + 360) % 360;
          const metres = i ? Math.hypot(here.x - prev.x, here.y - prev.y) : 0;
          const ms = i ? Math.min(20000, Math.max(800, metres / (150 * path.speed) * 1000)) : 1200;
          // A point in the view's own system: an array would be read as longitude and latitude.
          // A reader who asked for less motion is taken from point to point without the flight between (ux round 86, A-11).
          if (calmReader()) { await view.goTo({ center: { type: "point", x: here.x, y: here.y, spatialReference: view.spatialReference }, heading, tilt: 60, scale }, { animate: false }).catch(() => {}); await new Promise(r => setTimeout(r, 1500)); }
          else await view.goTo({ center: { type: "point", x: here.x, y: here.y, spatialReference: view.spatialReference }, heading, tilt: 60, scale }, { duration: ms, easing: path.curved ? "in-out-cubic" : "linear" }).catch(() => {});
        }
        if (run === mine) { flying = ""; says.textContent = t("The flight is over."); calm(); }
      });
    }
    btn("stop").addEventListener("click", () => { stop(); says.textContent = t("Stopped."); btn(rotate ? "rotate" : "draw").focus(); });
  });

  /**
   * An imagery widget (ADR-361 §5.35 steps 85 and 96): `draw(ctx, wrap, note, chosen)` once the map it follows is
   * drawn — a 2D map, or a scene through `sceneImageryCtx`, whose image layers are shimmed by `sceneImageLayer` —
   * with the map's image service layers — drawn by the dashboard runtime since this step — and a choice between them
   * where there are two or more. `chosen()` is the image layer chosen; `onPick` hears a change of it.
   */
  function onImagery(w, frame, kind, draw) {
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.model.widgets[mapId]) return box(frame, w, kind);
    const wrap = document.createElement("div");
    wrap.className = "xbPanel xbImagery";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t(X.kindName(kind)));
    frame.appendChild(wrap);
    const note = text => { wrap.innerHTML = `<p class="dbToolNote">${h(text)}</p>`; };
    note(t("Waiting for the map…"));
    // On a scene (step 96): the scene's image layers, each seen through the same face a web map's has, so the widgets
    // below are the same on both.
    const found = isScene(mapId)
      ? sceneOf(mapId).then(async view => {
        if (!view) return null;
        const imgs = view.map.allLayers.toArray().filter(l => l.type === "imagery");
        await Promise.all(imgs.map(l => l.load().catch(() => {})));
        const [MosaicRule] = await sceneRequire(["esri/layers/support/MosaicRule"]);
        return { ctx: await sceneImageryCtx(view), images: imgs.filter(l => l.loaded).map(l => l.xbShim || (l.xbShim = sceneImageLayer(l, MosaicRule))) };
      })
      : whenMap(mapId).then(async ok => {
        const ctx = ok ? await Dash.state.maps.get(mapId) : null;
        return ctx ? { ctx, images: [...ctx.layers.values()].filter(l => l.image) } : null;
      });
    found.then(async got => {
      if (!got) { note(t("The map this widget follows is not drawn here.")); return; }
      const { ctx, images } = got;
      if (!images.length) { note(t("The map this widget follows has no imagery layer.")); return; }
      const uid = `xbIm${++imageryCount}`;
      wrap.innerHTML = images.length > 1
        ? `<p class="xbField"><label for="${uid}-l">${h(t("Imagery layer"))}</label> <select id="${uid}-l">${images.map((l, i) => `<option value="${i}" translate="no">${h(l.op.title || l.url)}</option>`).join("")}</select></p><div class="xbImageryBody"></div>`
        : `<p class="xbImageryLayer"><bdi translate="no">${h(images[0].op.title || images[0].url)}</bdi></p><div class="xbImageryBody"></div>`;
      const body = wrap.querySelector(".xbImageryBody");
      const pick = wrap.querySelector("select");
      const chosen = () => images[pick ? Number(pick.value) : 0];
      const run = () => { body.innerHTML = ""; draw(ctx, body, text => { body.innerHTML = `<p class="dbToolNote">${h(text)}</p>`; }, chosen(), uid); };
      if (pick) pick.addEventListener("change", run);
      run();
    }).catch(e => note(t("Could not be drawn: {0}", (e && e.message) || "")));
    return frame;
  }
  let imageryCount = 0;

  /**
   * A scene's image layer seen as a web map's (step 96): `image.getParams` and `updateParams` read and set its raster
   * function (`RENDERINGRULE`) and mosaic rule (`MOSAICRULE`), so Processing Templates and Image Collection Explorer
   * act on it as they do on a web map's.
   */
  function sceneImageLayer(l, MosaicRule) {
    const params = {};
    const fn = l.rasterFunction && l.rasterFunction.functionName;
    if (fn) params.RENDERINGRULE = JSON.stringify({ rasterFunction: fn });
    const rule = l.mosaicRule ? l.mosaicRule.toJSON() : null;
    if (rule) params.MOSAICRULE = JSON.stringify(rule);
    return {
      sdk: l, url: l.url, op: { title: l.title || "", mosaicRule: rule },
      image: {
        getParams: () => params,
        updateParams: () => {
          const rr = params.RENDERINGRULE ? JSON.parse(params.RENDERINGRULE) : null;
          l.rasterFunction = rr && rr.rasterFunction ? { functionName: rr.rasterFunction } : null;
          l.mosaicRule = params.MOSAICRULE ? MosaicRule.fromJSON(JSON.parse(params.MOSAICRULE)) : null;
        },
      },
    };
  }

  /**
   * A scene as the imagery widgets ask a map for one (step 96): its view in Web Mercator, a zoom to shapes in WGS 84,
   * and the view's coming to rest as a web map's `moveend`.
   */
  async function sceneImageryCtx(view) {
    const d = await sceneDrawCtx(view);
    const [reactiveUtils] = await sceneRequire(["esri/core/reactiveUtils"]);
    return {
      scene: view,
      map: { ...d.map, on: (name, fn) => { if (name === "moveend") reactiveUtils.when(() => view.stationary, () => fn()); } },
      zoom: async geometries => { await view.goTo((await sceneGeometries(geometries)).filter(Boolean), { animate: !window.matchMedia("(prefers-reduced-motion: reduce)").matches }).catch(() => {}); },
    };
  }
  const imageParams = (layer, values) => {
    const p = layer.image.getParams();
    for (const [k, v] of Object.entries(values)) { if (v == null) delete p[k]; else p[k] = v; }
    layer.image.updateParams({});
  };

  /**
   * Processing Templates (step 85): the raster functions the image service lists (`rasterFunctionInfos`), one pressed
   * at a time, the service's own drawing first. A function is asked of the service once, over the map's view, before
   * the layer is drawn with it, so one the service refuses — most of this server's need arguments a template would
   * carry — says the service's reason and leaves the layer as it was.
   */
  DRAW["arcgis/processing-templates"] = (w, frame) => onImagery(w, frame, "arcgis/processing-templates", async (ctx, body, note, layer) => {
    let info;
    try { info = await Dash.api(`${layer.url}/rasterFunctionInfos`, { f: "json" }); } catch { info = null; }
    const names = ((info && info.rasterFunctionInfos) || []).map(f => f && f.name).filter(n => typeof n === "string" && n && n !== "None");
    if (!names.length) { note(t("This imagery layer offers no processing templates.")); return; }
    const now = (() => { try { return JSON.parse(layer.image.getParams().RENDERINGRULE || "null"); } catch { return null; } })();
    const current = now && now.rasterFunction || "";
    // Each asked of the service once, over the map's view, before it is offered: this server lists its functions, and
    // a function that needs arguments a template would carry is refused. Those are set apart, not offered to fail
    // (ux round 86, B-3, which found six of eleven refused).
    const tried = layer.templatesTried || (layer.templatesTried = new Map());
    body.innerHTML = `<p class="dbToolNote">${h(t("Loading…"))}</p>`;
    const size = ctx.map.getSize() || [256, 256];
    const ext = ctx.map.getView().calculateExtent(size);
    await Promise.all(names.filter(n => !tried.has(n)).map(n => Dash.api(`${layer.url}/exportImage`, { f: "json", bbox: ext.join(","), bboxSR: "3857", imageSR: "3857", size: "64,64", format: "png", renderingRule: JSON.stringify({ rasterFunction: n }) })
      .then(() => tried.set(n, true), () => tried.set(n, false))));
    const usable = names.filter(n => tried.get(n)), refused = names.filter(n => !tried.get(n));
    body.innerHTML = `<ul class="xbTemplates">${["", ...usable].map(n => `<li><button type="button" data-template="${h(n)}" aria-pressed="${n === current}">${n ? `<bdi translate="no">${h(n)}</bdi>` : h(t("As published"))}</button></li>`).join("")}</ul><p class="xbHint xbTemplateSays" role="status"></p>`
      + (refused.length ? `<details class="xbTemplatesOff"><summary>${h(t("Not available on this layer ({0})", refused.length))}</summary><p class="xbHint">${h(t("These need settings that only a saved template carries."))}</p><ul>${refused.map(n => `<li><bdi translate="no">${h(n)}</bdi></li>`).join("")}</ul></details>` : "");
    const says = body.querySelector(".xbTemplateSays");
    for (const b of body.querySelectorAll("[data-template]")) b.addEventListener("click", async () => {
      const name = b.dataset.template;
      if (name) {
        const size = ctx.map.getSize() || [256, 256];
        const e = ctx.map.getView().calculateExtent(size);
        try {
          await Dash.api(`${layer.url}/exportImage`, { f: "json", bbox: e.join(","), bboxSR: "3857", imageSR: "3857", size: "64,64", format: "png", renderingRule: JSON.stringify({ rasterFunction: name }) });
        } catch (err) { says.textContent = t("{0} could not be applied: {1}", name, (err && err.message) || ""); return; }
      }
      imageParams(layer, { RENDERINGRULE: name ? JSON.stringify({ rasterFunction: name }) : null });
      for (const o of body.querySelectorAll("[data-template]")) o.setAttribute("aria-pressed", String(o === b));
      says.textContent = name ? t("The layer is drawn with {0}.", name) : t("The layer is drawn as published.");
    });
  });

  /**
   * Image Collection Explorer (step 85): the images of an image service's catalog, a page at a time
   * (`maxImageItemCountPerPage`), filtered by name (`enableAttributeFilter`) and to the map's view
   * (`enableSpatialFilter`), sorted by a field (`enableSort`). Each image may be shown alone on the layer — a
   * lock-raster mosaic rule — zoomed to (`enableZoomTo`), its attributes read (`enableViewImageDetails`), or added to the
   * map as a layer of its own (`enableAddToMap`), listed in Map Layers for the visit. Step 97: *Include overviews*
   * (`enableImageTypeFilter`) — a mosaic catalog's overviews, its `Category` 2 to 4, are left out until it is ticked, and a
   * catalog with no such field says it has none — and *List settings* (`enableListSettings`): the fields shown under
   * each image's name and a thumbnail of it, drawn by the service's own `exportImage` locked to that image.
   */
  DRAW["arcgis/image-collection-explorer"] = (w, frame) => onImagery(w, frame, "arcgis/image-collection-explorer", async (ctx, body, note, layer, uid) => {
    const c = w.config || {};
    const per = Math.max(1, Math.min(200, Number(c.maxImageItemCountPerPage) || 60));
    let info;
    try { info = await Dash.api(layer.url, { f: "json" }); } catch (e) { note(t("Could not be drawn: {0}", (e && e.message) || "")); return; }
    if (!/Catalog/i.test(info.capabilities || "")) { note(t("This imagery layer has no catalog of images.")); return; }
    const fields = (info.fields || []).filter(f => f && f.name);
    const idField = (fields.find(f => f.type === "esriFieldTypeOID") || { name: "OBJECTID" }).name;
    const nameField = fields.find(f => /^name$/i.test(f.name)) || fields.find(f => f.type === "esriFieldTypeString");
    const dateField = fields.find(f => f.type === "esriFieldTypeDate");
    const sortable = fields.filter(f => ["esriFieldTypeString", "esriFieldTypeDate", "esriFieldTypeInteger", "esriFieldTypeDouble", "esriFieldTypeSmallInteger", "esriFieldTypeOID"].includes(f.type));
    // A mosaic dataset's catalog says what each item is in `Category`: 1 a primary image, 2 to 4 overviews (step 97).
    const categoryField = fields.find(f => /^category$/i.test(f.name) && /Integer/.test(f.type));
    const shownFields = fields.filter(f => f.type !== "esriFieldTypeOID" && !/^shape_/i.test(f.name) && f !== nameField && f.type !== "esriFieldTypeGeometry");
    const fmt = (f, v) => f.type === "esriFieldTypeDouble" || f.type === "esriFieldTypeSingle" ? Number(v).toLocaleString(document.documentElement.lang || undefined, { maximumSignificantDigits: 6 })
      : f.type === "esriFieldTypeDate" ? new Date(v).toLocaleString(document.documentElement.lang || undefined) : String(v);
    // What the list shows, as *Done* last applied it (step 97).
    const listing = { fields: [], thumbs: false };
    body.innerHTML = `<div class="xbIceTools">`
      + (c.enableAttributeFilter !== false && nameField ? `<p class="xbField"><label for="${uid}-q">${h(t("Name contains"))}</label> <input id="${uid}-q" type="search" dir="auto"></p>` : "")
      + (c.enableSpatialFilter === true ? `<p class="xbField"><label><input id="${uid}-v" type="checkbox"> ${h(t("Only images in the map's view"))}</label></p>` : "")
      + (c.enableImageTypeFilter === true ? (categoryField ? `<p class="xbField"><label><input id="${uid}-ov" type="checkbox"> ${h(t("Include overviews"))}</label></p>`
        : `<p class="xbHint">${h(t("This catalog has no overviews: every item in it is an image."))}</p>`) : "")
      + (c.enableListSettings === true ? `<p class="xbField"><button type="button" class="xbIceSet" id="${uid}-ls" aria-expanded="false" aria-controls="${uid}-lp">${h(t("List settings"))}</button></p>`
        + `<fieldset class="xbIcePanel" id="${uid}-lp" hidden><legend>${h(t("Show in the list"))}</legend>`
        + `<p class="xbField"><label><input type="checkbox" data-ice-thumb> ${h(t("Thumbnails"))}</label></p>`
        + shownFields.map(f => `<p class="xbField"><label><input type="checkbox" data-ice-field="${h(f.name)}"> <bdi>${h(f.alias || f.name)}</bdi></label></p>`).join("")
        + `<p class="xbField"><button type="button" class="xbIceDone">${h(t("Done"))}</button></p></fieldset>` : "")
      + (c.enableSort !== false && sortable.length ? `<p class="xbField"><label for="${uid}-s">${h(t("Sort by"))}</label> <select id="${uid}-s">${sortable.map(f => `<option value="${h(f.name)}"${f === (dateField || nameField) ? " selected" : ""}>${h(f.alias || f.name)}</option>`).join("")}</select>
          <select id="${uid}-o" aria-label="${h(t("Order"))}"><option value="ASC">${h(t("Ascending"))}</option><option value="DESC"${dateField ? " selected" : ""}>${h(t("Descending"))}</option></select></p>` : "")
      + `</div><p class="xbHint xbIceSays" role="status"></p><ul class="xbIceList"></ul><p class="xbIceMore" hidden><button type="button">${h(t("Show more"))}</button></p>`;
    const says = body.querySelector(".xbIceSays"), list = body.querySelector(".xbIceList"), more = body.querySelector(".xbIceMore");
    const val = id => { const el = body.querySelector(`#${uid}-${id}`); return el ? (el.type === "checkbox" ? el.checked : el.value) : null; };
    let shown = 0, total = 0, turn = 0;
    // The images added to the map this visit, so a row drawn again knows (ux round 86, B-2).
    const added = layer.addedImages || (layer.addedImages = new Set());
    const locked = () => { try { const r = JSON.parse(layer.image.getParams().MOSAICRULE || "null"); return r && r.mosaicMethod === "esriMosaicLockRaster" ? (r.lockRasterIds || [])[0] : null; } catch { return null; } };
    const query = () => {
      const q = String(val("q") || "").trim();
      const parts = [];
      if (q && nameField) parts.push(`UPPER(${D.field(nameField.name)}) LIKE ${D.literal(`%${q.toUpperCase()}%`, "esriFieldTypeString")}`);
      // Overviews left out unless asked for; an item with no category is kept (step 97).
      if (c.enableImageTypeFilter === true && categoryField && !val("ov")) parts.push(`(${D.field(categoryField.name)} IS NULL OR ${D.field(categoryField.name)} NOT IN (2, 3, 4))`);
      const params = { f: "json", where: parts.length ? parts.join(" AND ") : "1=1" };
      // The text is made upper case here: a catalog's where takes UPPER on a field and not on a value (measured).
      if (val("v")) {
        // In WGS 84: the catalog is queried in its own system, and refused a Web Mercator envelope (ux round 86, B-1).
        const view = ctx.map.getView();
        const e = ol.proj.transformExtent(view.calculateExtent(ctx.map.getSize() || [256, 256]), view.getProjection(), "EPSG:4326");
        Object.assign(params, { geometry: JSON.stringify({ xmin: e[0], ymin: e[1], xmax: e[2], ymax: e[3], spatialReference: { wkid: 4326 } }), geometryType: "esriGeometryEnvelope", inSR: "4326", spatialRel: "esriSpatialRelIntersects" });
      }
      return params;
    };
    const row = (a, geom) => {
      const id = a[idField];
      const name = nameField && a[nameField.name] != null ? String(a[nameField.name]) : t("Image {0}", id);
      const when = dateField && a[dateField.name] != null ? new Date(a[dateField.name]).toLocaleDateString(document.documentElement.lang || undefined) : "";
      const li = document.createElement("li");
      const attrs = listing.fields.map(n => fields.find(f => f.name === n)).filter(f => f && a[f.name] != null && a[f.name] !== "");
      li.innerHTML = (listing.thumbs ? `<img class="xbIceThumb" alt="" width="72" height="72">` : "") + `<div class="xbIceBody">`
        + `<p class="xbIceName"><bdi translate="no">${h(name)}</bdi>${when ? ` <span class="xbIceWhen">${h(when)}</span>` : ""}</p>`
        + (attrs.length ? `<p class="xbIceAttrs">${attrs.map(f => `<span><span class="xbIceKey">${h(f.alias || f.name)}:</span> <bdi translate="no">${h(fmt(f, a[f.name]))}</bdi></span>`).join(" ")}</p>` : "")
        + `<p class="xbIceActs">`
        + `<button type="button" data-ice="only" aria-pressed="${locked() === id}">${h(t("Show only this image"))}</button>`
        + (c.enableZoomTo !== false ? `<button type="button" data-ice="zoom">${h(t("Zoom to"))}</button>` : "")
        + (c.enableViewImageDetails !== false ? `<button type="button" data-ice="details" aria-expanded="false">${h(t("Details"))}</button>` : "")
        + (c.enableAddToMap === true ? (added.has(id) ? `<button type="button" data-ice="add" aria-disabled="true">${h(t("Added to map"))}</button>` : `<button type="button" data-ice="add">${h(t("Add to map"))}</button>`) : "")
        + `</p><dl class="xbIceDetails" hidden>${fields.filter(f => a[f.name] != null && a[f.name] !== "" && f.type !== "esriFieldTypeOID" && !/^shape_/i.test(f.name)).map(f => `<div><dt>${h(f.alias || f.name)}</dt><dd><bdi translate="no">${h(fmt(f, a[f.name]))}</bdi></dd></div>`).join("")}</dl></div>`;
      if (listing.thumbs) {
        const img = li.querySelector(".xbIceThumb");
        const xs = [], ys = [];
        for (const ring of (geom && geom.rings) || []) for (const p of ring) { xs.push(p[0]); ys.push(p[1]); }
        if (!xs.length) img.remove();
        else {
          // The image alone, over its own footprint, with the layer's raster function — as the service draws it.
          const rr = layer.image.getParams().RENDERINGRULE;
          Dash.api(`${layer.url}/exportImage`, { f: "image", format: "png", size: "72,72", bboxSR: "4326", imageSR: "4326",
            bbox: [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)].join(","),
            mosaicRule: JSON.stringify({ mosaicMethod: "esriMosaicLockRaster", lockRasterIds: [id] }), ...(rr ? { renderingRule: rr } : {}) }, { blob: true }).then(blob => {
            if (!(blob instanceof Blob)) throw new TypeError();
            const url = URL.createObjectURL(blob);
            img.addEventListener("load", () => URL.revokeObjectURL(url), { once: true });
            img.src = url;
          }).catch(() => img.remove());
        }
      }
      li.querySelector("[data-ice=only]").addEventListener("click", e => {
        const on = e.currentTarget.getAttribute("aria-pressed") !== "true";
        imageParams(layer, { MOSAICRULE: on ? JSON.stringify({ mosaicMethod: "esriMosaicLockRaster", lockRasterIds: [id] }) : (layer.op.mosaicRule ? JSON.stringify(layer.op.mosaicRule) : null) });
        for (const b of list.querySelectorAll("[data-ice=only]")) b.setAttribute("aria-pressed", String(on && b === e.currentTarget));
        says.textContent = on ? t("Only {0} is shown.", name) : t("Every image is shown again.");
      });
      li.querySelector("[data-ice=zoom]")?.addEventListener("click", async () => {
        try {
          const got = await Dash.api(`${layer.url}/query`, { f: "json", objectIds: String(id), returnGeometry: "true", outSR: "4326", outFields: idField });
          const g = got.features && got.features[0] && got.features[0].geometry;
          if (g) { ctx.zoom([g]); says.textContent = t("The map is zoomed to {0}.", name); }
        } catch (err) { says.textContent = t("Could not be drawn: {0}", (err && err.message) || ""); }
      });
      li.querySelector("[data-ice=details]")?.addEventListener("click", e => {
        const dl = li.querySelector(".xbIceDetails");
        dl.hidden = !dl.hidden;
        e.currentTarget.setAttribute("aria-expanded", String(!dl.hidden));
      });
      li.querySelector("[data-ice=add]")?.addEventListener("click", e => {
        if (added.has(id)) { says.textContent = t("{0} is already on the map.", name); return; }
        added.add(id);
        if (ctx.scene) {
          // On a scene, an image layer of the SDK's showing this image alone, with the layer's raster function (step 96).
          const btn = e.currentTarget;
          sceneRequire(["esri/layers/ImageryLayer", "esri/layers/support/MosaicRule"]).then(([ImageryLayer, MosaicRule]) => {
            ctx.scene.map.add(new ImageryLayer({ url: layer.url, title: name, mosaicRule: MosaicRule.fromJSON({ mosaicMethod: "esriMosaicLockRaster", lockRasterIds: [id] }),
              ...(layer.sdk.rasterFunction ? { rasterFunction: layer.sdk.rasterFunction.clone() } : {}) }));
            btn.setAttribute("aria-disabled", "true");
            btn.textContent = t("Added to map");
            says.textContent = t("{0} was added to the map for this visit.", name);
          }).catch(err => { added.delete(id); says.textContent = t("Could not be drawn: {0}", (err && err.message) || ""); });
          return;
        }
        const src = new ol.source.ImageArcGISRest({ url: layer.url, ratio: 1, params: { FORMAT: "png",
          MOSAICRULE: JSON.stringify({ mosaicMethod: "esriMosaicLockRaster", lockRasterIds: [id] }), ...(layer.image.getParams().RENDERINGRULE ? { RENDERINGRULE: layer.image.getParams().RENDERINGRULE } : {}) } });
        // Fetched as the map's own image layer is, with this tab's token (dashboard.js).
        src.setImageLoadFunction(layer.image.getImageLoadFunction());
        const own = new ol.layer.Image({ source: src });
        ctx.map.addLayer(own);
        ctx.listed = ctx.listed || [];
        ctx.listed.push({ title: name, getVisible: () => own.getVisible(), setVisible: v => own.setVisible(v),
          print: () => imagePrinted(`image-${id}`, name, layer.url, own.getOpacity(), src.getParams()) });
        document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
        // Marked, not disabled: a disabled button drops the focus to the page.
        e.currentTarget.setAttribute("aria-disabled", "true");
        e.currentTarget.textContent = t("Added to map");
        says.textContent = t("{0} was added to the map for this visit.", name);
      });
      return li;
    };
    const load = async fresh => {
      const mine = fresh ? ++turn : turn;
      if (fresh) { shown = 0; list.innerHTML = ""; says.textContent = t("Loading…"); }
      const params = query();
      try {
        if (fresh) total = Number((await Dash.api(`${layer.url}/query`, { ...params, returnCountOnly: "true" })).count) || 0;
        const sortBy = val("s");
        const got = await Dash.api(`${layer.url}/query`, { ...params, outFields: "*", resultOffset: String(shown), resultRecordCount: String(per),
          ...(listing.thumbs ? { returnGeometry: "true", outSR: "4326" } : { returnGeometry: "false" }),
          ...(sortBy ? { orderByFields: `${sortBy} ${val("o") === "DESC" ? "DESC" : "ASC"}` } : {}) });
        if (mine !== turn) return;
        const rows = (got.features || []).map(f => f.attributes || {});
        const geoms = (got.features || []).map(f => f.geometry);
        const first = list.children.length;
        list.append(...rows.map((a, i) => row(a, geoms[i])));
        shown += rows.length;
        more.hidden = shown >= total || !rows.length;
        says.textContent = total ? (total === 1 ? t("One image.") : t("{0} of {1} images.", shown, total)) : t("No image matches.");
        if (!fresh) list.children[first]?.querySelector("button")?.focus();
      } catch (err) { if (mine === turn) says.textContent = t("The images could not be listed: {0}", (err && err.message) || ""); }
    };
    let typing = 0;
    body.querySelector(`#${uid}-q`)?.addEventListener("input", () => { clearTimeout(typing); typing = setTimeout(() => load(true), 400); });
    for (const id of ["v", "s", "o", "ov"]) body.querySelector(`#${uid}-${id}`)?.addEventListener("change", () => load(true));
    const setBtn = body.querySelector(`#${uid}-ls`), panel = body.querySelector(`#${uid}-lp`);
    if (setBtn && panel) {
      // The panel shows what is applied each time it opens; *Done* applies its boxes and closes it (step 97).
      const open = on => {
        panel.hidden = !on;
        setBtn.setAttribute("aria-expanded", String(on));
        if (on) {
          panel.querySelector("[data-ice-thumb]").checked = listing.thumbs;
          for (const b of panel.querySelectorAll("[data-ice-field]")) b.checked = listing.fields.includes(b.dataset.iceField);
          panel.querySelector("input")?.focus();
        }
      };
      setBtn.addEventListener("click", () => open(panel.hidden));
      panel.addEventListener("keydown", e => { if (e.key === "Escape") { e.stopPropagation(); open(false); setBtn.focus(); } });
      panel.querySelector(".xbIceDone").addEventListener("click", () => {
        listing.thumbs = panel.querySelector("[data-ice-thumb]").checked;
        listing.fields = [...panel.querySelectorAll("[data-ice-field]")].filter(b => b.checked).map(b => b.dataset.iceField);
        open(false);
        setBtn.focus();
        load(true);
      });
    }
    if (c.enableSpatialFilter === true) ctx.map.on("moveend", () => { if (val("v")) load(true); });
    more.querySelector("button").addEventListener("click", () => load(false));
    load(true);
  });

  /**
   * A Building Explorer (steps 84 and 94): the SDK's own on the scene's building scene layers — levels, phases and
   * categories — zoomed to the first when `general.zoomToLayer` is not false. A scene without one says so. The layers it
   * names for its scene (`mapSettings.<data source>.layersOnLoad`, written `<map>-<data source>-<layer>`) are the ones
   * explored, every building layer where it names none; `layerMode: SINGLE` explores one; `enableLevel`, `enablePhase`
   * and `enableCtegories` — so spelled in the format — show or hide each part. With `general.applyFilterOnDs` the level
   * and phase chosen filter the widgets that read the building's layers, as a Filter widget's answers do.
   */
  DRAW["arcgis/building-explorer"] = (w, frame) => onScene(w, frame, "arcgis/building-explorer", async (view, wrap, note) => {
    const all = view.map.allLayers.toArray().filter(l => l.type === "building-scene");
    if (!all.length) { note(t("This scene has no building layer.")); return; }
    const c = w.config || {};
    const sets = Object.entries(c.mapSettings && typeof c.mapSettings === "object" ? c.mapSettings : {}).filter(([, v]) => v && typeof v === "object");
    const named = sets.flatMap(([ds, v]) => (Array.isArray(v.layersOnLoad) ? v.layersOnLoad : []).map(x => String(x).split(`${ds}-`).slice(1).join(`${ds}-`))).filter(Boolean);
    let layers = named.length ? all.filter(l => named.includes(String(l.id))) : all;
    if (!layers.length) layers = all;
    const setting = (sets.find(([, v]) => Array.isArray(v.layersOnLoad) && v.layersOnLoad.length) || sets[0] || [null, {}])[1];
    if (setting.layerMode === "SINGLE") layers = layers.slice(0, 1);
    const [BuildingExplorer] = await sceneRequire(["esri/widgets/BuildingExplorer"]);
    const el = document.createElement("div");
    wrap.append(el);
    const explorer = new BuildingExplorer({ view, layers, container: el,
      visibleElements: { levels: setting.enableLevel !== false, phases: setting.enablePhase !== false, disciplines: (setting.enableCategories ?? setting.enableCtegories) !== false } });
    el.xbSdk = explorer; // what the page's own checks read
    const g = c.general || {};
    if (g.zoomToLayer !== false) layers[0].when(() => view.goTo(layers[0].fullExtent)).catch(() => {});
    if (g.applyFilterOnDs === true) shareBuildingFilter(w, view, layers);
  });

  /**
   * A Building Explorer's level and phase as the filter of the widgets reading its layers (`general.applyFilterOnDs`,
   * step 94): the explorer's filter on the building layer — its solid blocks, what is drawn whole — is a source of the
   * page's own, `xbb:<widget>:<layer>`, filtering every widget drawn here whose data source is under that layer of the
   * scene; registered once the scene's layers are known, as a map's layer sources are. Nothing reads the explorer's
   * x-ray or wire-frame blocks: they draw what is around the chosen level, not what was chosen (INFERRED (zzzzzzz)).
   */
  async function shareBuildingFilter(w, view, layers) {
    const ds = Dash.state;
    if (!ds || !ds.model || !ds.model.layerSources || typeof Dash.select !== "function") return;
    const mapId = Object.keys(state.model.widgets).find(id => scenes.has(id) && (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : []).includes(id))
      || Object.keys(state.model.widgets).find(id => isScene(id));
    const sceneItem = mapId ? X.webSceneOf(state.model, state.model.widgets[mapId]) : null;
    const roots = Object.entries(state.model.dataSources || {}).filter(([, d]) => d && d.type === "WEB_SCENE" && d.itemId === sceneItem).map(([id]) => id);
    const [reactiveUtils] = await sceneRequire(["esri/core/reactiveUtils"]);
    for (const layer of layers) {
      const prefixes = roots.map(r => `${r}-${layer.id}`);
      const readers = Object.entries(state.model.widgets).filter(([wid, x]) => state.dash && state.dash.drawn.has(wid) && x && Array.isArray(x.useDataSources)
        && x.useDataSources.some(u => u && prefixes.some(p => String(u.dataSourceId || "") === p || String(u.dataSourceId || "").startsWith(`${p}-`)))).map(([wid]) => wid);
      const sid = `xbb:${w.id}:${layer.id}`;
      if (!ds.model.layerSources.has(sid)) {
        const raw = { events: [{ type: "selectionChanged", actions: [{ type: "filter", targets: readers.map(id => ({ targetId: `${id}#main`, by: "whereClause" })) }] }] };
        ds.model.layerSources.set(sid, { id: sid, type: "xbFilter", name: D.stripTags(w.label || "") || t("Building explorer"), caption: "", description: "",
          drawn: false, selector: false, place: "page", multiple: true, raw, events: raw.events.map(D.normaliseEvent), datasets: [] });
        ds.wiring = D.wiring(ds.model);
      }
      const active = () => (layer.filters ? layer.filters.toArray().find(f => f.id === layer.activeFilterId) : null);
      const solid = () => {
        const f = active();
        if (!f || !f.filterBlocks) return "";
        const parts = f.filterBlocks.toArray().filter(b => !b.filterMode || b.filterMode.type === "solid").map(b => b.filterExpression).filter(Boolean);
        return parts.length > 1 ? parts.map(p => `(${p})`).join(" OR ") : parts[0] || "";
      };
      let last = null;
      const publish = () => {
        const where = solid();
        if (where === last) return;
        last = where;
        Promise.resolve(Dash.select(sid, where ? { where, label: where } : null, [], { quiet: true, act: false })).catch(() => {});
      };
      reactiveUtils.watch(() => { const f = active(); return f && f.filterBlocks ? JSON.stringify(f.filterBlocks.toArray().map(b => [b.filterExpression, b.filterMode && b.filterMode.type])) : ""; }, publish);
      publish();
    }
  }

  DRAW["arcgis/elevation-profile"] = (w, frame) => {
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    // On a scene (step 83): the SDK's Elevation Profile on its view, the ground's line and the scene's own, as Portal's.
    if (isScene(mapId)) {
      const host = document.createElement("div");
      host.className = "xbPanel";
      host.innerHTML = `<p class="dbToolNote">${h(t("Waiting for the map…"))}</p>`;
      frame.appendChild(host);
      whenScene(mapId).then(async view => {
        if (!view) { host.innerHTML = `<p class="dbToolNote">${h(t("The map this widget follows is not drawn here."))}</p>`; return; }
        const [ElevationProfile] = await sceneRequire(["esri/widgets/ElevationProfile"]);
        host.innerHTML = "<div></div>";
        new ElevationProfile({ view, container: host.firstElementChild, profiles: [{ type: "ground" }, { type: "view" }] });
      }).catch(e => { host.innerHTML = `<p class="dbToolNote">${h(t("Could not be drawn: {0}", (e && e.message) || ""))}</p>`; });
      return;
    }
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/elevation-profile");
    const m = state.model.widgets[mapId] || {};
    const o = X.elevationOptions(w, ((m.useDataSources || [])[0] || {}).dataSourceId);
    const uid = `xbEl${++elevCount}`;
    const wrap = document.createElement("div");
    wrap.className = "xbElev";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Elevation profile"));
    wrap.innerHTML = `<p class="xbElevSays" role="status" aria-live="polite"></p>
      <div class="xbElevHome" hidden><p class="xbHint xbElevHomeHow">${h(t("Draw a line on the map to see how the ground rises and falls along it."))}</p>
        <p class="xbElevActs"><button type="button" data-el="draw">${h(t("Draw a profile line"))}</button>
        <button type="button" data-el="pick" class="xbElevSecond" hidden>${h(t("Choose a line on the map"))}</button></p></div>
      <div class="xbElevPick" hidden><p class="xbHint xbElevPickHow"></p>
        <p class="xbElevActs"><button type="button" data-el="pickcentre">${h(t("Choose the line nearest the map's centre"))}</button>
        <button type="button" data-el="pickdone" hidden>${h(t("Finish"))}</button><button type="button" data-el="pickstop">${h(t("Cancel"))}</button></p></div>
      <div class="xbElevDraw" hidden><p class="xbHint xbElevHow"></p>
        <p class="xbElevActs"><button type="button" data-el="place">${h(t("Add the map's centre"))}</button>
        <button type="button" data-el="back">${h(t("Remove the last point"))}</button><button type="button" data-el="finish">${h(t("Finish"))}</button>
        <button type="button" data-el="stop">${h(t("Cancel"))}</button></p></div>
      <div class="xbElevOut" hidden>
        <h3 class="xbElevHead" tabindex="-1" id="${uid}-h">${h(t("Elevation profile"))}</h3>
        <p class="xbElevAtText" aria-hidden="true"></p>
        <div class="xbElevChart" role="slider" tabindex="0" aria-labelledby="${uid}-h" aria-describedby="${uid}-k" aria-valuemin="0"><svg aria-hidden="true" focusable="false"></svg></div>
        <p class="xbHint" id="${uid}-k">${h(t("Use the arrow keys on the chart to move along the line; the place is marked on the map."))}</p>
        <p class="xbHint xbElevPart" hidden></p>
        <dl class="xbElevStats"></dl>
        <p class="xbElevActs"><button type="button" data-el="csv">${h(t("Download as CSV"))}</button>
        <button type="button" data-el="again">${h(t("Draw another line"))}</button><button type="button" data-el="pickagain" hidden>${h(t("Choose another line"))}</button><button type="button" data-el="clear">${h(t("Clear the profile"))}</button></p>
      </div>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbElevSays").textContent = t("The map this widget follows is not drawn here."); return; }
      elevTool(o, ctx, wrap, uid, w.id);
    });
  };
  let elevCount = 0;
  /** The organisation's elevation surface, asked for once per page. */
  let elevHelper = null;

  /** An Elevation Profile on one drawn map. */
  async function elevTool(o, ctx, wrap, uid, wid = "") {
    const says = wrap.querySelector(".xbElevSays"), home = wrap.querySelector(".xbElevHome"), drawBox = wrap.querySelector(".xbElevDraw");
    const out = wrap.querySelector(".xbElevOut"), chart = wrap.querySelector(".xbElevChart"), svg = chart.querySelector("svg"), stats = wrap.querySelector(".xbElevStats");
    const drawButton = wrap.querySelector('[data-el="draw"]');
    const lang = document.documentElement.lang || undefined;
    const view = ctx.map.getView(), target = ctx.map.getTargetElement();
    const say = (...sentences) => {
      says.replaceChildren(...sentences.filter(Boolean).flatMap((x, i) => {
        const sp = document.createElement("span");
        sp.textContent = x;
        return i ? [" ", sp] : [sp];
      }));
    };
    // ---- the surface it samples
    say(t("Loading…"));
    if (!elevHelper) elevHelper = Dash.api(`${location.origin}/sharing/rest/search`, { f: "json", q: ["typekeywords", JSON.stringify(["Elevation", "3D", "Layer"].join(" "))].join(":"), num: "1", sortField: "title" })
      .then(b => ((b && b.results) || [])[0]).catch(() => null);
    const found = await elevHelper;
    const url = X.groundServiceUrl(o.ground, found && found.url, location.origin);
    if (!url) { say(t("This organization has no elevation surface, so no profile can be drawn here.")); return; }
    home.hidden = false;
    say("");

    // ---- units
    const lengthText = metres => D.measureText("length", metres, o.imperial ? "imperial" : "metric", lang);
    const [zSymbol, zSize] = D.LENGTH_UNITS[o.imperial ? "feet" : "meters"];
    const heightText = z => `${(z / zSize).toLocaleString(lang, { maximumFractionDigits: 0 })} ${zSymbol}`;
    const slopeText = s => `${s.toLocaleString(lang, { maximumFractionDigits: 1 })}°`;

    // ---- what is drawn on the map: the line, and the place the chart points at
    const lineSource = new ol.source.Vector(), markSource = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: lineSource, zIndex: 64, style: [
      new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 6 }) }),
      new ol.style.Style({ stroke: new ol.style.Stroke({ color: o.colour, width: 3 }) })] }));
    ctx.map.addLayer(new ol.layer.Vector({ source: markSource, zIndex: 65, style: [
      new ol.style.Style({ image: new ol.style.Circle({ radius: 11, fill: new ol.style.Fill({ color: "rgba(0,0,0,0)" }), stroke: new ol.style.Stroke({ color: "#1f2a35", width: 2 }) }) }),
      new ol.style.Style({ image: new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: o.colour }), stroke: new ol.style.Stroke({ color: "#fff", width: 3 }) }) })] }));
    let cross = target.querySelector(":scope > .dbCrosshair");
    if (!cross) { cross = document.createElement("div"); cross.className = "dbCrosshair"; cross.hidden = true; cross.setAttribute("aria-hidden", "true"); target.appendChild(cross); }

    // ---- drawing the line: clicks, or Enter on the map for its centre and Shift+Enter to finish
    let draw = null, sketchFeature = null, last = null, profile = null, at = 0, counted = 0;
    const points = () => { const g = sketchFeature && sketchFeature.getGeometry(); return g ? Math.max(0, g.getCoordinates().length - 1) : 0; };
    const narrow = () => window.innerWidth < 600;
    const touch = () => navigator.maxTouchPoints > 0;
    // A point clicked or tapped is said as one added from the keyboard is (twenty-third review).
    const count = () => {
      const n = points();
      if (n > counted) say(touch() && narrow() ? t("Point {0} added. Tap Finish, or double-tap the last point, to end.", n)
        : t("Point {0} added. Press Shift+Enter on the map, or Finish, to end.", n));
      counted = n;
    };
    // On a phone the widget's buttons are below the map, out of sight while drawing: a bar on the map repeats them, as
    // Edit's does (twenty-third review). The status line is still what is heard.
    const bar = document.createElement("div");
    bar.className = "xbEditBar";
    bar.hidden = true;
    bar.innerHTML = `<p class="xbEditBarSays" aria-hidden="true"></p><p class="xbEditActs"></p>`;
    target.appendChild(bar);
    const proxies = { place: "Add the map's centre", back: "Remove the last point", finish: "Finish", stop: "Cancel" };
    const syncBar = () => {
      bar.hidden = !(narrow() && draw);
      if (bar.hidden) return;
      bar.querySelector(".xbEditActs").replaceChildren(...Object.keys(proxies).map(n => {
        const b = document.createElement("button");
        b.type = "button";
        b.dataset.proxy = n;
        b.textContent = t(proxies[n]);
        return b;
      }));
      bar.querySelector(".xbEditBarSays").textContent = says.textContent;
    };
    bar.addEventListener("click", e => {
      const b = e.target.closest("button[data-proxy]");
      if (b) wrap.querySelector(`[data-el="${b.dataset.proxy}"]`)?.click();
    });
    new MutationObserver(() => { if (!bar.hidden) bar.querySelector(".xbEditBarSays").textContent = says.textContent; })
      .observe(says, { childList: true, subtree: true, characterData: true });
    const stopDraw = () => {
      if (draw) { ctx.map.removeInteraction(draw); draw = null; setTimeout(() => { if (!draw && !picking) ctx.claimed = false; }, 400); }
      sketchFeature = null; last = null; counted = 0; cross.hidden = true; drawBox.hidden = true; bar.hidden = true;
    };
    const startDraw = () => {
      stopDraw();
      stopPick();
      draw = new ol.interaction.Draw({ type: "LineString", style: [
        new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 6 }) }),
        new ol.style.Style({ stroke: new ol.style.Stroke({ color: o.colour, width: 3 }),
          image: new ol.style.Circle({ radius: 5, fill: new ol.style.Fill({ color: o.colour }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) })] });
      draw.on("drawstart", ev => { sketchFeature = ev.feature; counted = 0; ev.feature.getGeometry().on("change", count); count(); });
      draw.on("drawabort", () => { sketchFeature = null; counted = 0; });
      draw.on("drawend", ev => { sketchFeature = null; const g = ev.feature.getGeometry(); setTimeout(() => sample(g), 0); });
      ctx.map.addInteraction(draw);
      ctx.claimed = true;
      cross.hidden = false;
      home.hidden = true; out.hidden = true; drawBox.hidden = false;
      drawBox.querySelector(".xbElevHow").textContent = touch() && narrow()
        ? t("Tap the map to add points and double-tap to finish; or pan the map and use the buttons on it to add its centre and finish.")
        : t("Click on the map to add points and double-click to finish; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.");
      say(t("Draw the line to profile."));
      drawBox.querySelector('[data-el="place"]').focus({ preventScroll: narrow() });
      if (narrow()) target.scrollIntoView({ block: "start", behavior: "smooth" });
      syncBar();
    };
    // ---- choosing lines already on the map (§5.35 step 37): from the line layers the widget names
    const pickBox = wrap.querySelector(".xbElevPick"), pickButton = wrap.querySelector('[data-el="pick"]');
    const pickable = o.select.layers.map(id => ctx.layers.get(id)).filter(l => l && l.layer && /Polyline/i.test(String((l.info && l.info.geometryType) || "")));
    pickButton.hidden = !pickable.length;
    if (pickable.length) home.querySelector(".xbElevHomeHow").textContent = t("Draw a line on the map, or choose one of its lines, to see how the ground rises and falls along it.");
    wrap.querySelector('[data-el="pickagain"]').hidden = !pickable.length;
    let picking = null, chosen = [], kept = [];
    const lineOf = f => {
      const g = f.getGeometry();
      const parts = g.getType() === "MultiLineString" ? g.getCoordinates() : g.getType() === "LineString" ? [g.getCoordinates()] : [];
      return X.joinLines(parts);
    };
    const nameOf = f => {
      const held = pickable.find(l => l.source && l.source.hasFeature && l.source.hasFeature(f));
      const field = held && held.info && held.info.displayField;
      const v = field ? f.get(field) : null;
      return v === null || v === undefined || v === "" ? "" : String(v);
    };
    const stopPick = () => {
      if (picking) { ctx.map.un("singleclick", picking); picking = null; setTimeout(() => { if (!picking && !draw) ctx.claimed = false; }, 0); }
      target.style.cursor = "";
      pickBox.hidden = true;
    };
    const take = f => {
      if (!f) { say(t("There is no line from the widget's layers there.")); return; }
      if (!o.select.multiple) { stopPick(); chosen = []; sample(new ol.geom.LineString(lineOf(f))); return; }
      if (chosen.includes(f)) { say(t("That line is chosen already.")); return; }
      chosen.push(f);
      lineSource.clear();
      for (const c of chosen) lineSource.addFeature(new ol.Feature(new ol.geom.LineString(lineOf(c))));
      const name = nameOf(f);
      say(name ? tn("{0} chosen: line {1}. Choose the next, or Finish.", name, chosen.length) : t("Line {0} chosen. Choose the next, or Finish.", chosen.length));
      pickBox.querySelector('[data-el="pickdone"]').hidden = false;
    };
    const at_ = pixel => ctx.map.forEachFeatureAtPixel(pixel, f => f, { layerFilter: l => pickable.some(p => p.layer === l), hitTolerance: 6 }) || null;
    const nearestCentre = () => {
      const c = view.getCenter();
      let best = null, bestD = Infinity;
      for (const l of pickable) {
        const f = l.source && l.source.getClosestFeatureToCoordinate ? l.source.getClosestFeatureToCoordinate(c) : null;
        if (!f) continue;
        const p = f.getGeometry().getClosestPoint(c), dd = Math.hypot(p[0] - c[0], p[1] - c[1]);
        if (dd < bestD) { bestD = dd; best = f; }
      }
      return best;
    };
    const startPick = () => {
      stopDraw(); stopPick();
      chosen = []; kept = lineSource.getFeatures().slice();
      picking = ev => take(at_(ev.pixel));
      ctx.claimed = true;
      ctx.map.on("singleclick", picking);
      target.style.cursor = "pointer";
      home.hidden = true; out.hidden = true; pickBox.hidden = false;
      pickBox.querySelector('[data-el="pickdone"]').hidden = true;
      pickBox.querySelector(".xbElevPickHow").textContent = o.select.multiple
        ? t("Click the lines to profile one after another, then Finish; or pan the map and choose the line nearest its centre.")
        : t("Click the line to profile; or pan the map and choose the line nearest its centre.");
      say(t("Choose the line to profile."));
      pickBox.querySelector('[data-el="pickcentre"]').focus();
    };
    const pickDone = () => {
      if (!chosen.length) { say(t("No line is chosen yet.")); return; }
      const line = X.joinLines(chosen.map(lineOf));
      stopPick();
      chosen = [];
      sample(new ol.geom.LineString(line), line.bridges);
    };
    const pickCancel = () => {
      stopPick(); chosen = []; lineSource.clear();
      // The profile shown before is shown again, with its line.
      if (profile) { out.hidden = false; lineSource.addFeatures(kept); } else home.hidden = false;
      say(t("Choosing a line is cancelled."));
      (profile ? wrap.querySelector('[data-el="again"]') : pickButton).focus();
    };
    const place = () => {
      if (!draw) return;
      const c = view.getCenter();
      if (last && last[0] === c[0] && last[1] === c[1]) { say(t("Pan the map before adding the next point: it would be on the last one.")); return; }
      draw.appendCoordinates([c]);
      last = c;
      count();
    };
    const back = () => {
      if (!draw) return;
      if (!points()) { say(t("There is no point to remove yet.")); return; }
      draw.removeLastPoint(); last = null;
      counted = points();
      say(t("Point removed; {0} left.", counted));
    };
    const cancelDraw = () => {
      stopDraw();
      if (profile) out.hidden = false; else home.hidden = false;
      say(t("Drawing cancelled."));
      (profile ? wrap.querySelector('[data-el="again"]') : drawButton).focus();
    };

    // ---- sampling the surface along the line
    const sample = async (g, bridges = []) => {
      if (!ol.sphere.getLength(g)) { startDraw(); say(t("The shape has no size, so it was not drawn. Pan the map between its points.")); return; }
      stopDraw();
      const coords = g.getCoordinates().map(c => ol.proj.toLonLat(c));
      lineSource.clear(); markSource.clear();
      lineSource.addFeature(new ol.Feature(g.clone()));
      say(t("Reading the elevations…"));
      let answer;
      try {
        answer = await Dash.api(`${url}/getSamples`, { f: "json", geometryType: "esriGeometryPolyline",
          geometry: JSON.stringify({ paths: [coords], spatialReference: { wkid: 4326 } }), sampleCount: "200", returnFirstValueOnly: "true" });
      } catch (e) {
        home.hidden = false; lineSource.clear();
        say(t("The elevations could not be read."), e.status === 403 || e.status === 498 || e.status === 499
          ? t("You may not have access to the elevation surface; ask the organization's administrator.")
          : t("Try again; if it keeps failing, tell the organization's administrator."));
        drawButton.focus();
        return;
      }
      const p = X.profileOf(answer);
      const st = X.profileStats(p);
      if (!st) { home.hidden = false; lineSource.clear(); say(t("The line is outside the elevation surface, so it has no profile.")); drawButton.focus(); return; }
      profile = p;
      at = Math.max(0, p.findIndex(x => x.z !== null));
      // A line partly off the surface keeps its whole length, and says how much of it the profile covers.
      const part = p.some(x => x.z === null) ? t("Only {0} of its {1} is on the elevation surface; the profile shows only the parts on it.", lengthText(st.covered), lengthText(st.maxDistance)) : "";
      // Lines that do not meet are joined by straight pieces the profile also crosses, which it says, with their
      // length; a gap under a metre is the lines' own rounding and is not one (ux review 22, E4).
      const proj = view.getProjection();
      const gap = (bridges || []).reduce((sum, b) => sum + ol.sphere.getLength(new ol.geom.LineString(b), { projection: proj }), 0);
      const joinedSay = gap >= 1 ? t("The lines do not meet; the profile joins them in a straight line ({0}).", lengthText(gap)) : "";
      const partBox = wrap.querySelector(".xbElevPart");
      partBox.textContent = [part, joinedSay].filter(Boolean).join(" "); partBox.hidden = !partBox.textContent;
      show();
      say(t("Profile drawn."), t("It is {0} long; its elevation is between {1} and {2}.", lengthText(st.maxDistance), heightText(st.minElevation), heightText(st.maxElevation)), part, joinedSay);
      wrap.querySelector(".xbElevHead").focus();
    };

    // View elevation profile from another widget's records (step 58): their lines, in WGS 84, joined where several.
    if (wid) profileSetters.set(wid, async shapes => {
      const proj = view.getProjection();
      const lines = shapes.flatMap(s => (s.paths || []).map(p => p.map(c => ol.proj.fromLonLat([c[0], c[1]], proj)))).filter(p => p.length > 1);
      if (!lines.length) return false;
      stopDraw(); stopPick(); chosen = [];
      home.hidden = true; out.hidden = true;
      const joined = lines.length === 1 ? lines[0] : X.joinLines(lines);
      await sample(new ol.geom.LineString(joined), joined.bridges);
      return true;
    });

    // ---- the chart, its statistics and the place it points at
    const NS = "http://www.w3.org/2000/svg";
    const el = (name, attrs, text) => { const e = document.createElementNS(NS, name); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, String(v)); if (text !== undefined) e.textContent = text; return e; };
    let scale = null;
    const render = () => {
      if (!profile) return;
      const W = Math.max(240, Math.round(chart.clientWidth || 300)), H = 190;
      const left = o.axisTitles ? 62 : 48, bottom = o.axisTitles ? 40 : 24, top = 10, right = 12;
      const dUnit = o.imperial ? (profile[profile.length - 1].d >= 1609.344 ? "miles" : "feet") : (profile[profile.length - 1].d >= 2000 ? "kilometers" : "meters");
      const [dSymbol, dSize] = D.LENGTH_UNITS[dUnit];
      const zs = profile.filter(p => p.z !== null).map(p => p.z / zSize), dMax = profile[profile.length - 1].d / dSize;
      const yt = X.niceTicks(Math.min(...zs), Math.max(...zs), 4), xt = X.niceTicks(0, dMax, Math.max(2, Math.floor(W / 90)));
      const y0 = Math.min(yt[0] ?? Math.min(...zs), Math.min(...zs)), y1 = Math.max(yt[yt.length - 1] ?? Math.max(...zs), Math.max(...zs));
      const sx = d => left + (d / dSize) / (dMax || 1) * (W - left - right), sy = z => top + (1 - (z / zSize - y0) / ((y1 - y0) || 1)) * (H - top - bottom);
      scale = { sx, sy, left, right, W };
      svg.setAttribute("viewBox", `0 0 ${W} ${H}`);
      svg.setAttribute("width", String(W)); svg.setAttribute("height", String(H));
      svg.replaceChildren();
      const ink = "#4a5560";
      // Without axis titles the units are said on the last tick of each axis (ux review 22, E3).
      const tick = (v, i, all, unit) => o.axisTitles || i !== all.length - 1 ? v.toLocaleString(lang) : `${v.toLocaleString(lang)} ${unit}`;
      yt.forEach((v, i) => {
        const y = top + (1 - (v - y0) / ((y1 - y0) || 1)) * (H - top - bottom);
        if (o.grid) svg.appendChild(el("line", { x1: left, x2: W - right, y1: y, y2: y, stroke: "#dde3ea" }));
        svg.appendChild(el("text", { x: left - 6, y: y + 4, "text-anchor": "end", "font-size": 12, fill: ink }, tick(v, i, yt, zSymbol)));
      });
      xt.forEach((v, i) => {
        const x = left + v / (dMax || 1) * (W - left - right);
        if (o.grid) svg.appendChild(el("line", { x1: x, x2: x, y1: top, y2: H - bottom, stroke: "#dde3ea" }));
        // The last one, with its unit, ends at the chart's edge rather than running past it.
        const last = !o.axisTitles && i === xt.length - 1 && x > W - right - 30;
        svg.appendChild(el("text", { x: last ? W - right : x, y: H - bottom + 15, "text-anchor": last ? "end" : "middle", "font-size": 12, fill: ink }, tick(v, i, xt, dSymbol)));
      });
      if (o.axisTitles) {
        svg.appendChild(el("text", { x: (left + W - right) / 2, y: H - 5, "text-anchor": "middle", "font-size": 12, fill: ink }, t("Distance ({0})", dSymbol)));
        const yTitle = el("text", { x: 0, y: 0, "text-anchor": "middle", "font-size": 12, fill: ink, transform: `translate(12 ${(top + H - bottom) / 2}) rotate(-90)` }, t("Elevation ({0})", zSymbol));
        svg.appendChild(yTitle);
      }
      const runs = [];
      profile.forEach((p, i) => { if (p.z === null) return; if (i && profile[i - 1].z !== null && runs.length) runs[runs.length - 1].push(p); else runs.push([p]); });
      for (const run of runs) {
        const line = run.map((p, i) => `${i ? "L" : "M"}${sx(p.d).toFixed(1)} ${sy(p.z).toFixed(1)}`).join(" ");
        svg.appendChild(el("path", { d: `${line} L${sx(run[run.length - 1].d).toFixed(1)} ${H - bottom} L${sx(run[0].d).toFixed(1)} ${H - bottom} Z`, fill: o.colour, "fill-opacity": 0.18 }));
        svg.appendChild(el("path", { d: line, fill: "none", stroke: o.colour, "stroke-width": 2 }));
      }
      svg.appendChild(el("line", { x1: left, x2: W - right, y1: H - bottom, y2: H - bottom, stroke: ink }));
      svg.appendChild(el("line", { x1: left, x2: left, y1: top, y2: H - bottom, stroke: ink }));
      svg.appendChild(el("line", { class: "xbElevAt", x1: 0, x2: 0, y1: top, y2: H - bottom, stroke: "#1f2a35", "stroke-dasharray": "3 3" }));
      svg.appendChild(el("circle", { class: "xbElevDot", r: 5, cx: 0, cy: 0, fill: o.colour, stroke: "#fff", "stroke-width": 2 }));
      mark();
    };
    const mark = () => {
      if (!profile || !scale) return;
      const p = profile[at];
      const x = scale.sx(p.d);
      const guide = svg.querySelector(".xbElevAt"), dot = svg.querySelector(".xbElevDot");
      guide.setAttribute("x1", x); guide.setAttribute("x2", x);
      dot.setAttribute("visibility", p.z === null ? "hidden" : "visible");
      if (p.z !== null) { dot.setAttribute("cx", x); dot.setAttribute("cy", scale.sy(p.z)); }
      chart.setAttribute("aria-valuemax", String(profile.length - 1));
      chart.setAttribute("aria-valuenow", String(at));
      chart.setAttribute("aria-valuetext", p.z === null ? t("Distance from the start {0}, off the elevation surface", lengthText(p.d))
        : t("Distance from the start {0}, elevation {1}", lengthText(p.d), heightText(p.z)));
      wrap.querySelector(".xbElevAtText").textContent = chart.getAttribute("aria-valuetext");
      markSource.clear();
      markSource.addFeature(new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat([p.x, p.y]))));
    };
    const show = () => {
      home.hidden = true; drawBox.hidden = true; out.hidden = false;
      const st = X.profileStats(profile);
      const names = { maxDistance: "Length", minElevation: "Lowest elevation", maxElevation: "Highest elevation", avgElevation: "Mean elevation",
        elevationGain: "Elevation gain", elevationLoss: "Elevation loss", maxPositiveSlope: "Steepest climb", maxNegativeSlope: "Steepest descent",
        avgPositiveSlope: "Mean climb", avgNegativeSlope: "Mean descent" };
      const value = n => (n === "maxDistance" ? lengthText(st[n]) : /Slope$/.test(n) ? slopeText(st[n]) : heightText(st[n]));
      stats.hidden = !o.showStats || !o.stats.length;
      stats.innerHTML = o.stats.map(n => `<div><dt>${h(t(names[n]))}</dt><dd>${h(value(n))}</dd></div>`).join("");
      wrap.querySelector('[data-el="csv"]').hidden = !o.allowExport;
      wrap.querySelector(`#${uid}-k`).textContent = touch() && narrow() ? t("Tap or drag along the chart to move along the line; the place is marked on the map.")
        : t("Use the arrow keys on the chart to move along the line; the place is marked on the map.");
      render();
    };
    if (typeof ResizeObserver === "function") new ResizeObserver(() => { if (!out.hidden) render(); }).observe(chart);
    chart.addEventListener("keydown", e => {
      if (!profile) return;
      const n = profile.length, big = Math.max(1, Math.round(n / 10));
      const next = { ArrowRight: at + 1, ArrowUp: at + 1, ArrowLeft: at - 1, ArrowDown: at - 1, PageUp: at + big, PageDown: at - big, Home: 0, End: n - 1 }[e.key];
      if (next === undefined) return;
      e.preventDefault();
      at = Math.max(0, Math.min(n - 1, next));
      mark();
    });
    const pointAt = e => {
      if (!profile || !scale) return;
      const r = svg.getBoundingClientRect();
      const x = (e.clientX - r.left) * (scale.W / (r.width || scale.W));
      let best = 0;
      for (let i = 1; i < profile.length; i++) if (Math.abs(scale.sx(profile[i].d) - x) < Math.abs(scale.sx(profile[best].d) - x)) best = i;
      if (best !== at) { at = best; mark(); }
    };
    chart.addEventListener("pointermove", pointAt);
    chart.addEventListener("pointerdown", pointAt);

    ctx.map.getTargetElement().addEventListener("keydown", e => {
      if (picking && !e.target.closest("button, a, input, select, textarea")) {
        if (e.key === "Escape") { e.preventDefault(); pickCancel(); }
        else if (e.key === "Enter") { e.preventDefault(); if (e.shiftKey && o.select.multiple) pickDone(); else take(nearestCentre()); }
        return;
      }
      if (!draw || e.target.closest("button, a, input, select, textarea")) return;
      if (e.key === "Escape") { e.preventDefault(); cancelDraw(); }
      else if (e.keyCode === 8) { e.preventDefault(); back(); }
      else if (e.key === "Enter") { e.preventDefault(); if (e.shiftKey) draw.finishDrawing(); else place(); }
    });
    wrap.addEventListener("keydown", e => {
      if (e.key === "Escape" && draw) { e.preventDefault(); cancelDraw(); }
      else if (e.key === "Escape" && picking) { e.preventDefault(); pickCancel(); }
    });
    wrap.addEventListener("click", e => {
      const b = e.target.closest("button[data-el]");
      if (!b) return;
      const act = b.dataset.el;
      if (act === "draw" || act === "again") startDraw();
      else if (act === "pick" || act === "pickagain") startPick();
      else if (act === "pickcentre") take(nearestCentre());
      else if (act === "pickdone") pickDone();
      else if (act === "pickstop") pickCancel();
      else if (act === "place") place();
      else if (act === "back") back();
      else if (act === "finish") { if (draw) draw.finishDrawing(); }
      else if (act === "stop") cancelDraw();
      else if (act === "csv" && profile) {
        const a = document.createElement("a");
        a.href = URL.createObjectURL(new Blob([X.profileCsv(profile, o.imperial)], { type: "text/csv" }));
        a.download = ["elevation", "profile.csv"].join("-");
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(a.href), 1000);
        say(t("The profile is downloaded."));
      } else if (act === "clear") {
        profile = null; lineSource.clear(); markSource.clear();
        out.hidden = true; home.hidden = false; wrap.querySelector(".xbElevPart").hidden = true;
        say(t("The profile is cleared."));
        drawButton.focus();
      }
    });
  }

  DRAW["common/edit"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("edit", w, frame);
    const o = X.editOptions(w, state.model);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    // Attribute mode (step 52) edits the records other widgets select, with no map (format §5.23).
    const attrMode = o.mode === "attribute";
    if (!attrMode && (!mapId || !state.dash || !state.dash.drawn.has(mapId))) return box(frame, w, "common/edit");
    const wanted = o.layers.filter(l => X.layerSource(state.model, l.use));
    if (!wanted.length) { frame.innerHTML = `<p class="xbBox">${h(t("No layer is chosen for this widget to edit yet."))}</p>`; return; }
    const uid = `xbEd${++editCount}`;
    const wrap = document.createElement("div");
    wrap.className = "xbEdit";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Edit"));
    wrap.innerHTML = (o.description ? `<p class="xbHint" translate="no" dir="auto">${h(o.description)}</p>` : "")
      + `<p class="xbEditSays" role="status" aria-live="polite"></p>
        <div class="xbEditHome" hidden>
          <div class="xbEditAddPart"><h3 class="xbEditH" id="${uid}-ah">${h(t("Add a feature"))}</h3>
          <p class="xbEditFind" hidden><label for="${uid}-find">${h(t("Search templates"))}</label><input type="search" id="${uid}-find" autocomplete="off" dir="auto"></p>
          <ul class="xbEditAdd" aria-labelledby="${uid}-ah"></ul></div>
          <div class="xbEditPickPart"><h3 class="xbEditH">${h(t("Change a feature"))}</h3>
          <p class="xbEditActs"><button type="button" data-ed="pick" aria-pressed="false">${h(t("Choose a feature on the map"))}</button>
          <button type="button" data-ed="under" hidden>${h(t("Use the map's centre"))}</button></p></div>
          <div class="xbEditSelPart" hidden><h3 class="xbEditH" id="${uid}-sh">${h(t("Selected records"))}</h3>
          <p class="xbHint xbEditSelHint" aria-live="polite"></p><ul class="xbEditSel" aria-labelledby="${uid}-sh"></ul></div>
          <p class="xbEditActs xbEditPasteRow" hidden><button type="button" data-ed="paste"></button></p>
        </div>
        <div class="xbEditDraw" hidden><p class="xbHint xbEditHow"></p>
          <p class="xbEditActs"><button type="button" data-ed="place">${h(t("Add the map's centre"))}</button>
          <button type="button" data-ed="back" hidden>${h(t("Remove the last point"))}</button>
          <button type="button" data-ed="finish" hidden>${h(t("Finish"))}</button><button type="button" data-ed="stop">${h(t("Cancel"))}</button></p></div>
        <form class="xbEditForm" novalidate hidden>
          <h3 class="xbEditTitle" tabindex="-1"></h3>
          <p class="xbEditName" translate="no" dir="auto" hidden></p>
          <p class="xbHint xbEditShape" hidden></p>
          <p class="xbEditMove" hidden><button type="button" data-ed="move">${h(t("Move it to the map's centre"))}</button>
            <button type="button" data-ed="reshape" aria-pressed="false">${h(t("Reshape"))}</button></p>
          <p class="xbEditActs xbEditTools" hidden><button type="button" data-ed="copy" hidden></button><button type="button" data-ed="split" hidden>${h(t("Split this feature"))}</button>
            <button type="button" data-ed="merge" hidden></button></p>
          <p class="xbEditMergeSure" hidden><span id="${uid}-mq"></span> <button type="button" data-ed="mergeyes" class="xbEditYes" aria-describedby="${uid}-mq">${h(t("Merge them"))}</button><button type="button" data-ed="mergeno" aria-describedby="${uid}-mq">${h(t("Keep them"))}</button></p>
          <div class="xbEditVertex" hidden><p class="xbHint xbEditVertexSays"></p>
            <p class="xbEditActs"><button type="button" data-ed="vprev">${h(t("Previous point"))}</button><button type="button" data-ed="vnext">${h(t("Next point"))}</button>
            <button type="button" data-ed="vmove" disabled>${h(t("Move this point to the map's centre"))}</button></p></div>
          <div class="xbEditFields"></div>
          <div class="xbEditAtt" hidden><h4 class="xbEditH4" id="${uid}-atth">${h(t("Attachments"))}</h4><ul class="xbEditAttList" aria-labelledby="${uid}-atth"></ul>
            <p class="xbEditActs"><button type="button" data-ed="attadd">${h(t("Attach a file"))}</button><input type="file" class="xbEditAttIn" multiple hidden></p></div>
          <div class="xbEditRel" hidden></div>
          <p class="xbEditActs"><button type="submit" class="xbEditSave">${h(t("Save"))}</button><button type="button" data-ed="cancel">${h(t("Cancel"))}</button>
          <button type="button" data-ed="delete" class="xbEditDel" hidden>${h(t("Delete"))}</button></p>
          <p class="xbEditSure" hidden><span id="${uid}-q">${h(t("Delete this feature? This cannot be undone."))}</span>
          <button type="button" data-ed="yes" class="xbEditYes" aria-describedby="${uid}-q">${h(t("Delete it"))}</button><button type="button" data-ed="no" aria-describedby="${uid}-q">${h(t("Keep it"))}</button></p>
        </form>
        <div class="xbEditOpts" hidden></div>`;
    frame.appendChild(wrap);
    if (attrMode) {
      // No map: the edit tool on a map of its own that is never shown, so the two modes cannot drift apart.
      const map = new ol.Map({ target: document.createElement("div"), layers: [], controls: [], interactions: [], view: new ol.View({ center: [0, 0], zoom: 1 }) });
      editTool(o, wanted, { map, layers: new Map(), widget: { id: `xbed:${w.id}`, raw: {} }, claimed: false, refilter: async () => {} }, wrap, uid, true, w.id);
      return;
    }
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbEditSays").textContent = t("The map this widget follows is not drawn here."); return; }
      editTool(o, wanted, ctx, wrap, uid, false, w.id);
    });
  };
  let editCount = 0;

  /** The Edit widget on one drawn map: adding a feature by drawing it, and changing or deleting one chosen on the map. */
  async function editTool(o, wanted, ctx, wrap, uid, attrMode = false, wid = "") {
    const home = wrap.querySelector(".xbEditHome"), drawBox = wrap.querySelector(".xbEditDraw"), form = wrap.querySelector(".xbEditForm");
    const says = wrap.querySelector(".xbEditSays"), fieldsBox = wrap.querySelector(".xbEditFields"), title = wrap.querySelector(".xbEditTitle");
    const pick = wrap.querySelector('[data-ed="pick"]'), save = wrap.querySelector(".xbEditSave"), sure = wrap.querySelector(".xbEditSure");
    const lang = document.documentElement.lang || undefined;
    const view = ctx.map.getView(), target = ctx.map.getTargetElement();
    const iso = s => `\u2068${s}\u2069`;
    let sayAt = 0;
    const say = (...sentences) => {
      const parts = sentences.filter(Boolean).flatMap((x, i) => {
        const sp = document.createElement("span");
        sp.textContent = x;
        return i ? [" ", sp] : [sp];
      });
      // The same words again are emptied first, so a screen reader hears them again (twenty-first review).
      const same = says.textContent && says.textContent === parts.map(x => (typeof x === "string" ? x : x.textContent)).join("");
      const at = ++sayAt;
      says.classList.remove("xbSr");
      if (!same) { says.replaceChildren(...parts); return; }
      says.replaceChildren();
      setTimeout(() => { if (at === sayAt) says.replaceChildren(...parts); }, 60);
    };
    const valueOf = (row, name) => {
      if (!row) return null;
      const key = Object.keys(row).find(k => k.toLowerCase() === String(name).toLowerCase());
      return key === undefined ? null : row[key];
    };
    say(t("Loading…"));

    // ---- the layers it edits, as the server answers them for this reader
    const ready = [];
    for (const l of wanted) {
      let layer = null;
      try { layer = await Dash.layerFor(X.layerSource(state.model, l.use)); } catch { continue; }
      if (!layer || !layer.info) continue;
      const op = X.opLayerOf(state.model, l.use);
      const drawn = op ? ctx.layers.get(op) : null;
      const caps = X.editCapabilities(layer.info);
      const type = { esriGeometryPoint: "Point", esriGeometryPolyline: "LineString", esriGeometryPolygon: "Polygon" }[layer.info.geometryType] || null;
      const onMap = attrMode || !!(drawn && drawn.layer);
      // The web map's form, where the widget honours the web map (`layerHonorMode`, 593 of 696 public entries) and the
      // layer has one (§5.35 step 9); else the fields the widget lists, as before (INFERRED (vvv)).
      const FI = window.GraticulaFormInfo;
      const layout = l.honor === "webmap" && FI && layer.formInfo ? X.editFormLayout(layer.formInfo, X.editableFields(layer.info, [], [])) : [];
      const flat = layout.flatMap(x => (x.type === "group" ? x.children : [x])).filter(x => x.type === "field").map(x => x.field);
      ready.push({ use: l.use, url: layer.url, info: layer.info, title: l.name || layer.title || layer.info.name || "", drawn, type,
        templates: X.editTemplates(layer.info, l.name || layer.title || layer.info.name || ""),
        oidField: layer.info.objectIdField || "objectid",
        add: !attrMode && l.add && caps.add && !!type, update: l.update && caps.update && onMap, attributes: l.attributes,
        geometry: !attrMode && l.geometry && caps.geometry && !!type, delete: l.delete && caps.delete && onMap,
        fields: layout.length ? flat : X.editableFields(layer.info, l.fields, l.locked),
        layout: layout.length ? layout : null, form: layout.length ? FI.compile(layer.formInfo) : null });
    }
    const adders = ready.filter(r => r.add), pickable = ready.filter(r => r.update || r.delete);
    if (!adders.length && !pickable.length && !(o.runtime && !attrMode)) { say(o.noData || t("You cannot edit any of this widget's layers.")); return; }
    const addList = wrap.querySelector(".xbEditAdd");
    wrap.querySelector(".xbEditAddPart").hidden = !adders.length;
    wrap.querySelector(".xbEditPickPart").hidden = attrMode || !pickable.length;
    // Named by its layer, described by the heading it is under; drawn as an action, not as a box to type in (twenty-first review).
    // A button a template (§5.35 step 30): a layer with no templates of its own is one, by its name; one with several
    // has one each, by the template's name, with its description and, among several layers, the layer's name under it.
    let entries = [];
    const drawAdders = () => {
    entries = adders.flatMap(r => r.templates.map((tp, ti) => ({ r, tp, ti })));
    wrap.querySelector(".xbEditAddPart").hidden = !adders.length;
    addList.innerHTML = entries.map(({ r, tp, ti }) => {
      const note = [tp.plain ? "" : tp.description, !tp.plain && adders.length > 1 ? r.title : ""].filter(Boolean).join(" · ");
      return `<li data-find="${h(`${tp.name} ${r.title} ${tp.description}`.toLowerCase())}"><button type="button" class="xbEditAddOne" data-add="${ready.indexOf(r)}" data-tpl="${ti}" aria-describedby="${uid}-ah"><svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" focusable="false"><path d="M12 5v14M5 12h14"/></svg>`
        + `<span class="xbEditTpl"><span translate="no" dir="auto">${h(tp.plain ? r.title : tp.name)}</span>${note ? `<span class="xbEditTplNote" translate="no" dir="auto">${h(note)}</span>` : ""}</span></button></li>`;
    }).join("");
    find.hidden = !(o.templateFilter && entries.length > 1);
    };
    // The widget's search over its templates (`templateFilter`), where there is more than one to search.
    const find = wrap.querySelector(".xbEditFind");
    drawAdders();
    find.querySelector("input").addEventListener("input", e => {
      const q = e.target.value.trim().toLowerCase();
      let shown = 0;
      for (const li of addList.children) { li.hidden = !!q && !li.dataset.find.includes(q); if (!li.hidden) shown++; }
      say(!q ? "" : shown ? t(shown === 1 ? "One template matches." : "{0} templates match.", shown) : t("No template matches “{0}”.", e.target.value.trim()));
    });
    home.hidden = false;
    say("");

    /** A layer added at run time drawn again from its service after an edit, as the map's own are refreshed. */
    const refreshAdded = async r => {
      try {
        const b = await Dash.api(`${r.url}/query`, { f: "json", where: "1=1", outFields: "*", returnGeometry: "true", outSR: "3857", resultRecordCount: "2000" });
        const fs = ESRI_JSON.readFeatures(b, { dataProjection: "EPSG:3857", featureProjection: "EPSG:3857" });
        r.drawn.features.clear();
        r.drawn.features.addFeatures(fs);
      } catch { /* left as it was */ }
    };
    if (o.runtime && !attrMode) document.addEventListener("xb:layer-added", e => {
      const l = e.detail;
      if (!wrap.isConnected || !l || !l.url || !l.info || !l.layer || ready.some(r => r.drawn === l)) return;
      const caps = X.editCapabilities(l.info);
      const type = { esriGeometryPoint: "Point", esriGeometryPolyline: "LineString", esriGeometryPolygon: "Polygon" }[l.info.geometryType] || null;
      const title = l.op.title || l.info.name || "";
      const r = { use: null, url: l.url, info: l.info, title, drawn: l, type, templates: X.editTemplates(l.info, title), oidField: l.info.objectIdField || "objectid",
        add: caps.add && !!type, update: caps.update, attributes: true, geometry: caps.geometry && !!type, delete: caps.delete,
        fields: X.editableFields(l.info, [], []), layout: null, form: null };
      if (!r.add && !r.update && !r.delete) return;
      ready.push(r);
      if (r.add) { adders.push(r); drawAdders(); }
      if (r.update || r.delete) { pickable.push(r); wrap.querySelector(".xbEditPickPart").hidden = false; }
      say(t("{0} can be edited here too.", iso(title)));
    });
    // ---- the records other widgets select (step 52): what attribute mode edits, and what batch editing edits together
    const selPart = wrap.querySelector(".xbEditSelPart");
    const watchSel = attrMode || o.batch;
    const readersOf = new Map(ready.map(r => [r, new Set(r.use ? X.useReaders(state.model, r.use) : [])]));
    let selTurn = 0;
    const numId = v => (/^-?\d+$/.test(String(v)) ? Number(v) : v);
    const readSel = async () => {
      const out = [];
      for (const r of pickable) {
        const ids = new Set();
        for (const rid of readersOf.get(r) || []) {
          const sel = Dash.state.selections[rid];
          if (!sel) continue;
          if (Array.isArray(sel.objectIds)) sel.objectIds.forEach(v => ids.add(String(v)));
          else if (typeof sel.where === "string" && sel.where.trim()) {
            try { const b = await Dash.api(`${r.url}/query`, { f: "json", where: sel.where, returnIdsOnly: true }); (b.objectIds || []).forEach(v => ids.add(String(v))); } catch { /* left out */ }
          }
        }
        if (!ids.size) continue;
        // Named by the layer's display field, and only those still there: a deleted record is not offered.
        const list = [...ids].slice(0, 500);
        const df = r.info.displayField || "";
        let rows = [];
        try {
          const b = await Dash.api(`${r.url}/query`, { f: "json", objectIds: list.slice(0, 200).join(","), outFields: [r.oidField, df].filter(Boolean).join(","), returnGeometry: "false" });
          rows = (b.features || []).map(f => f.attributes || {});
        } catch { rows = list.map(id => ({ [r.oidField]: id })); }
        const there = new Set(rows.map(a => recordId(a, r.oidField)));
        const kept = list.filter(id => list.length > 200 || there.has(id));
        if (kept.length) out.push({ r, ids: kept, names: new Map(rows.map(a => [recordId(a, r.oidField), df ? valueOf(a, df) : null])) });
      }
      return out;
    };
    const drawSel = async () => {
      if (!watchSel) return;
      const mine = ++selTurn;
      const got = await readSel();
      if (mine !== selTurn) return;
      const total = got.reduce((n, g) => n + g.ids.length, 0);
      selPart.hidden = !attrMode && !total;
      selPart.querySelector(".xbEditSelHint").textContent = total ? tn(total === 1 ? "One record is selected." : "{0} records are selected.", total)
        : t("Select records in a table, a list or Feature Info to edit them here.");
      selPart.querySelector(".xbEditSel").innerHTML = got.map(g => {
        const ri = ready.indexOf(g.r);
        const batch = o.batch && g.ids.length > 1 && g.r.update && g.r.attributes
          ? `<li class="xbEditSelBatch"><button type="button" data-ed="batch" data-r="${ri}">${h(tn("Edit these {0} records of {1}", g.ids.length, g.r.title))}</button></li>` : "";
        return batch + g.ids.slice(0, 50).map(id => {
          const n = g.names.get(id);
          const label = n === null || n === undefined || n === "" ? t("Record {0}", id) : String(n);
          return `<li><button type="button" data-ed="selone" data-r="${ri}" data-oid="${h(id)}"><span translate="no" dir="auto">${h(label)}</span>${got.length > 1 ? ` <span class="xbHint" translate="no">${h(g.r.title)}</span>` : ""}</button></li>`;
        }).join("");
      }).join("");
    };
    if (watchSel) {
      window.addEventListener("graticula-selection", e => {
        if (!wrap.isConnected) return;
        if ([...readersOf.values()].some(set => set.has(e.detail && e.detail.sourceId))) drawSel();
      });
      drawSel();
    }
    // ---- copy and paste, split and merge (step 53)
    const GEOMETRY = () => new URL("/rest/services/Utilities/Geometry/GeometryServer", location.origin).href;
    const ESRI_TYPES = { Point: "esriGeometryPoint", LineString: "esriGeometryPolyline", Polygon: "esriGeometryPolygon" };
    const toEsri = g => { const e = ESRI_JSON.writeGeometryObject(g, { featureProjection: "EPSG:3857", dataProjection: "EPSG:3857" }); e.spatialReference = { wkid: 102100 }; return e; };
    /** A record's attributes as a copy of it carries them: not its ids, editor tracking or the shape's measures. */
    const copyable = (r, attrs) => {
      const e = r.info.editFieldsInfo || {};
      const off = new Set([r.oidField, r.info.globalIdField, e.creationDateField, e.creatorField, e.editDateField, e.editorField].filter(Boolean).map(x => String(x).toLowerCase()));
      return Object.fromEntries(Object.entries(attrs || {}).filter(([k]) => !off.has(k.toLowerCase()) && !/^shape(_|\.)(len|area)|^st_(length|area)\(/i.test(k)));
    };
    let clipboard = null; // { r, items: [{ attributes, geometry (Esri JSON, 102100) }] }
    const pasteRow = wrap.querySelector(".xbEditPasteRow");
    const drawPaste = () => {
      const can = clipboard && clipboard.r.add && clipboard.items.length;
      pasteRow.hidden = !can;
      if (can) pasteRow.querySelector("button").textContent = (clipboard.items.length === 1 ? t("Paste the copied feature into {0}", clipboard.r.title) : tn("Paste the {0} copied features into {1}", clipboard.items.length, clipboard.r.title));
    };
    const copyNow = async () => {
      const c = current;
      if (!c) return;
      try {
        if (c.batch) {
          const items = [];
          for (let i = 0; i < c.batch.length && items.length < 200; i += 100) {
            const b = await Dash.api(`${c.r.url}/query`, { f: "json", objectIds: c.batch.slice(i, i + 100).join(","), outFields: "*", returnGeometry: "true", outSR: "3857" });
            for (const f of b.features || []) if (f.geometry) items.push({ attributes: copyable(c.r, f.attributes), geometry: { ...f.geometry, spatialReference: { wkid: 102100 } } });
          }
          clipboard = { r: c.r, items: items.slice(0, 200) };
        } else clipboard = { r: c.r, items: [{ attributes: copyable(c.r, c.attrs), geometry: toEsri(c.shape.getGeometry()) }] };
        drawPaste();
        say(tn(clipboard.items.length === 1 ? "One feature is copied." : "{0} features are copied.", clipboard.items.length), clipboard.items.length >= 200 ? tn("Only the first {0} are copied.", 200) : "");
      } catch (err) { say(t("Not copied: {0}", err.message || "")); }
    };
    const pasteNow = async button => {
      if (!clipboard || saving) return;
      const r = clipboard.r;
      saving = true;
      say(t("Saving…"));
      try {
        const answer = await Dash.api(`${r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true", adds: JSON.stringify(clipboard.items) }, { method: "POST" });
        const results = (answer || {}).addResults || [];
        const bad = results.find(x => !x || x.success === false);
        if (!results.length || bad) { say(t("Not pasted."), ((bad || {}).error || {}).description || ""); return; }
        if (typeof Dash.refreshLayer === "function") await Dash.refreshLayer(r.url); else await ctx.refilter();
        if (r.drawn && r.drawn.added) await refreshAdded(r);
        say((results.length === 1 ? t("One feature is pasted into {0}.", iso(r.title)) : tn("{0} features are pasted into {1}.", results.length, iso(r.title))));
        button.focus();
      } catch (err) { say(t("Not pasted."), err.message || ""); }
      finally { saving = false; }
    };
    /** The open feature cut by a line drawn across it: the first piece keeps its id, the others are added with its attributes. */
    const splitWith = async (c, line) => {
      say(t("Splitting…"));
      try {
        const type = ESRI_TYPES[c.r.type];
        const cut = await Dash.api(`${GEOMETRY()}/cut`, { f: "json", sr: "102100", target: JSON.stringify({ geometryType: type, geometries: [toEsri(c.shape.getGeometry())] }),
          cutter: JSON.stringify(toEsri(line)) }, { method: "POST" });
        const pieces = (cut && cut.geometries) || [];
        if (pieces.length < 2) {
          form.hidden = false; shapeMode(!!c.reshaping);
          say(t("The line does not cross the feature, so nothing was split."));
          wrap.querySelector('[data-ed="split"]').focus();
          return;
        }
        const geo = g => ({ ...g, spatialReference: { wkid: 102100 } });
        const answer = await Dash.api(`${c.r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true",
          updates: JSON.stringify([{ attributes: { [c.r.oidField]: c.oid }, geometry: geo(pieces[0]) }]),
          adds: JSON.stringify(pieces.slice(1).map(g => ({ attributes: copyable(c.r, c.attrs), geometry: geo(g) }))) }, { method: "POST" });
        const all = [...((answer || {}).updateResults || []), ...((answer || {}).addResults || [])];
        const bad = all.find(x => !x || x.success === false);
        if (!all.length || bad) { form.hidden = false; say(t("Not split."), ((bad || {}).error || {}).description || ""); return; }
        await settle(tn("The feature is split into {0}.", pieces.length), c.r);
      } catch (err) { form.hidden = false; shapeMode(!!c.reshaping); say(t("Not split."), err.message || ""); }
    };
    /** The batch's features as one: the union of their shapes kept by the first, the others deleted. */
    const mergeNow = async () => {
      const c = current;
      if (!c || !c.batch || saving) return;
      saving = true;
      say(t("Merging…"));
      try {
        const ids = c.batch.map(numId).sort((a, b) => (a > b ? 1 : a < b ? -1 : 0));
        const b = await Dash.api(`${c.r.url}/query`, { f: "json", objectIds: ids.join(","), outFields: c.r.oidField, returnGeometry: "true", outSR: "3857" });
        const shapes = (b.features || []).filter(f => f.geometry).map(f => f.geometry);
        if (shapes.length < 2) { say(t("Not merged."), t("Fewer than two of them have a shape.")); return; }
        const u = await Dash.api(`${GEOMETRY()}/union`, { f: "json", sr: "102100", geometries: JSON.stringify({ geometryType: ESRI_TYPES[c.r.type], geometries: shapes }) }, { method: "POST" });
        // ArcGIS answers one `geometry`; a server answering a list of one is read too.
        const merged = u && (u.geometry || (Array.isArray(u.geometries) ? u.geometries[0] : null));
        if (!merged) { say(t("Not merged.")); return; }
        const answer = await Dash.api(`${c.r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true",
          updates: JSON.stringify([{ attributes: { [c.r.oidField]: ids[0] }, geometry: { ...merged, spatialReference: { wkid: 102100 } } }]), deletes: ids.slice(1).join(",") }, { method: "POST" });
        const all = [...((answer || {}).updateResults || []), ...((answer || {}).deleteResults || [])];
        const bad = all.find(x => !x || x.success === false);
        if (!all.length || bad) { say(t("Not merged."), ((bad || {}).error || {}).description || ""); return; }
        await settle(tn("{0} features are merged into one.", ids.length), c.r);
      } catch (err) { say(t("Not merged."), err.message || ""); }
      finally { saving = false; }
    };

    /** A record by its id, opened as one chosen on the map is. */
    const openById = async (r, oid, button) => {
      say(t("Loading…"));
      try {
        const b = await Dash.api(`${r.url}/query`, { f: "json", objectIds: String(oid), outFields: "*", returnGeometry: "true", outSR: "3857" });
        const f = (b.features || [])[0];
        if (!f) { say(t("That record is no longer there.")); drawSel(); return; }
        let g = null;
        try { g = f.geometry ? ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:3857", featureProjection: "EPSG:3857" }) : null; } catch { g = null; }
        open(r, f.attributes || {}, g || new ol.geom.Point([0, 0]), false, numId(oid), button);
      } catch (err) { say(t("The record could not be read: {0}", err.message || "")); }
    };
    // Edit from another widget's records (step 58): a layer it may change; one record opened, several edited together
    // where the widget edits several at once (`batchEditing`), else the first. Answers how many it opened.
    if (wid) editSetters.set(wid, {
      takes: url => pickable.some(r => r.update && bareUrl(r.url) === bareUrl(url)),
      open: async (url, ids) => {
        const r = pickable.find(x => x.update && bareUrl(x.url) === bareUrl(url));
        if (!r || !ids.length) return 0;
        stopPick(); if (draw) stopDraw(); if (current) close();
        if (ids.length > 1 && o.batch && r.attributes) { open(r, {}, new ol.geom.Point([0, 0]), false, null, null, null, ids.slice(0, 2000)); return Math.min(ids.length, 2000); }
        await openById(r, ids[0], null);
        return 1;
      },
    });

    // ---- what is being drawn or changed, over the map's own layers
    const ink = "#1565d8";
    const sketch = new ol.source.Vector();
    const sketchLook = new ol.style.Style({
      fill: new ol.style.Fill({ color: "rgba(21,101,216,.2)" }), stroke: new ol.style.Stroke({ color: ink, width: 2, lineDash: [6, 4] }),
      image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color: ink }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) });
    ctx.map.addLayer(new ol.layer.Vector({ source: sketch, zIndex: 63, style: f => [sketchLook, ...(current && current.reshaping ? aids.segmentStyles(f.getGeometry()) : [])] }));
    let cross = target.querySelector(":scope > .dbCrosshair");
    if (!cross) { cross = document.createElement("div"); cross.className = "dbCrosshair"; cross.hidden = true; cross.setAttribute("aria-hidden", "true"); target.appendChild(cross); }
    let draw = null, drawing = null, placed = 0, last = null, picking = null, modify = null, current = null, saving = false, from = null;
    // Snapping and the measurement while drawing, as the widget offers them (§5.35 step 30).
    let snapSelf = !!(o.snapSelf && o.snapSelf.on), snapFeatures = !!(o.snapFeatures && o.snapFeatures.on), tipOn = !!(o.tip && o.tip.on), snaps = [];
    const opts = wrap.querySelector(".xbEditOpts");
    const optBox = (key, label, on) => `<label class="xbEditOpt"><input type="checkbox" data-opt="${key}"${on ? " checked" : ""}> ${h(t(label))}</label>`;
    opts.innerHTML = [o.snapSelf && !o.snapSelf.fixed ? optBox("self", "Snap to the feature's own points", snapSelf) : "",
      o.snapFeatures && !o.snapFeatures.fixed ? optBox("features", "Snap to the map's other features", snapFeatures) : "",
      o.tip ? optBox("tip", "Show the measurement while drawing", tipOn) : "",
      o.grid && !o.grid.fixed ? optBox("grid", "Show a grid and snap to it", o.grid.on) : "",
      o.segments && !o.segments.fixed ? optBox("seg", "Show each segment's length", o.segments.on) : ""].join("");
    // The layers snapped to (`defaultSnapLayers`, step 52): where the widget names some, only those are snapped to at
    // first, and each of the map's layers is a switch unless the settings are fixed.
    const snapOn = new Set(o.snapLayers || []);
    const snapNamed = snapOn.size > 0;
    if (o.snapFeatures && snapNamed && !o.snapFeatures.fixed) {
      const named = [...ctx.layers.entries()].filter(([, l]) => l.layer && (l.source || l.features) && !l.added);
      if (named.length) opts.innerHTML += `<fieldset class="xbEditSnapLayers"><legend>${h(t("Layers to snap to"))}</legend>${named.map(([id, l]) =>
        `<label class="xbEditOpt"><input type="checkbox" data-snaplayer="${h(id)}"${snapOn.has(String(id)) ? " checked" : ""}> <bdi translate="no">${h(l.op.title || id)}</bdi></label>`).join("")}</fieldset>`;
    }
    opts.hidden = !opts.innerHTML;
    const refreshSnap = () => {
      for (const s of snaps) ctx.map.removeInteraction(s);
      snaps = [];
      // The grid after the snaps, so it is asked before them (step 56).
      if (!draw && !modify) { aids.refresh(false); return; }
      const add = it => { ctx.map.addInteraction(it); snaps.push(it); };
      if (snapFeatures) for (const [id, l] of ctx.layers.entries()) if (l.layer && l.layer.getVisible() && (l.source || l.features) && (!snapNamed || snapOn.has(String(id)))) add(new ol.interaction.Snap({ source: l.source || l.features, pixelTolerance: 10 }));
      if (snapSelf && modify) add(new ol.interaction.Snap({ source: sketch, pixelTolerance: 10 }));
      if (snapSelf && draw && sketchFeature) add(new ol.interaction.Snap({ features: new ol.Collection([sketchFeature]), pixelTolerance: 10 }));
      aids.refresh(true);
    };
    opts.addEventListener("change", e => {
      const k = e.target.dataset.opt;
      if (e.target.dataset.snaplayer) { if (e.target.checked) snapOn.add(e.target.dataset.snaplayer); else snapOn.delete(e.target.dataset.snaplayer); refreshSnap(); return; }
      if (k === "self") snapSelf = e.target.checked; else if (k === "features") snapFeatures = e.target.checked;
      else if (k === "tip") { tipOn = e.target.checked; if (!tipOn) tipEl.hidden = true; }
      else if (k === "grid") aids.set("grid", e.target.checked);
      else if (k === "seg") { aids.set("segments", e.target.checked); sketch.changed(); }
      refreshSnap();
    });
    const tipEl = document.createElement("div");
    tipEl.className = "xbDrawTip"; tipEl.hidden = true; tipEl.setAttribute("aria-hidden", "true");
    const tip = new ol.Overlay({ element: tipEl, offset: [14, -14], positioning: "bottom-left", stopEvent: false });
    ctx.map.addOverlay(tip);
    const SYMBOLS = ["{0} m", "{0} km", "{0} m²", "{0} km²"];
    const inLanguage = text => { const m = /^(.+) (\S+)$/.exec(text); return m && SYMBOLS.includes("{0} " + m[2]) ? tn("{0} " + m[2], m[1]) : text; };
    const measureNow = g => g.getType() === "LineString" ? inLanguage(D.measureText("length", ol.sphere.getLength(g), "metric", lang))
      : g.getType() === "Polygon" ? inLanguage(D.measureText("area", ol.sphere.getArea(g), "metric", lang)) : "";
    // A grid to snap to (`gridSnapping`, 22 of 48) and each segment's length (`segmentLabel`, 6 of 85), as Draw's
    // (§5.35 step 56): on the feature being drawn and on the one whose points are being moved.
    const aids = sketchAids(ctx, { grid: !!(o.grid && o.grid.on), segments: !!(o.segments && o.segments.on), z: { grid: 54, segments: 65, guide: 66 },
      lengthText: (a, b) => inLanguage(D.measureText("length", ol.sphere.getLength(new ol.geom.LineString([a, b])), "metric", lang)) });
    // One point of a line's or an area's shape, chosen by the keys and moved to the map's centre (step 30).
    const vmarks = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: vmarks, zIndex: 64, style: new ol.style.Style({ image: new ol.style.RegularShape({ points: 4, radius: 10, angle: Math.PI / 4,
      stroke: new ol.style.Stroke({ color: "#1a1a1a", width: 2 }), fill: new ol.style.Fill({ color: "rgba(255,255,255,.6)" }) }) }) }));
    let vat = null;
    const release = () => setTimeout(() => { if (!draw && !picking && !modify) ctx.claimed = false; }, 400);
    // On a phone the map is above the widget, out of sight while the widget asks for it (twenty-first review).
    const narrow = () => window.innerWidth < 600;
    const showMap = () => { if (narrow()) target.scrollIntoView({ block: "start", behavior: "smooth" }); syncBar(); };
    // On a phone the widget's sentence and buttons are below the map, out of sight while it is used: a bar on the map
    // repeats them, its buttons pressing the widget's own (twenty-second review). The status line is still what is heard.
    const bar = document.createElement("div");
    bar.className = "xbEditBar";
    bar.hidden = true;
    bar.innerHTML = `<p class="xbEditBarSays" aria-hidden="true"></p><p class="xbEditActs"></p>`;
    target.appendChild(bar);
    const proxies = { place: "Add the map's centre", back: "Remove the last point", finish: "Finish", stop: "Cancel", under: "Use the map's centre", pick: "Cancel" };
    const syncBar = () => {
      const on = narrow() && (!!drawing || !!picking);
      bar.hidden = !on;
      if (!on) return;
      const names = drawing ? (drawing.r.type === "Point" ? ["place", "stop"] : ["place", "back", "finish", "stop"]) : ["under", "pick"];
      const row = bar.querySelector(".xbEditActs");
      row.replaceChildren(...names.map(n => {
        const b = document.createElement("button");
        b.type = "button";
        b.dataset.proxy = n;
        b.textContent = t(proxies[n]);
        return b;
      }));
      bar.querySelector(".xbEditBarSays").textContent = says.textContent;
    };
    bar.addEventListener("click", e => {
      const b = e.target.closest("button[data-proxy]");
      if (b) wrap.querySelector(`[data-ed="${b.dataset.proxy}"]`)?.click();
    });
    new MutationObserver(() => { if (!bar.hidden) bar.querySelector(".xbEditBarSays").textContent = says.textContent; })
      .observe(says, { childList: true, subtree: true, characterData: true });
    // The points of the shape being drawn, clicked or added from the keyboard alike: the sketch carries one more, the
    // point that follows the pointer, and an area's ring closes on its first (twenty-second review).
    let sketchFeature = null;
    const points = () => {
      const g = sketchFeature && sketchFeature.getGeometry();
      if (!g) return 0;
      const c = g.getCoordinates();
      return Math.max(0, g.getType() === "Polygon" ? (c[0] || []).length - 2 : c.length - 1);
    };
    const back = () => {
      if (!drawing || drawing.r.type === "Point" || !draw) return;
      if (!points()) { say(t("There is no point to remove yet.")); return; }
      draw.removeLastPoint();
      last = null;
      say(t("Point removed."));
    };

    // ---- choosing a feature on the map: a click, or Enter on the map for what is under its centre
    const stopPick = () => {
      if (picking) { ctx.map.un("singleclick", picking); picking = null; release(); }
      pick.setAttribute("aria-pressed", "false");
      wrap.querySelector('[data-ed="under"]').hidden = true;
      target.style.cursor = "";
      cross.hidden = !draw;
      syncBar();
    };
    const hitAt = pixel => {
      let hit = null;
      const layers = new Set(pickable.map(r => r.drawn.layer));
      ctx.map.forEachFeatureAtPixel(pixel, (f, layer) => {
        const r = pickable.find(p => p.drawn.layer === layer);
        if (r) { hit = { r, f }; return true; }
        return false;
      }, { layerFilter: l => layers.has(l), hitTolerance: 6 });
      return hit;
    };
    const chooseAt = pixel => {
      const hit = hitAt(pixel);
      if (!hit) { say(t("There is no feature you can change there. Choose another place, or press Escape on the map to stop.")); return; }
      stopPick();
      const attrs = hit.f.getProperties();
      wrap.querySelector('[data-ed="under"]').hidden = true;
      open(hit.r, attrs, hit.f.getGeometry(), false, valueOf(attrs, hit.r.oidField), pick);
    };

    // ---- drawing a new feature: clicks, or Enter on the map for its centre and Shift+Enter to finish
    const stopDraw = () => {
      if (draw) { ctx.map.removeInteraction(draw); draw = null; release(); }
      aids.sketch(null);
      refreshSnap(); tipEl.hidden = true;
      drawing = null; placed = 0; last = null; cross.hidden = true; drawBox.hidden = true;
      syncBar();
    };
    const how = {
      Point: "Click on the map where the feature is, or press Enter on the map to put it at its centre.",
      LineString: "Click on the map to add points and double-click to finish; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.",
      Polygon: "Click on the map to add points and double-click to finish; or pan the map with the arrow keys, press Enter on it to add its centre, and Shift+Enter to finish.",
    };
    const drawn = (r, g, button, tpl) => {
      if (r.split && g.getType() === "LineString" && ol.sphere.getLength(g)) { stopDraw(); splitWith(r.split, g); return; }
      if ((g.getType() === "LineString" && !ol.sphere.getLength(g)) || (g.getType() === "Polygon" && !ol.sphere.getArea(g))) {
        startDraw(r, button, tpl);
        say(t("The shape has no size, so it was not drawn. Pan the map between its points."));
        return;
      }
      stopDraw();
      const attrs = {};
      for (const f of r.fields) if (f.initial !== null) attrs[f.name] = f.initial;
      // A template's attributes are what the new feature starts with.
      for (const [k, v] of Object.entries((tpl && tpl.attributes) || {})) if (v !== null && v !== undefined) attrs[k] = v;
      open(r, attrs, g, true, null, button, tpl);
    };
    const startDraw = (r, button, tpl = r.templates[0]) => {
      stopPick();
      if (draw) { ctx.map.removeInteraction(draw); draw = null; }
      drawing = { r, button, tpl }; placed = 0; last = null;
      draw = new ol.interaction.Draw({ type: r.type });
      sketchFeature = null;
      let tipKey = null;
      draw.on("drawstart", ev => {
        sketchFeature = ev.feature;
        refreshSnap();
        if (r.type === "Point") return;
        const g = ev.feature.getGeometry();
        aids.sketch(g);
        const at = () => g.getType() === "Polygon" ? (g.getCoordinates()[0] || []).slice(-2)[0] || g.getFirstCoordinate() : g.getLastCoordinate();
        const show = () => {
          const thin = g.getType() === "Polygon" && ((g.getCoordinates()[0] || []).length < 4 || !(Math.abs(g.getArea()) > 0));
          const text = tipOn && !thin ? measureNow(g) : ""; tipEl.textContent = text; tipEl.hidden = !text; if (text) tip.setPosition(at());
        };
        tipKey = g.on("change", show); show();
      });
      draw.on("drawabort", () => { ol.Observable.unByKey(tipKey); aids.sketch(null); sketchFeature = null; tipEl.hidden = true; refreshSnap(); });
      draw.on("drawend", ev => { ol.Observable.unByKey(tipKey); aids.sketch(null); sketchFeature = null; tipEl.hidden = true; const g = ev.feature.getGeometry(); setTimeout(() => drawn(r, g, button, tpl), 0); });
      ctx.map.addInteraction(draw);
      refreshSnap();
      ctx.claimed = true;
      cross.hidden = false;
      home.hidden = true;
      drawBox.hidden = false;
      drawBox.querySelector('[data-ed="finish"]').hidden = r.type === "Point";
      drawBox.querySelector('[data-ed="back"]').hidden = r.type === "Point";
      drawBox.querySelector(".xbEditHow").textContent = t(how[r.type]);
      say(r.split ? t("Draw a line across the feature to split it.") : tpl && !tpl.plain ? t("Draw the new feature of {0}: {1}.", iso(r.title), iso(tpl.name)) : t("Draw the new feature of {0}.", iso(r.title)));
      drawBox.querySelector('[data-ed="place"]').focus({ preventScroll: narrow() });
      showMap();
    };
    const place = () => {
      if (!drawing) return;
      const c = view.getCenter();
      if (drawing.r.type === "Point") { const { r, button, tpl } = drawing; drawn(r, new ol.geom.Point(c), button, tpl); return; }
      if (last && last[0] === c[0] && last[1] === c[1]) { say(t("Pan the map before adding the next point: it would be on the last one.")); return; }
      draw.appendCoordinates([c]);
      last = c;
      say(t("Point {0} added. Press Shift+Enter on the map, or Finish, to end.", points() || 1));
    };
    const cancelDraw = () => {
      const was = drawing;
      if (was && was.r.split) {
        stopDraw();
        form.hidden = false;
        shapeMode(!!was.r.split.reshaping);
        say(t("Nothing was split."));
        was.button.focus();
        return;
      }
      stopDraw();
      home.hidden = false;
      say(t("Nothing was added."));
      if (was) was.button.focus();
    };

    // ---- the form: a feature's fields, and its shape on the map
    const close = () => {
      if (modify) { ctx.map.removeInteraction(modify); modify = null; release(); }
      refreshSnap(); vmarks.clear(); vat = null;
      sketch.clear();
      form.hidden = true; sure.hidden = true;
      home.hidden = false;
      drawPaste();
      const back = current && current.from;
      current = null;
      return back;
    };
    const open = (r, attrs, geometry, isNew, oid, button, tpl = null, batch = null) => {
      current = { r, attrs, isNew, oid, moved: false, from: button, tpl, queued: [], batch };
      sketch.clear();
      const shape = new ol.Feature(geometry.clone());
      if (!batch && !attrMode) sketch.addFeature(shape);
      current.shape = shape;
      const canShape = !batch && (isNew || (r.update && r.geometry));
      current.canShape = canShape;
      // A new feature's points are shown at once; a chosen one's where the widget says (`initialReshapeMode`), else it
      // is moved whole by dragging until Reshape is pressed (step 52).
      if (canShape) shapeMode(isNew || o.reshape);
      wrap.querySelector('[data-ed="reshape"]').hidden = !canShape || geometry.getType() === "Point";
      const vbox = wrap.querySelector(".xbEditVertex");
      if (!canShape) vbox.hidden = true;
      vbox.querySelector(".xbEditVertexSays").textContent = t("Choose a point of the shape with Previous point and Next point, pan the map to where it goes, and move it.");
      vbox.querySelector('[data-ed="vmove"]').disabled = true;
      title.textContent = batch ? tn("{0} records of {1}", batch.length, iso(r.title)) : isNew ? t("New feature of {0}", iso(r.title)) : t("A feature of {0}", iso(r.title));
      // Which one it is, by the layer's display field, so the reader can tell before they change or delete it.
      const named = wrap.querySelector(".xbEditName");
      const shown = batch ? null : isNew ? (tpl && !tpl.plain ? tpl.name : null) : valueOf(attrs, r.info.displayField || "");
      named.textContent = shown === null || shown === undefined || shown === "" ? "" : String(shown);
      named.hidden = !named.textContent;
      const shapeHint = wrap.querySelector(".xbEditShape");
      if (!canShape) { shapeHint.textContent = ""; shapeHint.hidden = true; }
      wrap.querySelector(".xbEditMove").hidden = !canShape;
      const fixed = !isNew && !(r.update && r.attributes);
      current.fixed = fixed;
      const fieldHtml = (f, i, hint = "", key = "") => {
        const id = `${uid}-f${i}`;
        const value = X.fieldText(f, valueOf(attrs, f.name));
        const ro = fixed || f.readOnly;
        const common = `id="${id}" name="${h(f.name)}"${ro ? " data-ro" : ""}${f.required ? " aria-required=\"true\"" : ""}${hint ? ` aria-describedby="${id}-h" data-hint="${id}-h"` : ""}`;
        let control;
        if (f.kind === "coded") {
          const known = f.codes.some(c => String(c.code) === value);
          control = `<select ${common}><option value="">${h(t("No value"))}</option>${value && !known ? `<option value="${h(value)}" selected>${h(value)}</option>` : ""}${f.codes.map(c =>
            `<option value="${h(String(c.code))}"${String(c.code) === value ? " selected" : ""} translate="no">${h(c.name)}</option>`).join("")}</select>`;
        } else if (f.type === "date") control = `<input type="date" ${common} value="${h(value)}">`;
        // A length past 64 k is a database's "no limit", not a long text (twenty-first review).
        else if (f.type === "text" && f.length > 255 && f.length <= 65535) control = `<textarea ${common} rows="3" maxlength="${f.length}" dir="auto">${h(value)}</textarea>`;
        else control = `<input type="text" ${common} value="${h(value)}"${f.type === "text" ? ` dir="auto"${f.length && f.length <= 65535 ? ` maxlength="${f.length}"` : ""}` : ` inputmode="${f.type === "integer" ? (f.range && f.range[0] >= 0 ? "numeric" : "text") : "decimal"}"`}>`;
        return `<div class="xbEditField"${key ? ` data-key="${h(key)}"` : ""}><label for="${id}"><bdi translate="no">${h(f.alias)}</bdi> <span class="xbEditReq" aria-hidden="true"${f.required ? "" : " hidden"}>${h(t("Required"))}</span></label>
          ${hint ? `<p class="xbHint" id="${id}-h" translate="no"><bdi>${h(hint)}</bdi></p>` : ""}${control}<p class="xbHint xbEditCalc" id="${id}-c" hidden>${h(t("Calculated by the form"))}</p><p class="xbFieldError" id="${id}-e" hidden></p></div>`;
      };
      // The web map's form: its groups as disclosures, open unless the form says collapsed, and its text.
      const at = new Map(r.fields.map((f, i) => [f.name, i]));
      const item = x => (x.type === "field" ? fieldHtml(x.field, at.get(x.field.name), x.hint, x.key)
        : x.type === "text" ? `<div class="xbEditText" data-key="${h(x.key)}"${x.markdown ? " data-md" : ""} translate="no"></div>`
        : `<details class="xbEditGroup" data-key="${h(x.key)}"${x.collapsed ? "" : " open"}><summary><bdi translate="no">${h(x.label || tn("Group"))}</bdi></summary>`
          + `${x.hint ? `<p class="xbHint" translate="no"><bdi>${h(x.hint)}</bdi></p>` : ""}${x.children.map(item).join("")}</details>`);
      fieldsBox.innerHTML = ((r.layout ? r.layout.map(item).join("") : r.fields.map((f, i) => fieldHtml(f, i)).join(""))
        || `<p class="xbHint">${h(t("This layer has no fields you can change here."))}</p>`);
      // Batch editing: a field left empty keeps each record's own value.
      if (batch) fieldsBox.insertAdjacentHTML("afterbegin", `<p class="xbHint xbEditBatchHint">${h(t("A field left empty keeps each record's own value."))}</p>`);
      wrap.querySelector(`#${uid}-q`).textContent = batch ? tn("Delete these {0} records? This cannot be undone.", batch.length) : t("Delete this feature? This cannot be undone.");
      // Set here rather than written in the markup: a field that cannot be changed is still read, and a list is shut.
      for (const el of fieldsBox.querySelectorAll("[data-ro]")) {
        if (el.tagName === "SELECT") el.disabled = true; else el.readOnly = true;
        el.setAttribute("aria-readonly", "true");
      }
      wrap.querySelector(".xbEditDel").hidden = isNew || !r.delete;
      save.hidden = !isNew && !(r.update && (r.attributes || r.geometry));
      home.hidden = true; drawBox.hidden = true; form.hidden = false;
      current.visible = null;
      formNow();
      if (batch) { attBox.hidden = true; relBox.hidden = true; } else { attachments(); related(); }
      // Copy, split and merge (step 53), as the widget offers them and the layer allows.
      const lineOrArea = ["LineString", "Polygon"].includes(r.type);
      const caps = X.editCapabilities(r.info);
      const copyBtn = wrap.querySelector('[data-ed="copy"]'), splitBtn = wrap.querySelector('[data-ed="split"]'), mergeBtn = wrap.querySelector('[data-ed="merge"]');
      copyBtn.hidden = !o.copyPaste || isNew || attrMode || !r.type;
      copyBtn.textContent = batch ? tn("Copy these {0}", batch.length) : t("Copy");
      splitBtn.hidden = !o.split || isNew || !!batch || attrMode || !lineOrArea || !(r.update && r.geometry && caps.add);
      mergeBtn.hidden = !o.merge || !batch || attrMode || !lineOrArea || !(r.update && r.geometry && r.delete);
      mergeBtn.textContent = batch ? tn("Merge these {0} into one", batch.length) : "";
      wrap.querySelector(".xbEditTools").hidden = copyBtn.hidden && splitBtn.hidden && mergeBtn.hidden;
      wrap.querySelector(".xbEditMergeSure").hidden = true;
      say(isNew ? t("Fill in the new feature, then choose Save.") : batch ? t("Fill in what all of them should have, then choose Save.") : "");
      title.focus();
    };
    /** The shape moved whole by dragging, or its points shown to drag one by one (step 52). */
    const shapeMode = reshape => {
      if (!current || !current.canShape) return;
      if (modify) { ctx.map.removeInteraction(modify); modify = null; }
      current.reshaping = reshape;
      sketch.changed();
      if (reshape) {
        modify = new ol.interaction.Modify({ source: sketch });
        modify.on("modifyend", () => { if (current) { current.moved = true; markVertex(); formNow(); say(t("The shape is changed. Save to keep it.")); } });
      } else {
        modify = new ol.interaction.Translate({ features: new ol.Collection([current.shape]) });
        modify.on("translateend", () => { if (current) { current.moved = true; formNow(); say(t("The shape is moved. Save to keep it.")); } });
      }
      ctx.map.addInteraction(modify);
      ctx.claimed = true;
      refreshSnap();
      const g = current.shape.getGeometry();
      wrap.querySelector('[data-ed="reshape"]').setAttribute("aria-pressed", String(reshape));
      // One point at a time by the keys, for a line or an area (step 30), while its points are shown.
      vat = null; vmarks.clear();
      wrap.querySelector(".xbEditVertex").hidden = !reshape || !["LineString", "Polygon"].includes(g.getType());
      const hint = wrap.querySelector(".xbEditShape");
      if (hint) { hint.textContent = reshape ? t("Drag the shape's points on the map to change it.") : t("Drag the shape on the map to move it, or choose Reshape to move its points."); hint.hidden = false; }
    };
    // ---- the shape's points by the keys
    const vertices = () => {
      const g = current && current.shape.getGeometry();
      if (!g) return [];
      return g.getType() === "Polygon" ? (g.getCoordinates()[0] || []).slice(0, -1) : g.getType() === "LineString" ? g.getCoordinates() : [];
    };
    const markVertex = () => {
      vmarks.clear();
      const v = vertices();
      if (vat === null || !v.length) return;
      vat = Math.min(vat, v.length - 1);
      vmarks.addFeature(new ol.Feature(new ol.geom.Point(v[vat])));
    };
    const stepVertex = d => {
      const v = vertices();
      if (!v.length) return;
      vat = vat === null ? (d > 0 ? 0 : v.length - 1) : (vat + d + v.length) % v.length;
      markVertex();
      view.animate({ center: v[vat], duration: 200 });
      wrap.querySelector('[data-ed="vmove"]').disabled = false;
      const text = t("Point {0} of {1} is chosen; the map is centred on it.", vat + 1, v.length);
      wrap.querySelector(".xbEditVertexSays").textContent = text;
      say(text);
    };
    const moveVertex = () => {
      const g = current && current.shape.getGeometry();
      if (!g || vat === null) return;
      const c = view.getCenter();
      if (g.getType() === "LineString") { const cs = g.getCoordinates(); cs[vat] = c; g.setCoordinates(cs); }
      else {
        const rings = g.getCoordinates(), ring = rings[0];
        ring[vat] = c;
        if (vat === 0) ring[ring.length - 1] = c;
        g.setCoordinates(rings);
      }
      current.moved = true;
      markVertex();
      formNow();
      say(t("Point {0} is moved to the map's centre. Save to keep it.", vat + 1));
    };
    // ---- the feature's attachments (where the layer has them) and its related records (where the widget shows them)
    const attBox = form.querySelector(".xbEditAtt"), attList = form.querySelector(".xbEditAttList"), attIn = form.querySelector(".xbEditAttIn");
    const sizeText = n => n >= 1048576 ? tn("{0} MB", (n / 1048576).toLocaleString(lang, { maximumFractionDigits: 1 })) : tn("{0} KB", Math.max(1, Math.round(n / 1024)).toLocaleString(lang));
    const attachments = async () => {
      const c = current;
      attBox.hidden = !(c && c.r.info.hasAttachments && (c.isNew || c.r.update));
      if (attBox.hidden) return;
      attBox.querySelector('[data-ed="attadd"]').hidden = !c.isNew && c.fixed;
      if (c.isNew) {
        attList.innerHTML = c.queued.length ? c.queued.map((f, i) => `<li><span translate="no" dir="auto">${h(f.name)}</span> <span class="xbHint">${h(sizeText(f.size))}</span>`
          + ` <button type="button" data-ed="attdrop" data-i="${i}">${h(t("Remove"))}</button></li>`).join("") : `<li class="xbHint">${h(t("No file is attached yet. Files are attached when the feature is saved."))}</li>`;
        return;
      }
      attList.innerHTML = `<li class="xbHint">${h(t("Loading…"))}</li>`;
      let infos = [];
      try { infos = ((await Dash.api(`${c.r.url}/${encodeURIComponent(c.oid)}/attachments`, { f: "json" })) || {}).attachmentInfos || []; }
      catch (err) { if (current === c) attList.innerHTML = `<li class="xbHint">${h(t("The attachments could not be read: {0}", err.message || ""))}</li>`; return; }
      if (current !== c) return;
      attList.innerHTML = infos.length ? infos.map(a => `<li data-att="${h(String(a.id))}"><button type="button" class="xbLinkish" data-ed="attget" data-att="${h(String(a.id))}" data-name="${h(a.name || "")}"><span translate="no" dir="auto">${h(a.name || String(a.id))}</span></button>`
        + ` <span class="xbHint">${h(sizeText(Number(a.size) || 0))}</span>${c.fixed ? "" : ` <button type="button" class="xbEditDel" data-ed="attdel" data-att="${h(String(a.id))}" data-name="${h(a.name || "")}">${h(t("Delete"))}</button>`}</li>`).join("")
        : `<li class="xbHint">${h(t("No file is attached."))}</li>`;
    };
    const attachTo = async (r, oid, files) => {
      const failed = [];
      for (const file of files) {
        const body = new FormData();
        body.append("attachment", file, file.name);
        body.append("f", "json");
        try {
          const answer = await Dash.api(`${r.url}/${encodeURIComponent(oid)}/addAttachment`, body);
          if (!answer || !answer.addAttachmentResult || answer.addAttachmentResult.success === false) failed.push(file.name);
        } catch { failed.push(file.name); }
      }
      return failed;
    };
    attIn.addEventListener("change", async () => {
      const files = [...(attIn.files || [])];
      attIn.value = "";
      if (!files.length || !current) return;
      if (current.isNew) { current.queued.push(...files); attachments(); say(t("Files to attach when the feature is saved: {0}.", current.queued.length)); return; }
      say(t("Attaching…"));
      const c = current, failed = await attachTo(c.r, c.oid, files);
      if (current !== c) return;
      await attachments();
      say(failed.length ? t("Not attached: {0}.", joinNames(failed)) : files.length === 1 ? t("“{0}” is attached.", files[0].name) : t("Files attached: {0}.", files.length));
      attBox.querySelector('[data-ed="attadd"]').focus();
    });
    const relBox = form.querySelector(".xbEditRel");
    const relCtx = new Map();
    /** A related record added, changed or deleted, in a small form inside its relationship (step 52). */
    const relAct = async b => {
      const c = current, k = relCtx.get(Number(b.dataset.ri));
      if (!k) return;
      const li = b.closest("li");
      // Its relationship is open while its records are acted on.
      if (k.d) k.d.open = true;
      const oidF = k.table.objectIdField || "objectid";
      if (b.dataset.rel === "del") {
        if (li.querySelector(".xbEditAttSure")) return;
        const q = document.createElement("span");
        q.className = "xbEditAttSure";
        q.innerHTML = `<span>${h(t("Delete this related record? This cannot be undone."))}</span> <button type="button" class="xbEditYes" data-rel="yes" data-ri="${b.dataset.ri}" data-oid="${h(b.dataset.oid)}">${h(t("Delete it"))}</button><button type="button" data-rel="no" data-ri="${b.dataset.ri}">${h(t("Keep it"))}</button>`;
        li.appendChild(q);
        q.querySelector('[data-rel="no"]').focus();
        return;
      }
      if (b.dataset.rel === "no") { const del = li.querySelector('[data-rel="del"]'); li.querySelector(".xbEditAttSure")?.remove(); del?.focus(); return; }
      if (b.dataset.rel === "yes") {
        try {
          const answer = await Dash.api(`${k.tableUrl}/applyEdits`, { f: "json", deletes: String(b.dataset.oid) }, { method: "POST" });
          const res = ((answer || {}).deleteResults || [])[0];
          if (!res || res.success === false) throw new Error(((res || {}).error || {}).description || "");
          await related();
          say(t("The related record is deleted."));
          relBox.querySelectorAll("details")[Number(b.dataset.ri)]?.querySelector("summary")?.focus();
        } catch (err) { say(t("Not deleted."), err.message || ""); }
        return;
      }
      if (b.dataset.rel === "cancel") { const f = b.closest(".xbEditRelForm"); const from = f && f.xbFrom; f?.remove(); from?.focus(); return; }
      if (b.dataset.rel === "save") {
        const f = b.closest(".xbEditRelForm");
        const fields = f.xbFields, rec = f.xbRec;
        const vals = {};
        let first = null;
        fields.forEach((fd, i) => {
          const el = f.querySelector(`[data-rf="${i}"]`), err = f.querySelector(`[data-rfe="${i}"]`);
          const got = X.readFieldValue(fd, el.value, document.documentElement.lang);
          if (got.error) { err.textContent = t(got.error, ...got.args.map(a => Number(a).toLocaleString(lang))); err.hidden = false; el.setAttribute("aria-invalid", "true"); first = first || el; return; }
          err.hidden = true; el.removeAttribute("aria-invalid");
          const was = rec ? valueOf(rec, fd.name) : null;
          if (rec ? got.value !== (was ?? null) : got.value !== null) vals[fd.name] = got.value;
        });
        if (first) { say(t("Not saved. Correct the fields that say what is wrong.")); first.focus(); return; }
        if (rec && !Object.keys(vals).length) { say(t("Nothing has changed.")); return; }
        const edit = rec ? { updates: JSON.stringify([{ attributes: { [oidF]: numId(recordId(rec, oidF)), ...vals } }]) }
          : { adds: JSON.stringify([{ attributes: { ...vals, [k.fk]: k.pkv } }]) };
        try {
          const answer = await Dash.api(`${k.tableUrl}/applyEdits`, { f: "json", ...edit }, { method: "POST" });
          const res = ((answer || {})[rec ? "updateResults" : "addResults"] || [])[0];
          if (!res || res.success === false) throw new Error(((res || {}).error || {}).description || "");
          await related();
          say(rec ? t("The related record is saved.") : t("The related record is added."));
          relBox.querySelectorAll("details")[Number(b.dataset.ri)]?.querySelector("summary")?.focus();
        } catch (err) { say(t("Not saved."), err.message || ""); }
        return;
      }
      // Add or change: the table's editable fields, but the key that links it.
      if (c.r !== undefined) relBox.querySelector(".xbEditRelForm")?.remove();
      const fields = X.editableFields(k.table, [], []).filter(fd => String(fd.name).toLowerCase() !== String(k.fk || "").toLowerCase());
      const rec = b.dataset.rel === "chg" ? ((k.recs.find(x => recordId(x.attributes, oidF) === b.dataset.oid) || {}).attributes || null) : null;
      const f = document.createElement("div");
      f.className = "xbEditRelForm";
      f.setAttribute("role", "group");
      const rid = `${uid}-rf${b.dataset.ri}`;
      f.setAttribute("aria-labelledby", `${rid}-h`);
      f.innerHTML = `<h5 class="xbEditH4" id="${rid}-h" tabindex="-1">${h(rec ? t("Change a related record") : t("New related record"))}</h5>` + fields.map((fd, i) => {
        const v = rec ? X.fieldText(fd, valueOf(rec, fd.name)) : X.fieldText(fd, fd.initial);
        const id = `${rid}-${i}`;
        const control = fd.kind === "coded" ? `<select id="${id}" data-rf="${i}"><option value="">${h(t("No value"))}</option>${fd.codes.map(cd => `<option value="${h(String(cd.code))}"${String(cd.code) === v ? " selected" : ""} translate="no">${h(cd.name)}</option>`).join("")}</select>`
          : fd.type === "date" ? `<input type="date" id="${id}" data-rf="${i}" value="${h(v)}">`
          : `<input type="text" id="${id}" data-rf="${i}" value="${h(v)}"${fd.type === "text" ? ' dir="auto"' : ' inputmode="decimal"'}>`;
        return `<div class="xbEditField"><label for="${id}"><bdi translate="no">${h(fd.alias)}</bdi>${fd.required ? ` <span class="xbEditReq">${h(t("Required"))}</span>` : ""}</label>${control}<p class="xbFieldError" data-rfe="${i}" hidden></p></div>`;
      }).join("") + `<p class="xbEditActs"><button type="button" data-rel="save" data-ri="${b.dataset.ri}">${h(t("Save"))}</button><button type="button" data-rel="cancel" data-ri="${b.dataset.ri}">${h(t("Cancel"))}</button></p>`;
      f.xbFields = fields; f.xbRec = rec; f.xbFrom = b;
      li.after(f);
      f.querySelector("h5").focus();
    };
    const related = async () => {
      const c = current;
      const rels = c && !c.isNew && o.related && Array.isArray(c.r.info.relationships) ? c.r.info.relationships.filter(x => x && x.id !== undefined) : [];
      relBox.hidden = !rels.length;
      relBox.innerHTML = rels.length ? `<h4 class="xbEditH4">${h(t("Related records"))}</h4>` : "";
      for (const rel of rels) {
        const d = document.createElement("details");
        d.className = "xbEditRelOne";
        d.innerHTML = `<summary><bdi translate="no">${h(rel.name || tn("Related records"))}</bdi> <span class="xbEditRelN"></span></summary><ul class="xbEditRelList"></ul>`;
        relBox.appendChild(d);
        try {
          const tableUrl = `${String(c.r.url).replace(/\/\d+\/?$/, "")}/${rel.relatedTableId}`;
          const [table, body] = await Promise.all([Dash.layerInfoOf(tableUrl).catch(() => ({})),
            Dash.api(`${c.r.url}/queryRelatedRecords`, { objectIds: String(c.oid), relationshipId: String(rel.id), outFields: "*", returnGeometry: "false", f: "json" })]);
          if (current !== c) return;
          const recs = ((((body || {}).relatedRecordGroups || [])[0] || {}).relatedRecords) || [];
          d.querySelector(".xbEditRelN").textContent = `(${recs.length.toLocaleString(lang)})`;
          const df = table && table.displayField;
          // Added to, changed and deleted where the related table lets this reader (step 52), the new record linked by the
          // relationship's key.
          const caps = X.editCapabilities(table || {});
          const layerId = String(c.r.info.id ?? String(c.r.url).replace(/\/+$/, "").split("/").pop());
          const back = (Array.isArray(table && table.relationships) ? table.relationships : []).find(x => x && String(x.relatedTableId) === layerId);
          const fk = back && back.keyField, pkv = rel.keyField ? valueOf(c.attrs, rel.keyField) : null;
          const ri = rels.indexOf(rel);
          relCtx.set(ri, { tableUrl, table: table || {}, fk, pkv, recs, d, caps, title: rel.name || t("Related records") });
          const oidF = (table && table.objectIdField) || "objectid";
          d.querySelector(".xbEditRelList").innerHTML = (recs.length ? recs.slice(0, 50).map(x => {
            const a = x.attributes || {};
            const label = df && a[df] != null && a[df] !== "" ? a[df] : Object.entries(a).filter(([k, v]) => v != null && v !== "" && !/^(objectid|globalid|parentglobalid)$/i.test(k)).slice(0, 2).map(([, v]) => v).join(" · ");
            const id = recordId(a, oidF);
            const acts = !c.fixed && id ? (caps.update ? ` <button type="button" class="xbEditRelBtn" data-rel="chg" data-ri="${ri}" data-oid="${h(id)}">${h(t("Change"))}</button>` : "")
              + (caps.delete ? ` <button type="button" class="xbEditRelBtn" data-rel="del" data-ri="${ri}" data-oid="${h(id)}">${h(t("Delete"))}</button>` : "") : "";
            return `<li><span translate="no" dir="auto">${h(String(label || "—"))}</span>${acts}</li>`;
          }).join("") : `<li class="xbHint">${h(t("None."))}</li>`)
            + (!c.fixed && caps.add && fk && pkv !== null && pkv !== undefined && pkv !== "" ? `<li><button type="button" class="xbEditRelBtn" data-rel="add" data-ri="${ri}">${h(t("Add a related record"))}</button></li>` : "");
        } catch (err) {
          if (current !== c) return;
          d.querySelector(".xbEditRelList").innerHTML = `<li class="xbHint">${h(t("The related records could not be read: {0}", err.message || ""))}</li>`;
        }
      }
    };
    // ---- the web map's form, evaluated as it is filled in (form-info.js): what is shown, required and editable, and
    // the values it calculates or clears.
    const setRo = (el, on) => {
      if (el.tagName === "SELECT") el.disabled = on; else el.readOnly = on;
      if (on) el.setAttribute("aria-readonly", "true"); else el.removeAttribute("aria-readonly");
    };
    const formNow = () => {
      if (!current || !current.r.form) return;
      const { r } = current;
      const values = {};
      for (const f of Array.isArray(r.info.fields) ? r.info.fields : []) if (f && f.name) values[f.name] = valueOf(current.attrs, f.name);
      r.fields.forEach((f, i) => {
        const el = form.querySelector(`#${uid}-f${i}`);
        if (!el) return;
        const got = X.readFieldValue({ ...f, required: false }, el.value, document.documentElement.lang);
        if (!got.error) values[f.name] = got.value;
      });
      let res;
      try {
        res = window.GraticulaFormInfo.evaluate(r.form, { fields: r.info.fields || [], values, original: current.isNew ? null : current.attrs,
          editType: current.isNew ? "INSERT" : "UPDATE", geometry: current.shape ? shapeOf() : null, layer: r.info, previousVisible: current.visible });
      } catch { return; }
      current.visible = res.visible;
      current.values = res.values;
      current.calculated = new Set([...res.calculated, ...res.cleared]);
      current.states = new Map(res.elements.map(s => [s.key, s]));
      for (const box of fieldsBox.querySelectorAll("[data-key]")) {
        const s = current.states.get(box.dataset.key);
        if (!s) continue;
        box.hidden = !s.visible;
        if (s.type === "text") {
          const text = String(s.text || "");
          if (box.hasAttribute("data-md")) box.innerHTML = window.GraticulaFormInfo.markdownHtml(text); else box.textContent = text;
        } else if (s.type === "field" && s.field) {
          const i = r.fields.findIndex(f => f.name === s.field.name);
          const el = i < 0 ? null : form.querySelector(`#${uid}-f${i}`);
          if (!el) continue;
          setRo(el, current.fixed || r.fields[i].readOnly || !s.editable);
          const required = !!s.required && s.visible;
          if (required) el.setAttribute("aria-required", "true"); else el.removeAttribute("aria-required");
          const badge = box.querySelector(".xbEditReq");
          if (badge) badge.hidden = !required;
          // A calculated field says so, beside its hint (ux review of step 9).
          const calc = box.querySelector(".xbEditCalc");
          if (calc) calc.hidden = !(typeof s.element.valueExpression === "string" && !s.editable);
          describe(el);
          if (current.calculated.has(s.field.name)) {
            const v = X.fieldText(r.fields[i], res.values[s.field.name]);
            if (el.value !== v) {
              if (el.tagName === "SELECT" && v && ![...el.options].some(o => o.value === v)) el.add(new Option(v, v));
              el.value = v;
            }
          }
        }
      }
      // A group whose every element is hidden is hidden too, as the web map's form does.
      for (const g of fieldsBox.querySelectorAll("details.xbEditGroup")) g.hidden = ![...g.querySelectorAll(":scope > [data-key]")].some(c => !c.hidden);
    };
    // What describes a field: its hint, that it is calculated, and its error, whichever are shown.
    const describe = el => {
      const ids = [el.dataset.hint, `${el.id}-c`, `${el.id}-e`].filter(x => x && form.querySelector(`#${x}`) && !form.querySelector(`#${x}`).hidden);
      if (ids.length) el.setAttribute("aria-describedby", ids.join(" ")); else el.removeAttribute("aria-describedby");
    };
    // A field corrected after a refused Save loses its error as soon as it is right, not at the next Save.
    fieldsBox.addEventListener("input", e => {
      const el = e.target.closest("[aria-invalid=true]");
      if (!el || !current) return;
      const i = Number(String(el.id).split("-f").pop());
      const f = current.r.fields[i];
      const s = current.states ? [...current.states.values()].find(x => x.type === "field" && x.field && x.field.name === f.name) : null;
      if (!f || X.readFieldValue(s ? { ...f, required: !!s.required } : f, el.value, document.documentElement.lang).error) return;
      el.removeAttribute("aria-invalid");
      form.querySelector(`#${el.id}-e`).hidden = true;
      describe(el);
      if (!form.querySelector("[aria-invalid=true]")) say("");
    });
    fieldsBox.addEventListener("input", () => formNow());
    fieldsBox.addEventListener("change", () => formNow());
    const reading = () => {
      const changed = {};
      let first = null;
      formNow();
      const byName = new Map(current.states ? [...current.states.values()].filter(s => s.type === "field" && s.field).map(s => [s.field.name, s]) : []);
      current.r.fields.forEach((f, i) => {
        const el = form.querySelector(`#${uid}-f${i}`), err = form.querySelector(`#${uid}-f${i}-e`);
        if (!el || el.readOnly || el.disabled) return;
        const s = byName.get(f.name);
        // A field the form hides is not read, and one it makes required is, while it is shown.
        if (s && !s.visible) return;
        const got = X.readFieldValue(current.batch ? { ...f, required: false } : s ? { ...f, required: !!s.required } : f, el.value, document.documentElement.lang);
        const hint = el.dataset.hint || "";
        if (got.error) {
          err.textContent = t(got.error, ...got.args.map(a => Number(a).toLocaleString(lang)));
          err.hidden = false;
          el.setAttribute("aria-invalid", "true");
          describe(el);
          first = first || el;
          return;
        }
        err.hidden = true;
        el.removeAttribute("aria-invalid");
        describe(el);
        const was = valueOf(current.attrs, f.name);
        if (current.isNew ? got.value !== null : got.value !== (was ?? null)) changed[f.name] = got.value;
      });
      // What the form calculated or cleared goes with the rest, though its control is not typed in.
      for (const name of current.calculated || []) {
        const v = current.values[name] ?? null, was = valueOf(current.attrs, name);
        if (current.isNew ? v !== null : v !== (was ?? null)) changed[name] = v;
      }
      if (first) first.closest("details")?.setAttribute("open", "");
      return { changed, first };
    };
    const shapeOf = () => {
      const esri = ESRI_JSON.writeGeometryObject(current.shape.getGeometry(), { featureProjection: "EPSG:3857", dataProjection: "EPSG:3857" });
      esri.spatialReference = { wkid: 102100, latestWkid: 3857 };
      return esri;
    };
    const settle = async (sentences, r0) => {
      const back = close();
      if (typeof Dash.refreshLayer === "function") await Dash.refreshLayer(r0.url); else await ctx.refilter();
      if (r0.drawn && r0.drawn.added) await refreshAdded(r0);
      drawSel();
      say(...[].concat(sentences));
      (back && back.isConnected && !back.closest("[hidden]") ? back : pick.closest("[hidden]") ? addList.querySelector("button") : pick)?.focus();
    };
    form.addEventListener("keydown", e => {
      const rf = e.target.closest(".xbEditRelForm");
      if (rf && e.key === "Enter" && e.target.tagName === "INPUT") { e.preventDefault(); rf.querySelector('[data-rel="save"]').click(); }
    });
    form.addEventListener("submit", async e => {
      e.preventDefault();
      if (!current || saving) return;
      const { changed, first } = reading();
      if (first) { say(t("Not saved. Correct the fields that say what is wrong.")); first.focus(); return; }
      const { r, isNew } = current;
      if (!isNew && !Object.keys(changed).length && !current.moved) { say(t("Nothing has changed.")); return; }
      if (current.batch) {
        const ids = current.batch;
        saving = true;
        say(t("Saving…"));
        try {
          const answer = await Dash.api(`${r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true",
            updates: JSON.stringify(ids.map(id => ({ attributes: { [r.oidField]: numId(id), ...changed } }))) }, { method: "POST" });
          const results = (answer || {}).updateResults || [];
          const bad = results.filter(x => !x || x.success === false);
          if (!results.length || bad.length) { say(t("Not saved."), ((bad[0] || {}).error || {}).description || ""); return; }
          await settle(tn("{0} records are saved.", results.length), r);
        } catch (err) { say(t("Not saved."), err.message || ""); }
        finally { saving = false; }
        return;
      }
      // A template's attributes with no field on the form go with the new feature too.
      const extra = {};
      if (isNew && current.tpl) {
        const names = new Set(r.fields.map(f => String(f.name).toLowerCase()));
        for (const [k, v] of Object.entries(current.tpl.attributes || {})) if (!names.has(k.toLowerCase()) && v !== null && v !== undefined) extra[k] = v;
      }
      const queued = current.queued || [];
      const edit = isNew ? { adds: JSON.stringify([{ geometry: shapeOf(), attributes: { ...extra, ...changed } }]) }
        : { updates: JSON.stringify([{ attributes: { [r.oidField]: current.oid, ...changed }, ...(current.moved ? { geometry: shapeOf() } : {}) }]) };
      saving = true;
      save.setAttribute("aria-disabled", "true");
      say(t("Saving…"));
      try {
        const answer = await Dash.api(`${r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true", ...edit }, { method: "POST" });
        const result = ((answer || {})[isNew ? "addResults" : "updateResults"] || [])[0];
        if (!result || result.success === false) { say(t("Not saved."), ((result || {}).error || {}).description || ""); return; }
        // The files chosen for a new feature are attached once it has its number.
        const failed = isNew && queued.length && result.objectId !== undefined ? await attachTo(r, result.objectId, queued) : [];
        await settle([isNew ? t("The feature is added to {0}.", iso(r.title)) : t("The feature is saved."),
          isNew && queued.length ? (failed.length ? t("Not attached: {0}.", joinNames(failed)) : t("Files attached: {0}.", queued.length)) : ""], r);
      } catch (err) {
        say(t("Not saved."), err.status === 403 || err.status === 498 || err.status === 499 ? t("You may not have access to it.") : err.message || "");
      } finally {
        saving = false;
        save.removeAttribute("aria-disabled");
      }
    });
    const remove = async () => {
      if (!current || saving) return;
      const { r, oid, batch } = current;
      saving = true;
      say(t("Deleting…"));
      try {
        const answer = await Dash.api(`${r.url}/applyEdits`, { f: "json", rollbackOnFailure: "true", deletes: batch ? batch.join(",") : String(oid) }, { method: "POST" });
        const results = (answer || {}).deleteResults || [];
        const result = batch ? (results.length === batch.length && results.every(x => x && x.success !== false) ? results[0] : results.find(x => !x || x.success === false) || null) : results[0];
        if (!result || result.success === false) { sure.hidden = true; say(t("Not deleted."), ((result || {}).error || {}).description || ""); wrap.querySelector(".xbEditDel").focus(); return; }
        await settle(batch ? tn("{0} records are deleted.", batch.length) : t("The feature is deleted."), r);
      } catch (err) {
        sure.hidden = true;
        say(t("Not deleted."), err.message || "");
        wrap.querySelector(".xbEditDel").focus();
      } finally {
        saving = false;
      }
    };

    target.addEventListener("keydown", e => {
      if (e.target.closest("button, a, input, select, textarea")) return;
      if (drawing) {
        if (e.key === "Escape") { e.preventDefault(); cancelDraw(); }
        else if (e.keyCode === 8) { e.preventDefault(); back(); }
        else if (e.key === "Enter") { e.preventDefault(); if (e.shiftKey && drawing.r.type !== "Point") draw.finishDrawing(); else place(); }
      } else if (picking) {
        if (e.key === "Escape") { e.preventDefault(); stopPick(); say(t("Choosing a feature is stopped.")); pick.focus(); }
        else if (e.key === "Enter") { e.preventDefault(); chooseAt(ctx.map.getPixelFromCoordinate(view.getCenter())); }
      }
    });
    wrap.addEventListener("keydown", e => {
      if (e.key !== "Escape" || e.target.closest("select")) return;
      if (drawing) { e.preventDefault(); cancelDraw(); }
      else if (picking) { e.preventDefault(); stopPick(); say(t("Choosing a feature is stopped.")); pick.focus(); }
      else if (!sure.hidden) { e.preventDefault(); sure.hidden = true; say(""); wrap.querySelector(".xbEditDel").focus(); }
      else {
        const ask = e.target.closest("li")?.querySelector(".xbEditAttSure");
        if (ask) { e.preventDefault(); const li = ask.closest("li"); ask.remove(); li.querySelector('[data-ed="attdel"]')?.focus(); }
      }
    });
    wrap.addEventListener("click", async e => {
      const b = e.target.closest("button");
      if (!b || !wrap.contains(b)) return;
      if (b.dataset.add !== undefined) { const r = ready[Number(b.dataset.add)]; startDraw(r, b, r.templates[Number(b.dataset.tpl) || 0]); return; }
      const act = b.dataset.ed;
      if (act === "vprev" || act === "vnext") { stepVertex(act === "vnext" ? 1 : -1); return; }
      if (act === "vmove") { moveVertex(); return; }
      if (act === "attadd") { attIn.click(); return; }
      if (act === "attdrop" && current) { current.queued.splice(Number(b.dataset.i), 1); attachments(); say(t("Files to attach when the feature is saved: {0}.", current.queued.length)); attBox.querySelector('[data-ed="attadd"]').focus(); return; }
      if (act === "attget" && current) {
        const c = current;
        Dash.api(`${c.r.url}/${encodeURIComponent(c.oid)}/attachments/${encodeURIComponent(b.dataset.att)}`, null, { blob: true }).then(blob => {
          const a = document.createElement("a");
          a.href = URL.createObjectURL(blob); a.download = b.dataset.name || "attachment";
          document.body.appendChild(a); a.click(); a.remove();
          setTimeout(() => URL.revokeObjectURL(a.href), 1000);
        }).catch(err => say(t("The file could not be downloaded: {0}", err.message || "")));
        return;
      }
      if (act === "attdel" && current) {
        // Asked first, beside the file, as deleting the feature is.
        const li = b.closest("li");
        if (li.querySelector(".xbEditAttSure")) return;
        const q = document.createElement("span");
        q.className = "xbEditAttSure";
        q.innerHTML = `<span id="${uid}-aq${h(b.dataset.att)}">${h(t("Delete “{0}”? This cannot be undone.", b.dataset.name || ""))}</span> <button type="button" class="xbEditYes" data-ed="attyes" data-att="${h(b.dataset.att)}" data-name="${h(b.dataset.name || "")}" aria-describedby="${uid}-aq${h(b.dataset.att)}">${h(t("Delete it"))}</button> <button type="button" data-ed="attno" aria-describedby="${uid}-aq${h(b.dataset.att)}">${h(t("Keep it"))}</button>`;
        li.appendChild(q);
        q.querySelector('[data-ed="attno"]').focus();
        return;
      }
      if (act === "attno") { const li = b.closest("li"); li.querySelector(".xbEditAttSure")?.remove(); li.querySelector('[data-ed="attdel"]')?.focus(); return; }
      if (act === "attyes" && current) {
        const c = current, name = b.dataset.name;
        try {
          const answer = await Dash.api(`${c.r.url}/${encodeURIComponent(c.oid)}/deleteAttachments`, { f: "json", attachmentIds: b.dataset.att }, { method: "POST" });
          const res = ((answer || {}).deleteAttachmentResults || [])[0];
          if (res && res.success === false) throw new Error(((res.error || {}).description) || "");
          await attachments();
          say(t("“{0}” is deleted.", name));
        } catch (err) { say(t("Not deleted."), err.message || ""); }
        attBox.querySelector('[data-ed="attadd"]')?.focus();
        return;
      }
      if (act === "pick") {
        if (picking) { stopPick(); say(t("Choosing a feature is stopped.")); return; }
        b.setAttribute("aria-pressed", "true");
        target.style.cursor = "crosshair";
        cross.hidden = false;
        picking = ev => chooseAt(ev.pixel);
        ctx.claimed = true;
        ctx.map.on("singleclick", picking);
        wrap.querySelector('[data-ed="under"]').hidden = false;
        say(t("Click a feature on the map, or pan the map until it is under the centre and press Enter on the map."));
        showMap();
      } else if (act === "under") { if (picking) chooseAt(ctx.map.getPixelFromCoordinate(view.getCenter())); }
      else if (act === "back") back();
      else if (act === "place") place();
      else if (act === "finish") { if (draw) draw.finishDrawing(); }
      else if (act === "stop") cancelDraw();
      else if (act === "move" && current) {
        const g = current.shape.getGeometry(), c = view.getCenter(), m = ol.extent.getCenter(g.getExtent());
        g.translate(c[0] - m[0], c[1] - m[1]);
        current.moved = true;
        say(t("The shape is moved to the map's centre. Save to keep it."));
      } else if (act === "cancel" && current) {
        const was = current;
        const { changed, first } = reading();
        const back = close();
        say(was.isNew ? t("Nothing was added.") : first || was.moved || Object.keys(changed).length ? t("Your changes are not saved.") : t("Nothing has changed."));
        (back && back.isConnected ? back : pick)?.focus();
      } else if (act === "delete") { sure.hidden = false; sure.querySelector('[data-ed="no"]').focus(); say(wrap.querySelector(`#${uid}-q`).textContent); says.classList.add("xbSr"); }
      else if (act === "reshape" && current) { shapeMode(!current.reshaping); say(current.reshaping ? t("The shape's points are shown: drag one to move it.") : t("Drag the shape to move it.")); }
      else if (act === "selone") openById(ready[Number(b.dataset.r)], b.dataset.oid, b);
      else if (act === "copy") copyNow();
      else if (act === "paste") pasteNow(b);
      else if (act === "split" && current) {
        const c = current;
        if (modify) { ctx.map.removeInteraction(modify); modify = null; }
        form.hidden = true;
        startDraw({ ...c.r, type: "LineString", split: c, templates: c.r.templates }, b);
      }
      else if (act === "merge" && current) {
        const box = wrap.querySelector(".xbEditMergeSure");
        box.querySelector(`#${uid}-mq`).textContent = tn("Merge these {0} features into one? The others are deleted. This cannot be undone.", current.batch.length);
        box.hidden = false;
        box.querySelector('[data-ed="mergeno"]').focus();
      }
      else if (act === "mergeno") { wrap.querySelector(".xbEditMergeSure").hidden = true; wrap.querySelector('[data-ed="merge"]').focus(); }
      else if (act === "mergeyes") mergeNow();
      else if (act === "batch") {
        const r = ready[Number(b.dataset.r)];
        const g = (await readSel()).find(x => x.r === r);
        if (!g || g.ids.length < 2) { drawSel(); return; }
        open(r, {}, new ol.geom.Point([0, 0]), false, null, b, null, g.ids);
      }
      else if (b.dataset.rel !== undefined && current) relAct(b);
      else if (act === "no") { sure.hidden = true; say(""); wrap.querySelector(".xbEditDel").focus(); }
      else if (act === "yes") remove();
    });
  }

  DRAW["arcgis/directions"] = (w, frame) => {
    if (isScene(firstMapOf(w))) return sceneWidget("directions", w, frame);
    const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0];
    if (!mapId || !state.dash || !state.dash.drawn.has(mapId)) return box(frame, w, "arcgis/directions");
    const o = X.directionsOptions(w, state.raw);
    const uid = `xbDir${++directionsCount}`;
    const wrap = document.createElement("div");
    wrap.className = "xbDir";
    moreBelow(wrap);
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Directions"));
    wrap.innerHTML = `<form class="xbDirForm" novalidate hidden><ol class="xbDirStops"></ol>
        <p class="xbHint" id="${uid}-h">${directionsHint(o)}</p>
        <p class="xbDirBy"><label for="${uid}-by">${h(t("Route by"))}</label> <select id="${uid}-by" class="xbDirByIn"><option value="TravelTime">${h(t("Time (fastest)"))}</option><option value="Kilometers">${h(t("Distance (shortest)"))}</option></select></p>
        <p class="xbDirActs"><button type="button" data-dir="add">${h(t("Add a stop"))}</button><button type="button" data-dir="reverse">${h(t("Reverse the stops"))}</button>
        <button type="submit" class="xbDirGo">${h(t("Get directions"))}</button></p></form>
      <p class="xbDirSays" role="status" aria-live="polite"></p>
      <div class="xbDirOut" hidden><p class="xbDirPrintStops" translate="no" dir="auto"></p><p class="xbDirSum"></p><p class="xbDirNotes xbHint" hidden></p><h3 class="xbDirHead" tabindex="-1">${h(t("Steps"))}</h3><ol class="xbDirSteps"></ol>
        <p class="xbDirOutActs"><button type="button" data-dir="print">${h(t("Print the directions"))}</button><button type="button" data-dir="clear">${h(t("Clear the route"))}</button></p></div>`;
    frame.appendChild(wrap);
    whenMap(mapId).then(async ok => {
      const ctx = ok ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.querySelector(".xbDirSays").textContent = t("The map this widget follows is not drawn here."); return; }
      directionsTool(o, ctx, wrap, uid, w.id);
    });
  };
  let directionsCount = 0;
  /** The organisation's route service, asked for once per page. */
  let routeHelper = null;
  /** The organisation's helper services, asked for once per page: the route and the geocoders. */
  let portalHelpers = null;
  const helpersOf = async () => {
    if (portalHelpers === null) {
      try { const self = await Dash.api(`${location.origin}/sharing/rest/portals/self`, { f: "json" }); portalHelpers = self.helperServices || {}; }
      catch { portalHelpers = {}; }
    }
    return portalHelpers;
  };

  /**
   * What a Directions' stop field takes, as markup: the author's hint where there is one, then the coordinate it
   * always reads; else where the widget looks a stop up — an address with a geocoder, the names of its layers, or
   * what is drawn on the map (§5.35 step 14).
   */
  function directionsHint(o) {
    if (o.hint) return `<span class="xbDirHintOwn" translate="no" dir="auto">${h(o.hint)}</span> ${h(t("Or a coordinate, such as 39.92, 32.85."))}`;
    if (o.sources.some(s => s.kind === "geocoder")) return h(t("An address or a place, or a coordinate such as 39.92, 32.85."));
    const labels = o.sources.map(s => s.label).filter(Boolean);
    if (o.sources.length && labels.length) return `${h(t("A coordinate, such as 39.92, 32.85, or a name to look up in {0}.", "\u2068" + joinNames(labels) + "\u2069"))}`;
    return h(t("A coordinate, such as 39.92, 32.85, or the name of something on the map."));
  }

  /** Directions on one drawn map. */
  function directionsTool(o, ctx, wrap, uid, wid = "") {
    const form = wrap.querySelector(".xbDirForm"), list = wrap.querySelector(".xbDirStops"), says = wrap.querySelector(".xbDirSays");
    form.hidden = false;
    const out = wrap.querySelector(".xbDirOut"), stepsList = wrap.querySelector(".xbDirSteps"), go = wrap.querySelector(".xbDirGo");
    const lang = document.documentElement.lang || undefined;
    const view = ctx.map.getView(), proj = view.getProjection();
    let staleSaid = false;
    const showMap = () => {
      const el = ctx.map.getTargetElement(), box = el.getBoundingClientRect();
      if (innerWidth < 600 && (box.bottom < 48 || box.top > innerHeight - 48)) el.scrollIntoView({ block: "nearest" });
    };
    const say = (...sentences) => {
      if (staleSaid) { sentences.push(t("The route no longer matches the stops. Get directions again.")); staleSaid = false; }
      says.classList.remove("xbSr");
      says.replaceChildren(...sentences.filter(Boolean).filter((x, i, all) => all.indexOf(x) === i).flatMap((x, i) => {
        const sp = document.createElement("span");
        sp.textContent = x;
        return i ? [" ", sp] : [sp];
      }));
    };
    // Lengths as Near Me says them; metres and feet below a kilometre or a tenth of a mile.
    const lengthText = km => {
      const metres = km * 1000;
      const unit = o.imperial ? (metres < 160.9344 ? "feet" : "miles") : (metres < 1000 ? "meters" : "kilometers");
      const [symbol, size] = D.LENGTH_UNITS[unit] || D.LENGTH_UNITS.kilometers;
      return `${(metres / size).toLocaleString(lang, { maximumFractionDigits: unit === "meters" || unit === "feet" ? 0 : 1 })} ${symbol}`;
    };
    // The route's length and time, each a sentence of its own, so each is translated whole.
    const lengthSentence = km => t("It is {0} long.", lengthText(km));
    const timeSentence = minutes => {
      const m = Math.max(1, Math.round(minutes));
      if (m < 60) return m === 1 ? t("It takes about 1 minute.") : t("It takes about {0} minutes.", m.toLocaleString(lang));
      return t("It takes about {0} h {1} min.", Math.floor(m / 60).toLocaleString(lang), (m % 60).toLocaleString(lang));
    };

    const stopsLayer = new ol.source.Vector(), routeLayer = new ol.source.Vector();
    ctx.map.addLayer(new ol.layer.Vector({ source: routeLayer, zIndex: 70, style: f => f.get("step")
      ? new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#ffb000", width: 9 }) })
      : [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 8 }) }), new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#0b62a4", width: 5 }) })] }));
    ctx.map.addLayer(new ol.layer.Vector({ source: stopsLayer, zIndex: 73, style: f => new ol.style.Style({
      image: new ol.style.Circle({ radius: 10, fill: new ol.style.Fill({ color: "#0b62a4" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }),
      text: new ol.style.Text({ text: String(f.get("n")), fill: new ol.style.Fill({ color: "#fff" }), font: ["bold", "11px", "sans-serif"].join(" ") }) }) }));
    // The route and its stops listed among the map's layers, to be hidden and shown there (`showRuntimeLayers`, step 57).
    if (o.runtime) {
      const held = ctx.map.getLayers().getArray().filter(l => l instanceof ol.layer.Vector && (l.getSource() === routeLayer || l.getSource() === stopsLayer));
      const of = src => held.find(l => l.getSource() === src);
      ctx.listed = ctx.listed || [];
      ctx.listed.push({ title: t("Route"), getVisible: () => of(routeLayer).getVisible(), setVisible: v => of(routeLayer).setVisible(v) },
        { title: t("Stops"), getVisible: () => of(stopsLayer).getVisible(), setVisible: v => of(stopsLayer).setVisible(v) });
      document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
    }

    const blank = () => ({ text: "", point: null });
    const from = p => (p ? { text: p.name || X.coordinateFormats(p.y, p.x, "en").dd, point: p } : blank());
    let stops = [from(o.start), from(o.end)];
    const nameOf = i => (i === 0 ? t("From") : i === stops.length - 1 ? t("To") : t("Stop no. {0}", i + 1));
    /** A sentence about one stop, written whole for the start, the destination and a stop between. */
    const about = (i, start, destination, between) => (i === 0 ? t(start) : i === stops.length - 1 ? t(destination) : t(between, i + 1));

    const mark = () => {
      stopsLayer.clear();
      stops.forEach((s, i) => { if (s.point) { const f = new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat([s.point.x, s.point.y], proj))); f.set("n", i + 1); stopsLayer.addFeature(f); } });
    };
    const unsay = input => { input.removeAttribute("aria-invalid"); input.setAttribute("aria-describedby", `${uid}-h`); const e = input.closest("li").querySelector(".xbFieldError"); e.hidden = true; e.textContent = ""; };
    const refuse = (i, text) => {
      const li = list.children[i], input = li.querySelector("input"), e = li.querySelector(".xbFieldError");
      e.textContent = text; e.hidden = false;
      input.setAttribute("aria-invalid", "true");
      input.setAttribute("aria-describedby", [e.id, uid + "-h"].join(" "));
    };
    const draw = focusAt => {
      list.replaceChildren(...stops.map((s, i) => {
        const li = document.createElement("li");
        const id = `${uid}-s${i}`;
        li.innerHTML = `<label for="${id}" id="${id}-l"></label><span class="xbDirRow"><input id="${id}" type="text" dir="auto" autocomplete="off" aria-describedby="${uid}-h">
          <button type="button" data-dir="pick" aria-pressed="false"></button>${o.myLocation && i === 0 ? `<button type="button" data-dir="here"></button>` : ""}${stops.length > 2 ? `<button type="button" data-dir="remove"></button>` : ""}</span>
          <span class="xbFieldError" id="${id}-e" hidden></span><span class="xbDirChoices" hidden></span>`;
        li.querySelector("label").textContent = nameOf(i);
        const input = li.querySelector("input");
        input.value = s.text;
        input.dataset.i = String(i);
        input.addEventListener("input", () => {
          stops[i] = { text: input.value, point: null }; unsay(input); li.querySelector(".xbDirChoices").hidden = true; input.setAttribute("aria-expanded", "false"); mark();
          if (!out.hidden) { stale(); say(t("The route no longer matches the stops. Get directions again.")); }
          suggestSoon(i, input.value);
        });
        // Down from the field goes to its first suggestion.
        const choicesBox = li.querySelector(".xbDirChoices");
        choicesBox.id = `${id}-c`;
        input.setAttribute("role", "combobox");
        input.setAttribute("aria-autocomplete", "list");
        input.setAttribute("aria-controls", choicesBox.id);
        input.setAttribute("aria-expanded", "false");
        input.addEventListener("keydown", e => {
          if (e.key === "Escape" && !choicesBox.hidden) { e.preventDefault(); e.stopPropagation(); choicesBox.hidden = true; input.setAttribute("aria-expanded", "false"); return; }
          if (e.key !== "ArrowDown") return;
          const first = li.querySelector(".xbDirChoices:not([hidden]) .xbDirChoice");
          if (first) { e.preventDefault(); first.focus(); }
        });
        choicesBox.addEventListener("keydown", e => {
          const all = [...choicesBox.querySelectorAll(".xbDirChoice")], k = all.indexOf(document.activeElement);
          if (k < 0) return;
          if (e.key === "ArrowDown") { e.preventDefault(); all[Math.min(k + 1, all.length - 1)].focus(); }
          else if (e.key === "ArrowUp") { e.preventDefault(); (k ? all[k - 1] : input).focus(); }
          else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); choicesBox.hidden = true; input.setAttribute("aria-expanded", "false"); input.focus(); }
        });
        const pick = li.querySelector('[data-dir="pick"]');
        // The visible words are the name (WCAG 2.5.3); which stop it is, is said by the stop's own label.
        pick.textContent = t("Choose on map");
        pick.setAttribute("aria-describedby", `${id}-l`);
        const rm = li.querySelector('[data-dir="remove"]');
        if (rm) { rm.textContent = t("Remove"); rm.setAttribute("aria-describedby", `${id}-l`); }
        const here = li.querySelector('[data-dir="here"]');
        if (here) { here.textContent = t("Use my location"); here.setAttribute("aria-describedby", `${id}-l`); }
        return li;
      }));
      wrap.querySelector('[data-dir="add"]').disabled = stops.length >= 10;
      mark();
      if (focusAt !== undefined) list.children[Math.min(focusAt, stops.length - 1)].querySelector("input").focus();
    };
    draw();
    // Directions from, Directions to and Plan route from another widget's records (step 58): the route is asked for
    // once every stop has a place, as a stop chosen here does not ask, because the reader sent them to be routed.
    if (wid) directionSetters.set(wid, (how, places) => {
      stopPick();
      const ss = places.slice(0, 10).map(p => ({ text: p.name || X.coordinateFormats(p.y, p.x, "en").dd, point: p }));
      if (how === "from") stops[0] = ss[0];
      else if (how === "to") stops[stops.length - 1] = ss[0];
      else stops = ss.length > 1 ? ss : [ss[0], blank()];
      draw();
      stale();
      if (stops.every(s => s.point)) form.requestSubmit();
      else say(how === "to" ? t("The destination is set.") : t("The start is set."));
    });

    // ---- choosing a stop on the map, as Coordinate Conversion chooses a point: a click, or Enter on the map for its centre
    let picking = null;
    const stopPick = () => {
      if (picking) { ctx.map.un("singleclick", picking.handler); setTimeout(() => { if (!picking) ctx.claimed = false; }, 0); }
      for (const b of list.querySelectorAll('[data-dir="pick"]')) b.setAttribute("aria-pressed", "false");
      ctx.map.getTargetElement().style.cursor = "";
      const was = picking;
      picking = null;
      return was;
    };
    const chosen = (i, coordinate) => {
      const [x, y] = ol.proj.toLonLat(coordinate, proj);
      stops[i] = { text: X.coordinateFormats(y, x, "en").dd, point: { x, y, name: "" } };
      draw();
      const b = list.children[i].querySelector('[data-dir="pick"]');
      b.focus();
      stale();
      say(about(i, "The start is set on the map.", "The destination is set on the map.", "Stop no. {0} is set on the map."));
    };
    ctx.map.getTargetElement().addEventListener("keydown", e => {
      if (!picking || e.target.closest("button, a, input, select")) return;
      if (e.key === "Escape") { e.preventDefault(); const was = stopPick(); say(t("Choosing a point is stopped.")); list.children[was.i]?.querySelector('[data-dir="pick"]').focus(); }
      else if (e.key === "Enter") { e.preventDefault(); const was = stopPick(); chosen(was.i, view.getCenter()); }
    });
    wrap.addEventListener("keydown", e => { if (e.key === "Escape" && picking) { stopPick(); say(t("Choosing a point is stopped.")); } });

    // ---- a typed stop: a coordinate, else something drawn on the map whose text holds it
    const places = text => {
      const want = text.toLocaleLowerCase(lang);
      const hits = [];
      for (const l of ctx.layers.values()) {
        const src = l.source || l.features;
        if (!src || !l.layer || !l.layer.getVisible()) continue;
        for (const f of src.getFeatures()) {
          const g = f.getGeometry();
          if (!g) continue;
          const props = f.getProperties();
          const value = Object.entries(props).find(([k, v]) => k !== "geometry" && typeof v === "string" && v.toLocaleLowerCase(lang).includes(want));
          if (!value) continue;
          const c = g.getType() === "Point" ? g.getCoordinates() : ol.extent.getCenter(g.getExtent());
          const [x, y] = ol.proj.toLonLat(c, proj);
          hits.push({ x, y, name: value[1], layer: l.op.title || "" });
          if (hits.length >= 6) return hits;
        }
      }
      return hits;
    };
    // A place's middle in WGS 84, from a point, or from the extent of a line's or an area's first part.
    const middle = g => {
      if (!g) return null;
      if (Number.isFinite(g.x) && Number.isFinite(g.y)) return [g.x, g.y];
      const part = (g.rings || g.paths || [])[0];
      if (!Array.isArray(part) || !part.length) return null;
      const e = ol.extent.boundingExtent(part.map(p => [p[0], p[1]]));
      return ol.extent.getCenter(e);
    };
    // The map's extent in WGS 84, for a source that searches only what is in view.
    const inView = () => {
      const e = ol.proj.transformExtent(view.calculateExtent(ctx.map.getSize()), proj, "EPSG:4326");
      return { geometry: e.join(","), geometryType: "esriGeometryEnvelope", inSR: "4326", spatialRel: "esriSpatialRelIntersects" };
    };
    /**
     * The places a typed text names, from the widget's sources in their order (`searchConfig`), each source giving
     * at most its number of suggestions; where it names none, from what is drawn on the map. `failed` counts the
     * sources that could not be asked.
     */
    const lookup = async text => {
      if (!o.sources.length) return { hits: places(text), failed: 0, unanswered: 0 };
      const hits = [];
      // `unanswered`: a geocoder source the organisation has none to answer.
      let failed = 0, unanswered = 0, more = false;
      for (const s of o.sources) {
        try {
          if (s.kind === "layer") {
            const layer = await Dash.layerFor(X.layerSource(state.model, s.use));
            const where = X.directionsWhere(s, text);
            if (!where) continue;
            const def = layer.definitionExpression || "";
            const shown = s.display.length ? s.display : s.fields;
            const body = await Dash.api(`${layer.url}/query`, { f: "json", where: def ? `(${def}) AND (${where})` : where,
              outFields: [...new Set([...shown, ...s.fields].map(f => f.name))].join(","), returnGeometry: true, outSR: "4326",
              resultRecordCount: o.suggestions + 1, ...(s.inExtent ? inView() : {}) });
            const from = s.label || (layer.info && layer.info.name) || "";
            if ((body.features || []).length > o.suggestions) more = true;
            for (const ft of (body.features || []).slice(0, o.suggestions)) {
              const at = middle(ft.geometry), a = ft.attributes || {};
              if (!at) continue;
              const value = n => { const k = Object.keys(a).find(x => x.toLowerCase() === n.toLowerCase()); return k === undefined || a[k] === null ? "" : String(a[k]); };
              const name = shown.map(f => value(f.name)).filter(Boolean).join(", ") || text;
              hits.push({ x: at[0], y: at[1], name, layer: from });
            }
          } else {
            const url = X.geocoderUrl((await helpersOf()).geocode, location.origin);
            if (!url) { unanswered += 1; continue; }
            const body = await Dash.api(`${url}/findAddressCandidates`, { f: "json", SingleLine: text, outSR: "4326", maxLocations: o.suggestions + 1,
              ...(s.countryCode ? { countryCode: s.countryCode } : {}), ...(s.inExtent ? { searchExtent: inView().geometry } : {}) });
            if ((body.candidates || []).length > o.suggestions) more = true;
            for (const c of (body.candidates || []).slice(0, o.suggestions)) {
              const at = c.location || {};
              if (Number.isFinite(at.x) && Number.isFinite(at.y)) hits.push({ x: at.x, y: at.y, name: String(c.address || text), layer: s.label || "" });
            }
          }
        } catch { failed += 1; }
      }
      return { hits, failed, unanswered, more };
    };
    const resolve = async i => {
      const s = stops[i];
      if (s.point) return true;
      const text = s.text.trim();
      if (!text) { refuse(i, about(i, "Enter the start, or choose it on the map.", "Enter the destination, or choose it on the map.", "Enter stop no. {0}, or choose it on the map.")); return false; }
      const c = X.parseCoordinate(text);
      if (c) { stops[i] = { text, point: { x: c[1], y: c[0], name: "" } }; return true; }
      const { hits, failed, unanswered, more } = await lookup(text);
      if (hits.length === 1 && !more) { stops[i] = { text, point: hits[0] }; return true; }
      if (!hits.length && unanswered && unanswered + failed === o.sources.length) { refuse(i, t("This organization has no address search yet. Type a coordinate, or choose the place on the map.")); return false; }
      if (!hits.length && failed && failed + unanswered === o.sources.length) { refuse(i, t("{0} could not be looked up just now. Type a coordinate, or choose the place on the map.", text)); return false; }
      if (!hits.length) {
        refuse(i, o.sources.length ? t("Nothing was found for {0}. Type a coordinate, or choose the place on the map.", text)
          : t("Nothing on the map is called {0}. Type a coordinate, or choose the place on the map.", text));
        return false;
      }
      // More than one: the reader chooses, and nothing is solved until then.
      offer(i, hits, more, t("Which one?"));
      return null;
    };
    /** Places to choose from under stop `i`, headed by `head`. */
    function offer(i, hits, more, head) {
      const box = list.children[i] && list.children[i].querySelector(".xbDirChoices");
      if (!box) return;
      box.replaceChildren(Object.assign(document.createElement("span"), { className: "xbHint", textContent: head }),
        ...hits.map(hp => {
          const b = document.createElement("button");
          b.type = "button";
          b.className = "xbDirChoice";
          b.setAttribute("translate", "no");
          b.setAttribute("dir", "auto");
          b.textContent = hp.layer ? `${hp.name} · ${hp.layer}` : hp.name;
          b.addEventListener("click", () => { stops[i] = { text: hp.name, point: hp }; draw(); list.children[i].querySelector("input").focus(); stale(); say(about(i, "The start is set.", "The destination is set.", "Stop no. {0} is set.")); });
          return b;
        }),
        // More match than the widget offers: said, with how to narrow them (ux review 7, R3).
        ...(more ? [Object.assign(document.createElement("span"), { className: "xbHint", textContent: t("More places match: type more of the name.") })] : []));
      box.hidden = false;
      list.children[i].querySelector("input")?.setAttribute("aria-expanded", "true");
    }
    // Suggestions while typing (`searchConfig.suggestionConfig`, §5.35 step 31): from three letters, a pause after
    // the last key, the places the widget's sources name, under the field; a coordinate needs none. The count is
    // said, not each place: the list is there to Tab or arrow into.
    let suggestWait = 0, suggestTurn = 0;
    function suggestSoon(i, text) {
      clearTimeout(suggestWait);
      const typed = String(text || "").trim();
      if (typed.length < 3 || X.parseCoordinate(typed)) return;
      const turn = ++suggestTurn;
      suggestWait = setTimeout(async () => {
        const { hits, more } = await lookup(typed);
        const input = list.children[i] && list.children[i].querySelector("input");
        if (turn !== suggestTurn || !input || !stops[i] || input.value.trim() !== typed || stops[i].point) return;
        const box = list.children[i].querySelector(".xbDirChoices");
        if (!hits.length || (box && box.contains(document.activeElement))) return;
        offer(i, hits, more, t("Suggestions:"));
        say(hits.length === 1 ? t("1 suggestion below the field.") : t("{0} suggestions below the field.", hits.length.toLocaleString(lang)));
      }, 450);
    }

    const clearRoute = () => { routeLayer.clear(); stepsList.replaceChildren(); out.hidden = true; says.classList.remove("xbSr"); };
    /** After any change to the stops: a route on show no longer matches them, so it goes, and the status says why. */
    function stale() {
      if (out.hidden) return;
      clearRoute();
      staleSaid = true;
    }
    const helper = async () => {
      if (routeHelper === null) { const hs = await helpersOf(); routeHelper = (hs.route && hs.route.url) || ""; }
      return routeHelper;
    };
    wrap.querySelector(".xbDirByIn").addEventListener("change", () => { if (!out.hidden) { stale(); say(t("The route no longer matches the stops. Get directions again.")); } });

    /**
     * What the route goes round: the features of the widget's barrier layers (`barrierLayers`), at most 250 a layer, in
     * degrees — points, lines (`paths`) and areas (`rings`), each line or area with the layer's name, so one the route
     * service refuses can be named (§5.35 step 57; until then only points were sent).
     */
    async function barrierPoints() {
      const points = [], lines = [], areas = [], skipped = [];
      let failed = 0;
      for (const id of o.barriers) {
        try {
          const layer = await Dash.layerFor(X.layerSource(state.model, { dataSourceId: id }));
          const kind = layer && layer.info && layer.info.geometryType;
          const name = (layer && ((layer.info && layer.info.name) || layer.title)) || "";
          if (!/^esriGeometry(Point|Multipoint|Polyline|Polygon)$/.test(kind || "")) continue;
          const body = await Dash.api(`${layer.url}/query`, { f: "json", where: layer.definitionExpression || "1=1", returnGeometry: true, outSR: "4326", outFields: "", resultRecordCount: 250 });
          const ok = p => Array.isArray(p) && Number.isFinite(p[0]) && Number.isFinite(p[1]);
          for (const ft of (body && body.features) || []) {
            const g = ft.geometry || {};
            if (Number.isFinite(g.x) && Number.isFinite(g.y)) points.push([g.x, g.y]);
            else if (Array.isArray(g.points)) for (const p of g.points) { if (ok(p)) points.push([p[0], p[1]]); }
            else if (Array.isArray(g.paths)) lines.push({ name, parts: g.paths.map(path => path.filter(ok)).filter(path => path.length >= 2) });
            else if (Array.isArray(g.rings)) areas.push({ name, parts: g.rings.map(ring => ring.filter(ok)).filter(ring => ring.length >= 4) });
          }
        } catch { failed += 1; }
      }
      return { points, lines: lines.filter(l => l.parts.length), areas: areas.filter(a => a.parts.length), skipped, failed };
    }

    /**
     * How many barriers stand on the way the route would have taken without them — those it goes round (§5.35 step 57).
     * Counted against the route found with no barriers, so a barrier that closed a street far from the route it then
     * took is counted, which one counted by its distance from that route was not. In Web Mercator, within 30 metres.
     */
    function barriersOnTheWay(paths, fence) {
      const merc = p => ol.proj.fromLonLat(p);
      const way = new ol.geom.MultiLineString(paths.map(path => path.map(merc)));
      const near = p => {
        const c = way.getClosestPoint(merc(p));
        return X.geodesicMetres(ol.proj.toLonLat(c), p) <= 30;
      };
      const segments = paths.flatMap(path => path.slice(1).map((b, i) => [merc(path[i]), merc(b)]));
      const cross = (a, b, c, d) => {
        const r = [b[0] - a[0], b[1] - a[1]], q = [d[0] - c[0], d[1] - c[1]], den = r[0] * q[1] - r[1] * q[0];
        if (Math.abs(den) < 1e-9) return false;
        const t = ((c[0] - a[0]) * q[1] - (c[1] - a[1]) * q[0]) / den, u = ((c[0] - a[0]) * r[1] - (c[1] - a[1]) * r[0]) / den;
        return t >= 0 && t <= 1 && u >= 0 && u <= 1;
      };
      const meets = parts => parts.some(part => part.slice(1).some((b, i) => segments.some(([c, d]) => cross(merc(part[i]), merc(b), c, d)))
        || part.some(near));
      const inside = parts => paths.some(path => path.some(p => new ol.geom.Polygon(parts.map(r => r.map(merc))).intersectsCoordinate(merc(p))));
      return fence.points.filter(near).length + fence.lines.filter(l => meets(l.parts)).length + fence.areas.filter(a => meets(a.parts) || inside(a.parts)).length;
    }

    /**
     * Prints the directions alone (Directions' print, §5.35 step 31): the stops, the length and time, the steps, and
     * the map as it is drawn where the browser lets its pixels be read. The rest of the page is hidden for the print.
     */
    function printDirections() {
      let shot = null;
      try {
        const size = ctx.map.getSize();
        const canvas = document.createElement("canvas");
        canvas.width = size[0]; canvas.height = size[1];
        const g = canvas.getContext("2d");
        for (const c of ctx.map.getViewport().querySelectorAll(".ol-layer canvas, canvas.ol-layer")) {
          if (!c.width) continue;
          const opacity = c.parentNode && c.parentNode.style.opacity;
          g.globalAlpha = opacity === "" || opacity === undefined ? 1 : Number(opacity);
          const m = (c.style.transform || "").match(/^matrix\(([^(]*)\)$/);
          if (m) g.setTransform(...m[1].split(",").map(Number)); else g.setTransform(1, 0, 0, 1, 0, 0);
          g.drawImage(c, 0, 0);
        }
        g.setTransform(1, 0, 0, 1, 0, 0);
        shot = document.createElement("img");
        shot.className = "xbDirPrintMap";
        shot.alt = t("The route on the map");
        shot.src = canvas.toDataURL("image/png");
      } catch { shot = null; /* a map drawn from another site's tiles cannot be read: the steps print without it */ }
      if (shot) out.prepend(shot);
      wrap.classList.add("xbPrinting");
      document.body.classList.add("xbPrintDir");
      const done = () => { wrap.classList.remove("xbPrinting"); document.body.classList.remove("xbPrintDir"); if (shot) shot.remove(); window.removeEventListener("afterprint", done); };
      window.addEventListener("afterprint", done);
      const go = () => window.print();
      if (shot && typeof shot.decode === "function") shot.decode().then(go, go); else go();
      // A browser that prints without waiting, or never says afterprint, still gets the page back.
      setTimeout(() => { if (document.body.classList.contains("xbPrintDir") && !matchMedia("print").matches) done(); }, 1000);
    }

    let solving = false;
    form.addEventListener("submit", async e => {
      e.preventDefault();
      if (solving) return;
      stopPick();
      // A suggestion still waiting would redraw the choices this asks for, and drop the focus from them.
      clearTimeout(suggestWait); suggestTurn += 1;
      for (const input of list.querySelectorAll("input")) unsay(input);
      // Looking stops up asks the server where the widget has sources: said, so the wait is not silent.
      if (o.sources.length && stops.some(s => !s.point && s.text.trim() && !X.parseCoordinate(s.text.trim()))) say(t("Looking up the stops…"));
      solving = true;
      let states;
      try { states = await Promise.all(stops.map((s, i) => resolve(i))); } finally { solving = false; }
      if (states.some(x => x === false)) {
        const first = states.indexOf(false);
        say(t("Some stops could not be read."));
        list.children[first].querySelector("input").focus();
        return;
      }
      if (states.some(x => x === null)) {
        const first = states.indexOf(null);
        say(about(first, "More than one place matches the start. Choose one.", "More than one place matches the destination. Choose one.", "More than one place matches stop no. {0}. Choose one."));
        list.children[first].querySelector(".xbDirChoice").focus();
        return;
      }
      mark();
      const url = X.routeServiceUrl(o.utility, await helper(), location.origin);
      if (!url) { say(t("This organization has no route service. An administrator can choose one under Network services.")); return; }
      say(t("Finding the route…"));
      solving = true;
      go.setAttribute("aria-disabled", "true");
      const by = wrap.querySelector(".xbDirByIn").value;
      const fence = await barrierPoints();
      const onStop = p => stops.some(st => st.point && X.geodesicMetres([st.point.x, st.point.y], p) <= 25);
      const kept = fence.points.filter(p => !onStop(p)), onBarrier = fence.points.length - kept.length;
      fence.points = kept;
      const base = { f: "json", stops: JSON.stringify(X.routeStops(stops.map(s => s.point && { ...s.point, name: s.point.name || s.text.trim() }))),
        returnDirections: "true", returnRoutes: "true", outSR: "4326", directionsLanguage: "en", directionsLengthUnits: "esriNAUKilometers", impedanceAttributeName: by };
      const fenced = shapes => ({ ...(fence.points.length ? { barriers: JSON.stringify({ features: fence.points.map(p => ({ geometry: { x: p[0], y: p[1], spatialReference: { wkid: 4326 } } })) }) } : {}),
        ...(shapes && fence.lines.length ? { polylineBarriers: JSON.stringify({ features: fence.lines.map(l => ({ geometry: { paths: l.parts, spatialReference: { wkid: 4326 } } })) }) } : {}),
        ...(shapes && fence.areas.length ? { polygonBarriers: JSON.stringify({ features: fence.areas.map(a => ({ geometry: { rings: a.parts, spatialReference: { wkid: 4326 } } })) }) } : {}) });
      const anyFence = fence.points.length || fence.lines.length || fence.areas.length;
      let answer;
      try {
        try {
          answer = await Dash.api(`${url}/solve`, { ...base, ...fenced(true) }, { method: "POST" });
        } catch (err) {
          // A route service that refuses lines and areas (the routing engine's) is asked again without them, and the
          // layers they came from are named as ones it cannot go round.
          if (!(fence.lines.length || fence.areas.length) || !/'(polylineBarriers|polygonBarriers)'/.test(String(err && err.message || err))) throw err;
          for (const x of [...fence.lines, ...fence.areas]) if (x.name && !fence.skipped.includes(x.name)) fence.skipped.push(x.name);
          fence.lines = []; fence.areas = [];
          answer = await Dash.api(`${url}/solve`, { ...base, ...fenced(false) }, { method: "POST" });
        }
      } catch (err) {
        solving = false;
        go.removeAttribute("aria-disabled");
        clearRoute();
        say(t("No route was found between these stops."), anyFence ? t("A stop may be too far from a street, or the barriers may close every way.")
          : t("A stop may be too far from a street: move it closer to one, or choose it on the map."));
        return;
      }
      solving = false;
      go.removeAttribute("aria-disabled");
      const r = X.routeSteps(answer);
      clearRoute();
      if (!r || !r.paths.length) { say(t("No route was found between these stops."), t("A stop may be too far from a street: move it closer to one, or choose it on the map.")); return; }
      const line = new ol.Feature(new ol.geom.MultiLineString(r.paths).transform("EPSG:4326", proj));
      routeLayer.addFeature(line);
      // The route and its stops: a stop away from the street stays in view (ux review 7, R4).
      const seen = ol.extent.clone(line.getGeometry().getExtent());
      for (const s of stops) if (s && s.point) ol.extent.extendCoordinate(seen, ol.proj.transform([s.point.x, s.point.y], "EPSG:4326", proj));
      view.fit(seen, { padding: [48, 48, 48, 48], maxZoom: 17, duration: 300 });
      for (const [i, step] of r.steps.entries()) {
        const li = document.createElement("li");
        const b = document.createElement("button");
        b.type = "button";
        b.className = "xbDirStep";
        b.dataset.step = String(i);
        const text = document.createElement("span");
        text.textContent = X.routeSentence(step.text);
        b.append(text);
        if (step.km > 0) { const len = document.createElement("span"); len.className = "xbHint"; len.textContent = lengthText(step.km); b.append(" ", len); }
        li.append(b);
        stepsList.append(li);
      }
      out.hidden = false;
      out.querySelector(".xbDirSum").replaceChildren(...[lengthSentence(r.km), timeSentence(r.minutes)].flatMap((x, i) => {
        const sp = document.createElement("span"); sp.textContent = x; return i ? [" ", sp] : [sp];
      }));
      // The barriers on the way it would have taken without them (step 57).
      let round = 0;
      if (fence.points.length || fence.lines.length || fence.areas.length) {
        try {
          const free = X.routeSteps(await Dash.api(`${url}/solve`, { ...base, returnDirections: "false" }, { method: "POST" }));
          if (free && free.paths.length) round = barriersOnTheWay(free.paths, fence);
        } catch { round = 0; }
      }
      const fenceSaid = [round ? (round === 1 ? t("It goes round 1 barrier.") : t("It goes round {0} barriers.", round.toLocaleString(lang))) : "",
        onBarrier ? (onBarrier === 1 ? t("A stop is on a barrier, so the route goes to it.") : t("{0} stops are on barriers, so the route goes to them.", onBarrier.toLocaleString(lang))) : "",
        fence.skipped.length ? t("{0} has lines or areas, which this route service cannot go round.", "\u2068" + joinNames(fence.skipped) + "\u2069") : "",
        fence.failed ? t("Some barrier layers could not be read.") : ""].filter(Boolean);
      const notes = out.querySelector(".xbDirNotes");
      notes.hidden = !fenceSaid.length;
      notes.replaceChildren(...fenceSaid.flatMap((x, i) => { const sp = document.createElement("span"); sp.textContent = x; return i ? [" ", sp] : [sp]; }));
      stepsList.onclick = ev => {
        const b = ev.target.closest(".xbDirStep");
        if (!b) return;
        const step = r.steps[Number(b.dataset.step)];
        showMap();
        for (const x of stepsList.querySelectorAll("[aria-current]")) x.removeAttribute("aria-current");
        b.setAttribute("aria-current", "step");
        for (const f of routeLayer.getFeatures().filter(f => f.get("step"))) routeLayer.removeFeature(f);
        const paths = step.paths.length ? step.paths : null;
        if (paths) {
          const f = new ol.Feature(new ol.geom.MultiLineString(paths).transform("EPSG:4326", proj));
          f.set("step", true);
          routeLayer.addFeature(f);
          view.fit(f.getGeometry().getExtent(), { padding: [64, 64, 64, 64], maxZoom: 17, duration: 300 });
        } else {
          const at = step.maneuver === "esriDMTStop" ? stops[stops.length - 1].point : stops[0].point;
          if (at) view.animate({ center: ol.proj.fromLonLat([at.x, at.y], proj), zoom: Math.max(view.getZoom() || 0, 15), duration: 300 });
        }
      };
      out.querySelector(".xbDirPrintStops").textContent = stops.map(s => s.text.trim()).join(" → ");
      say(t("Route found."), lengthSentence(r.km), timeSentence(r.minutes), r.steps.length === 1 ? t("It has 1 step.") : t("It has {0} steps.", r.steps.length.toLocaleString(lang)), ...fenceSaid);
      says.classList.add("xbSr");
      out.querySelector(".xbDirHead").focus();
    });

    wrap.addEventListener("click", e => {
      const b = e.target.closest("button[data-dir]");
      if (!b) return;
      const li = b.closest(".xbDirStops > li");
      const i = li ? [...list.children].indexOf(li) : -1;
      const act = b.dataset.dir;
      if (act === "pick") {
        const was = stopPick();
        if (was && was.i === i) { say(t("Choosing a point is stopped.")); return; }
        b.setAttribute("aria-pressed", "true");
        ctx.map.getTargetElement().style.cursor = "crosshair";
        say(about(i, "Click on the map for the start, or press Enter on it to use its centre.", "Click on the map for the destination, or press Enter on it to use its centre.", "Click on the map for stop no. {0}, or press Enter on it to use its centre."));
        picking = { i, handler: ev => { stopPick(); chosen(i, ev.coordinate); } };
        ctx.claimed = true;
        ctx.map.on("singleclick", picking.handler);
        showMap();
      } else if (act === "here") {
        // The reader's own place, for the start (`isUseCurrentLoation`): asked of the browser, said when refused.
        stopPick();
        if (!navigator.geolocation) { refuse(i, t("This browser cannot tell where you are. Type the start, or choose it on the map.")); return; }
        b.setAttribute("aria-busy", "true");
        say(t("Finding your location…"));
        navigator.geolocation.getCurrentPosition(pos => {
          b.removeAttribute("aria-busy");
          stops[i] = { text: tw("My location"), point: { x: pos.coords.longitude, y: pos.coords.latitude, name: "" } };
          draw();
          list.children[i].querySelector('[data-dir="here"]')?.focus();
          stale();
          say(t("The start is set to your location."));
        }, err => {
          b.removeAttribute("aria-busy");
          const text = err && err.code === 1 ? t("Your browser did not share your location. Type the start, or choose it on the map.")
            : t("Your location could not be found. Type the start, or choose it on the map.");
          refuse(i, text);
          say(text);
        }, { enableHighAccuracy: false, timeout: 15000, maximumAge: 60000 });
      } else if (act === "remove") {
        stopPick();
        stops.splice(i, 1);
        draw(i);
        stale();
        say(t("A stop is removed."));
      } else if (act === "add") {
        stopPick();
        stops.splice(stops.length - 1, 0, blank());
        draw(stops.length - 2);
        stale();
        say(t("Stop no. {0} is added.", stops.length - 1));
      } else if (act === "reverse") {
        stopPick();
        stops.reverse();
        draw();
        stale();
        say(t("The stops are reversed."));
      } else if (act === "print") {
        printDirections();
      } else if (act === "clear") {
        stopPick();
        clearRoute();
        stops = [from(o.start), from(o.end)];
        draw(0);
        say(t("The route is cleared, and the stops are as they were at the start."));
      }
    });
  }

  /**
   * A relationship to other features' shapes in the reader's words, said of the features found (Select step 24, Query
   * step 27). Each more than one word: a single lower-case word is not in the page's catalogue, and stayed English (ux review 14).
   */
  const REL_WORDS = { Intersects: "intersect them", Contains: "contain them", Crosses: "cross them", EnvelopeIntersects: "have bounding boxes that overlap theirs",
    IndexIntersects: "roughly intersect them (faster)", Overlaps: "overlap them", Touches: "touch them", Within: "are within them" };

  /** A layer's address without its query or a trailing slash, lower case: the same layer however it was reached. */
  const bareUrl = u => String(u || "").replace(/[?#].*$/, "").replace(/\/+$/, "").toLowerCase();
  /** What a Select widget has selected in each layer, by its address: ids, and shapes in WGS 84. */
  const picked = new Map();

  /**
   * The shapes selected in a layer (by its address), in WGS 84: what a Select widget selected there, else the rows a
   * table, a list or a click selected on it, asked of the layer by their ids. [] when nothing is selected.
   */
  async function selectedShapes(url, info) {
    const want = bareUrl(url);
    const own = picked.get(want);
    if (own && own.geometries.length) return own.geometries;
    for (const [id, sel] of Object.entries(Dash.state.selections || {})) {
      const ids = sel && Array.isArray(sel.objectIds) ? sel.objectIds.filter(v => v !== null && v !== undefined && v !== "") : [];
      if (!ids.length) continue;
      const src = Dash.state.model ? D.sourceOf(Dash.state.model, id) : null;
      const ds = src && Array.isArray(src.datasets) ? src.datasets.find(d => d && d.source) : null;
      let at = "";
      try { at = ds ? bareUrl((await Dash.layerFor(ds.source)).url) : ""; } catch { at = ""; }
      if (at !== want) continue;
      try {
        const body = await Dash.api(`${url}/query`, { f: "json", objectIds: ids.join(","), outFields: (info && info.objectIdField) || "OBJECTID", returnGeometry: "true", outSR: "4326" });
        const gs = ((body && body.features) || []).map(f => f.geometry).filter(Boolean);
        if (gs.length) return gs;
      } catch { /* the next selection, if any */ }
    }
    return [];
  }

  /** The farthest a Near Me searches, in metres: half the earth's circumference. */
  const NEAR_MAX = 20037508;

  const ESRI_JSON = typeof ol !== "undefined" ? new ol.format.EsriJSON() : null;

  /**
   * The controls for clauses that ask the reader (a Query's and a Filter's, format §5.3 and §5.14): one a clause, labelled
   * by what the author wrote, else by the field's alias — a text, a choice of the layer's own values (`distinct`), several
   * of them, or a range. Each carries `data-ask`; `answersOf` reads them back.
   */
  // A number field's attributes, put together so the page's word list does not take them for a sentence.
  const NUMBER_ATTRS = [" inputmode=\"decimal\"", "autocomplete=\"off\"", "data-number"].join(" ");

  async function askControls(asks, uid, fieldOf, distinct, answers = null) {
    const rows = [];
    // What the controls open with: the author's answers, or the reader's where they are given (a list narrowed again).
    const opened = answers || Object.fromEntries(asks.map(a => [a.key, X.askOpening(a)]));
    for (const a of asks) {
      const f = fieldOf(a.field);
      const name = (a.label || f.alias || a.field).replace(/\s*:\s*$/, "");
      const id = `${uid}-${a.key}`;
      const hint = a.hint ? `<span class="xbHint" id="${id}-hint" translate="no"><bdi>${h(a.hint)}</bdi></span>` : "";
      // Each control is described by the hint, not only its group (tenth ux review).
      const described = a.hint ? ` aria-describedby="${id}-hint"` : "";
      const between = /_IS_(NOT_)?BETWEEN$/.test(a.operator);
      const date = a.operator.startsWith("DATE_");
      const number = a.operator.startsWith("NUMBER_");
      const relative = /_IN_THE_(LAST|NEXT)$/.test(a.operator);
      // A date and time picker asks for a moment, a date picker for a day (format §5.3: DATE_TIME_PICKER, 7 of them asking).
      const dateType = /DATE_TIME/.test(a.editor) ? "datetime-local" : "date";
      const many = /_IS_(ANY|NONE)_OF$/.test(a.operator) || /MULTIPLE/.test(a.editor);
      const listed = !a.values.length && /UNIQUE|MULTIPLE|SELECT/.test(a.source + a.editor) && !between && !relative;
      const picks = a.values.length ? a.values : listed
        ? (await distinct(a.field, X.cascadeWhere(asks, a.key, opened)).catch(() => [])).map(v => ({ value: v, label: String(v) })) : [];
      const row = listed && a.cascade ? ` data-row="${a.key}" data-cascade="${a.cascade}"` : ` data-row="${a.key}"`;
      let html;
      if (relative) {
        // In the last (or next) so many minutes, hours, days, weeks, months or years: a number and its unit.
        const words = { DATE_OPERATOR_IS_IN_THE_LAST: "In the last", DATE_OPERATOR_IS_NOT_IN_THE_LAST: "Not in the last",
          DATE_OPERATOR_IS_IN_THE_NEXT: "In the next", DATE_OPERATOR_IS_NOT_IN_THE_NEXT: "Not in the next" }[a.operator] || "In the last";
        const units = { MINUTE: "Minutes", HOUR: "Hours", DAY: "Days", WEEK: "Weeks", MONTH: "Months", YEAR: "Years" };
        html = `<fieldset class="xbQField xbQRel"${row}${described}><legend translate="no"><bdi>${h(name)}</bdi></legend>`
          + `<label for="${id}">${h(t(words))}</label><span class="xbQRelRow"><input id="${id}" type="text" inputmode="numeric" autocomplete="off" data-ask="${a.key}" data-part="amount" data-whole data-name="${h(name)}"${described}>`
          + `<select data-ask="${a.key}" data-part="unit" aria-label="${h(t("Unit of time"))}">${X.TIME_UNITS.map(u => `<option value="${u}">${h(t(units[u]))}</option>`).join("")}</select></span>${hint}</fieldset>`;
      } else if (between) {
        // A number is typed into a text field and read as the page's language writes numbers: a number field drops
        // "1,5" in Turkish and "١٠" in any language to nothing (ux review 20).
        const type = date ? dateType : "text";
        const num = number ? NUMBER_ATTRS : "";
        html = `<fieldset class="xbQField xbQRange"${row}${described}><legend translate="no"><bdi>${h(name)}</bdi></legend>`
          + `<label>${h(t("From"))} <input id="${id}-from" type="${type}" data-ask="${a.key}" data-end="from" data-name="${h(name)}"${num}${described}></label>`
          + `<label>${h(t("To"))} <input id="${id}-to" type="${type}" data-ask="${a.key}" data-end="to" data-name="${h(name)}"${num}${described}></label>${hint}</fieldset>`;
      } else if (picks.length && many) {
        html = `<fieldset class="xbQField xbQMany"${row}${described}><legend translate="no"><bdi>${h(name)}</bdi></legend><div class="xbQChecks">`
          + picks.map(p => `<label><input type="checkbox" data-ask="${a.key}" value="${h(String(p.value))}"> <span translate="no">${h(p.label)}</span></label>`).join("")
          + `</div>${hint}</fieldset>`;
      } else if (picks.length) {
        html = `<div class="xbQField"${row}><label for="${id}" translate="no"><bdi>${h(name)}</bdi></label>`
          + `<select id="${id}" data-ask="${a.key}"${described}><option value="">${h(t("Any"))}</option>`
          + picks.map(p => `<option value="${h(String(p.value))}" translate="no">${h(p.label)}</option>`).join("") + `</select>${hint}</div>`;
      } else {
        html = `<div class="xbQField"${row}><label for="${id}" translate="no"><bdi>${h(name)}</bdi></label>`
          + `<input id="${id}" data-ask="${a.key}" data-name="${h(name)}" type="${date ? dateType : "text"}"${number ? NUMBER_ATTRS : ""}${described}>${hint}</div>`;
      }
      rows.push(html);
    }
    return rows;
  }

  /** Puts answers (by clause key, as `answersOf` reads them back) into a form's asking controls. */
  function fillAsks(form, asks, answers) {
    for (const a of asks) {
      const v = answers[a.key];
      if (v === undefined) continue;
      for (const el of form.querySelectorAll(`[data-ask="${a.key}"]`)) {
        if (el.dataset.end) el.value = (v && v[el.dataset.end]) || "";
        else if (el.dataset.part) el.value = (v && v[el.dataset.part]) || (el.dataset.part === "unit" ? "DAY" : "");
        else if (el.type === "checkbox") el.checked = Array.isArray(v) && v.map(String).includes(el.value);
        else el.value = Array.isArray(v) ? (v[0] ?? "") : v ?? "";
      }
    }
  }

  /**
   * Draws again the lists of values that other answers narrow (`cascade`), keeping what is chosen in them where it is
   * still among the values.
   */
  async function recascade(form, asks, uid, fieldOf, distinct) {
    const answers = answersOf(form, asks);
    for (const a of asks) {
      const old = form.querySelector(`[data-row="${a.key}"][data-cascade]`);
      if (!old) continue;
      const where = X.cascadeWhere(asks, a.key, answers);
      if ((old.dataset.where || "") === where) continue;
      const [html] = await askControls([a], uid, fieldOf, (field, w) => distinct(field, where), { [a.key]: answers[a.key] });
      const tmp = document.createElement("div");
      tmp.innerHTML = html;
      const row = tmp.firstElementChild;
      if (!row) continue;
      row.dataset.where = where;
      // A list stays the element it was, its options swapped, so the reader's focus is not dropped to the page while
      // the list they moved into is narrowed (ux review 20).
      const was = old.querySelector("select"), now = row.querySelector("select");
      if (was && now && !old.querySelector('input[type="checkbox"]')) {
        was.innerHTML = now.innerHTML;
        old.dataset.where = where;
        fillAsks(form, [a], { [a.key]: answers[a.key] });
        continue;
      }
      const active = old.contains(document.activeElement) ? document.activeElement : null;
      const key = active && (active.id || (active.type === "checkbox" ? `[value="${CSS.escape(active.value)}"]` : ""));
      old.replaceWith(row);
      fillAsks(form, [a], { [a.key]: answers[a.key] });
      if (active) (active.id ? row.querySelector(`#${CSS.escape(active.id)}`) : key ? row.querySelector(`[data-ask]${key}`) : null || row.querySelector("[data-ask]"))?.focus();
    }
  }

  /** A number field's value as the query is sent it: the number read in the page's language, else what was typed. */
  /**
   * A distance typed in the reader's own way — "1,5" in Turkish is one and a half, which a number field read as 15 (ux
   * review 21): 0 when empty, NaN when it does not read.
   */
  function distanceOf(el) {
    if (!el || String(el.value).trim() === "") return 0;
    return X.typedNumber(el.value, document.documentElement.lang || undefined).value;
  }

  /** A number as the reader writes it, for a field they may change: no grouping, every digit kept. */
  function localNumber(n) {
    const v = Number(n);
    return Number.isFinite(v) ? v.toLocaleString(document.documentElement.lang || undefined, { useGrouping: false, maximumFractionDigits: 20 }) : "";
  }

  function numberOf(el) {
    if (!el) return undefined;
    if (!("number" in el.dataset) && !("whole" in el.dataset)) return el.value;
    if (String(el.value).trim() === "") return "";
    const n = X.typedNumber(el.value, document.documentElement.lang || undefined).value;
    return Number.isFinite(n) ? String(n) : el.value;
  }

  /**
   * The first asking field whose answer is not a number where a number is asked — or not a whole number of 1 or more
   * where so many minutes or days are — marked invalid with the reason under it; `null` where every answer reads. A
   * field given a number again loses the mark (ux review 20: the reason was a script's English, said of the query).
   */
  function askProblem(form) {
    let first = null;
    for (const el of form.querySelectorAll("input[data-number], input[data-whole]")) {
      const raw = String(el.value).trim();
      const n = raw === "" ? NaN : X.typedNumber(raw, document.documentElement.lang || undefined).value;
      const whole = "whole" in el.dataset;
      const bad = raw !== "" && (!Number.isFinite(n) || (whole && (!Number.isInteger(n) || n < 1)));
      const whyId = `${el.id || ""}-why`;
      let why = el.id ? form.querySelector(`#${CSS.escape(whyId)}`) : null;
      const described = (el.getAttribute("aria-describedby") || "").split(/\s+/).filter(x => x && x !== whyId);
      if (!bad) {
        el.removeAttribute("aria-invalid");
        if (why) why.remove();
        if (described.length) el.setAttribute("aria-describedby", described.join(" ")); else el.removeAttribute("aria-describedby");
        continue;
      }
      const name = tw(el.dataset.name || "");
      const message = whole ? t("“{0}” needs a whole number of 1 or more.", name) : t("“{0}” needs a number.", name);
      el.setAttribute("aria-invalid", "true");
      if (el.id) {
        if (!why) {
          why = document.createElement("p");
          why.className = "xbFieldError";
          why.id = whyId;
          (el.closest("label") || el.closest(".xbQRelRow") || el).insertAdjacentElement("afterend", why);
        }
        why.textContent = message;
        el.setAttribute("aria-describedby", [...described, whyId].join(" "));
      }
      if (!first) first = { el, message, why };
    }
    // The reason in view: below a field at the foot of a short widget it was clipped (ux review 21).
    if (first && first.why && first.why.scrollIntoView) first.why.scrollIntoView({ block: "nearest" });
    return first;
  }

  /** The answers in a form's asking controls, by clause key: a text, a list (several), or `{ from, to }` (a range). */
  function answersOf(form, asks) {
    const out = {};
    for (const a of asks) {
      const els = [...form.querySelectorAll(`[data-ask="${a.key}"]`)];
      if (els.some(e => e.dataset.end)) out[a.key] = { from: numberOf(els.find(e => e.dataset.end === "from")), to: numberOf(els.find(e => e.dataset.end === "to")) };
      else if (els.some(e => e.dataset.part)) out[a.key] = { amount: numberOf(els.find(e => e.dataset.part === "amount")), unit: (els.find(e => e.dataset.part === "unit") || {}).value };
      else if (els.some(e => e.type === "checkbox")) out[a.key] = els.filter(e => e.checked).map(e => e.value);
      else out[a.key] = els[0] ? numberOf(els[0]) : "";
    }
    return out;
  }

  /**
   * What to do with a drawing tool, and how to stop it, in a touch screen's words on one (ux review 2 of steps 8 and
   * 10): Select and Query draw with the same gestures and say so in the same words. `point` is what a point picks.
   */
  function drawHow(kind, point) {
    const coarse = window.matchMedia("(pointer:coarse)").matches;
    return coarse
      ? t({ rectangle: "Drag on the map to draw a rectangle. Tap Stop to cancel.",
        polygon: "Tap the map to add points, and double-tap to finish. Tap Stop to cancel.",
        circle: "Tap the map for the centre, then tap for the edge. Tap Stop to cancel.",
        polyline: "Tap the map to add points, and double-tap to finish. Tap Stop to cancel.",
        point: point === "place" ? "Tap a place on the map. Tap Stop to cancel." : "Tap a feature on the map. Tap Stop to cancel." }[kind])
      : t({ rectangle: "Drag on the map to draw a rectangle. Press Escape to stop.",
        polygon: "Click on the map to add points, and double-click to finish. Press Escape to stop.",
        circle: "Click on the map for the centre, then click for the edge. Press Escape to stop.",
        polyline: "Click on the map to add points, and double-click to finish. Press Escape to stop.",
        point: point === "place" ? "Click a place on the map. Press Escape to stop." : "Click a feature on the map. Press Escape to stop." }[kind]);
  }

  // The time OpenLayers waits before it calls a click a single click (it waits to rule out a double one): a map held
  // for a drawing stays held that long after the drawing ends, or the click that ended it opens a pop-up too.
  const CLICK_SETTLES = 400;

  // A query names its buffer unit by Esri's name; the geometry service takes the unit's code.
  const UNIT_CODES = { esriSRUnit_Meter: 9001, esriSRUnit_Kilometer: 9036, esriSRUnit_Foot: 9002, esriSRUnit_StatuteMile: 9093, esriSRUnit_NauticalMile: 9030 };

  /**
   * A shape drawn on a map as a layer's query takes it: in the layer's own spatial reference, which the page projects
   * to where OpenLayers knows it, for the server does not reproject a geometry it is given; else in WGS 84.
   * Answers the query's `geometry`, `geometryType` and `inSR`.
   */
  function geometryInLayer(g, viewProjection, info) {
    const sr = (info && (info.sourceSpatialReference || (info.extent && info.extent.spatialReference) || info.spatialReference)) || {};
    const wkid = Number(sr.latestWkid || sr.wkid) || 4326;
    const code = wkid === 102100 || wkid === 102113 || wkid === 900913 ? 3857 : wkid;
    const proj = ol.proj.get(`EPSG:${code}`) || ol.proj.get("EPSG:4326");
    const id = Number(String(proj.getCode()).split(":")[1]);
    const esri = ESRI_JSON.writeGeometryObject(g, { featureProjection: viewProjection, dataProjection: proj });
    esri.spatialReference = { wkid: id };
    const type = { Point: "esriGeometryPoint", MultiPoint: "esriGeometryMultipoint", LineString: "esriGeometryPolyline", MultiLineString: "esriGeometryPolyline",
      Polygon: "esriGeometryPolygon", MultiPolygon: "esriGeometryPolygon" }[g.getType()] || "esriGeometryPolygon";
    return { geometry: JSON.stringify(esri), geometryType: type, inSR: String(id) };
  }

  /**
   * A Select widget with no map (`useMap: false`, ADR-361 §5.35 step 51): the layers it names, selected by their
   * attributes and by another's selection, shared with every table, list and Feature Info reading the same layer.
   * There is nothing to draw on, so there are no drawing tools (format §5.4). The selection tool is the map's, on a
   * map of its own that is never shown; what a layer holds is what its output holds, where it reads one. Where the
   * widget allows generated data, a layer Add Data brings from a service joins the list (INFERRED (aaaaaa)).
   */
  function selectNoMap(w, frame, data) {
    const label = D.stripTags(w.label || "") || t("Select");
    const wrap = document.createElement("div");
    wrap.className = "xbSelect xbSelectNoMap";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    wrap.innerHTML = `<div class="xbSelectTools"><button type="button" class="xbSelectView" hidden></button>
        <button type="button" class="xbSelectClear" disabled>${h(t("Clear selection"))}</button></div>
      <ul class="xbSelectLayers"><li>${h(t("Loading the layer…"))}</li></ul>
      <p class="xbSelectSays" aria-live="polite"></p>`;
    frame.appendChild(wrap);
    (async () => {
      const held = [];
      for (const it of data.items) {
        try {
          const layer = await Dash.layerFor(X.layerSource(state.model, it.use));
          const ds = state.model.dataSources[it.use.mainDataSourceId || it.use.dataSourceId] || {};
          const use = it.use;
          held.push({ use, url: layer.url, info: layer.info || {}, source: true,
            op: { id: it.key, title: D.stripTags(ds.label || "") || layer.title || (layer.info || {}).name || "", popupInfo: layer.popupInfo,
              // Read when asked: what an output holds changes as its producer runs.
              layerDefinition: { get definitionExpression() { return joinWhere(layer.definitionExpression || "", outputWhere(use)); } } } });
        } catch { /* a layer that cannot be read is left out, as the map leaves out one it cannot draw */ }
      }
      const target = document.createElement("div");
      const map = new ol.Map({ target, layers: [], controls: [], interactions: [], view: new ol.View({ center: [0, 0], zoom: 1 }) });
      const ctx = { map, layers: new Map(held.map(l => [l.op.id, l])), widget: { id: `xbsel:${w.id}`, raw: {} }, claimed: false,
        readersOf: l => (l.use ? X.useReaders(state.model, l.use) : []) };
      if (!held.length) { wrap.querySelector(".xbSelectLayers").innerHTML = `<li>${h(t("This widget has no layer to select from."))}</li>`; return; }
      selectTool(w, ctx, wrap);
      // Generated data (`allowGenerated`): a layer added while the experience is open, from a service.
      if (data.generated) document.addEventListener("xb:layer-added", e => {
        const l = e.detail;
        if (!wrap.isConnected || !l || !l.url || !l.info || !ctx.xbGrow) return;
        l.source = true;
        ctx.xbGrow(l);
      });
    })();
  }

  /** The Select widget's tools on one drawn map. */
  function selectTool(w, ctx, wrap) {
    const o = X.selectOptions(state.model, w);
    const all = [...ctx.layers.values()].filter(l => l.source && l.info);
    // The layers `mapInfo` names, when it names any of the map's; a name matching none of them is read as every layer.
    const named = o.layers ? all.filter(l => o.layers.includes(String(l.op.id))) : [];
    const layers = named.length ? named : all;
    const list = wrap.querySelector(".xbSelectLayers");
    const says = wrap.querySelector(".xbSelectSays");
    const viewBtn = wrap.querySelector(".xbSelectView"), clearBtn = wrap.querySelector(".xbSelectClear");
    const toolBtns = [...wrap.querySelectorAll("[data-tool]")];
    const chosen = new Map(); // operational layer id → selected object ids
    const shapes = new Map(); // operational layer id → the selected features' shapes, Esri JSON in 4326 (step 24)
    const off = new Set();    // layers the reader has turned off for selecting
    const name = l => l.op.title || l.info.name || l.op.id;
    const uid = `xbSel-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const draw = () => {
      // A checkbox a layer when there are several, so the reader chooses where a shape selects (format §5.4).
      list.innerHTML = layers.length ? layers.map((l, i) => {
        const n = h(t("{0} selected", (chosen.get(l.op.id) || []).length));
        return layers.length > 1
          ? `<li><label for="${uid}-${i}"><input type="checkbox" id="${uid}-${i}" data-layer="${h(l.op.id)}"${off.has(l.op.id) ? "" : " checked"}> <span translate="no">${h(name(l))}</span></label> <span class="n">${n}</span></li>`
          : `<li><span translate="no">${h(name(l))}</span> <span class="n">${n}</span></li>`;
      }).join("") : `<li>${h(t("This map has no layer to select from."))}</li>`;
      clearBtn.disabled = ![...chosen.values()].some(a => a.length);
    };
    draw();
    // A layer joining later, from a widget that adds data (step 51, Select with no map).
    ctx.xbGrow = l => { if (layers.includes(l)) return; layers.push(l); draw(); if (typeof drawBy === "function") drawBy(); };
    // Data actions on what is selected, a group a layer (ADR-361 §5.35 step 50).
    if (!EDITING() && X.dataActionsOf(state.model, w)) {
      const daBtn = actionsButton(w.id, w, async () => layers.filter(l => (chosen.get(l.op.id) || []).length).map(l => ({
        label: tn("Selected in {0}", name(l)), level: "selected", idField: l.info.objectIdField || "OBJECTID", ids: chosen.get(l.op.id).map(String), name: name(l),
        layer: { url: l.url, info: l.info, popupInfo: l.op.popupInfo, definitionExpression: (l.op.layerDefinition || {}).definitionExpression || "" } })), D.stripTags(w.label || "") || t("Select"));
      daBtn.classList.add("xbDaInline");
      wrap.querySelector(".xbSelectTools").appendChild(daBtn);
    }
    list.addEventListener("change", e => {
      const box = e.target.closest("[data-layer]");
      if (!box) return;
      if (box.checked) off.delete(box.dataset.layer); else off.add(box.dataset.layer);
    });
    const tint = selectionTint(ctx).stroke;
    if (!ctx.xbSelected) {
      ctx.xbSelected = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 60, style: new ol.style.Style({
        image: new ol.style.Circle({ radius: 9, stroke: new ol.style.Stroke({ color: tint, width: 3 }) }),
        stroke: new ol.style.Stroke({ color: tint, width: 3 }), fill: new ol.style.Fill({ color: selectionTint(ctx).fill }) }) });
      ctx.map.addLayer(ctx.xbSelected);
    }
    const CAP = 2000;
    let turn = 0;
    /**
     * Selects in each layer what a shape (map coordinates) holds, asked of the layer's service rather than of what the
     * map has drawn, so a feature the map did not fetch is selected too (§5.35 step 8). A line and a point select what
     * they touch; another shape what it touches, or with `partiallyWithin` off what lies wholly inside it.
     */
    const apply = async (geometry, kind) => {
      const mine = ++turn;
      ctx.xbSelected.getSource().clear();
      chosen.clear();
      shapes.clear();
      if (!geometry) {
        for (const l of layers) await share(l, [], []);
        draw();
        says.textContent = t("Selection cleared.");
        return;
      }
      says.textContent = t("Selecting…");
      const geometryType = geometry.getType() === "Polygon" ? "esriGeometryPolygon" : geometry.getType() === "LineString" ? "esriGeometryPolyline" : "esriGeometryEnvelope";
      const viewProjection = ctx.map.getView().getProjection();
      const within = !o.partly && geometryType !== "esriGeometryPolyline" && kind !== "point";
      const conditions = D.mapLayerConditions(Dash.state.model, ctx.widget.id, Dash.state.selections, { wiring: Dash.state.wiring }) || {};
      let total = 0, capped = false, failed = 0;
      for (const l of layers) {
        if (off.has(l.op.id)) { await share(l, [], []); continue; }
        const idField = l.info.objectIdField || "OBJECTID";
        const own = (l.op.layerDefinition && l.op.layerDefinition.definitionExpression) || "";
        const cond = conditions[l.op.id] && conditions[l.op.id].where;
        const where = [own, cond].filter(Boolean).map(x => `(${x})`).join(" AND ") || "1=1";
        let feats = [];
        try {
          const body = await Dash.api(`${l.url}/query`, { f: "json", where, ...geometryInLayer(geometry, viewProjection, l.info),
            spatialRel: within ? "esriSpatialRelContains" : "esriSpatialRelIntersects", outFields: idField, returnGeometry: "true", outSR: "4326",
            resultRecordCount: String(CAP) });
          feats = (body && body.features) || [];
          if (body && body.exceededTransferLimit) capped = true;
        } catch { failed++; }
        if (mine !== turn) return;
        const ids = [], geometries = [];
        for (const f of feats) {
          const a = f.attributes || {};
          const k = Object.keys(a).find(x => x.toLowerCase() === idField.toLowerCase());
          if (k !== undefined && a[k] !== null) ids.push(a[k]);
          if (f.geometry) {
            geometries.push(f.geometry);
            try { ctx.xbSelected.getSource().addFeature(new ol.Feature(ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }))); } catch { /* a shape the map cannot draw */ }
          }
        }
        chosen.set(l.op.id, ids);
        shapes.set(l.op.id, geometries);
        total += ids.length;
        await share(l, ids, geometries, idField);
      }
      draw();
      drawBy();
      says.dataset.how = "";
      says.textContent = [total === 0 && geometry && kind !== "view" ? tn("Nothing is inside the shape.") : tn(total === 1 ? "One feature selected." : "{0} features selected.", total),
        capped ? tn("Only the first {0} of a layer are selected.", CAP.toLocaleString(document.documentElement.lang || undefined)) : "",
        failed ? tn("Some layers could not be asked.") : ""].filter(Boolean).join(" ");
    };
    const readers = new Set();
    /** Hands a layer's selection to every table and list reading it, as its own (format §5.4). */
    const share = async (l, ids, geometries, idField = l.info.objectIdField || "OBJECTID") => {
      picked.set(bareUrl(l.url), { ids: ids.slice(), geometries: geometries.slice() });
      for (const id of ctx.readersOf ? ctx.readersOf(l) : X.layerReaders(state.model, ctx.widget.raw.itemId, l.op.id)) {
        readers.add(id);
        await Dash.select(id, ids.length ? { objectIds: ids, idField, geometries, label: name(l) } : null, geometries, { quiet: true, act: false });
      }
    };
    // Select by another layer's shapes (step 24): what is selected in one layer selects, in the others, the features
    // that stand to it as the reader chooses, with a distance around it where the widget gives one.
    const sp = X.selectSpatial(state.model, w);
    const UNIT_WORDS = { Meters: "Meters", Kilometers: "Kilometers", Feet: "Feet", Miles: "Miles", NauticalMiles: "Nautical miles", Yards: "Yards" };
    const byBox = document.createElement("fieldset");
    // A source is a layer this widget selects in, for its selection is what the shapes are; the ones the widget names, if
    // it names any of them, else every one.
    const sourcesOf = () => { const named = sp && sp.sources.length ? layers.filter(l => sp.sources.includes(String(l.op.id))) : []; return named.length ? named : layers; };
    const drawBy = () => {
      if (!sp) return;
      const from = byBox.querySelector(`#${uid}-byFrom`);
      const was = from ? from.value : "";
      const list = sourcesOf();
      const pick = list.find(l => String(l.op.id) === was) || list.find(l => (chosen.get(l.op.id) || []).length) || list[0];
      if (!from) return;
      from.innerHTML = list.map(l => `<option value="${h(l.op.id)}" translate="no"${l === pick ? " selected" : ""}>${h(name(l))} (${h(tn("{0} selected", (chosen.get(l.op.id) || []).length))})</option>`).join("");
    };
    if (sp && layers.length > 1) {
      byBox.className = "xbSelectBy";
      byBox.innerHTML = `<legend>${h(t("Select by another layer's shapes"))}</legend>`
        + `<label for="${uid}-byFrom">${h(t("What is selected in"))}</label><select id="${uid}-byFrom"></select>`
        + `<label for="${uid}-byRel">${h(t("Selects the features that"))}</label><select id="${uid}-byRel">${sp.rels.map(r => `<option value="${r.key}">${h(t(REL_WORDS[r.key]))}</option>`).join("")}</select>`
        + (sp.buffer ? `<label for="${uid}-byDist">${h(t("Distance around it"))}</label><span class="xbSelectByDist"><input type="text"${NUMBER_ATTRS} id="${uid}-byDist" value="${h(localNumber(sp.buffer.distance))}"> <span>${h(t(UNIT_WORDS[sp.buffer.unit] || sp.buffer.unit))}</span></span>` : "")
        + `<button type="button" class="xbSelectByGo">${h(t("Select them"))}</button>`;
      wrap.insertBefore(byBox, says);
      drawBy();
      const distField = byBox.querySelector(`#${uid}-byDist`);
      if (!says.id) says.id = `${uid}-says`;
      distField?.addEventListener("input", () => {
        if (distField.getAttribute("aria-invalid") !== "true") return;
        distField.removeAttribute("aria-invalid"); distField.removeAttribute("aria-describedby");
        says.textContent = "";
      });
      byBox.querySelector(".xbSelectByGo").addEventListener("click", async () => {
        const fromId = byBox.querySelector(`#${uid}-byFrom`).value;
        const src = all.find(l => String(l.op.id) === fromId);
        const own = shapes.get(src && src.op.id) || [];
        if (!src || !own.length) { says.textContent = tn("Nothing is selected in {0} yet: select there first.", src ? name(src) : ""); return; }
        const relKey = byBox.querySelector(`#${uid}-byRel`).value;
        const rel = (sp.rels.find(r => r.key === relKey) || sp.rels[0]).rel;
        const distIn = byBox.querySelector(`#${uid}-byDist`);
        const dist = distanceOf(distIn);
        if (distIn && (!Number.isFinite(dist) || dist < 0 || distIn.value.trim() === "")) {
          distIn.setAttribute("aria-invalid", "true");
          distIn.setAttribute("aria-describedby", says.id);
          says.textContent = t("Enter a distance of 0 or more.");
          distIn.focus();
          return;
        }
        distIn?.removeAttribute("aria-invalid"); distIn?.removeAttribute("aria-describedby");
        // The selected shapes as one: every area of them, else every line, else every point.
        // Read and sent in WGS 84, as they came: a round trip through the map's projection moves a point off itself, and a
        // point then intersects nothing (fixture, step 24).
        const view = ol.proj.get("EPSG:4326");
        const read = own.map(g => { try { return ESRI_JSON.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: view }); } catch { return null; } }).filter(Boolean);
        const polys = read.flatMap(g => (g.getType() === "Polygon" ? [g.getCoordinates()] : g.getType() === "MultiPolygon" ? g.getCoordinates() : []));
        const lines = read.flatMap(g => (g.getType() === "LineString" ? [g.getCoordinates()] : g.getType() === "MultiLineString" ? g.getCoordinates() : []));
        const points = read.flatMap(g => (g.getType() === "Point" ? [g.getCoordinates()] : g.getType() === "MultiPoint" ? g.getCoordinates() : []));
        const geometry = polys.length ? new ol.geom.MultiPolygon(polys) : lines.length ? new ol.geom.MultiLineString(lines) : points.length ? new ol.geom.MultiPoint(points) : null;
        if (!geometry) { says.textContent = t("Those shapes could not be read."); return; }
        const mine = ++turn;
        says.textContent = t("Selecting…");
        const conditions = D.mapLayerConditions(Dash.state.model, ctx.widget.id, Dash.state.selections, { wiring: Dash.state.wiring }) || {};
        let total = 0, capped = false, failed = 0;
        const targets = layers.filter(l => l !== src && !off.has(l.op.id));
        // What the map marks as selected is the source's shapes and what they select, nothing older.
        ctx.xbSelected.getSource().clear();
        for (const g of own) { try { ctx.xbSelected.getSource().addFeature(new ol.Feature(ESRI_JSON.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }))); } catch { /* a shape the map cannot draw */ } }
        for (const l of layers) if (l !== src && off.has(l.op.id)) { chosen.set(l.op.id, []); shapes.set(l.op.id, []); await share(l, [], []); }
        for (const l of targets) {
          const idField = l.info.objectIdField || "OBJECTID";
          const ownWhere = (l.op.layerDefinition && l.op.layerDefinition.definitionExpression) || "";
          const cond = conditions[l.op.id] && conditions[l.op.id].where;
          const where = [ownWhere, cond].filter(Boolean).map(x => `(${x})`).join(" AND ") || "1=1";
          const params = { f: "json", where, ...geometryInLayer(geometry, view, l.info), spatialRel: rel, outFields: idField, returnGeometry: "true", outSR: "4326", resultRecordCount: String(CAP) };
          if (sp.buffer && dist > 0) { params.distance = String(dist * sp.buffer.factor); params.units = sp.buffer.units; }
          let feats = [];
          try {
            const body = await Dash.api(`${l.url}/query`, params);
            feats = (body && body.features) || [];
            if (body && body.exceededTransferLimit) capped = true;
          } catch { failed++; }
          if (mine !== turn) return;
          const ids = [], geometries = [];
          for (const f of feats) {
            const a = f.attributes || {};
            const k = Object.keys(a).find(x => x.toLowerCase() === idField.toLowerCase());
            if (k !== undefined && a[k] !== null) ids.push(a[k]);
            if (f.geometry) {
              geometries.push(f.geometry);
              try { ctx.xbSelected.getSource().addFeature(new ol.Feature(ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }))); } catch { /* a shape the map cannot draw */ }
            }
          }
          chosen.set(l.op.id, ids);
          shapes.set(l.op.id, geometries);
          total += ids.length;
          await share(l, ids, geometries, idField);
        }
        draw();
        drawBy();
        says.textContent = [!targets.length ? tn("There is no other layer to select in.")
          : (total === 0 ? tn("No feature selected by the shapes of {0}.", name(src)) : total === 1 ? tn("One feature selected by the shapes of {0}.", name(src))
            : tn("{0} features selected by the shapes of {1}.", total, name(src))),
          capped ? tn("Only the first {0} of a layer are selected.", CAP.toLocaleString(document.documentElement.lang || undefined)) : "",
          failed ? tn("Some layers could not be asked.") : ""].filter(Boolean).join(" ");
      });
    }
    // Select by attributes (step 26): a layer's expression with what it asks the reader; what matches is the layer's
    // new selection, outlined and shared as a drawn shape's is.
    const attrs = X.selectAttributes(state.model, w).filter(e => layers.some(l => String(l.op.id) === e.layer));
    if (attrs.length) {
      const attrBox = document.createElement("form");
      attrBox.className = "xbSelectBy xbSelectAttr";
      attrBox.noValidate = true;
      const aid = `${uid}-attr`;
      attrBox.setAttribute("aria-labelledby", `${aid}-h`);
      attrBox.innerHTML = `<h3 class="xbSelectAttrHead" id="${aid}-h">${h(t("Select by attributes"))}</h3>`
        + (attrs.length > 1 ? `<label for="${aid}-layer">${h(t("Layer"))}</label><select id="${aid}-layer">${attrs.map((e, i) => {
          const l = layers.find(x => String(x.op.id) === e.layer);
          return `<option value="${i}" translate="no">${h(name(l))}</option>`;
        }).join("")}</select>` : "")
        + `<div class="xbSelectAttrAsks"></div><button type="submit" class="xbSelectByGo">${h(t("Select them"))}</button>`;
      wrap.insertBefore(attrBox, says);
      const asksBox = attrBox.querySelector(".xbSelectAttrAsks");
      const layerOf = e => layers.find(x => String(x.op.id) === e.layer);
      const current = () => attrs[Number((attrBox.querySelector(`#${aid}-layer`) || { value: 0 }).value) || 0];
      const distinctOf = l => async (field, narrow = "") => {
        const ownWhere = (l.op.layerDefinition && l.op.layerDefinition.definitionExpression) || "";
        const where = [ownWhere, narrow].filter(Boolean).map(x => `(${x})`).join(" AND ") || "1=1";
        const body = await Dash.api(`${l.url}/query`, { f: "json", where, outFields: field, returnDistinctValues: true, returnGeometry: false, orderByFields: field, resultRecordCount: 500 });
        return (body.features || []).map(ft => { const a = ft.attributes || {}; const k = Object.keys(a)[0]; return k === undefined ? null : a[k]; }).filter(v => v !== null && v !== "");
      };
      const drawAsks = async () => {
        const e = current(), l = layerOf(e);
        const fields = Array.isArray(l.info.fields) ? l.info.fields : [];
        const fieldOf = n => fields.find(x => String(x.name).toLowerCase() === String(n).toLowerCase()) || { name: n, alias: n };
        const hid = `${aid}-hint`;
        const hint = e.hint ? `<p class="xbHint" id="${hid}" translate="no" dir="auto">${h(e.hint)}</p>` : "";
        // A layer that asks nothing says what it selects, rather than a button with no reason beside it (ux review 20).
        const plain = !e.asks.length && e.display ? `<p class="xbHint" id="${aid}-what">${h(t("Selects the features where:"))} <code translate="no" dir="ltr">${h(e.display)}</code></p>` : "";
        const describedBy = [e.hint ? hid : "", plain ? `${aid}-what` : ""].filter(Boolean).join(" ");
        if (describedBy) attrBox.setAttribute("aria-describedby", describedBy); else attrBox.removeAttribute("aria-describedby");
        asksBox.innerHTML = hint + plain + (await askControls(e.asks, `${aid}-${e.layer}`.replace(/[^\w-]/g, "_"), fieldOf, distinctOf(l))).join("");
        fillAsks(asksBox, e.asks, Object.fromEntries(e.asks.map(a => [a.key, X.askOpening(a)])));
        if (e.asks.some(a => a.cascade)) {
          let wait = 0;
          const again = () => { clearTimeout(wait); wait = setTimeout(() => recascade(asksBox, e.asks, `${aid}-${e.layer}`.replace(/[^\w-]/g, "_"), fieldOf, distinctOf(l)), 300); };
          asksBox.oninput = again; asksBox.onchange = again;
        } else { asksBox.oninput = null; asksBox.onchange = null; }
      };
      drawAsks();
      // What was said of the last layer's questions is not said of the next one's (ux review 21).
      attrBox.querySelector(`#${aid}-layer`)?.addEventListener("change", () => { says.textContent = ""; drawAsks(); });
      attrBox.addEventListener("submit", async ev => {
        ev.preventDefault();
        const e = current(), l = layerOf(e);
        let sql = "";
        const wrong = askProblem(asksBox);
        if (wrong) { says.textContent = wrong.message; wrong.el.focus(); return; }
        try { sql = X.selectAttributeWhere(e, answersOf(asksBox, e.asks)); }
        catch (err) { says.textContent = t("The query could not be run: {0}", err.message); return; }
        if (!sql) { says.textContent = t("Answer at least one question first."); asksBox.querySelector("[data-ask]")?.focus(); return; }
        const mine = ++turn;
        says.textContent = t("Selecting…");
        const conditions = D.mapLayerConditions(Dash.state.model, ctx.widget.id, Dash.state.selections, { wiring: Dash.state.wiring }) || {};
        const idField = l.info.objectIdField || "OBJECTID";
        const ownWhere = (l.op.layerDefinition && l.op.layerDefinition.definitionExpression) || "";
        const cond = conditions[l.op.id] && conditions[l.op.id].where;
        const where = [ownWhere, cond, sql].filter(Boolean).map(x => `(${x})`).join(" AND ");
        let feats = [], capped = false;
        try {
          const body = await Dash.api(`${l.url}/query`, { f: "json", where, outFields: idField, returnGeometry: "true", outSR: "4326", resultRecordCount: String(CAP) });
          feats = (body && body.features) || [];
          capped = !!(body && body.exceededTransferLimit);
        } catch (err) { if (mine === turn) says.textContent = t("The query could not be run: {0}", failure(err)); return; }
        if (mine !== turn) return;
        const ids = [], geometries = [];
        ctx.xbSelected.getSource().clear();
        for (const f of feats) {
          const a = f.attributes || {};
          const k = Object.keys(a).find(x => x.toLowerCase() === idField.toLowerCase());
          if (k !== undefined && a[k] !== null) ids.push(a[k]);
          if (f.geometry) {
            geometries.push(f.geometry);
            try { ctx.xbSelected.getSource().addFeature(new ol.Feature(ESRI_JSON.readGeometry(f.geometry, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }))); } catch { /* a shape the map cannot draw */ }
          }
        }
        // The other layers keep their selection on the map.
        for (const [id, gs] of shapes) if (id !== l.op.id) for (const g of gs) { try { ctx.xbSelected.getSource().addFeature(new ol.Feature(ESRI_JSON.readGeometry(g, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }))); } catch { /* skip */ } }
        chosen.set(l.op.id, ids);
        shapes.set(l.op.id, geometries);
        await share(l, ids, geometries, idField);
        draw();
        drawBy();
        says.textContent = [ids.length === 0 ? tn("No feature of {0} matches.", name(l)) : ids.length === 1 ? tn("One feature of {0} selected.", name(l)) : tn("{0} features of {1} selected.", ids.length, name(l)),
          capped ? tn("Only the first {0} of a layer are selected.", CAP.toLocaleString(document.documentElement.lang || undefined)) : ""].filter(Boolean).join(" ");
        // The only word on what was selected is not left below the widget's scroll (ux review 20).
        says.scrollIntoView({ block: "nearest" });
      });
    }
    // One tool at a time holds the map's clicks (ctx.claimed), as every drawing widget here does.
    let active = null, interaction = null;
    const onMapBar = () => window.matchMedia("(pointer:coarse)").matches || window.innerWidth < 600;
    const bar = document.createElement("div");
    bar.className = "xbEditBar xbSelectBar";
    bar.hidden = true;
    bar.innerHTML = `<p class="xbEditBarSays" aria-hidden="true"></p><p class="xbEditActs"><button type="button" class="xbSelectStop">${h(t("Stop"))}</button></p>`;
    ctx.map.getTargetElement().appendChild(bar);
    const stop = () => {
      if (interaction) { ctx.map.removeInteraction(interaction); interaction = null; setTimeout(() => { if (!interaction) ctx.claimed = false; }, CLICK_SETTLES); }
      for (const b of toolBtns) b.setAttribute("aria-pressed", "false");
      bar.hidden = true;
      ctx.map.getTargetElement().classList.remove("xbBoxing");
      if (active && says.dataset.how === "1") says.textContent = "";
      says.dataset.how = "";
      active = null;
    };
    const start = kind => {
      stop();
      active = kind;
      ctx.claimed = true;
      if (kind === "rectangle") {
        interaction = new ol.interaction.DragBox({ condition: ol.events.condition.always });
        interaction.on("boxend", () => apply(ol.geom.Polygon.fromExtent(interaction.getGeometry().getExtent()), kind));
        ctx.map.getTargetElement().classList.add("xbBoxing");
      } else {
        const type = { polygon: "Polygon", circle: "Circle", polyline: "LineString", point: "Point" }[kind];
        interaction = new ol.interaction.Draw({ type, source: new ol.source.Vector() });
        interaction.on("drawend", e => {
          let g = e.feature.getGeometry();
          if (kind === "circle") g = ol.geom.Polygon.fromCircle(g, 64);
          // A point selects what is drawn under it: six pixels around it, as a click on the map finds a feature.
          if (kind === "point") g = ol.geom.Polygon.fromExtent(ol.extent.buffer(ol.extent.boundingExtent([g.getCoordinates()]), ctx.map.getView().getResolution() * 6));
          apply(g, kind);
        });
      }
      ctx.map.addInteraction(interaction);
      wrap.querySelector(`[data-tool="${kind}"]`).setAttribute("aria-pressed", "true");
      // What to do with the tool, and how to stop (ux review of step 8), in a touch screen's words there (review 2).
      says.textContent = drawHow(kind);
      says.dataset.how = "1";
      // On a phone or a touch screen the same words and a Stop button are on the map, where the reader is looking: the
      // widget may be far below it (ux review 2 of step 8).
      if (onMapBar()) {
        bar.querySelector(".xbEditBarSays").textContent = says.textContent;
        bar.hidden = false;
      }
      const m = ctx.map.getTargetElement().getBoundingClientRect();
      if (m.bottom < 0 || m.top > window.innerHeight) ctx.map.getTargetElement().scrollIntoView({ block: "nearest", behavior: window.matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
    };
    for (const b of toolBtns) b.addEventListener("click", () => (active === b.dataset.tool ? stop() : start(b.dataset.tool)));
    bar.querySelector(".xbSelectStop").addEventListener("click", () => { const was = active; stop(); wrap.querySelector(`[data-tool="${was}"]`)?.focus({ preventScroll: true }); });
    // Without a drag (WCAG 2.5.7): what the map shows now.
    viewBtn.addEventListener("click", () => apply(ol.geom.Polygon.fromExtent(ctx.map.getView().calculateExtent(ctx.map.getSize())), "view"));
    clearBtn.addEventListener("click", () => { stop(); apply(null); viewBtn.focus(); });
    // Escape stops a drawing wherever focus is — in the widget, on the map, or nowhere after a click on the canvas —
    // but not inside another widget's own controls, which may use it.
    document.addEventListener("keydown", e => {
      if (e.key !== "Escape" || !active || !wrap.isConnected) return;
      const at = document.activeElement;
      if (at && at !== document.body && !wrap.contains(at) && !ctx.map.getTargetElement().contains(at)) return;
      const was = active;
      stop();
      wrap.querySelector(`[data-tool="${was}"]`)?.focus();
    });
  }

  /**
   * A Menu widget (ADR-361 §5.13): the experience's pages a menu lists, each a link, the one shown marked as current.
   * Drawn across, or down when its `type` says vertical; a drawer is drawn across too (INFERRED (p)).
   */
  /**
   * A Navigator (ADR-361 §5.15, format §5.6): the views of a section, as tabs of buttons (`nav`) or as Previous and
   * Next with where the section is (`navButtonGroup`); across or down (`vertical`), in the style it names.
   */
  /**
   * A Menu's or a Navigator's own look (§5.35 step 65) as a style scoped to this one widget: `items` names its entries,
   * `active` the one shown, `dead` one that cannot be used, `icons` their icons.
   */
  let variantSeq = 0;
  /** An icon as a mask over the text's colour, as a view's is in a navigator (step 43). */
  const iconMark = (svg, css = "") => {
    const mark = document.createElement("span");
    mark.className = "xbNavIcon";
    mark.setAttribute("aria-hidden", "true");
    if (css) mark.style.cssText = css;
    if (svg) mark.style.setProperty("--xb-icon", `url("data:image/svg+xml,${encodeURIComponent(svg)}")`);
    return mark;
  };
  function applyVariant(el, v, sel) {
    const parts = [];
    const key = `v${++variantSeq}`;
    el.dataset.xbv = key;
    const at = s => s.split(",").map(x => `[data-xbv="${key}"] ${x.trim()}`).join(", ");
    const rule = (s, d) => { if (d) parts.push(`${s} { ${d}; }`); };
    rule(`[data-xbv="${key}"]`, [v.paper, v.root].filter(Boolean).join(";"));
    rule(at("ul"), v.list);
    rule(at(sel.items), v.item.default);
    rule(at(sel.items.split(",").map(x => `${x.trim()}:hover`).join(", ")), v.item.hover);
    rule(at(sel.active), v.item.active);
    if (sel.dead) rule(at(sel.dead), v.item.disabled);
    if (sel.icons) {
      rule(at(sel.icons), v.icon.default);
      rule(at(sel.items.split(",").map(x => `${x.trim()}:hover ${sel.icons}`).join(", ")), v.icon.hover);
      rule(at(sel.active.split(",").map(x => `${x.trim()} ${sel.icons}`).join(", ")), v.icon.active);
    }
    if (!parts.length) { delete el.dataset.xbv; return; }
    const style = document.createElement("style");
    style.textContent = parts.join("\n");
    el.prepend(style);
  }

  DRAW["common/navigator"] = (w, frame) => {
    const { section, views } = X.navigatorViews(state.model, w);
    if (!section) return box(frame, w, "common/navigator");
    const d = isObj(w.config) && isObj(w.config.display) ? w.config.display : {};
    const nav = document.createElement("nav");
    nav.className = ["xbNav", d.vertical ? "down" : "across", ["pills", "underline"].includes(d.navStyle) ? d.navStyle : ""].join(" ").trim();
    nav.dataset.section = section;
    nav.dataset.views = views.join(" ");
    nav.setAttribute("aria-label", D.stripTags(w.label || "") || sectionName(section));
    if (d.type === "navButtonGroup") {
      nav.classList.add("steps");
      nav.innerHTML = `<button type="button" data-step="-1">${h(t("Previous"))}</button><span class="xbStepAt" translate="no"></span>`
        + `<button type="button" data-step="1">${h(t("Next"))}</button>`;
      // Its own arrows (`previousIcon`, `nextIcon`, 678 of 703 step navigators; step 65): the arrow shown, its word kept
      // for a screen reader and as the button's title.
      const st0 = isObj(d.standard) ? d.standard : {};
      for (const [sel, icon] of [['[data-step="-1"]', st0.previousIcon], ['[data-step="1"]', st0.nextIcon]]) {
        const ic = X.svgIcon(icon), b = nav.querySelector(sel);
        if (!ic.svg || !b) continue;
        const word = b.textContent;
        b.textContent = "";
        b.title = word;
        b.classList.add("xbStepIcon");
        const sr = document.createElement("span");
        sr.className = "xbSr";
        sr.textContent = word;
        b.append(iconMark(ic.svg, ic.css), sr);
      }
    } else {
      // A view's icon where the navigator shows icons (step 43, 1,129 of 6,474), drawn as a mask over the text's colour,
      // so nothing in the SVG runs; its name kept for a screen reader where the navigator hides the text (719).
      const st = isObj(d.standard) ? d.standard : {};
      const icons = st.showIcon === true, words = st.showText !== false || !icons;
      if (icons && st.iconPosition === "above") nav.classList.add("above");
      nav.innerHTML = `<ul>${views.map(v => {
        const svg = icons ? X.viewIcon(state.model.views[v]) : "";
        const mark = svg ? '<span class="xbNavIcon" aria-hidden="true"></span>' : "";
        return `<li><button type="button" data-view="${h(v)}" translate="no"${words ? "" : ` title="${h(viewName(section, v))}"`}>${mark}<span${words || !svg ? "" : ' class="xbSr"'}>${h(viewName(section, v))}</span></button></li>`;
      }).join("")}</ul>`;
      for (const mark of nav.querySelectorAll(".xbNavIcon")) {
        const svg = X.viewIcon(state.model.views[mark.closest("[data-view]").dataset.view]);
        mark.style.setProperty("--xb-icon", `url("data:image/svg+xml,${encodeURIComponent(svg)}")`);
      }
      // A view with no icon of its own takes the navigator's (`alternateIcon`), and the one shown `activedIcon`
      // (71 of 6,539 navigators; INFERRED (eeeeeee)).
      const alt = icons ? X.svgIcon(st.alternateIcon) : { svg: "" }, on = icons ? X.svgIcon(st.activedIcon) : { svg: "" };
      if (alt.svg) {
        nav.style.setProperty("--xb-icon-off", `url("data:image/svg+xml,${encodeURIComponent(alt.svg)}")`);
        nav.style.setProperty("--xb-icon-on", `url("data:image/svg+xml,${encodeURIComponent(on.svg || alt.svg)}")`);
        for (const b of nav.querySelectorAll("button[data-view]")) {
          if (b.querySelector(".xbNavIcon")) continue;
          const mark = iconMark("", alt.css);
          mark.classList.add("xbNavAlt");
          b.prepend(mark);
          const name = b.querySelector("span:not(.xbNavIcon)");
          if (!words && name) { name.className = "xbSr"; b.title = name.textContent; }
        }
      }
    }
    nav.addEventListener("click", e => {
      const b = e.target.closest("button");
      if (!b || state.designing) return;
      if (b.dataset.view) showView(section, b.dataset.view); else step(section, Number(b.dataset.step), views);
    });
    applyVariant(nav, X.navVariant(d.advanced, d.variant, null), { items: "button[data-view], button[data-step]", active: 'button[aria-current="true"]', icons: ".xbNavIcon" });
    frame.appendChild(nav);
    syncNav(nav);
  };

  /**
   * A card's frame in one state (`DEFAULT`, `HOVER`) as CSS for `.xbCard`'s variables: its border, colour, shadow,
   * corners, text colour and picture (step 46). A picture is shown only from this server, as a view's is.
   */
  function cardLook(look) {
    const l = X.cardLook(look, state.item && state.item.id);
    const out = {};
    if (l.border) out.border = `${l.border.width} ${l.border.type} ${colour(l.border.color) || "var(--light-400)"}`;
    const bg = colour(l.color);
    if (bg) out.bg = bg;
    const shc = l.shadow && colour(l.shadow.color);
    if (shc) out.shadow = `${l.shadow.x} ${l.shadow.y} ${l.shadow.blur} ${l.shadow.spread} ${shc}`;
    if (l.radius) out.radius = l.radius;
    const ink = colour(l.ink);
    if (ink) out.ink = ink;
    const pic = l.picture && D.safeUrl(l.picture.url, true);
    if (pic && ownUrl(pic)) { out.img = `url("${String(pic).replace(/["\\]/g, "")}")`; out.imgsize = l.picture.size; }
    return out;
  }

  /**
   * A Card (ADR-361 §5.16, format §5.7): a frame holding a layout of its own, and when its `HOVER` state is on, a second
   * layout shown while it is pointed at or has the focus. A link (a page, a view, a window, an address) makes the whole
   * card one, unless the card holds a control, which a link cannot hold.
   */
  DRAW["common/card"] = (w, frame) => {
    const c = isObj(w.config) ? w.config : {};
    const card = document.createElement("div");
    card.className = "xbCard";
    const set = (prefix, look) => { for (const [k, v] of Object.entries(cardLook(look))) card.style.setProperty(`--xb-${prefix}${k}`, v); };
    set("", c.DEFAULT);
    const hover = isObj(c.HOVER) && c.HOVER.enable === true;
    if (hover) { card.classList.add("lit"); set("h", c.HOVER); }
    const face = slot => {
      const f = document.createElement("div");
      f.className = `xbCardFace ${slot === "HOVER" ? "hover" : "rest"}`;
      f.appendChild(drawLayout(X.widgetLayout(w, slot, state.size, state.model.mainSize), document.createElement("div"), w));
      return f;
    };
    card.appendChild(face("DEFAULT"));
    // The builder shows the card at rest; its pointed-at state is edited on its own.
    if (hover && !state.designing && isObj(w.layouts) && w.layouts.HOVER) {
      card.classList.add("swaps");
      card.appendChild(face("HOVER"));
      // Its turn to the pointed-at face (step 46), for a reader who has not asked for less motion.
      const move = X.cardTransition(c);
      if (move && !calmReader()) card.classList.add("moves", `xbCT-${move.type}`, ...(move.down ? ["down"] : []));
      // Its second face's widgets one after another as it turns (step 78), each a share of the pace later; not for a
      // reader who asked for less motion.
      const each = X.cardOneByOne(c);
      if (each && !calmReader()) {
        const second = card.querySelector(":scope > .hover");
        second.classList.add("xb1b", `xb1b-${each.type}`);
        second.style.setProperty("--xb-1b-ms", `${each.ms}ms`);
        [...second.querySelectorAll(".xbWidget")].filter(x => x.closest(".xbCardFace") === second).forEach((x, i) => x.style.setProperty("--xb-1b-i", String(i)));
      }
      // A card of words alone, with no link and no control, is reached and turned without a mouse: it takes the
      // focus, and a tap turns it; both faces stay readable to a screen reader (ux round 23, K2).
      const lp0 = isObj(c.linkParam) && c.linkParam.linkType && c.linkParam.linkType !== "NONE";
      if (!lp0 && !X.holdsControls(state.model, w)) {
        card.classList.add("plain");
        card.tabIndex = 0;
        card.setAttribute("role", "group");
        card.setAttribute("aria-label", D.stripTags(w.label || "") || t("Card"));
        card.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); turn.flip(); } });
      }
    }
    // Its pointed-at look and face, set by one class (ux round 24, K-1 to K-4).
    const turn = hover && !state.designing ? turns(card) : null;
    if (turn && card.classList.contains("swaps") && !(isObj(c.linkParam) && c.linkParam.linkType && c.linkParam.linkType !== "NONE")) {
      // A tap turns it and a second tap turns it back, away from a control on it; a mouse turns it by being over it.
      card.addEventListener("click", e => {
        if (turn.mouse()) return;
        const hit = e.target.closest("a, button, input, select, textarea, [tabindex]");
        if (hit && hit !== card && card.contains(hit)) return;
        turn.flip();
      });
    }
    const lp = isObj(c.linkParam) && c.linkParam.linkType && c.linkParam.linkType !== "NONE" ? c.linkParam : null;
    if (!lp || state.designing || X.holdsControls(state.model, w)) { frame.appendChild(card); return; }
    // A link is named by what the card says at rest: its pointed-at face replaces that on the screen, and would
    // otherwise replace it in the name the moment the link takes the focus (third ux review).
    const rest = card.querySelector(":scope > .rest");
    rest.id = `xbCardRest-${w.id}`;
    card.querySelector(":scope > .hover")?.setAttribute("aria-hidden", "true");
    const link = linked(card, lp);
    if (link !== card && (rest.textContent || "").trim()) link.setAttribute("aria-labelledby", rest.id);
    frame.appendChild(link);
  };

  /**
   * What turns a card, as one class (ux round 24): a mouse over it, the focus inside its second face, or a tap, Enter or
   * Space, which turn it and turn it back. A touch is not a hover: the browser keeps :hover after a tap, so a card turned
   * by a tap could not be turned back by another (K-2). A focus leaving the card puts it back at rest.
   */
  function turns(card) {
    let pointed = false, flipped = false, inside = false, lastMouse = false;
    const show = () => card.classList.toggle("on", pointed !== flipped || inside);
    const inHover = el => { const f = el && el.closest && el.closest(".xbCardFace"); return !!f && f.parentElement === card && f.classList.contains("hover"); };
    card.addEventListener("pointerdown", e => { lastMouse = e.pointerType === "mouse" || e.pointerType === "pen"; });
    card.addEventListener("pointerenter", e => { if (e.pointerType === "mouse" || e.pointerType === "pen") { lastMouse = true; pointed = true; show(); } });
    card.addEventListener("pointerleave", e => { if (e.pointerType === "mouse" || e.pointerType === "pen") { pointed = false; flipped = false; show(); } });
    card.addEventListener("focusin", e => { inside = inHover(e.target); show(); });
    card.addEventListener("focusout", e => {
      if (card.contains(e.relatedTarget)) inside = inHover(e.relatedTarget);
      else { inside = false; flipped = false; }
      show();
    });
    return { flip: () => { flipped = !flipped; show(); }, mouse: () => lastMouse };
  }

  /** The address a Share widget gives: this experience as a reader opens it, on the page shown. */
  function shareUrl() {
    const page = state.page && state.page !== state.model.home ? `#page=${encodeURIComponent(state.page)}` : "";
    return `${location.origin}${location.pathname}?id=${encodeURIComponent(ITEM_ID)}${page}`;
  }

  /** The QR encoder, loaded from this server once (the console's `qrcode.js`, vendored, MIT). */
  let qrLoading = null;
  function loadQr() {
    if (window.qrcode) return Promise.resolve(true);
    if (!qrLoading) qrLoading = new Promise(done => {
      const tag = document.createElement("script");
      tag.src = "qrcode.js";
      tag.onload = () => done(true);
      tag.onerror = () => done(false);
      document.head.appendChild(tag);
    });
    return qrLoading;
  }

  /** An address as a QR code: whole pixels per module and four of quiet zone, black on white, as a camera reads it. */
  async function drawQr(holder, text) {
    if (!await loadQr()) { holder.textContent = t("The QR code could not be drawn."); return; }
    const qr = window.qrcode(0, "M");
    qr.addData(text);
    qr.make();
    const n = qr.getModuleCount(), quiet = 4, side = n + 2 * quiet;
    let d = "";
    for (let row = 0; row < n; row++) for (let col = 0; col < n; col++) if (qr.isDark(row, col)) d += `M${col + quiet} ${row + quiet}h1v1h-1z`;
    holder.innerHTML = `<svg viewBox="0 0 ${side} ${side}" width="${side * 3}" height="${side * 3}" role="img" aria-label="${h(t("QR code of this experience's address"))}"`
      + ` shape-rendering="crispEdges"><rect width="${side}" height="${side}" fill="#fff"/><path d="${d}" fill="#000"/></svg>`;
  }

  /** Copies text, saying so in `says`; where the browser refuses, the text is put in a box, selected, to copy by hand. */
  async function copyText(text, says, box) {
    try {
      await navigator.clipboard.writeText(text);
      says.textContent = t("Copied.");
    } catch {
      if (box) { box.hidden = false; box.select(); }
      says.textContent = t("Copy it from the box: the browser did not allow it here.");
    }
  }

  /** A small modal window for Share: its content filled once, Escape and × close it, the focus goes back to `opener`. */
  let shareWindowSeq = 0;
  function shareWindow(label, opener, fill) {
    const dlg = document.createElement("dialog");
    dlg.className = "xbDialog xbShareDialog";
    // A visible title, the window's name (minor finding, review 30): the reader sees what it is, not only hears it.
    const head = document.createElement("h2");
    head.className = "xbShareHead";
    head.id = `xbShareHead${++shareWindowSeq}`;
    head.textContent = label;
    dlg.setAttribute("aria-labelledby", head.id);
    const close = document.createElement("button");
    close.type = "button"; close.className = "xbDialogClose"; close.textContent = "×"; close.setAttribute("aria-label", t("Close"));
    close.addEventListener("click", () => dlg.close());
    const body = document.createElement("div");
    body.className = "xbDialogBody";
    body.appendChild(head);
    dlg.append(close, body);
    dlg.addEventListener("close", () => { dlg.remove(); if (opener.isConnected) opener.focus(); });
    dlg.addEventListener("click", e => { if (e.target === dlg) dlg.close(); });
    fill(body);
    ($("xbApp") || document.body).appendChild(dlg);
    dlg.showModal();
    close.focus();
  }

  /** A Share widget's tools in `host`: each item it enables, in its order (format §5.8). */
  // Each way to share as an icon (§5.35 step 66): drawn here, not a site's mark; a site is named by its own letters.
  const SHARE_GLYPH = { sharelink: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M6.5 9.5l3-3M7 4.5l1.2-1.2a2.5 2.5 0 013.5 3.5L10.5 8M9 11.5l-1.2 1.2a2.5 2.5 0 01-3.5-3.5L5.5 8" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"/></svg>', email: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M2 4h12v8H2zM2 4l6 5 6-5" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/></svg>', qrcode: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M2 2h5v5H2zM9 2h5v5H9zM2 9h5v5H2z" fill="none" stroke="currentColor" stroke-width="1.4"/><path d="M4 4h1v1H4zM11 4h1v1h-1zM4 11h1v1H4zM9 9h2v2H9zM12 12h2v2h-2zM12 9h2v1h-2zM9 12h1v2H9z" fill="currentColor"/></svg>', embed: '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M5.5 4.5L2 8l3.5 3.5M10.5 4.5L14 8l-3.5 3.5M9 3l-2 10" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>' };
  const SHARE_MONO = { facebook: "f", twitter: "X", linkedin: "in", pinterest: "P" };

  /** A way to share drawn as the widget's design says: its icon in a button of its size, its name under it or hidden. */
  function shareFace(el, id, words, look) {
    const ico = document.createElement("span");
    ico.className = "xbShareIco";
    ico.setAttribute("aria-hidden", "true");
    if (SHARE_GLYPH[id]) ico.innerHTML = SHARE_GLYPH[id];
    else { ico.textContent = SHARE_MONO[id] || ""; ico.classList.add("mono"); ico.setAttribute("translate", "no"); }
    const name = document.createElement("span");
    name.className = look.hideLabel ? "xbSr" : "xbShareLbl";
    name.append(...words);
    if (look.hideLabel) el.title = name.textContent.trim();
    el.replaceChildren(ico, name);
  }

  function shareTools(w, host, inWindow = false) {
    const items = X.shareItems(w);
    // The design is the row's (`inline.design`): a pop-up Share's window shows its ways to share in the page's own look.
    const look = inWindow ? X.shareDesign({}) : X.shareDesign(w);
    const url = shareUrl();
    const title = state.item.title || "";
    const tools = document.createElement("div");
    tools.className = ["xbShareTools", "faces", look.size, look.down && !inWindow ? "down" : ""].join(" ").trim();
    if (look.fill) tools.style.setProperty("--xb-share-fill", look.fill);
    if (look.radius) tools.style.setProperty("--xb-share-rad", look.radius);
    if (look.iconInk) tools.style.setProperty("--xb-share-ink", look.iconInk);
    if (look.labelInk) tools.style.setProperty("--xb-share-label", look.labelInk);
    if (look.fill) tools.classList.add("filled");
    const says = document.createElement("p");
    says.className = "xbShareSays";
    says.setAttribute("aria-live", "polite");
    const more = [];
    const names = { facebook: "Facebook", twitter: "X", linkedin: "LinkedIn", pinterest: "Pinterest" };
    for (const id of items) {
      if (id === "sharelink") {
        const box = document.createElement("input");
        box.type = "text"; box.readOnly = true; box.value = url; box.hidden = true; box.className = "xbShareBox";
        box.setAttribute("aria-label", t("Address of this experience"));
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = t("Copy link");
        b.addEventListener("click", () => copyText(url, says, box));
        shareFace(b, id, [b.textContent], look);
        tools.appendChild(b);
        more.push(box);
      } else if (id === "email" || names[id]) {
        const a = document.createElement("a");
        a.href = X.shareTarget(id, url, title);
        if (id !== "email") { a.target = "_blank"; a.rel = "noopener noreferrer"; }
        a.innerHTML = id === "email" ? h(t("Email")) : `<span translate="no">${h(names[id])}</span><span class="xbSr"> ${h(t("(opens in a new tab)"))}</span>`;
        shareFace(a, id, [...a.childNodes], look);
        if (look.hideLabel && id !== "email") a.title = names[id];
        tools.appendChild(a);
      } else if ((id === "qrcode" || id === "embed") && !inWindow) {
        // In a row the widget is a strip: the code opens in a window of its own rather than inside it.
        const b = document.createElement("button");
        b.type = "button";
        b.setAttribute("aria-haspopup", "dialog");
        b.textContent = t(id === "qrcode" ? "QR code" : "Embed code");
        b.addEventListener("click", () => shareWindow(t(id === "qrcode" ? "QR code" : "Embed code"), b, body => {
          const panel = document.createElement("div");
          panel.className = "xbSharePanel";
          const said = document.createElement("p");
          said.className = "xbShareSays";
          said.setAttribute("aria-live", "polite");
          body.append(panel);
          if (id === "embed") body.append(said);
          sharePanel(id, panel, url, title, said);
        }));
        shareFace(b, id, [b.textContent], look);
        tools.appendChild(b);
      } else if (id === "qrcode" || id === "embed") {
        const panel = document.createElement("div");
        panel.className = "xbSharePanel";
        panel.id = `xbShare-${w.id}-${id}`;
        panel.hidden = true;
        const b = document.createElement("button");
        b.type = "button";
        b.setAttribute("aria-expanded", "false");
        b.setAttribute("aria-controls", panel.id);
        b.textContent = t(id === "qrcode" ? "QR code" : "Embed code");
        b.addEventListener("click", () => {
          const open = panel.hidden;
          panel.hidden = !open;
          b.setAttribute("aria-expanded", String(open));
          if (open && !panel.dataset.drawn) {
            panel.dataset.drawn = "1";
            sharePanel(id, panel, url, title, says);
          }
        });
        shareFace(b, id, [b.textContent], look);
        tools.appendChild(b);
        more.push(panel);
      }
    }
    host.append(tools, ...more, says);
  }

  /** A QR code of the address, or the code that embeds it with a button to copy it, drawn into `panel`. */
  function sharePanel(id, panel, url, title, says) {
    if (id === "qrcode") {
      panel.classList.add("qr");
      const hint = document.createElement("p");
      hint.className = "xbQrHint";
      hint.textContent = t("Scan it with a phone's camera to open this experience there.");
      const code = document.createElement("div");
      const where = document.createElement("p");
      where.className = "xbQrUrl";
      where.setAttribute("dir", "ltr");
      where.setAttribute("translate", "no");
      where.textContent = url;
      panel.append(hint, code, where);
      drawQr(code, url);
      return;
    }
    const code = `<iframe src="${url}" width="100%" height="600" frameborder="0" allowfullscreen title="${title.replace(/"/g, "&quot;")}"></iframe>`;
    const area = document.createElement("textarea");
    area.readOnly = true; area.rows = 4; area.value = code; area.className = "xbShareBox";
    area.setAttribute("aria-label", t("Embed code"));
    const copy = document.createElement("button");
    copy.type = "button";
    copy.textContent = t("Copy the code");
    copy.addEventListener("click", () => copyText(code, says, area));
    panel.append(area, copy);
  }

  /** A Share widget (ADR-361 §5.16, format §5.8): its tools in a row (`INLINE`), or behind one Share button (`POPUP`). */
  /**
   * Login (ADR-361 §5.35 step 2, format §5.26): *Sign in* for a reader who is not, through this server's sign-in page,
   * which brings them back here — to the page `afterLoginLinkParam` names, when it names one; the account's name and
   * *Sign out* for one who is. `quickStyleMode: "ICON_ONLY"` draws the button as an icon with its name.
   */
  DRAW["common/login"] = (w, frame) => {
    const f = isObj(w.config) && isObj(w.config.functionConfig) ? w.config.functionConfig : {};
    const iconOnly = f.quickStyleMode === "ICON_ONLY";
    const wrap = document.createElement("div");
    wrap.className = "xbLogin";
    const me = state.me && state.me.authenticated ? state.me : null;
    const icon = `<svg viewBox="0 0 24 24" aria-hidden="true">${X.iconOf("common/login")}</svg>`;
    const pageAfter = l => (isObj(l) && l.linkType === "PAGE" && state.model.pages[l.value] && X.pageKind(state.model.pages[l.value]) !== "LINK" ? `#page=${encodeURIComponent(X.shownPage(state.model, l.value))}` : "");
    if (!me) {
      const a = document.createElement("a");
      a.className = "xbLoginBtn";
      const back = location.pathname + location.search + (pageAfter(f.afterLoginLinkParam) || location.hash);
      a.href = `/rest/login?return=${encodeURIComponent(back)}`;
      a.innerHTML = iconOnly ? `${icon}<span class="xbSr">${h(t("Sign in"))}</span>` : `${icon}<span>${h(t("Sign in"))}</span>`;
      if (state.designing) a.addEventListener("click", e => e.preventDefault());
      wrap.appendChild(a);
    } else {
      const who = document.createElement("span");
      who.className = iconOnly ? "xbSr" : "xbLoginWho";
      who.setAttribute("translate", "no");
      who.textContent = me.fullName || me.name || "";
      const b = document.createElement("button");
      b.type = "button";
      b.className = "xbLoginBtn";
      // Icon only, signed in: the account's initials, not the sign-in glyph, and the button says whose session it ends
      // (ux review of §5.35 step 2: both states looked the same).
      const whoName = me.fullName || me.name || "";
      const initials = whoName.split(/[\s._@-]+/).filter(Boolean).slice(0, 2).map(x => x.charAt(0).toLocaleUpperCase()).join("") || "?";
      b.innerHTML = iconOnly ? `<span class="xbLoginInitials" aria-hidden="true" translate="no">${h(initials)}</span><span aria-hidden="true">${h(t("Sign out"))}</span><span class="xbSr">${h(t("Sign out, {0}", whoName))}</span>` : `<span>${h(t("Sign out"))}</span>`;
      if (iconOnly) b.title = t("Sign out, {0}", whoName);
      b.addEventListener("click", async () => {
        if (state.designing) return;
        b.disabled = true;
        try { await api("/rest/auth/logout", { f: "json" }, { method: "POST" }); } catch { /* the session may be gone already */ }
        try { sessionStorage.removeItem("gis-token"); } catch { /* private mode */ }
        const after = pageAfter(f.afterLogoutLinkParam);
        if (after) location.hash = after;
        location.reload();
      });
      wrap.append(who, b);
    }
    frame.appendChild(wrap);
  };

  /**
   * Language Switcher (format §5.26): a button naming the language shown (`type: "dropdown"`), or a globe alone
   * (`"button"`), opening the experience's languages as a menu. A choice opens the experience again in that language
   * and is kept for it; the focus comes back to the switcher. Not a `<select>`: one that reloads on an arrow key takes
   * the reader somewhere they did not ask to go (WCAG 3.2.2, ux review of §5.35 step 2). The menu is drawn over the
   * page, not inside the widget's box, which clips it.
   */
  DRAW["common/language-switcher"] = (w, frame) => {
    const c = isObj(w.config) ? w.config : {};
    const langs = X.languagesOf(state.raw);
    const now = state.designing ? langs.main : state.locale || langs.main;
    const nowLabel = (langs.list.find(l => l.value === now) || {}).label || now;
    const name = D.stripTags(w.label || "") || t("Language");
    const iconOnly = c.type === "button";
    const wrap = document.createElement("div");
    wrap.className = "xbLang";
    const b = document.createElement("button");
    b.type = "button";
    b.className = "xbLangBtn";
    b.dataset.langOf = w.id;
    b.setAttribute("aria-haspopup", "menu");
    b.setAttribute("aria-expanded", "false");
    const icon = c.useIcon !== false || iconOnly ? `<svg viewBox="0 0 24 24" aria-hidden="true">${X.iconOf("common/language-switcher")}</svg>` : "";
    b.innerHTML = iconOnly
      ? `${icon}<span class="xbSr">${h(t("Language: {0}", nowLabel))}</span>`
      : `${icon}<span translate="no" lang="${h(now)}">${h(nowLabel)}</span><span class="xbLangCaret" aria-hidden="true">▾</span>`;
    if (iconOnly) b.title = t("Language: {0}", nowLabel);
    else b.setAttribute("aria-label", t("Language: {0}", nowLabel));
    const go = v => {
      if (state.designing || v === now) return;
      keep("locale", v === langs.main ? "" : v);
      try { sessionStorage.setItem("graticula-xb-refocus", `lang:${w.id}`); } catch { /* private mode */ }
      const q = new URLSearchParams(location.search);
      q.delete("locale");
      if (v !== langs.main) q.set("locale", v);
      location.assign(`${location.pathname}?${q}${location.hash}`);
    };
    let menu = null;
    const close = back => {
      if (!menu) return;
      // Cleared before it is removed: removing it blurs its focused item, and that focusout closes it again.
      const m = menu; menu = null; m.remove();
      b.setAttribute("aria-expanded", "false");
      if (back) b.focus();
    };
    const open = () => {
      menu = document.createElement("ul");
      menu.className = "xbLangList";
      menu.setAttribute("role", "menu");
      menu.setAttribute("aria-label", name);
      for (const l of langs.list) {
        const li = document.createElement("li");
        li.setAttribute("role", "none");
        const o = document.createElement("button");
        o.type = "button";
        o.setAttribute("role", "menuitemradio");
        o.setAttribute("aria-checked", String(l.value === now));
        o.tabIndex = -1;
        o.lang = l.value;
        o.setAttribute("translate", "no");
        o.textContent = l.label;
        o.addEventListener("click", () => { close(false); go(l.value); });
        li.appendChild(o);
        menu.appendChild(li);
      }
      // Placed under the button, over the page, kept inside the window (or above the button when there is no room below).
      $("xbApp").appendChild(menu);
      const r = b.getBoundingClientRect(), mh = menu.offsetHeight, rtl = getComputedStyle(b).direction === "rtl";
      const below = window.innerHeight - r.bottom - 8 >= Math.min(mh, 160) || r.top < mh;
      menu.style.top = `${Math.max(4, below ? r.bottom + 4 : r.top - mh - 4)}px`;
      if (rtl) menu.style.right = `${Math.max(4, window.innerWidth - r.right)}px`; else menu.style.left = `${Math.max(4, Math.min(r.left, window.innerWidth - menu.offsetWidth - 4))}px`;
      b.setAttribute("aria-expanded", "true");
      const items = [...menu.querySelectorAll("button")];
      (items.find(x => x.getAttribute("aria-checked") === "true") || items[0])?.focus();
      menu.addEventListener("keydown", e => {
        const at = items.indexOf(document.activeElement);
        const to = e.key === "ArrowDown" ? (at + 1) % items.length : e.key === "ArrowUp" ? (at - 1 + items.length) % items.length
          : e.key === "Home" ? 0 : e.key === "End" ? items.length - 1 : -1;
        if (to >= 0) { e.preventDefault(); items[to].focus(); }
        else if (e.key === "Escape") { e.preventDefault(); close(true); }
        else if (e.key === "Tab") close(false);
      });
      menu.addEventListener("focusout", e => { if (menu && !menu.contains(e.relatedTarget) && e.relatedTarget !== b) close(false); });
    };
    b.addEventListener("click", () => { if (menu) close(true); else open(); });
    b.addEventListener("keydown", e => { if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !menu) { e.preventDefault(); open(); } });
    document.addEventListener("pointerdown", e => { if (menu && !menu.contains(e.target) && !b.contains(e.target)) close(false); });
    wrap.appendChild(b);
    frame.appendChild(wrap);
  };

  /**
   * Theme Mode Switcher (format §5.27): light or dark, a switch the reader turns, kept for this experience in this
   * browser. `iconColor` and `iconSize` style its icon, as the survey's widgets set them.
   */
  DRAW["common/theme-mode"] = (w, frame) => {
    const c = isObj(w.config) ? w.config : {};
    const b = document.createElement("button");
    b.type = "button";
    b.className = "xbThemeMode";
    b.setAttribute("aria-pressed", String(state.mode === "dark"));
    b.setAttribute("aria-label", D.stripTags(w.label || "") && !/^Theme mode/i.test(D.stripTags(w.label || "")) ? D.stripTags(w.label) : t("Dark mode"));
    const size = Number(c.iconSize);
    b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"${Number.isFinite(size) && size >= 12 && size <= 96 ? ` width="${size}" height="${size}"` : ""}>${X.iconOf("common/theme-mode")}</svg>`;
    if (typeof c.iconColor === "string" && /^(#[0-9a-f]{3,8}|var\(--[\w-]+\)|rgba?\([\d\s.,%]+\))$/i.test(c.iconColor.trim())) b.style.color = c.iconColor.trim();
    b.addEventListener("click", () => {
      if (state.designing) return;
      const next = state.mode === "dark" ? "light" : "dark";
      keep("mode", next === "dark" ? "dark" : "");
      themeMode(next);
      for (const x of document.querySelectorAll(".xbThemeMode")) x.setAttribute("aria-pressed", String(next === "dark"));
    });
    frame.appendChild(b);
  };

  /**
   * Timeline (ADR-361 §5.35 step 3, format §5.28): the time the layers are shown at, stepped by a slider, the arrows
   * beside it, or Play. On a web map it filters the map's layers that have time; on layers of its own, every map
   * layer, table, list and chart reading them. A switch turns the filtering off, and the layers show all their time.
   * Play does not start by itself for a reader who asks for less motion, and the sentence saying the time is spoken
   * when it stops, not at every frame.
   */
  DRAW["common/timeline"] = (w, frame) => {
    const label = D.stripTags(w.label || "") || t("Timeline");
    const wrap = document.createElement("div");
    wrap.className = "xbTimeline";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    const uid = `xbTl-${String(w.id).replace(/[^\w-]/g, "_")}`;
    wrap.innerHTML = `<p class="xbTlNow" id="${uid}-now" aria-live="polite">${h(t("Reading the layers' time…"))}</p>`;
    frame.appendChild(wrap);
    timelineStart(w, wrap, uid, label).catch(e => { wrap.innerHTML = `<p class="xbBox">${h(t("Could not be drawn: {0}", failure(e)))}</p>`; });
  };

  /** The layers a Timeline filters and how, read once its map or layers are ready. */
  async function timelineStart(w, wrap, uid, label) {
    const m = state.model;
    const own = X.timelineOptions(w).source === "FEATURE_LAYER";
    let ctx = null, timed = [];
    if (own) {
      for (const use of Array.isArray(w.useDataSources) ? w.useDataSources : []) {
        const ds = use && (use.mainDataSourceId || use.dataSourceId);
        const src = X.layerSource(m, use);
        if (!ds || !src) continue;
        const layer = await Dash.layerFor(src).catch(() => null);
        const ti = layer && layer.info && layer.info.timeInfo;
        if (ti && ti.startTimeField) timed.push({ sid: `xbt:${w.id}:${ds}`, ti });
      }
    } else {
      const mapId = (Array.isArray(w.useMapWidgetIds) ? w.useMapWidgetIds : [])[0]
        || Object.keys(m.widgets).find(id => X.kindOf(m.widgets[id].uri) === "arcgis/arcgis-map");
      // The map may be drawn after this widget: it is waited for, a few seconds at most.
      for (let i = 0; mapId && !Dash.state.maps.has(mapId) && i < 50 && wrap.isConnected; i++) await new Promise(r => setTimeout(r, 200));
      ctx = mapId && Dash.state.maps.has(mapId) ? await Dash.state.maps.get(mapId) : null;
      if (!ctx) { wrap.innerHTML = `<p class="xbBox">${h(t("{0} follows a map, and there is none drawn here.", label))}</p>`; return; }
      timed = [...ctx.layers.values()].filter(l => l.info && l.info.timeInfo && l.info.timeInfo.startTimeField).map(l => ({ layer: l, ti: l.info.timeInfo }));
    }
    if (!timed.length) { wrap.innerHTML = `<p class="xbBox">${h(t("No layer here has time, so {0} has nothing to show.", label))}</p>`; return; }
    const o = X.timelineOptions(w, ctx ? ctx.webmap : null);
    const extent = X.timeExtentOf(timed.map(x => x.ti));
    const fromMin = o.start && o.start.value === "MIN" && !(o.start.offset && Number(o.start.offset.val));
    const start = fromMin && extent ? X.timeFloor(extent[0], o.step && o.step.unit) : X.timeBound(o.start, extent), end = X.timeBound(o.end, extent);
    const stops = X.timeStops(start, end, o);
    if (stops.length < 2) { wrap.innerHTML = `<p class="xbBox">${h(t("The layers' time has no span to step through."))}</p>`; return; }
    const last = stops.length - 2;
    const lang = document.documentElement.lang || undefined;
    let at = o.at !== null ? Math.max(0, stops.findIndex((s, i) => i <= last && stops[i + 1] > o.at)) : 0;
    let on = o.filter, playing = null;
    // A step's end is open — the next one's start — so it is said as the last moment inside it (ux review of step 3).
    const say = (lo, hi, closed) => (lo === hi ? X.timeText(lo, o.accuracy, lang) : X.timeRangeText(lo, closed ? hi : Math.max(lo, hi - 1), o.accuracy, lang));
    wrap.innerHTML = `<div class="xbTlHead"><p class="xbTlNow" id="${uid}-now" aria-live="polite"></p>`
      + `<label class="xbCheck"><input type="checkbox" class="xbTlOn"${on ? " checked" : ""}> ${h(t("Show only this time"))}</label></div>`
      + `<div class="xbTlBar">`
      + `<button type="button" class="xbTlStep" data-step="-1" aria-label="${h(t("Earlier"))}" title="${h(t("Earlier"))}"><svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M10 3 5 8l5 5" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/></svg></button>`
      + (o.play ? `<button type="button" class="xbTlPlay">${h(t("Play"))}</button>` : "")
      + `<button type="button" class="xbTlStep" data-step="1" aria-label="${h(t("Later"))}" title="${h(t("Later"))}"><svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M6 3l5 5-5 5" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/></svg></button>`
      + `<div class="xbTlTrack"><input type="range" class="xbTlRange" id="${uid}-r" min="0" max="${last}" step="1" value="${at}" aria-label="${h(t("Time shown"))}">`
      // The slider's own value says the time; its ends are for the eye only.
      + `<p class="xbTlEnds" aria-hidden="true"><span>${h(X.timeText(stops[0], o.accuracy, lang))}</span><span>${h(X.timeText(stops[stops.length - 1], o.accuracy, lang))}</span></p></div>`
      + `</div>`;
    const now = wrap.querySelector(".xbTlNow"), range = wrap.querySelector(".xbTlRange"), play = wrap.querySelector(".xbTlPlay"), box = wrap.querySelector(".xbTlOn");
    const where = new Map(); // a map layer's op id, or a source id → its SQL
    const apply = async () => {
      const [lo, hi] = X.timeWindow(stops, at, o.strategy);
      const text = say(lo, hi, at === last || o.strategy === "INSTANT");
      now.textContent = on ? t("Time: {0}", text) : t("All time is shown; the slider is at {0}.", text);
      range.value = at;
      range.setAttribute("aria-valuetext", text);
      wrap.classList.toggle("xbTlOff", !on);
      // Dimmed, not disabled: a button that disables itself under the focus drops it to the page (WCAG 2.4.3).
      for (const b of wrap.querySelectorAll(".xbTlStep")) b.setAttribute("aria-disabled", String(Number(b.dataset.step) < 0 ? at <= 0 : at >= last));
      if (state.designing) return;
      where.clear();
      for (const x of timed) {
        let sql = "";
        try { sql = on ? X.timeWhere(x.ti, lo, hi, at === last || o.strategy === "INSTANT") : ""; } catch { sql = ""; }
        where.set(x.sid || x.layer.op.id, sql);
      }
      if (ctx) await ctx.refilter();
      else for (const x of timed) await Dash.select(x.sid, where.get(x.sid) ? { where: where.get(x.sid) } : null, [], { quiet: true });
    };
    if (ctx) {
      // The map asks each of its layers for its time when it filters them; another map's layers are not this one's.
      const timelines = Dash.state.timelines instanceof Map ? Dash.state.timelines : (Dash.state.timelines = new Map());
      timelines.set(w.id, { mapId: ctx.widget.id, where });
      Dash.state.layerTime = (id, l) => {
        const parts = [...timelines.values()].filter(r => r.mapId === id && r.where.get(l.op.id)).map(r => r.where.get(l.op.id));
        return parts.length > 1 ? parts.map(p => `(${p})`).join(" AND ") : parts[0] || "";
      };
    }
    const stop = () => {
      if (!playing) return;
      clearInterval(playing); playing = null;
      if (play) { play.textContent = t("Play"); delete play.dataset.playing; }
      if (document.activeElement !== range) now.setAttribute("aria-live", "polite");
      apply();
    };
    const go = to => { at = Math.max(0, Math.min(last, to)); return apply(); };
    for (const b of wrap.querySelectorAll(".xbTlStep")) b.addEventListener("click", () => {
      if (b.getAttribute("aria-disabled") === "true") return;
      stop(); go(at + Number(b.dataset.step));
    });
    range.addEventListener("input", () => { stop(); go(Number(range.value)); });
    // On the slider its value is spoken; the sentence above would say the same again (ux review of step 3).
    range.addEventListener("focus", () => now.setAttribute("aria-live", "off"));
    range.addEventListener("blur", () => { if (!playing) now.setAttribute("aria-live", "polite"); });
    box.addEventListener("change", () => { on = box.checked; apply(); });
    const start2 = () => {
      if (state.designing || playing) return;
      if (at >= last) at = -1;
      if (play) { play.textContent = t("Pause"); play.dataset.playing = "true"; }
      // While it plays the sentence is not spoken at every frame; it is when it stops.
      now.setAttribute("aria-live", "off");
      playing = setInterval(() => {
        if (!wrap.isConnected) { clearInterval(playing); playing = null; return; }
        if (at >= last) { if (o.loop) at = -1; else { stop(); return; } }
        go(at + 1);
      }, o.speed);
    };
    if (play) play.addEventListener("click", () => (playing ? stop() : start2()));
    await apply();
    const calm = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (o.autoPlay && o.play && !calm) start2();
  }

  /**
   * Date Filter (ADR-361 §5.35 step 3, format §5.29): a day, or a range of days, keeping the features of its layers on
   * them — every map layer and widget reading those layers. A choice filters at once, or on Apply when the widget says
   * so; Clear shows every day again. A range whose first day is after its last is said so and not applied.
   */
  DRAW["common/date-filter"] = (w, frame) => {
    const label = D.stripTags(w.label || "") || t("Date filter");
    const o = X.dateFilterOptions(w);
    const layers = X.dateFilterLayers(w);
    const wrap = document.createElement("div");
    wrap.className = "xbDateFilter";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    frame.appendChild(wrap);
    if (!layers.length) {
      wrap.innerHTML = `<p class="xbBox">${h(state.designing ? t("Choose the layers {0} filters, and their date fields, in its settings.", label) : t("{0} has no layer to filter.", label))}</p>`;
      return;
    }
    const uid = `xbDf-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const kept = state.dateOn instanceof Map ? state.dateOn.get(w.id) : null;
    const val = kept || { from: o.from, to: o.to };
    // A form, so Enter in a box applies as Apply does (ux review 2 of step 3); the line under it describes both boxes.
    // INLINE is a calendar on the page (ADR-361 §5.35); the days it chooses are kept where the boxes keep them.
    wrap.innerHTML = `<form class="xbDfForm" novalidate>`
      + (o.inline
        ? `<input type="hidden" class="xbDfFrom" value="${h(val.from)}">` + (o.range ? `<input type="hidden" class="xbDfTo" value="${h(val.to)}">` : "")
          + `<div class="xbDfCal" role="group" aria-labelledby="${uid}-month" aria-describedby="${uid}-says"></div>`
        : `<div class="xbDfDays">`
          + `<label for="${uid}-from">${h(o.range ? t("From") : t("Day"))}</label><input type="date" id="${uid}-from" class="xbDfFrom" value="${h(val.from)}" aria-describedby="${uid}-says">`
          + (o.range ? `<label for="${uid}-to">${h(t("To"))}</label><input type="date" id="${uid}-to" class="xbDfTo" value="${h(val.to)}" aria-describedby="${uid}-says">` : "")
          + `</div>`)
      + `<div class="xbDfActs">`
      + (o.auto ? "" : `<button type="submit" class="xbDfApply">${h(t("Apply"))}</button>`)
      + `<button type="button" class="xbDfClear">${h(t("Clear"))}</button></div></form>`
      + `<p class="xbDfSays" id="${uid}-says" aria-live="polite"></p>`;
    const from = wrap.querySelector(".xbDfFrom"), to = wrap.querySelector(".xbDfTo"), says = wrap.querySelector(".xbDfSays");
    const lang = document.documentElement.lang || undefined;
    const dayText = v => X.timeText(Date.parse(`${v}T00:00:00Z`), "day", lang);
    const tell = (a, b) => { says.textContent = sentence(a, b); };
    const sentence = (a, b) => {
      return !a && !b ? t("Every day is shown.")
        : !o.range ? t("Day: {0}", dayText(a))
        : a && b ? t("Days: {0}", X.timeRangeText(Date.parse(`${a}T00:00:00Z`), Date.parse(`${b}T00:00:00Z`), "day", lang))
        : a ? t("Days: from {0}", dayText(a)) : t("Days: up to {0}", dayText(b));
    };
    // The calendar shows a choice before it is applied, so the line says so, and what to do next (ux review 1).
    const spanText = (a, b) => (o.range && a && b ? X.timeRangeText(Date.parse(`${a}T00:00:00Z`), Date.parse(`${b}T00:00:00Z`), "day", lang) : dayText(a));
    tell(val.from, o.range ? val.to : "");
    // A reversed pair is said under both boxes, and the last day has the focus to be put right; it clears once it is.
    const wrongNow = () => !!(o.range && from.value && to.value && from.value > to.value);
    const mark = wrong => { for (const el of [from, to]) if (el) el.setAttribute("aria-invalid", wrong ? "true" : "false"); };
    let refused = false, applied = { a: val.from, b: o.range ? val.to : "" };
    const apply = async () => {
      const a = from.value, b = to ? to.value : "";
      if (wrongNow()) {
        refused = true; mark(true);
        says.textContent = t("The first day is after the last. Nothing was applied.");
        to.focus();
        says.scrollIntoView({ block: "nearest" });
        return;
      }
      refused = false; mark(false);
      applied = { a, b };
      if (state.designing) { tell(a, b); return; }
      (state.dateOn instanceof Map ? state.dateOn : (state.dateOn = new Map())).set(w.id, { from: a, to: b });
      tell(a, b);
      for (const l of layers) {
        let where = "";
        try { where = X.dateWhere(l, a, o.range ? b : undefined); } catch { where = ""; }
        await Dash.select(`xbd:${w.id}:${l.ds}`, where ? { where } : null, [], { quiet: true });
      }
    };
    for (const el of [from, to]) if (el) el.addEventListener("change", () => {
      // A range on the calendar waits for its last day, so one choice does not change the map twice (ux review 1).
      if (o.inline && o.range && from.value && !to.value) {
        says.textContent = t(o.auto ? "From {0}. Choose the last day." : "From {0}. Choose the last day, then Apply.", dayText(from.value));
        return;
      }
      if (o.auto) { apply(); return; }
      if (refused && !wrongNow()) { refused = false; mark(false); tell(applied.a, applied.b); }
      if (o.inline && (from.value !== applied.a || (to ? to.value : "") !== applied.b)) {
        // And what the map shows meanwhile, which the calendar no longer marks (ux review 2).
        const chosen = spanText(from.value, to ? to.value : "");
        says.textContent = !applied.a && !applied.b ? t("Chosen: {0}. Press Apply to show it. Every day is shown now.", chosen)
          // One keyed sentence: the page translates a text node whole, so two joined would stay English (ux review 2 of
          // the Feature Report found the same in its heading). An open end is a dash, as a range is written.
          : t("Chosen: {0}. Press Apply to show it. Shown now: {1}.", chosen, !o.range || (applied.a && applied.b) ? spanText(applied.a, applied.b)
            : applied.a ? `${dayText(applied.a)} –` : `– ${dayText(applied.b)}`);
      }
    });
    wrap.querySelector(".xbDfForm").addEventListener("submit", e => { e.preventDefault(); apply(); });
    const cal = o.inline ? dateCalendar(wrap.querySelector(".xbDfCal"), uid, from, to, o.range, lang) : null;
    if (cal && !from.value) {
      // Opening on no day, the calendar shows the month of the first layer's latest day rather than today's.
      (async () => {
        try {
          const l = layers[0];
          const layer = await Dash.layerFor(X.layerSource(state.model, l.use));
          const body = await Dash.api(`${layer.url}/query`, { f: "json", where: "1=1",
            outStatistics: JSON.stringify([{ statisticType: "max", onStatisticField: l.start, outStatisticFieldName: "latest" }]) });
          const v = body && Array.isArray(body.features) && body.features[0] && body.features[0].attributes
            ? Object.values(body.features[0].attributes)[0] : null;
          const ms = typeof v === "number" ? v : typeof v === "string" ? Date.parse(v) : NaN;
          if (Number.isFinite(ms)) cal.showMonth(new Date(ms).toISOString().slice(0, 10));
        } catch { /* today's month stays */ }
      })();
    }
    wrap.querySelector(".xbDfClear").addEventListener("click", () => {
      from.value = ""; if (to) to.value = "";
      apply();
      if (cal) cal.redraw(true); else from.focus();
    });
  };

  /**
   * A Feature Report widget (ADR-361 §5.35 step 3, format §5.30): the records selected in its layer — on the map, in a
   * table, a list or by a Select widget — made into a report by one of its form's templates, by this server's report
   * engine (ADR-301, ADR-302), and downloaded. Its layer must be the form's own: the engine reads a report's records
   * through the form's layers. The reports made are listed under it for this visit, each to be downloaded again.
   */
  DRAW["common/feature-report"] = (w, frame) => {
    const label = D.stripTags(w.label || "") || t("Feature report");
    const o = X.reportOptions(w);
    const wrap = document.createElement("div");
    wrap.className = "xbReport";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    frame.appendChild(wrap);
    // The author's notices are the dashed slot of an unfinished widget; a reader's is a plain sentence (ux review 1).
    const box = text => { wrap.innerHTML = `<p class="${state.designing ? "xbBox" : "xbRpNote"}">${h(text)}</p>`; };
    if (!o.formId) { box(state.designing ? t("Choose the form {0} reports on, in its settings.", label) : t("{0} has no survey to report on.", label)); return; }
    if (!o.use) { box(state.designing ? t("Choose the layer whose selected records {0} reports on, in its settings.", label) : t("{0} has no layer to report on.", label)); return; }
    box(t("Loading…"));
    reportStart(w, wrap, o, label, box);
  };

  async function reportStart(w, wrap, o, label, box) {
    const author = state.designing;
    const form = encodeURIComponent(o.formId.toLowerCase());
    let info = null;
    try { info = await api(`/admin/forms/${form}/reports/templates`); } catch (e) { info = { failed: e && e.status }; }
    if (!wrap.isConnected) return;
    if (info.failed !== undefined) {
      // Reports are made for a member who may open the form (ADR-301 §5.5); an anonymous reader is told to sign in, with
      // a way to, back to this page (ux review 1: the page may have no Login widget).
      if (!token && !author) {
        const back = location.pathname + location.search + location.hash;
        wrap.innerHTML = `<p class="xbRpNote">${h(t("{0} makes reports for signed-in members.", label))} <a href="/rest/login?return=${h(encodeURIComponent(back))}">${h(t("Sign in"))}</a></p>`;
        return;
      }
      box(author ? t("The form this widget reports on is not on this server, or it is not shared with you.")
        : t("{0} can't be used: its survey is not shared with you.", label));
      return;
    }
    if (!info.published) { box(author ? t("This form is not published yet, so it has no records to report on.") : t("This survey isn't ready yet. Try again later.")); return; }
    const templates = X.reportTemplatesOffered(o.templates, (info.templates || []).map(x => x && x.name));
    if (!templates.length) { box(author ? t("The form has no report template yet. Add one in Forms, on the form's Results, under Reports.") : t("{0} has no report template yet.", label)); return; }
    let layer = null, client = null;
    try { layer = await Dash.layerFor(X.layerSource(state.model, o.use)); } catch { layer = null; }
    try { client = await api(`/forms/${form}/form.json`); } catch { client = null; }
    if (!wrap.isConnected) return;
    if (!layer) { box(author ? t("The layer whose records this widget reports on cannot be read.") : t("The records {0} reports on can't be read right now. Try again later.", label)); return; }
    if (client && client.publication && !X.surveyLayerMatches(client.publication, layer.url, location.origin)) {
      box(author ? t("The layer this widget follows is not the form's own layer, so its records cannot be put in a report.")
        : t("{0} can't make reports here. The app's author needs to connect it to the survey's own layer.", label));
      return;
    }
    const uid = `xbRp-${String(w.id).replace(/[^\w-]/g, "_")}`;
    const formats = Array.isArray(info.formats) && info.formats.length ? info.formats : ["docx"];
    const hidden = p => o.hide.includes(p);
    const most = Number(info.maximumRecords) || 100, mostPdf = Number(info.maximumPdfDocuments) || 25;
    const head = o.labels.records || t("Selected records");
    wrap.innerHTML = `<section class="xbRpRecords" aria-labelledby="${uid}-rec"><h3 class="xbRpHead" id="${uid}-rec"${o.labels.records ? ' translate="no"' : ""}>${h(head)}</h3>`
      + `<p class="xbRpCount" id="${uid}-count"></p><ul class="xbRpList"></ul></section>`
      + `<div class="xbRpFields">`
      + (hidden("selectTemplate") || templates.length < 2 ? ""
        : `<label for="${uid}-t">${h(o.labels.template || t("Template"))}</label><select id="${uid}-t" class="xbRpTemplate">${templates.map(n => `<option value="${h(n)}">${h(n.replace(/\.docx$/i, ""))}</option>`).join("")}</select>`)
      + (hidden("reportName") ? "" : `<label for="${uid}-n">${h(t("File name"))}</label><input id="${uid}-n" class="xbRpName" value="${h(o.name)}" placeholder="${h(t("The form's title and the record's number"))}" aria-describedby="${uid}-n-hint">`
        + `<p class="xbHint xbRpSpan" id="${uid}-n-hint"></p>`)
      + (hidden("outputFormat") || formats.length < 2 ? ""
        : `<label for="${uid}-f">${h(t("Format"))}</label><select id="${uid}-f" class="xbRpFormat">${formats.map(f => `<option value="${h(f)}">${h(f === "pdf" ? t("PDF (.pdf)") : t("Word (.docx)"))}</option>`).join("")}</select>`)
      + (hidden("fileOptions") ? "" : `<label for="${uid}-m" class="xbRpMulti" hidden>${h(t("Several records"))}</label><select id="${uid}-m" class="xbRpMode xbRpMulti" hidden>`
        + `<option value="separate">${h(t("A document for each record"))}</option><option value="merged">${h(t("One document for them all"))}</option></select>`)
      + `</div><button type="button" class="xbRpMake" aria-describedby="${uid}-count ${uid}-says">${h(o.labels.make || t("Generate report"))}</button>`
      + `<p class="xbRpSays" id="${uid}-says" aria-live="polite"></p>`
      + `<section class="xbRpRecent" aria-labelledby="${uid}-recent" hidden><h3 class="xbRpHead" id="${uid}-recent"${o.labels.recent ? ' translate="no"' : ""}>${h(o.labels.recent || t("Reports made"))}</h3>`
      + `<p class="xbHint">${h(t("Available until you leave or reload this page."))}</p><ul></ul></section>`;
    const $$ = s => wrap.querySelector(s);
    const count = $$(".xbRpCount"), list = $$(".xbRpList"), make = $$(".xbRpMake"), says = $$(".xbRpSays");
    const bare = u => String(u || "").replace(/[?#].*$/, "").replace(/\/+$/, "").toLowerCase();
    const want = bare(layer.url);
    const urls = new Map();
    const urlOf = id => {
      if (!urls.has(id)) urls.set(id, (async () => {
        const src = Dash.state.model ? D.sourceOf(Dash.state.model, id) : null;
        const ds = src && Array.isArray(src.datasets) ? src.datasets.find(d => d && d.source) : null;
        try { return ds ? bare((await Dash.layerFor(ds.source)).url) : ""; } catch { return ""; }
      })());
      return urls.get(id);
    };
    let ids = [], turn = 0;
    const SHOWN = 20;
    const blocked = () => (!ids.length ? t("Select records in the map, a table or a list first.")
      : ids.length > most ? t("A report takes at most {0} records at once. Select fewer.", most)
      : ($$(".xbRpFormat")?.value === "pdf" && ($$(".xbRpMode")?.value || "separate") === "separate" && ids.length > mostPdf)
        ? t("At most {0} PDF documents are made at once. Select fewer, choose one document for them all, or Word.", mostPdf) : "");
    const ready = () => { make.setAttribute("aria-disabled", String(!!blocked())); hint(); };
    // What the file will be called, for the reader: a record's values, or the form's name for one document of several.
    const hint = () => {
      const el = $$(`#${uid}-n-hint`), input = $$(".xbRpName");
      if (!el || !input) return;
      const merged = ids.length > 1 && ($$(".xbRpMode")?.value || "separate") === "merged";
      el.textContent = merged && input.value.includes("${") ? t("One document for them all is named after the form: a record's values cannot go in its name.")
        : input.value.includes("${") ? t("Leave it as it is to name each file after its record.") : "";
      el.hidden = !el.textContent;
    };
    $$(".xbRpName")?.addEventListener("input", hint);
    const refresh = async () => {
      const mine = ++turn;
      let found = [];
      for (const [id, sel] of Object.entries(Dash.state.selections || {})) {
        const picked = sel && Array.isArray(sel.objectIds) ? sel.objectIds.filter(v => v !== null && v !== undefined && v !== "") : [];
        if (picked.length && await urlOf(id) === want) { found = picked; break; }
      }
      if (mine !== turn || !wrap.isConnected) return;
      ids = found;
      // A reason or a result said earlier no longer holds once the selection changes (ux review 1).
      if (!make.hasAttribute("aria-busy")) says.textContent = "";
      // A keyed sentence, so the page's translation finds it (ux review 2); the author's own label is theirs, as it is.
      const n = ids.length.toLocaleString(document.documentElement.lang || undefined);
      wrap.querySelector(`#${uid}-rec`).textContent = !ids.length ? head : o.labels.records ? `${head} (${n})` : t("Selected records ({0})", n);
      count.textContent = ids.length ? "" : t("Select records in the map, a table or a list to make a report of them.");
      count.hidden = !!ids.length;
      for (const el of wrap.querySelectorAll(".xbRpMulti")) el.hidden = ids.length < 2;
      list.innerHTML = "";
      ready();
      if (!ids.length) return;
      let rows = [];
      try {
        const body = await Dash.api(`${layer.url}/query`, { f: "json", objectIds: ids.slice(0, SHOWN).join(","), outFields: "*", returnGeometry: "false" });
        rows = (body && body.features) || [];
      } catch { rows = []; }
      if (mine !== turn || !wrap.isConnected) return;
      const oidField = (layer.info && layer.info.objectIdField) || "OBJECTID";
      list.innerHTML = rows.map(f => {
        const a = f && f.attributes ? f.attributes : {};
        const oid = a[oidField] ?? a.objectid ?? a.OBJECTID ?? "";
        const line = X.reportLine(o.line, a);
        return line ? `<li translate="no">${h(line)}</li>` : `<li>${h(t("Record {0}", oid))}</li>`;
      }).join("") + (ids.length > SHOWN ? `<li class="xbRpMore">${h(t("And {0} more.", ids.length - SHOWN))}</li>` : "");
    };
    for (const el of wrap.querySelectorAll(".xbRpFormat, .xbRpMode")) el.addEventListener("change", ready);
    window.addEventListener("graticula-selection", () => { if (wrap.isConnected) refresh(); });
    const recent = $$(".xbRpRecent"), recentList = recent.querySelector("ul");
    const made = [];
    window.addEventListener("pagehide", () => { for (const u of made) URL.revokeObjectURL(u); });
    make.addEventListener("click", async () => {
      if (author) return;
      const why = blocked();
      if (why) { says.textContent = why; return; }
      if (make.hasAttribute("aria-busy")) return;
      const chosen = ids.slice();
      const template = $$(".xbRpTemplate")?.value || templates[0];
      const format = $$(".xbRpFormat")?.value || "docx";
      const mode = chosen.length > 1 ? ($$(".xbRpMode")?.value || "separate") : "separate";
      // A merged report is one document, so its name takes no record's values (Survey123's rule, ADR-301 §5.6).
      let name = hidden("reportName") ? o.name : ($$(".xbRpName")?.value || "").trim();
      if (mode === "merged" && name.includes("${")) name = "";
      make.setAttribute("aria-busy", "true");
      make.setAttribute("aria-disabled", "true");
      says.textContent = t("Making the report…");
      const still = setTimeout(() => { if (make.hasAttribute("aria-busy")) says.textContent = t("Still making the report. Maps and photographs take longer; the file downloads when it is ready."); }, 4000);
      try {
        const answer = await fetch(`/admin/forms/${form}/reports`, {
          method: "POST",
          headers: { "Content-Type": "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) },
          body: JSON.stringify({ template, objectIds: chosen, mode, name, utcOffsetMinutes: -new Date().getTimezoneOffset(), format }),
        });
        if (!answer.ok) {
          const said = await answer.json().catch(() => null);
          const message = (said && (said.reason || (said.error && said.error.message))) || t("the server could not make the report (error {0}).", answer.status);
          // Its own words alone, so the page's translation finds them inside "Not made: {0}" (ux review 2).
          throw new Error(said && said.fallback === "docx" ? "the PDF could not be laid out. Choose Word and make it again." : message);
        }
        const blob = await answer.blob();
        const disposition = answer.headers.get("Content-Disposition") || "";
        const raw = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1] || /filename="?([^";]+)"?/i.exec(disposition)?.[1];
        let file = `report.${format}`;
        try { if (raw) file = decodeURIComponent(raw); } catch { file = raw || file; }
        const address = URL.createObjectURL(blob);
        made.push(address);
        const link = Object.assign(document.createElement("a"), { href: address, download: file });
        document.body.appendChild(link); link.click(); link.remove();
        // Kept for this visit under the widget, each to be downloaded again (Survey123's recent reports).
        const li = document.createElement("li");
        const again = Object.assign(document.createElement("a"), { href: address, download: file, textContent: file });
        again.setAttribute("translate", "no");
        li.appendChild(again);
        recentList.prepend(li);
        recent.hidden = false;
        says.textContent = /\.zip$/i.test(file)
          ? t("{0} is ready: a document for each record, in one .zip file. If it did not download, use its link under Reports made.", file)
          : t("{0} is ready. If it did not download, use its link under Reports made.", file);
      } catch (e) {
        says.textContent = e instanceof TypeError ? t("Not made: the server could not be reached. Try again when you are online.")
          : t("Not made: {0}", String((e && e.message) || e).replace(/^\w/, c => c.toLowerCase()));
      } finally {
        clearTimeout(still);
        make.removeAttribute("aria-busy");
        ready();
      }
    });
    await refresh();
  }

  /**
   * A Date Filter's calendar on the page (`INLINE`, ADR-361 §5.35): a month as a grid, its days chosen by pointer or
   * keyboard as a date picker's are — the arrows a day or a week, Home and End the week's ends, Page Up and Page Down a
   * month (with Shift a year), Enter or Space to choose. A month and a year are also chosen from two lists above it,
   * so a pointer reaches a far month without a click a month (ux review 1). One day, or for a range its first and then
   * its last day; a day before the first starts the range there, and a third choice starts a new one. What it chooses
   * is written to the form's own `from` and `to`, and their change event does the rest, as the date boxes' does. The
   * header is drawn once and only the weeks are drawn again, so the lists keep the focus and nothing is re-announced.
   */
  function dateCalendar(cal, uid, from, to, range, lang) {
    const first = X.weekStart(lang);
    const now = new Date();
    const today = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
    const at = v => Date.parse(`${v}T00:00:00Z`);
    const fmt = opts => new Intl.DateTimeFormat(lang, { timeZone: "UTC", ...opts });
    const monthName = fmt({ month: "long", year: "numeric" }), monthOnly = fmt({ month: "long" }), monthShort = fmt({ month: "short" });
    const dayName = fmt({ weekday: "long", day: "numeric", month: "long", year: "numeric" });
    // Short names (Pzt Sal Çar …): the narrow ones repeat a letter in Turkish, where P is Monday, Thursday and Sunday
    // (ux review 1). The narrow ones are kept for a calendar too narrow for the short, by a container query.
    const shortDay = fmt({ weekday: "short" }), narrowDay = fmt({ weekday: "narrow" }), longDay = fmt({ weekday: "long" });
    // 2026-12-20 is a Sunday: the week's names from the language's first day.
    const names = Array.from({ length: 7 }, (_, i) => new Date(Date.UTC(2026, 11, 20 + (first + i) % 7)));
    let focus = from.value || today, moved = false;
    const chev = d => `<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="${d}" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
    cal.innerHTML = `<div class="xbDfCalHead">`
      + `<button type="button" class="xbDfCalMove" data-move="-1" aria-label="${h(t("Previous month"))}" title="${h(t("Previous month"))}">${chev("M10 3 5 8l5 5")}</button>`
      + `<div class="xbDfCalPick"><label class="xbSr" for="${uid}-m">${h(t("Month"))}</label><select id="${uid}-m" class="xbDfCalM">`
      + Array.from({ length: 12 }, (_, i) => `<option value="${i}">${h(monthOnly.format(new Date(Date.UTC(2026, i, 1))))}</option>`).join("")
      + `</select><label class="xbSr" for="${uid}-y">${h(t("Year"))}</label><select id="${uid}-y" class="xbDfCalY"></select></div>`
      + `<button type="button" class="xbDfCalMove" data-move="1" aria-label="${h(t("Next month"))}" title="${h(t("Next month"))}">${chev("M6 3l5 5-5 5")}</button></div>`
      + `<table class="xbDfCalGrid" role="grid"><thead><tr>`
      + names.map(d => `<th scope="col" abbr="${h(longDay.format(d))}"><span class="xbDfWdS">${h(shortDay.format(d))}</span><span class="xbDfWdN">${h(narrowDay.format(d))}</span></th>`).join("")
      + `</tr></thead><tbody></tbody></table>`;
    const mSel = cal.querySelector(".xbDfCalM"), ySel = cal.querySelector(".xbDfCalY");
    // Under 300 px the months are named short (Aug, Ağu), so the list shows a whole name beside the year (ux review 2).
    let short = null;
    const nameMonths = () => {
      const want = cal.clientWidth > 0 && cal.clientWidth < 300;
      if (want === short) return;
      short = want;
      [...mSel.options].forEach((o, i) => { o.textContent = (want ? monthShort : monthOnly).format(new Date(Date.UTC(2026, i, 1))); });
    };
    if (typeof ResizeObserver === "function") new ResizeObserver(nameMonths).observe(cal);
    const grid = cal.querySelector(".xbDfCalGrid"), body = grid.querySelector("tbody");
    const redraw = focusDay => {
      const f = new Date(at(focus));
      const y = f.getUTCFullYear(), mo = f.getUTCMonth();
      const lo = Math.min(now.getFullYear() - 30, y), hi = Math.max(now.getFullYear() + 5, y);
      if (Number(ySel.options[0]?.value) !== lo || Number(ySel.options[ySel.options.length - 1]?.value) !== hi) {
        ySel.innerHTML = Array.from({ length: hi - lo + 1 }, (_, i) => `<option value="${lo + i}">${lo + i}</option>`).join("");
      }
      mSel.value = String(mo); ySel.value = String(y);
      grid.setAttribute("aria-label", monthName.format(f));
      const a = from.value, b = to ? to.value : "";
      const span = range && a && b && a !== b;
      body.innerHTML = X.calendarWeeks(y, mo, first).map(row => `<tr>${row.map(c => {
        const end = c.iso === a || (range && c.iso === b);
        const between = span && c.iso > a && c.iso < b;
        const cls = [c.inMonth ? "" : "xbDfOut", end ? "xbDfPick" : "", between ? "xbDfBetween" : "", span && c.iso === a ? "xbDfStart" : "", span && c.iso === b ? "xbDfEnd" : ""].filter(Boolean).join(" ");
        const name = dayName.format(new Date(at(c.iso)));
        // Every day of a range is selected, and its ends say which they are (ux review 1).
        const label = span && c.iso === a ? t("{0}, first day of the range", name) : span && c.iso === b ? t("{0}, last day of the range", name) : name;
        return `<td data-day="${c.iso}" tabindex="${c.iso === focus ? 0 : -1}" aria-selected="${end || between}"${cls ? ` class="${cls}"` : ""}`
          + `${c.iso === today ? ' aria-current="date"' : ""} aria-label="${h(label)}">${c.day}</td>`;
      }).join("")}</tr>`).join("");
      if (focusDay) { const td = body.querySelector(`td[data-day="${focus}"]`); if (td) td.focus(); }
    };
    const choose = iso => {
      if (!range) from.value = iso;
      else if (!from.value || to.value) { from.value = iso; to.value = ""; }
      else if (iso < from.value) from.value = iso;
      else to.value = iso;
      focus = iso;
      redraw(true);
      from.dispatchEvent(new Event("change"));
    };
    const pick = () => {
      const y = Number(ySel.value), mo = Number(mSel.value);
      const day = Math.min(new Date(at(focus)).getUTCDate(), new Date(Date.UTC(y, mo + 1, 0)).getUTCDate());
      focus = new Date(Date.UTC(y, mo, day)).toISOString().slice(0, 10);
      moved = true;
      redraw(false);
    };
    mSel.addEventListener("change", pick);
    ySel.addEventListener("change", pick);
    for (const move of cal.querySelectorAll(".xbDfCalMove")) move.addEventListener("click", () => {
      focus = X.addMonths(focus, Number(move.dataset.move)); moved = true; redraw(false);
    });
    body.addEventListener("click", e => {
      const td = e.target.closest("td[data-day]");
      if (td) choose(td.dataset.day);
    });
    body.addEventListener("keydown", e => {
      const td = e.target.closest("td[data-day]");
      if (!td) return;
      const rtl = getComputedStyle(cal).direction === "rtl";
      const day = n => new Date(at(focus) + n * 864e5).toISOString().slice(0, 10);
      const dow = (new Date(at(focus)).getUTCDay() - first + 7) % 7;
      let next;
      switch (e.key) {
        case "ArrowLeft": next = day(rtl ? 1 : -1); break;
        case "ArrowRight": next = day(rtl ? -1 : 1); break;
        case "ArrowUp": next = day(-7); break;
        case "ArrowDown": next = day(7); break;
        case "Home": next = day(-dow); break;
        case "End": next = day(6 - dow); break;
        case "PageUp": next = X.addMonths(focus, e.shiftKey ? -12 : -1); break;
        case "PageDown": next = X.addMonths(focus, e.shiftKey ? 12 : 1); break;
        case "Enter": case " ": e.preventDefault(); choose(td.dataset.day); return;
        default: return;
      }
      e.preventDefault();
      focus = next; moved = true;
      redraw(true);
    });
    redraw(false);
    return {
      redraw: focusDay => { focus = from.value || focus; redraw(focusDay); },
      // The month of the layers' latest day, for a calendar that opens on no day and has not been moved yet: the data
      // may be months behind today, and paging there a month at a time is what the reader should not have to do.
      showMonth: iso => { if (!moved && !from.value && iso) { focus = iso; redraw(false); } },
    };
  }

  DRAW["common/share"] = (w, frame) => {
    const c = isObj(w.config) ? w.config : {};
    const label = D.stripTags(w.label || "") || t("Share");
    const wrap = document.createElement("div");
    wrap.className = "xbShare";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", label);
    if (c.uiMode === "POPUP") {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "xbShareOpen";
      b.setAttribute("aria-haspopup", "dialog");
      b.textContent = t("Share");
      // Its own icon and tooltip (§5.35 step 66; 2,159 of the 5,038 Share widgets carry an icon): the word kept for a
      // screen reader, the tooltip as the button's title.
      const look = X.shareDesign(w);
      if (look.popupIcon.svg) {
        b.classList.add("iconed");
        const sr = document.createElement("span");
        sr.className = "xbSr";
        // The name holds the author's tooltip, so what a pointer user reads is what a voice user says (WCAG 2.5.3).
        sr.textContent = look.tooltip || t("Share");
        b.replaceChildren(iconMark(look.popupIcon.svg, look.popupIcon.css || "inline-size:24px;block-size:24px"), sr);
      }
      if (look.tooltip || look.popupIcon.svg) b.title = look.tooltip || t("Share");
      b.addEventListener("click", () => { if (!state.designing) shareWindow(label, b, body => shareTools(w, body, true)); });
      wrap.appendChild(b);
    } else {
      shareTools(w, wrap);
    }
    frame.appendChild(wrap);
  };

  /**
   * A Widget Controller (ADR-361 §5.17, format §5.9): a button for each widget it holds, each opening that widget in a
   * panel beside it. One at a time when onlyOpenOne says so, as 15 of 18 do; the ones openStarts names are open at
   * first. The panel is not modal: the map under it stays in reach; Escape and × close it and give the focus back.
   */
  DRAW["common/controller"] = (w, frame) => {
    const m = state.model;
    const ids = X.controllerWidgets(m, w, state.size);
    const c = isObj(w.config) ? w.config : {};
    const be = isObj(c.behavior) ? c.behavior : {};
    const showLabel = isObj(c.appearance) && isObj(c.appearance.card) && c.appearance.card.showLabel === true;
    const look = X.controllerLook(c.appearance);
    const bar = document.createElement("div");
    bar.className = ["xbController", be.vertical ? "down" : "across", `shape-${look.shape}`, look.indicator ? "dots" : ""].join(" ").trim();
    // Its own space, button size and icon size (§5.35 step 67).
    bar.style.gap = `${Math.max(4, look.space)}px`;
    bar.style.setProperty("--xb-ctl-size", `${look.size}px`);
    bar.style.setProperty("--xb-ctl-icon", `${look.icon}px`);
    // Where its buttons sit when it is longer than they are (ADR-361 §5.35 step 44): `start`, `center` or `end`.
    bar.style.justifyContent = { center: "center", end: "flex-end" }[be.alignment] || "flex-start";
    bar.setAttribute("role", "group");
    bar.setAttribute("aria-label", D.stripTags(w.label || "") || t("Widget controller"));
    if (!ids.length) { bar.innerHTML = `<p class="xbBox">${h(t("No widget is in this controller yet."))}</p>`; frame.appendChild(bar); return; }
    const open = new Map(); // widget id → its panel
    const closeOne = (id, back) => {
      const panel = open.get(id);
      if (!panel) return;
      open.delete(id);
      if (panel._off) panel._off();
      panel.close();
      panel.remove();
      const btn = bar.querySelector(`[data-opens="${CSS.escape(id)}"]`);
      // A button moved into More widgets gives the focus to More widgets (step 44).
      if (btn) { btn.setAttribute("aria-expanded", "false"); if (back) (btn.hidden ? bar.querySelector(".xbCtlMore") || btn : btn).focus(); }
    };
    const openOne = (id, btn, focus) => {
      if (be.onlyOpenOne !== false) for (const other of [...open.keys()]) if (other !== id) closeOne(other, false);
      const panel = document.createElement("dialog");
      panel.className = "xbDialog anchored xbCtlPanel";
      panel.id = `xbCtl-${w.id}-${id}`;
      const name = D.stripTags(m.widgets[id].label || "") || X.kindName(X.kindOf(m.widgets[id].uri));
      panel.setAttribute("aria-label", name);
      const size = isObj(be.size) && isObj(be.size[id]) ? be.size[id] : {};
      const wanted = { width: X.length(size.width) || "320px", height: X.length(size.height) || "420px" };
      const close = document.createElement("button");
      close.type = "button"; close.className = "xbDialogClose"; close.textContent = "×"; close.setAttribute("aria-label", t("Close"));
      close.addEventListener("click", () => closeOne(id, true));
      const head = document.createElement("p");
      head.className = "xbCtlHead";
      head.setAttribute("translate", "no");
      head.textContent = name;
      const body = document.createElement("div");
      body.className = "xbCtlBody";
      body.appendChild(drawWidget(id));
      panel.append(head, close, body);
      // Collapse and Expand (§5.35 step 77): the panel folded to its head and opened again, without closing it.
      body.id = `${panel.id}-body`;
      panel.insertBefore(panelFolder(panel, name, body), close);
      // A floating panel the reader makes larger or smaller (step 44), by its corner or by the keyboard (WCAG 2.5.7),
      // and moves (step 67), by its head, its move button or the keyboard.
      if (be.arrangement !== "fixed") {
        panel.appendChild(panelGrip(panel, name));
        panel.insertBefore(panelMover(panel, name, head, () => placePanel(panel, btn, bar, wanted, !!be.vertical)), head);
        panel.classList.add("moves");
      }
      panel.addEventListener("keydown", e => { if (e.key === "Escape") { e.preventDefault(); closeOne(id, true); } });
      // Tab from its last control goes on to what follows its button, as if the panel were beside it (third ux review).
      panel.addEventListener("keydown", e => {
        if (e.key !== "Tab") return;
        const all = [...panel.querySelectorAll(FOCUSABLE)].filter(x => x.getClientRects().length);
        if (!all.length) return;
        if (e.shiftKey && document.activeElement === all[0]) { e.preventDefault(); btn.focus(); }
        else if (!e.shiftKey && document.activeElement === all[all.length - 1]) { e.preventDefault(); (focusableAfter(btn, panel) || btn).focus(); }
      });
      ($("xbApp") || document.body).appendChild(panel);
      panel.show();
      placePanel(panel, btn, bar, wanted, !!be.vertical);
      // Side by side (step 44, 724 of 13,124): a panel opened while others are opens beyond the last of them, along
      // the bar, rather than over them, as long as the screen has room; else it is placed as one alone is.
      if (be.displayType === "SIDEBYSIDE" && be.onlyOpenOne === false && !panel.classList.contains("sheet")) besidePanels(panel, [...open.values()], !!be.vertical);
      // On a phone every panel is the same sheet, so one open hides the rest: one at a time there (ux round 23, C9).
      if (panel.classList.contains("sheet")) for (const other of [...open.keys()]) if (other !== id) closeOne(other, false);
      // The keyboard going elsewhere closes it, so it never covers what has the focus (fourth ux review). A pointer
      // on the map does not: a legend stays open beside the map it explains.
      const away = e => { if (!panel.contains(e.target) && e.target !== btn && e.target.matches(":focus-visible")) closeOne(id, false); };
      document.addEventListener("focusin", away);
      panel._off = () => document.removeEventListener("focusin", away);
      open.set(id, panel);
      // The widget's own button is the one marked open, also when More widgets opened it (step 44).
      (bar.querySelector(`[data-opens="${CSS.escape(id)}"]`) || btn).setAttribute("aria-expanded", "true");
      if (focus) close.focus();
    };
    for (const id of ids) {
      const x = m.widgets[id];
      const name = D.stripTags(x.label || "") || X.kindName(X.kindOf(x.uri));
      const b = document.createElement("button");
      b.type = "button";
      b.dataset.opens = id;
      b.setAttribute("aria-expanded", "false");
      b.setAttribute("aria-controls", `xbCtl-${w.id}-${id}`);
      b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true">${X.iconOf(X.kindOf(x.uri))}</svg><span${showLabel ? "" : ' class="xbSr"'} translate="no">${h(name)}</span>`;
      // The widget's own icon where it has one (§5.35 step 67): an SVG as a mask in the text's colour, an uploaded
      // picture as it is; else the one this page draws for its kind.
      const own = isObj(x.icon) ? x.icon : null;
      const ownSvg = X.svgIcon(own);
      const ownPic = own && !ownSvg.svg && typeof own.svg === "string" && /^\$\{appResourceUrl\}\//.test(own.svg) ? X.resourceUrl(own.svg, state.item && state.item.id) : "";
      if (ownSvg.svg) b.firstElementChild.replaceWith(iconMark(ownSvg.svg, ""));
      else if (ownPic) {
        const img = document.createElement("img"); img.className = "xbCtlPic"; img.alt = "";
        // A picture that does not come gives back the kind's own icon, never the browser's broken one (ux C3).
        const kind = b.firstElementChild;
        img.addEventListener("error", () => img.replaceWith(kind), { once: true });
        img.src = ownPic; b.firstElementChild.replaceWith(img);
      }
      if (!showLabel && look.tooltip) b.title = name;
      b.addEventListener("click", () => {
        if (state.designing) return;
        if (open.has(id)) closeOne(id, true); else openOne(id, b, true);
      });
      bar.appendChild(b);
    }
    applyVariant(bar, look.variant, { items: "button[data-opens]", active: 'button[data-opens][aria-expanded="true"]', icons: ":is(svg, .xbNavIcon)" });
    frame.appendChild(bar);
    // A button taking the focus is scrolled into the part of the bar the arrows do not cover (ux round 23, C3).
    bar.addEventListener("focusin", e => { if (e.target.dataset && e.target.dataset.opens) e.target.scrollIntoView({ block: "nearest", inline: "nearest" }); });
    if (be.overflownStyle === "ARROWS" || be.overflownStyle === "POPUP_WINDOW") overflowControls(bar, be, (id, from) => (open.has(id) ? closeOne(id, true) : openOne(id, from, true)));
    if (!state.designing && Array.isArray(be.openStarts)) {
      // After the page is drawn, so each panel finds its button where it is.
      requestAnimationFrame(() => { for (const id of be.openStarts) { const b = bar.querySelector(`[data-opens="${CSS.escape(String(id))}"]`); if (b && b.isConnected) openOne(String(id), b, false); } });
    }
  };

  /**
   * A floating panel's corner (step 44): dragged, it makes the panel larger or smaller; with the focus on it, the arrow
   * keys do, twenty pixels at a time, and it says the size it is. Pressed — a tap, a click, Enter — it opens buttons
   * that do the same one press at a time, so a single pointer and a screen reader in browse mode can resize it too
   * (WCAG 2.5.7; ux round 23, C4). The corner is at the panel's end in the reading direction, and the panel grows
   * from its start edge (C12).
   */
  function panelGrip(panel, name) {
    const g = document.createElement("button");
    g.type = "button";
    g.className = "xbCtlGrip";
    g.setAttribute("aria-label", t("Resize “{0}”", name));
    g.setAttribute("aria-describedby", `${panel.id}-grip`);
    g.setAttribute("aria-expanded", "false");
    g.setAttribute("aria-controls", `${panel.id}-sizes`);
    g.innerHTML = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="M14 6 6 14M14 10l-4 4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>'
      + `<span class="xbSr" id="${h(panel.id)}-grip">${h(t("Arrow keys make it wider, narrower, taller or shorter."))}</span>`;
    const rtl = () => getComputedStyle(panel).direction === "rtl";
    let first = null;
    const set = (w, hgt, dw, dh) => {
      const vw = window.innerWidth, vh = window.innerHeight, r = panel.getBoundingClientRect();
      if (!first) first = [r.width, r.height];
      const room = rtl() ? r.right - 8 : vw - r.left - 8;
      const width = Math.round(Math.max(200, Math.min(w, room)));
      // The least height: 80, or with the size list open, everything but what it holds and 48 pixels of that (C25-1).
      const body = panel.querySelector(".xbCtlBody");
      const least = panel.querySelector(".xbCtlSizes") && body ? Math.max(80, Math.ceil(r.height - body.clientHeight + 48)) : 80;
      const height = Math.round(Math.max(least, Math.min(hgt, vh - r.top - 8)));
      Object.assign(panel.style, { width: `${width}px`, height: `${height}px`, maxHeight: "none", bottom: "auto", top: `${r.top}px` });
      if (rtl()) Object.assign(panel.style, { left: `${r.right - width}px`, right: "auto" });
      // What it measures, not what was asked: a panel has a least height of its own (ux round 24, C-2).
      const now = panel.getBoundingClientRect();
      // A limit is said for the side that was asked to move: with the list open the panel sits at its least
      // height, and a wider panel is not "the smallest it can be" (ux round 26, C26-1). Without a step (Original
      // size), a limit is said only where the size asked for was cut.
      const step = dw !== undefined;
      const small = step ? (dw < 0 && width <= 200) || (dh < 0 && height <= least) : w < 199.5 || hgt < least - 0.5;
      const large = step ? (dw > 0 && w > room + 0.5) || (dh > 0 && hgt > vh - r.top - 8.5) : w > room + 0.5 || hgt > vh - r.top - 8.5;
      return [Math.round(now.width), Math.round(now.height), small, large];
    };
    const say = ([w2, h2, least, most]) => heard(t(least ? "{0} by {1} pixels, the smallest it can be."
      : most ? "{0} by {1} pixels, the largest it can be here." : "{0} by {1} pixels.", w2, h2));
    const by = (dw, dh) => { const r = panel.getBoundingClientRect(); say(set(r.width + dw, r.height + dh, dw, dh)); };
    g.addEventListener("keydown", e => {
      const grow = rtl() ? -20 : 20;
      const step = { ArrowRight: [grow, 0], ArrowLeft: [-grow, 0], ArrowDown: [0, 20], ArrowUp: [0, -20] }[e.key];
      if (!step) return;
      e.preventDefault();
      by(...step);
    });
    let dragged = false;
    g.addEventListener("pointerdown", e => {
      if (e.button !== 0) return;
      e.preventDefault();
      dragged = false;
      const r0 = panel.getBoundingClientRect(), x0 = e.clientX, y0 = e.clientY, sign = rtl() ? -1 : 1;
      g.setPointerCapture(e.pointerId);
      const move = ev => {
        if (Math.abs(ev.clientX - x0) + Math.abs(ev.clientY - y0) > 3) dragged = true;
        if (dragged) set(r0.width + (ev.clientX - x0) * sign, r0.height + ev.clientY - y0);
      };
      const up = () => { g.removeEventListener("pointermove", move); g.removeEventListener("pointerup", up); g.removeEventListener("pointercancel", up); };
      g.addEventListener("pointermove", move);
      g.addEventListener("pointerup", up);
      g.addEventListener("pointercancel", up);
    });
    g.addEventListener("click", () => {
      if (dragged) { dragged = false; return; }
      const shown = panel.querySelector(".xbCtlSizes");
      if (shown) { shown.remove(); g.setAttribute("aria-expanded", "false"); return; }
      const bar = document.createElement("div");
      bar.className = "xbCtlSizes";
      bar.id = `${panel.id}-sizes`;
      bar.setAttribute("role", "group");
      bar.setAttribute("aria-label", t("Resize “{0}”", name));
      for (const [label, dw, dh] of [["Wider", 40, 0], ["Narrower", -40, 0], ["Taller", 0, 40], ["Shorter", 0, -40]]) {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = t(label);
        b.addEventListener("click", () => by(dw, dh));
        bar.appendChild(b);
      }
      const back = document.createElement("button");
      back.type = "button";
      back.textContent = t("Original size");
      back.addEventListener("click", () => { if (first) say(set(first[0], first[1])); });
      bar.appendChild(back);
      panel.insertBefore(bar, g);
      g.setAttribute("aria-expanded", "true");
      // A panel too short for the list grows until the list and a little of what it holds fit (C-1).
      const pr = panel.getBoundingClientRect(), lr = bar.getBoundingClientRect();
      const body = panel.querySelector(".xbCtlBody");
      const short = lr.bottom + parseFloat(getComputedStyle(bar).marginBlockEnd || "0") - pr.bottom + Math.max(0, 48 - (body ? body.clientHeight : 48));
      if (short > 0) set(pr.width, pr.height + short);
      bar.addEventListener("keydown", e => {
        if (e.key !== "Escape") return;
        e.preventDefault();
        e.stopPropagation();
        bar.remove();
        g.setAttribute("aria-expanded", "false");
        g.focus();
      });
      bar.querySelector("button").focus();
    });
    return g;
  }

  /**
   * A floating panel's move button (§5.35 step 67), as Esri's documentation has a floating panel moved: dragged, by it
   * or by the panel's head, it moves the panel; with the focus on it, the arrow keys do, twenty pixels at a time, and
   * it says where the panel is. Pressed, it opens buttons that do the same one press at a time and one that puts the
   * panel back beside its button (WCAG 2.5.7). The panel stays on the screen. Its sides are the screen's.
   */
  /**
   * A controller panel's Collapse and Expand (ADR-361 §5.35 step 77). Portal's guide: the reader uses them "to change
   * the amount of space that panels take up without fully closing them". Collapsed, the panel is its head alone, in
   * the same place; expanded, it is as it was. INFERRED (lllllll): the two are one button that says which it will do.
   */
  function panelFolder(panel, name, body) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "xbCtlFold";
    b.setAttribute("aria-controls", body.id);
    const svg = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="M3 10l5-5 5 5" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>';
    const show = folded => {
      b.setAttribute("aria-expanded", folded ? "false" : "true");
      b.setAttribute("aria-label", t(folded ? "Expand “{0}”" : "Collapse “{0}”", name));
      b.title = t(folded ? "Expand" : "Collapse");
      b.innerHTML = svg;
    };
    show(false);
    let kept = "", keptAt = null;
    b.addEventListener("click", () => {
      const folded = !panel.classList.contains("folded");
      if (folded) {
        kept = panel.style.height || "auto"; panel.style.height = "";   // "auto" too: a move while folded writes the head's height (ux review 31, C1)
        // The resize and move lists close with the body, and their buttons say so (ux review 30, C1).
        for (const list of panel.querySelectorAll(".xbCtlSizes")) list.remove();
        for (const g of panel.querySelectorAll(".xbCtlGrip, .xbCtlMove")) g.setAttribute("aria-expanded", "false");
        // A panel held by its bottom edge (opened above its button) is held by its top while folded, so its head and
        // this button stay under the pointer (ux review 30, C2). A phone's sheet folds down to the screen's foot.
        keptAt = null;
        if (!panel.classList.contains("sheet") && panel.style.bottom && panel.style.bottom !== "auto") {
          keptAt = [panel.style.top, panel.style.bottom];
          panel.style.top = `${Math.round(panel.getBoundingClientRect().top)}px`;
          panel.style.bottom = "auto";
          keptAt.push(panel.style.top);
        }
      } else {
        panel.style.height = kept === "auto" ? "" : kept;
        // Put back where it was held only if the reader did not move it meanwhile; a move is kept (ux review 31, C2).
        if (keptAt && panel.style.top === keptAt[2] && panel.style.bottom === "auto") { panel.style.top = keptAt[0]; panel.style.bottom = keptAt[1]; }
        keptAt = null;
      }
      panel.classList.toggle("folded", folded);
      body.hidden = folded;
      // Expanded near the screen's foot, it is kept on the screen, as the move list keeps it (ux review 32): measured
      // once it is open again, not while still folded.
      if (!folded && !panel.classList.contains("sheet")) {
        const r = panel.getBoundingClientRect();
        if (r.bottom > window.innerHeight - 8) { panel.style.bottom = "auto"; panel.style.top = `${Math.max(8, window.innerHeight - 8 - r.height)}px`; }
      }
      show(folded);
      heard(t(folded ? "{0} is collapsed to its title." : "{0} is expanded.", `\u2066${name}\u2069`));
    });
    return b;
  }

  function panelMover(panel, name, head, home) {
    const g = document.createElement("button");
    g.type = "button";
    g.className = "xbCtlMove";
    g.setAttribute("aria-label", t("Move “{0}”", name));
    g.setAttribute("aria-describedby", `${panel.id}-move`);
    g.setAttribute("aria-expanded", "false");
    g.setAttribute("aria-controls", `${panel.id}-moves`);
    g.innerHTML = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="M8 1v14M1 8h14M8 1 6 3M8 1l2 2M8 15l-2-2M8 15l2-2M1 8l2-2M1 8l2 2M15 8l-2-2M15 8l-2 2" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round"/></svg>'
      + `<span class="xbSr" id="${h(panel.id)}-move">${h(t("Arrow keys move it."))}</span>`;
    const put = (x, y, dx, dy) => {
      const r = panel.getBoundingClientRect(), vw = window.innerWidth, vh = window.innerHeight, edge = 8;
      const left = Math.round(Math.max(edge, Math.min(x, vw - r.width - edge)));
      const top = Math.round(Math.max(edge, Math.min(y, vh - r.height - edge)));
      // Physical sides only: in Arabic the inline end is the left, and setting it would undo the left set here.
      Object.assign(panel.style, { insetInlineEnd: "", insetBlockEnd: "" });
      Object.assign(panel.style, { left: `${left}px`, top: `${top}px`, right: "auto", bottom: "auto", height: `${r.height}px`, maxHeight: "none" });
      const stuck = dx !== undefined && ((dx < 0 && left <= edge) || (dx > 0 && left >= vw - r.width - edge) || (dy < 0 && top <= edge) || (dy > 0 && top >= vh - r.height - edge));
      return [left, top, stuck];
    };
    const say = ([left, top, stuck]) => heard(t(stuck ? "{0} pixels from the left and {1} from the top, as far as it goes." : "{0} pixels from the left and {1} from the top.", left, top));
    const by = (dx, dy) => { const r = panel.getBoundingClientRect(); say(put(r.left + dx, r.top + dy, dx, dy)); };
    g.addEventListener("keydown", e => {
      const step = { ArrowRight: [20, 0], ArrowLeft: [-20, 0], ArrowDown: [0, 20], ArrowUp: [0, -20] }[e.key];
      if (!step) return;
      e.preventDefault();
      by(...step);
    });
    let dragged = false;
    const drag = (el, e) => {
      if (e.button !== 0 || (el === head && e.target !== head)) return;
      e.preventDefault();
      dragged = false;
      const r0 = panel.getBoundingClientRect(), x0 = e.clientX, y0 = e.clientY;
      el.setPointerCapture(e.pointerId);
      const move = ev => {
        if (Math.abs(ev.clientX - x0) + Math.abs(ev.clientY - y0) > 3) dragged = true;
        if (dragged) put(r0.left + ev.clientX - x0, r0.top + ev.clientY - y0);
      };
      const up = () => { el.removeEventListener("pointermove", move); el.removeEventListener("pointerup", up); el.removeEventListener("pointercancel", up); };
      el.addEventListener("pointermove", move);
      el.addEventListener("pointerup", up);
      el.addEventListener("pointercancel", up);
    };
    g.addEventListener("pointerdown", e => drag(g, e));
    head.addEventListener("pointerdown", e => drag(head, e));
    g.addEventListener("click", () => {
      if (dragged) { dragged = false; return; }
      const shown = panel.querySelector(".xbCtlMoves");
      if (shown) { shown.remove(); g.setAttribute("aria-expanded", "false"); return; }
      // A move fixed the panel's height; the buttons below need room, so it grows to them and is kept on the screen
      // (ux review 2026-12-24, C2: four of five were cut off after a move).
      if (!panel.classList.contains("folded")) { panel.style.height = ""; panel.style.maxHeight = ""; }
      const bar = document.createElement("div");
      bar.className = "xbCtlSizes xbCtlMoves";
      bar.id = `${panel.id}-moves`;
      bar.setAttribute("role", "group");
      bar.setAttribute("aria-label", t("Move “{0}”", name));
      for (const [label, dx, dy] of [["Move left", -40, 0], ["Move right", 40, 0], ["Move up", 0, -40], ["Move down", 0, 40]]) {
        const b = document.createElement("button");
        b.type = "button";
        b.textContent = t(label);
        b.addEventListener("click", () => by(dx, dy));
        bar.appendChild(b);
      }
      const back = document.createElement("button");
      back.type = "button";
      back.textContent = t("Back beside its button");
      back.addEventListener("click", () => { panel.style.height = ""; home(); const r = panel.getBoundingClientRect(); heard(t("{0} pixels from the left and {1} from the top.", Math.round(r.left), Math.round(r.top))); });
      bar.appendChild(back);
      // Left and right are the screen's, so the pair is laid out as the screen is, in Arabic too (ux C4).
      bar.style.direction = "ltr";
      for (const x of bar.children) x.dir = "auto";
      head.after(bar);
      { const r = panel.getBoundingClientRect(); if (r.bottom > window.innerHeight - 8) panel.style.top = `${Math.max(8, window.innerHeight - 8 - r.height)}px`; }
      g.setAttribute("aria-expanded", "true");
      bar.addEventListener("keydown", e => {
        if (e.key !== "Escape") return;
        e.preventDefault();
        e.stopPropagation();
        bar.remove();
        g.setAttribute("aria-expanded", "false");
        g.focus();
      });
      bar.querySelector("button").focus();
    });
    return g;
  }

  /** A panel opened beside the others open, along the bar, where the screen has room for it (step 44). */
  function besidePanels(panel, others, vertical) {
    const shown = others.filter(o => o !== panel && o.isConnected && !o.classList.contains("sheet"));
    if (!shown.length) return;
    const gap = 8, edge = 8, r = panel.getBoundingClientRect();
    const rtl = getComputedStyle(panel).direction === "rtl";
    if (vertical) {
      const lowest = Math.max(...shown.map(o => o.getBoundingClientRect().bottom));
      if (lowest + gap + r.height <= window.innerHeight - edge) Object.assign(panel.style, { top: `${lowest + gap}px`, bottom: "auto" });
      return;
    }
    // Beyond them in the reading direction, or on their other side where the screen ends first.
    const leftmost = Math.min(...shown.map(o => o.getBoundingClientRect().left));
    const rightmost = Math.max(...shown.map(o => o.getBoundingClientRect().right));
    const toLeft = leftmost - gap - r.width >= edge ? `${leftmost - gap - r.width}px` : null;
    const toRight = rightmost + gap + r.width <= window.innerWidth - edge ? `${rightmost + gap}px` : null;
    const at = rtl ? toLeft || toRight : toRight || toLeft;
    if (at) { panel.style.left = at; return; }
    // No room on either side (ux round 23, C8): under the lowest of them where the screen has room, else a step down
    // and in from the last, so that no panel is hidden whole behind another.
    const lowest = Math.max(...shown.map(o => o.getBoundingClientRect().bottom));
    if (lowest + gap + r.height <= window.innerHeight - edge) { Object.assign(panel.style, { top: `${lowest + gap}px`, bottom: "auto" }); return; }
    const last = shown[shown.length - 1].getBoundingClientRect();
    const left = Math.max(edge, Math.min(last.left + (rtl ? -24 : 24), window.innerWidth - r.width - edge));
    Object.assign(panel.style, { left: `${left}px`, top: `${Math.max(edge, Math.min(last.top + 24, window.innerHeight - r.height - edge))}px`, bottom: "auto" });
  }

  /**
   * A controller whose buttons do not all fit (step 44, `overflownStyle`): arrows at its ends that move along them
   * (`ARROWS`, 817), or the buttons that fit and a *More widgets* button that lists the rest (`POPUP_WINDOW`, 2,132).
   * Measured again whenever the controller changes size.
   */
  function overflowControls(bar, be, toggle) {
    const down = !!be.vertical;
    const buttons = [...bar.querySelectorAll(":scope > button[data-opens]")];
    if (be.overflownStyle === "ARROWS") {
      bar.classList.add("xbCtlArrows");
      const arrow = (cls, label, sign) => {
        const a = document.createElement("button");
        a.type = "button";
        a.className = `xbCtlScroll ${cls}`;
        a.setAttribute("aria-label", t(label));
        a.innerHTML = `<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><path d="${down ? (sign < 0 ? "M3 10l5-5 5 5" : "M3 6l5 5 5-5") : (sign < 0 ? "M10 3 5 8l5 5" : "M6 3l5 5-5 5")}" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
        a.addEventListener("click", () => {
          // Off at its end, it keeps the focus and does nothing (ux round 23, C1: a disabled button lost the focus).
          if (a.getAttribute("aria-disabled") === "true") return;
          const rtl = getComputedStyle(bar).direction === "rtl";
          const step = Math.max(40, (down ? bar.clientHeight : bar.clientWidth) * 0.7) * sign * (!down && rtl ? -1 : 1);
          const behavior = calmReader() ? "auto" : "smooth";
          bar.scrollBy(down ? { top: step, behavior } : { left: step, behavior });
        });
        return a;
      };
      const back = arrow("back", "Earlier widgets", -1), on = arrow("on", "Later widgets", 1);
      bar.prepend(back);
      bar.append(on);
      const fit = () => {
        const over = down ? bar.scrollHeight > bar.clientHeight + 1 : bar.scrollWidth > bar.clientWidth + 1;
        back.hidden = on.hidden = !over;
        if (!over) return;
        const pos = Math.abs(down ? bar.scrollTop : bar.scrollLeft), most = (down ? bar.scrollHeight - bar.clientHeight : bar.scrollWidth - bar.clientWidth) - 1;
        back.setAttribute("aria-disabled", String(pos <= 0));
        on.setAttribute("aria-disabled", String(pos >= most));
      };
      bar.addEventListener("scroll", fit, { passive: true });
      new ResizeObserver(fit).observe(bar);
      return;
    }
    // More widgets: the buttons that fit, then one that opens the rest in a list beside it.
    const more = document.createElement("button");
    more.type = "button";
    more.className = "xbCtlMore";
    const listId = `xbCtlMore-${bar.closest(".xbWidget")?.dataset.widget || Math.random().toString(36).slice(2)}`;
    more.setAttribute("aria-controls", listId);
    more.setAttribute("aria-expanded", "false");
    more.innerHTML = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true" focusable="false"><circle cx="3" cy="8" r="1.5" fill="currentColor"/><circle cx="8" cy="8" r="1.5" fill="currentColor"/><circle cx="13" cy="8" r="1.5" fill="currentColor"/></svg>'
      + `<span class="xbSr">${h(t("More widgets"))}</span>`;
    more.title = t("More widgets");
    bar.append(more);
    let list = null;
    const shut = back => {
      if (!list) return;
      // The focus moved before the list goes, so it never falls to the page with it.
      const gone = list;
      list = null;
      more.setAttribute("aria-expanded", "false");
      if (back) more.focus();
      gone.remove();
    };
    more.addEventListener("click", () => {
      if (state.designing) return;
      if (list) { shut(true); return; }
      list = document.createElement("div");
      list.className = "xbCtlMoreList";
      list.id = listId;
      list.setAttribute("role", "group");
      list.setAttribute("aria-label", t("More widgets"));
      for (const b of buttons.filter(x => x.hidden)) {
        const item = document.createElement("button");
        item.type = "button";
        item.innerHTML = b.innerHTML;
        item.querySelector(".xbSr")?.classList.remove("xbSr");
        item.setAttribute("aria-expanded", b.getAttribute("aria-expanded") || "false");
        item.addEventListener("click", () => { const id = b.dataset.opens; shut(false); toggle(id, more); });
        list.appendChild(item);
      }
      list.addEventListener("keydown", e => {
        if (e.key === "Escape") { e.preventDefault(); shut(true); return; }
        if (e.key !== "Tab") return;
        // Out of the list, the focus goes on from More widgets, not to the end of the page (ux round 23, C2).
        const all = [...list.querySelectorAll("button")];
        if (e.shiftKey && document.activeElement === all[0]) { e.preventDefault(); shut(true); }
        else if (!e.shiftKey && document.activeElement === all[all.length - 1]) { e.preventDefault(); const next = focusableAfter(more, list); shut(!next); next?.focus(); }
      });
      list.addEventListener("focusout", e => { if (list && !list.contains(e.relatedTarget) && e.relatedTarget !== more) shut(false); });
      ($("xbApp") || document.body).appendChild(list);
      const r = more.getBoundingClientRect(), lw = list.offsetWidth, lh = list.offsetHeight;
      const rtl = getComputedStyle(bar).direction === "rtl";
      const left = down ? (rtl ? r.left - lw - 6 : r.right + 6) : (rtl ? r.right - lw : r.left);
      const top = down ? r.top : (r.bottom + 6 + lh <= window.innerHeight ? r.bottom + 6 : r.top - 6 - lh);
      Object.assign(list.style, { left: `${Math.max(8, Math.min(left, window.innerWidth - lw - 8))}px`, top: `${Math.max(8, top)}px` });
      more.setAttribute("aria-expanded", "true");
      list.querySelector("button")?.focus();
    });
    const fit = () => {
      for (const b of buttons) b.hidden = false;
      more.hidden = true;
      const over = () => (down ? bar.scrollHeight > bar.clientHeight + 1 : bar.scrollWidth > bar.clientWidth + 1);
      if (!over()) return;
      more.hidden = false;
      // An open widget's button stays; the others go from the end until the rest and More widgets fit.
      for (let i = buttons.length - 1; i > 0 && over(); i--) if (buttons[i].getAttribute("aria-expanded") !== "true") buttons[i].hidden = true;
    };
    new ResizeObserver(() => { if (!list) fit(); }).observe(bar);
  }

  /**
   * The Menu (ADR-361 §5.13, §5.35 step 41): the experience's pages in a row (`nav`), a column (`vertical`) or behind a
   * button that opens them in a panel at the side (`drawer`, 1,839 of 6,377 in the corpus). A folder, or a page with
   * pages under it, holds them one level down: under a row they drop down; in a column they fold open, or are always
   * open where `submenuMode` is `static`. A folder is a button that shows its pages; a page with pages under it is its
   * own link and a second button beside it. A link page opens its address. A page drop-down closes on Escape, on a
   * click elsewhere and when the focus leaves it, as the disclosure navigation pattern has it.
   */
  let menuOutside = false;
  DRAW["common/menu"] = (w, frame) => {
    const c = w.config || {};
    const st = isObj(c.standard) ? c.standard : {};
    const m = state.model;
    const drawer = c.type === "drawer";
    const down = drawer || c.vertical === true || /vertical/i.test(String(c.type || ""));
    const mode = !down ? "dropdown" : st.submenuMode === "static" ? "static" : "foldable";
    const name = D.stripTags(w.label || "") || t("Pages");
    const style = { pills: "pills", underline: "underline" }[String(c.menuStyle || "").toLowerCase()] || "plain";
    const holder = X.parentPage(m, state.page);
    const nameOf = id => D.stripTags(m.pages[id].label || "") || id;
    const uid = `xbMenu-${String(w.id || "m").replace(/[^A-Za-z0-9_-]/g, "")}`;
    const closeAll = (except = null) => {
      for (const b of nav.querySelectorAll("button[aria-expanded='true'][data-holds]")) {
        if (b === except) continue;
        b.setAttribute("aria-expanded", "false");
        const sub = document.getElementById(b.getAttribute("aria-controls"));
        if (sub) sub.hidden = true;
      }
    };
    const entry = id => {
      const p = m.pages[id];
      const kind = X.pageKind(p);
      if (kind === "LINK") {
        const href = X.linkAddress(p);
        if (!href) {
          // An address not written yet, or not one a link may go to: its name, and no link.
          const span = authored(document.createElement("span"));
          span.className = "xbMenuDead";
          span.textContent = nameOf(id);
          span.setAttribute("translate", "no");
          // Told apart from a link by more than its colour, and by a screen reader (ux round 23, A4).
          const why = document.createElement("span");
          why.className = "xbSr";
          why.setAttribute("translate", "yes");
          why.textContent = ` ${t("(no address yet)")}`;
          span.appendChild(why);
          return span;
        }
        const a = document.createElement("a");
        a.href = href;
        const fresh = X.opensNewTab(p) && !/^mailto:/i.test(href);
        if (fresh) { a.target = "_blank"; a.rel = "noopener"; }
        a.innerHTML = `<span translate="no">${h(nameOf(id))}</span>${fresh ? `<span class="xbSr"> ${h(t("(opens in a new tab)"))}</span>` : ""}`;
        authored(a.firstElementChild);
        return a;
      }
      const a = authored(document.createElement("a"));
      a.href = `#page=${encodeURIComponent(id)}`;
      a.textContent = nameOf(id);
      a.setAttribute("translate", "no");
      // A page's own icon where the menu shows icons (`standard.showIcon`, 591 of 6,422 menus; step 65), before or above its
      // name, the name kept for a screen reader where the menu hides the text.
      const ic = st.showIcon === true ? X.svgIcon(p.icon) : { svg: "" };
      if (ic.svg) {
        a.classList.add("xbMenuIconed");
        if (st.iconPosition === "above") a.classList.add("above");
        if (st.showText === false) {
          a.textContent = "";
          a.title = nameOf(id);
          const sr = document.createElement("span");
          sr.className = "xbSr";
          sr.textContent = nameOf(id);
          a.append(sr);
        }
        a.prepend(iconMark(ic.svg, ic.css));
      }
      if (id === state.page) a.setAttribute("aria-current", "page");
      return a;
    };
    const list = (nodes, top) => {
      const ul = document.createElement("ul");
      for (const n of nodes) {
        const li = document.createElement("li");
        const kind = X.pageKind(m.pages[n.id]);
        if (!top || !n.under.length) {
          if (kind !== "FOLDER") li.appendChild(entry(n.id));
          ul.appendChild(li);
          continue;
        }
        li.classList.add("xbMenuHolds");
        if (n.id === holder || n.id === state.page) li.classList.add("xbMenuHere");
        const here = n.id === holder && n.id !== state.page;
        const subId = `${uid}-${String(n.id).replace(/[^A-Za-z0-9_-]/g, "")}`;
        const sub = list(n.under.map(u => ({ id: u, under: [] })), false);
        sub.id = subId;
        sub.className = "xbMenuSub";
        if (mode === "static") {
          if (kind === "FOLDER") {
            const head = authored(document.createElement("span"));
            head.className = "xbMenuHead";
            head.textContent = nameOf(n.id);
            head.setAttribute("translate", "no");
            head.id = `${subId}-h`;
            sub.setAttribute("aria-labelledby", head.id);
            li.appendChild(head);
          } else li.appendChild(entry(n.id));
          li.appendChild(sub);
          ul.appendChild(li);
          continue;
        }
        // Folded open where the page shown is, or is one of those under it.
        const open = mode === "foldable" && (n.id === holder || n.id === state.page);
        const btn = document.createElement("button");
        btn.type = "button";
        btn.dataset.holds = n.id;
        btn.setAttribute("aria-expanded", String(open));
        btn.setAttribute("aria-controls", subId);
        const chevron = '<svg class="xbMenuChev" viewBox="0 0 16 16" aria-hidden="true"><path d="M4 6l4 4 4-4" fill="none" stroke="currentColor" stroke-width="1.8"/></svg>';
        if (kind === "FOLDER") {
          btn.className = "xbMenuFolder";
          btn.innerHTML = `<span translate="no">${h(nameOf(n.id))}</span>${here ? `<span class="xbSr"> ${h(t("(holds this page)"))}</span>` : ""}${chevron}`;
          authored(btn.firstElementChild);
          li.appendChild(btn);
        } else {
          // A page with pages under it: the page is a link, the button beside it shows the ones under it.
          btn.className = "xbMenuMore";
          btn.innerHTML = `${chevron}<span class="xbSr">${h(t("Pages under “{0}”", nameOf(n.id)))}</span>`;
          const row = document.createElement("span");
          row.className = "xbMenuSplit";
          row.append(entry(n.id), btn);
          li.appendChild(row);
        }
        sub.hidden = !open;
        btn.addEventListener("click", () => {
          const opening = btn.getAttribute("aria-expanded") !== "true";
          if (mode === "dropdown") closeAll(btn);
          btn.setAttribute("aria-expanded", String(opening));
          sub.hidden = !opening;
        });
        li.appendChild(sub);
        ul.appendChild(li);
      }
      return ul;
    };
    const nav = document.createElement("nav");
    nav.className = `xbMenu ${down ? "down" : "across"} ${mode} ${style}`;
    nav.setAttribute("aria-label", name);
    nav.appendChild(list(X.menuTree(m), true));
    applyVariant(nav, X.navVariant(c.advanced, c.variant, c.paper), { items: "a, button[data-holds], .xbMenuHead", active: 'a[aria-current="page"]', dead: ".xbMenuDead" });
    if (mode === "dropdown") {
      nav.addEventListener("keydown", e => {
        if (e.key !== "Escape") return;
        const btn = e.target.closest(".xbMenuHolds")?.querySelector("button[data-holds]");
        if (!btn || btn.getAttribute("aria-expanded") !== "true") return;
        e.preventDefault();
        closeAll();
        btn.focus();
      });
      nav.addEventListener("focusout", e => { if (!nav.contains(e.relatedTarget)) closeAll(); });
      if (!menuOutside) {
        menuOutside = true;
        // One listener for every row menu: a pointer pressed outside a menu closes what it dropped down.
        document.addEventListener("pointerdown", e => {
          for (const b of document.querySelectorAll(".xbMenu.dropdown button[aria-expanded='true'][data-holds]")) {
            if (b.closest(".xbMenu").contains(e.target)) continue;
            b.setAttribute("aria-expanded", "false");
            const sub = document.getElementById(b.getAttribute("aria-controls"));
            if (sub) sub.hidden = true;
          }
        });
      }
    }
    if (!drawer) { frame.appendChild(nav); return; }
    // A drawer: a button that opens the pages in a panel at the side the menu says, which closes on ×, Escape, a click
    // outside it or a page chosen, the focus going back to the button.
    const side = st.anchor === "right" ? "right" : "left";
    const open = document.createElement("button");
    open.type = "button";
    open.className = "xbMenuOpen";
    open.setAttribute("aria-haspopup", "dialog");
    open.setAttribute("aria-expanded", "false");
    open.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 6h16M4 12h16M4 18h16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/></svg><span class="xbSr" translate="no">${h(name)}</span>`;
    // The drawer's own icon (`standard.icon`, 1,439 of 1,865 drawers; step 65) in place of the three lines, at its size and colour.
    const own = X.svgIcon(st.icon);
    if (own.svg) open.firstElementChild.replaceWith(iconMark(own.svg, own.css || "inline-size:24px;block-size:24px"));
    authored(open.lastElementChild);
    const panel = document.createElement("dialog");
    panel.className = `xbMenuDrawer ${side}`;
    panel.setAttribute("aria-labelledby", `${uid}-t`);
    panel.innerHTML = `<div class="xbMenuDrawerHead"><h2 id="${uid}-t" translate="no">${h(name)}</h2><button type="button" class="xbMenuClose">`
      + `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 3l10 10M13 3L3 13" stroke="currentColor" stroke-width="2"/></svg><span class="xbSr">${h(t("Close"))}</span></button></div>`;
    authored(panel.querySelector("h2"));
    panel.appendChild(nav);
    const shut = () => { if (panel.open) panel.close(); };
    open.addEventListener("click", () => { panel.showModal(); open.setAttribute("aria-expanded", "true"); (nav.querySelector("[aria-current='page']") || nav.querySelector("a, button"))?.focus(); });
    panel.addEventListener("close", () => { open.setAttribute("aria-expanded", "false"); if (open.isConnected) open.focus(); });
    panel.querySelector(".xbMenuClose").addEventListener("click", shut);
    panel.addEventListener("click", e => { if (e.target === panel || e.target.closest("a")) shut(); });
    frame.append(open, panel);
  };

  /**
   * A window (ADR-361 §5.13, format §3.1) opened by a link or with the experience: its own layout in a dialog, the size
   * it says, in the middle of the page. One that covers the page (`blockPage`) is modal and closes on a click outside it
   * when it says so; one anchored to what opened it is drawn beside it and is not modal. Escape and × close it, and the
   * focus goes back to what opened it.
   */
  function openDialog(id, opener = null, quiet = false) {
    const d = state.model.dialogs[id];
    if (!d) return;
    const open = document.querySelector(`dialog.xbDialog[data-dialog="${CSS.escape(id)}"]`);
    if (open) { open.focus(); return; }
    const size = X.dialogSize(d, state.size, state.model.mainSize);
    const anchored = d.mode === "ANCHORED";
    const modal = !anchored && d.blockPage !== false;
    const el = document.createElement("dialog");
    el.className = "xbDialog";
    el.dataset.dialog = id;
    const elId = `xbDlg-${String(id).replace(/[^A-Za-z0-9_-]/g, "")}`;
    el.id = elId;
    const title = D.stripTags(d.label || "");
    if (title) {
      const named = document.createElement("span");
      named.id = `${elId}-t`;
      named.className = "xbSr";
      named.setAttribute("translate", "no");
      named.textContent = title;
      authored(named);
      el.appendChild(named);
      el.setAttribute("aria-labelledby", named.id);
    } else el.setAttribute("aria-label", t("Window"));
    el.style.width = `min(${size.width}, 96vw)`;
    el.style.height = `min(${size.height}, 92vh)`;
    const bg = colour(d.dialogBackground && d.dialogBackground.color);
    if (bg) el.style.background = bg;
    // Its picture (ADR-361 §5.35 step 42): an address on this server only, under the colour, as the window fills it.
    const pic = X.dialogPicture(d, state.item && state.item.id);
    const picUrl = pic && D.safeUrl(pic.url, true);
    if (picUrl && ownUrl(picUrl)) {
      el.style.backgroundImage = `url("${String(picUrl).replace(/["\\]/g, "")}")`;
      el.style.backgroundSize = pic.size;
      el.style.backgroundRepeat = pic.repeat;
      el.style.backgroundPosition = "center";
    }
    if (isObj(d.border) && d.border.width) el.style.border = `${X.length(d.border.width) || "1px"} ${d.border.type || "solid"} ${colour(d.border.color) || "var(--light-300)"}`;
    // How it arrives: the effect the window names, which a reader who asks for less motion does not get (CSS).
    const fx = isObj(d.effect) ? String(d.effect.type || "") : "";
    if (/^(FADE_IN|FLOAT_IN|FLY_IN|ZOOM_IN|WIPE_IN|SPIN_IN)$/.test(fx)) el.classList.add(`xbFx-${fx.toLowerCase().replace("_in", "")}`);
    const close = document.createElement("button");
    close.type = "button";
    close.className = "xbDialogClose";
    close.setAttribute("aria-label", t("Close"));
    close.textContent = "×";
    const body = document.createElement("div");
    body.className = "xbDialogBody";
    body.appendChild(drawLayout(X.layoutFor(d.layout, state.size, state.model.mainSize), document.createElement("div")));
    el.append(close, body);
    // What it asks before it closes (step 42): a box to tick, and a button that closes it. A window that must be
    // confirmed closes no way at all until the box is ticked — ×, Escape, a click outside and the button alike — and
    // says so where the box is; a ticked *Don't show this again* keeps it from opening with the experience again.
    const asks = X.dialogAsks(d);
    let box = null, why = null;
    if (asks) {
      el.classList.add("asks");
      el.style.height = "auto";
      el.style.maxHeight = "92vh";
      body.style.height = size.height;
      const foot = document.createElement("div");
      foot.className = `xbDialogAsk ${asks.layout === "BUTTON_BLOCK" ? "block" : "inline"}`;
      const uid = `xbAsk-${String(id).replace(/[^A-Za-z0-9_-]/g, "")}`;
      const label = asks.text ? h(asks.text) : h(t(asks.confirm ? "I have read this and agree" : "Don't show this again"));
      foot.innerHTML = `<label class="xbDialogAskBox" for="${uid}"><input type="checkbox" id="${uid}"><span${asks.text ? ' translate="no" dir="auto"' : ""}>${label}</span></label>`
        + `<div class="xbDialogAskWhyBox">${asks.confirm ? `<span aria-hidden="true">${h(t("Tick the box to close this window."))}</span><span aria-hidden="true">${h(t("You can close this window now."))}</span>` : ""}`
        + `<p class="xbDialogAskWhy${asks.confirm ? " hint" : ""}" id="${uid}-why" role="status">${asks.confirm ? h(t("Tick the box to close this window.")) : ""}</p></div>`
        + (asks.layout === "NO_BUTTON" ? "" : `<button type="button" class="xbDialogAskGo"${asks.button ? ' translate="no"' : ""}>${asks.button ? h(asks.button) : h(t("Okay"))}</button>`);
      if (asks.text) authored(foot.querySelector(".xbDialogAskBox span"));
      if (asks.button) authored(foot.querySelector(".xbDialogAskGo"));
      el.appendChild(foot);
      box = foot.querySelector("input");
      why = foot.querySelector(".xbDialogAskWhy");
      foot.querySelector(".xbDialogAskGo")?.addEventListener("click", () => shut());
      // A window that must be confirmed says so before anyone tries to close it, and has no × until the box is ticked
      // (W9): a × that only scolds is a control that does not do what it shows.
      if (asks.confirm) {
        box.setAttribute("aria-describedby", why.id);
        close.hidden = true;
      }
      box.addEventListener("change", () => {
        if (asks.confirm) {
          close.hidden = !box.checked;
          why.classList.remove("bad");
          why.textContent = t(box.checked ? "You can close this window now." : "Tick the box to close this window.");
          box.removeAttribute("aria-invalid");
        } else if (box.checked) { why.textContent = ""; box.removeAttribute("aria-invalid"); box.removeAttribute("aria-describedby"); }
      });
    }
    const shut = () => {
      if (asks && asks.confirm && !box.checked) {
        why.textContent = t("Tick the box to close this window.");
        why.classList.add("bad");
        box.setAttribute("aria-invalid", "true");
        box.setAttribute("aria-describedby", why.id);
        box.focus();
        return;
      }
      if (asks && box.checked && (!asks.confirm || !asks.always)) keep(`hide-${id}`, "1");
      el.close();
    };
    // Inside the experience's own element, so it takes the experience's colours, not the console's theme.
    ($("xbApp") || document.body).appendChild(el);
    close.addEventListener("click", shut);
    el.addEventListener("cancel", e => { e.preventDefault(); shut(); });
    const onOpener = e => { if (e.key === "Escape" && el.open) { e.preventDefault(); shut(); } };
    if (opener) {
      opener.setAttribute("aria-controls", elId);
      opener.setAttribute("aria-expanded", "true");
      opener.addEventListener("keydown", onOpener);
    }
    el.addEventListener("close", () => {
      if (opener) { opener.setAttribute("aria-expanded", "false"); opener.removeEventListener("keydown", onOpener); }
      el.remove();
      // A window nothing opened (the splash) gives the focus to the page, not to the document's end (UX review 2).
      if (opener && opener.isConnected) opener.focus();
      else { const main = document.querySelector("#xbApp .xbPage"); if (main) main.focus({ preventScroll: true }); }
    });
    if (modal && d.closeWhenClickOverlay !== false) el.addEventListener("click", e => { if (e.target === el) shut(); });
    if (!anchored) {
      // Where it sits (step 42): one of nine places, moved by its offsets, or stretched between margins.
      const at = X.dialogPlacement(d, state.size, state.model.mainSize);
      el.classList.add("placed");
      for (const k of ["top", "bottom", "left", "right"]) el.style[k] = at[k];
      if (at.width === "auto") el.style.width = "auto";
      if (at.height === "auto") { el.style.height = "auto"; body.style.height = ""; }
      el.style.transform = at.transform;
    }
    // `disable_window_focus` (step 87): a window the page opens of itself takes no focus, so a page embedded in another
    // does not pull its host to it. Inert while it opens, the window cannot be given the focus; it is a window like
    // any other a moment later.
    if (quiet) el.inert = true;
    if (modal) el.showModal();
    else el.show();
    if (quiet) requestAnimationFrame(() => { el.inert = false; });
    if (!modal) {
      if (anchored) {
        el.classList.add("anchored");
        // Beside what opened it: below where there is room, else above, and kept on the screen.
        const r = opener ? opener.getBoundingClientRect() : null;
        if (r) {
          const box2 = el.getBoundingClientRect();
          const below = r.bottom + 6 + box2.height <= window.innerHeight || r.top - 6 - box2.height < 0;
          el.style.top = `${Math.max(8, below ? Math.min(r.bottom + 6, window.innerHeight - box2.height - 8) : r.top - 6 - box2.height)}px`;
          const rtl = getComputedStyle(el).direction === "rtl";
          el.style.left = `${Math.max(8, Math.min(rtl ? r.right - box2.width : r.left, window.innerWidth - box2.width - 8))}px`;
        }
      }
      el.addEventListener("keydown", e => { if (e.key === "Escape") { e.preventDefault(); shut(); } });
    }
    if (!anchored) {
      const r = el.getBoundingClientRect();
      const fit = (lo, size, room) => (size + 16 > room ? 8 - lo : lo < 8 ? 8 - lo : lo + size > room - 8 ? room - 8 - (lo + size) : 0);
      const dx = fit(r.left, r.width, window.innerWidth), dy = fit(r.top, r.height, window.innerHeight);
      if (dx || dy) el.style.translate = [dx, dy].map(v => `${Math.round(v)}px`).join(" ");
    }
    (close.hidden ? box : close).focus();
  }

  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);

  /** The windows that open with the experience (`isSplash`), once a visit, in their order. */
  function splash() {
    if (state.splashed || state.designing) return;
    state.splashed = true;
    const first = Object.values(state.model.dialogs).filter(d => isObj(d) && d.isSplash === true).sort((a, b) => (a.index || 0) - (b.index || 0))[0];
    // A splash whose box was ticked here — Don't show this again, or a confirmation that is shown once — stays shut.
    if (first && !(X.dialogAsks(first) && kept(`hide-${first.id}`))) openDialog(first.id, null, !!state.url && !state.url.dialogFocus);
  }

  DRAW["common/divider"] = (w, frame) => {
    const c = w.config || {};
    const s = c.strokeStyle || {};
    const line = document.createElement("div");
    const upright = /^vertical$/i.test(c.direction || "");
    line.className = `xbDivider ${upright ? "v" : "h"}`;
    line.setAttribute("role", "separator");
    if (upright) line.setAttribute("aria-orientation", "vertical");
    line.style.setProperty("--xb-line", colour(s.color) || "var(--dark-100)");
    line.style.setProperty("--xb-line-size", X.length(s.size) || "1px");
    line.style.setProperty("--xb-line-style", /dash/i.test(String(s.type)) ? "dashed" : /dot/i.test(String(s.type)) ? "dotted" : "solid");
    frame.appendChild(line);
  };

  /** An address on this server, or null: another site is never framed or drawn here (ADR-320 §5.3, ADR-361). */
  function ownUrl(url) {
    try { const u = new URL(url, location.href); return u.origin === location.origin ? u : null; } catch { return null; }
  }

  /** A line saying what is on another site, with a link that opens it in its own tab. */
  function offsite(frame, what, url) {
    let host = "";
    try { host = new URL(url).host; } catch { /* not an address */ }
    frame.innerHTML = `<p class="xbBox">${h(t(what))} <a href="${h(url)}" target="_blank" rel="noopener noreferrer">${h(t("Open it in a new tab"))}</a>${host ? ` (${h(host)})` : ""}.</p>`;
  }

  /**
   * A Survey123 (ADR-361 §5.34, format §5.25): a form of this server (ADR-362) in a frame of its own page, addressed as
   * the widget says — a new response, or the record selected in its layer opened to change or to read, with the mapped
   * fields of a selected record filling a new one, and the parts it hides hidden. A form that is not on this server is
   * said, not framed. The frame is the form's page itself: its focus, its scroll and its offline copy are its own.
   */
  DRAW.survey123 = (w, frame) => {
    const o = X.surveyOptions(w);
    const wrap = document.createElement("div");
    wrap.className = "xbSurvey idle";
    wrap.setAttribute("role", "group");
    wrap.setAttribute("aria-label", D.stripTags(w.label || "") || t("Survey"));
    // An explanation stands alone, centred in the widget under the form's title; a note above a drawn form is one line
    // over it (UX review 48: a bare line at the top, with no name, read as something broken).
    const head = document.createElement("p");
    head.className = "xbSurveyTitle";
    head.setAttribute("translate", "no");
    head.dir = "auto";
    head.hidden = true;
    const says = document.createElement("p");
    says.className = "xbSurveySays";
    says.setAttribute("role", "status");
    says.tabIndex = -1;
    wrap.append(head, says);
    frame.appendChild(wrap);
    // The experience's scheme, for the widget's own words as for the form it frames: on a dark page the empty state was
    // dark grey on dark blue, 1.08:1 (UX review 48, round 2).
    wrap.dataset.scheme = surveyScheme(wrap);
    const ui = {
      wrap, says, name: o.title || "",
      tell(text, idle = true) {
        says.textContent = text;
        says.hidden = !text;
        wrap.classList.toggle("idle", idle);
        head.textContent = ui.name;
        head.hidden = !(idle && text && ui.name);
      },
    };
    ui.tell("");
    const where = X.surveyWhere(o, location.origin);
    if (where === "none") { ui.tell(state.designing ? t("No form is chosen for this widget yet.") : t("This survey isn't ready yet. Try again later.")); return; }
    // The reader is told what it means for them; the builder's canvas, what happened to the settings (UX review 48).
    if (where === "elsewhere") {
      ui.tell(state.designing ? t("This survey is not on this server, so it cannot be shown here. Its settings are kept as they came.")
        : t("This survey is on another site and can't be shown here."));
      return;
    }
    ui.tell(t("Loading the form…"));
    surveyFrame(w, o, ui).catch(e => ui.tell(t("Could not be drawn: {0}", failure(e))));
  };

  /** The experience's scheme where an element is: the first background behind it that is not transparent. */
  function surveyScheme(el) {
    for (let n = el; n && n.nodeType === 1; n = n.parentElement) {
      const s = X.schemeOf(getComputedStyle(n).backgroundColor);
      if (s) return s;
    }
    return "light";
  }

  /** A Survey123 widget once its form is asked for: the frame, and the record it follows. */
  async function surveyFrame(w, o, ui) {
    const { wrap, says } = ui;
    const tell = (text, idle) => ui.tell(text, idle);
    let client;
    try { client = await api(`/forms/${encodeURIComponent(o.formId.toLowerCase())}/form.json`); }
    catch (e) {
      // The server answers 404 both for a form it does not have and for one the reader may not open (INFERRED (tt)).
      tell(e.status === 404 ? t("This survey is not on this server, or it is not shared with you.") : t("The form could not be read: {0}", failure(e)));
      return;
    }
    const title = (client && typeof client.title === "string" && client.title) || o.title || t("Survey");
    ui.name = title;
    const record = o.mode === "edit" || o.mode === "view";
    let layer = null;
    if (o.use) {
      const source = X.layerSource(state.model, o.use);
      try { layer = source ? await Dash.layerFor(source) : null; } catch { layer = null; }
    }
    if (record) {
      // The author's sentences on the builder's canvas; a reader's say what it means for them (UX review 48, round 2).
      const author = state.designing;
      if (!client.publication) { tell(author ? t("This form is not published yet, so it has no records to open.") : t("This survey isn't ready yet. Try again later.")); return; }
      if (!o.use) { tell(author ? t("No layer is chosen for the records this form opens yet.") : t("This survey can't open records here. The app's author needs to connect it to the survey's own layer.")); return; }
      if (!layer) { tell(author ? t("The layer whose records this form opens cannot be read.") : t("The records this survey opens can't be read right now. Try again later.")); return; }
      // A record of another layer would open a different record of the form's, or none (INFERRED (ss)). The builder
      // says so where the layer is chosen; a reader is told what it means for them (UX review 48).
      if (!X.surveyLayerMatches(client.publication, layer.url, location.origin)) {
        tell(state.designing ? t("The layer this widget follows is not the form's own layer, so its records cannot be opened in the form.")
          : t("This survey can't open records here. The app's author needs to connect it to the survey's own layer."));
        return;
      }
    }
    const linked = o.mode === "new" && o.linked && layer;
    const bare = u => String(u || "").replace(/[?#].*$/, "").replace(/\/+$/, "").toLowerCase();
    const urls = new Map(); // a selection source's id → its layer's address, asked once
    const urlOf = async id => {
      if (!urls.has(id)) {
        urls.set(id, (async () => {
          const src = Dash.state.model ? D.sourceOf(Dash.state.model, id) : null;
          const ds = src && Array.isArray(src.datasets) ? src.datasets.find(d => d && d.source) : null;
          try { return ds ? bare((await Dash.layerFor(ds.source)).url) : ""; } catch { return ""; }
        })());
      }
      return urls.get(id);
    };
    let lastSource = null; // the selection source that last spoke for the widget's layer
    let own = false;       // a selection this widget is putting back itself, not one to follow
    /** The record selected in the widget's layer now: the first of the last selection made on it. */
    const current = async () => {
      if (!layer) return null;
      const want = bare(layer.url);
      for (const [id, sel] of Object.entries(Dash.state.selections || {})) {
        const picked = X.surveySelected(sel);
        if (picked && await urlOf(id) === want) { lastSource = id; return picked; }
      }
      return null;
    };
    /**
     * Puts a selection on the widget's layer back as it was, without the widget following it: while answers are held,
     * the table shows the record the form shows (UX review 48, round 2). `selection` null clears it.
     */
    const reselect = async (sourceId, selection) => {
      if (!sourceId || typeof Dash.select !== "function") return;
      own = true;
      let done;
      try { done = Dash.select(sourceId, selection ? JSON.parse(JSON.stringify(selection)) : null, [], { quiet: true, act: false }); }
      finally { own = false; }
      await done;
    };
    /** A record as a reader knows it: the name its selection gave it, else its layer's display field, else its number. */
    const nameOf = async picked => {
      if (picked.label) return picked.label;
      const info = layer && layer.info;
      const key = info && (info.displayField || info.objectIdField);
      if (key) {
        try {
          const answer = await api(`${layer.url}/query`, { f: "json", objectIds: String(picked.objectId), outFields: key, returnGeometry: "false" });
          const a = ((((answer && answer.features) || [])[0]) || {}).attributes || {};
          const k = Object.keys(a).find(x => x.toLowerCase() === String(key).toLowerCase());
          const v = k === undefined ? null : a[k];
          if (v !== null && v !== undefined && typeof v !== "object" && String(v).trim()) return String(v).trim();
        } catch { /* named by its number */ }
      }
      return t("Record {0}", picked.objectId);
    };
    const scheme = () => { const s = surveyScheme(wrap); wrap.dataset.scheme = s; return s; };
    const emptyText = () => {
      const named = layer && typeof layer.title === "string" ? layer.title.trim() : "";
      if (o.mode === "edit") return named ? t("Select a record in {0} to change it here.", named) : t("Select a record to change it in this form.");
      return named ? t("Select a record in {0} to read it here.", named) : t("Select a record to read it in this form.");
    };
    let f = null, shown = null, asked = 0, hold = null;
    let shownPick = null, shownSel = null; // the record the frame shows, and the selection that named it
    /** Whether the form in the frame holds answers not sent: the page's own word, read across this origin. */
    const unsent = () => {
      try {
        const page = f && f.contentWindow && f.contentWindow.GraticulaFormFill;
        return !!(page && typeof page.unsent === "function" && page.unsent());
      } catch { return false; }
    };
    const release = () => { if (hold) { hold.bar.remove(); hold = null; } };
    /** The live region emptied once the line has gone, so nothing about it is read again later. */
    const hush = () => { const line = $("xbHeard"); if (line) line.textContent = ""; };
    /** Into the form, without scrolling the column under the reader (UX review 48, round 2: 126 px). */
    const intoForm = () => { if (f) f.focus({ preventScroll: true }); else says.focus({ preventScroll: true }); };
    /** The frame at an address, or the empty state for none. */
    const place = (url, note, picked = null, sel = null) => {
      release();
      shownPick = url ? picked : null;
      shownSel = url ? sel : null;
      if (!url) {
        if (f) { f.remove(); f = null; shown = null; }
        tell(emptyText(), true);
        return;
      }
      tell(note, false);
      if (url === shown) return;
      shown = url;
      if (!f) {
        f = document.createElement("iframe");
        f.className = "xbSurveyFrame";
        f.title = title;
        // The questions' camera, location and microphone, as the form's own embed code allows them (ADR-362 §5.3). Not
        // sandboxed: it is this server's page, and a sandbox would cut it from the reader's session (INFERRED (vv)).
        f.allow = ["camera", "geolocation", "microphone"].join("; ");
        f.referrerPolicy = "no-referrer";
        wrap.appendChild(f);
        // Full screen (`embeds: fullScreen`, step 82): the widget with its form fills the screen, and Escape or the
        // same button gives the page back. Where the browser offers no full screen there is no button.
        if (o.fullScreen && !wrap.querySelector(".xbSurveyFull") && wrap.requestFullscreen && document.fullscreenEnabled !== false) {
          const full = document.createElement("button");
          full.type = "button";
          full.className = "xbSurveyFull";
          full.setAttribute("aria-pressed", "false");
          full.textContent = t("Full screen");
          full.addEventListener("click", () => {
            if (document.fullscreenElement === wrap) document.exitFullscreen().catch(() => {});
            else wrap.requestFullscreen().catch(() => heard(t("The browser did not allow full screen here.")));
          });
          document.addEventListener("fullscreenchange", () => {
            const on = document.fullscreenElement === wrap;
            full.setAttribute("aria-pressed", on ? "true" : "false");
            full.textContent = on ? t("Leave full screen") : t("Full screen");
          });
          wrap.insertBefore(full, f);
        }
      }
      f.src = url;
    };
    /**
     * Answers typed and not sent are never thrown away by a click somewhere else (UX review 48): the form stays, and a
     * line above it says what is waiting, with a way to discard the answers and open the record, and a way to keep them.
     * Focus stays where the reader is; the line is announced, and is the next stop before the form.
     */
    const ask = async (url, note, picked) => {
      const name = url && picked ? await nameOf(picked) : "";
      const was = shownPick ? await nameOf(shownPick) : "";
      // The table goes back to the record the form shows, so the two never disagree; the record asked for waits here.
      const source = lastSource;
      const wanted = source && Dash.state.selections && Dash.state.selections[source] ? JSON.parse(JSON.stringify(Dash.state.selections[source])) : null;
      if (source) await reselect(source, shownSel);
      release();
      const bar = document.createElement("div");
      bar.className = "xbSurveyHold";
      bar.setAttribute("role", "group");
      // Focused when it appears, so it is in view on a phone and the next key acts on it (UX review 48, round 2: ten
      // Shift+Tabs away and 43 px off the top at 390 px).
      bar.tabIndex = -1;
      const words = document.createElement("p");
      words.id = `xbSurveyHold-${w.id}`;
      // What the answers stand between (UX review 48, round 3): the record asked for, a new response filled from it, or
      // a selection cleared.
      words.textContent = url
        ? (o.mode === "new" ? t("You have unsent answers. Send or discard them to start a new response from {0}.", name)
          : t("You have unsent answers. Send or discard them to open {0}.", name))
        : was ? t("You have unsent answers to {0}. Send or discard them to clear the selection.", was)
          : t("You have unsent answers. Send or discard them to clear the selection.");
      bar.setAttribute("aria-labelledby", words.id);
      const button = (text, cls) => { const b = document.createElement("button"); b.type = "button"; b.className = cls; b.textContent = text; return b; };
      // Send is here too: the line pushes the form's own Submit below the column's visible bottom (UX review 48, round 3).
      const send = button(t("Send answers"), "xbSurveySend");
      const discard = button(t("Discard answers"), "xbSurveyDiscard");
      const keep = button(t("Keep answers"), "xbSurveyKeep");
      const actions = document.createElement("div");
      actions.className = "xbSurveyHoldActions";
      actions.append(send, discard, keep);
      bar.append(words, actions);
      wrap.insertBefore(bar, f);
      hold = { bar, url, note, picked, name, source, wanted };
      // The focused group is read with its label, so the line is not also put in the live region: it was heard twice.
      bar.focus();
      /** The record asked for, opened: its selection put back, then the frame. */
      const go = async held => {
        if (held.source) await reselect(held.source, held.wanted);
        place(held.url, held.note, held.picked, held.wanted);
        intoForm();
      };
      discard.addEventListener("click", async () => {
        const held = hold;
        if (!held) return;
        // The form's page throws its saved copy of these answers away, or they come back when the record is opened
        // again (UX review 48, round 2). The widget has asked, so the page does not ask again.
        try {
          const page = f && f.contentWindow && f.contentWindow.GraticulaFormFill;
          if (page && typeof page.discard === "function") await page.discard();
        } catch { /* a page that cannot be reached keeps nothing this widget can see */ }
        hush();
        await go(held);
      });
      send.addEventListener("click", async () => {
        // The page's own Submit: on success it says so (graticula-form-sent) and the record waiting opens; with an
        // answer missing, the page shows what and takes the focus to it.
        try {
          const page = f && f.contentWindow && f.contentWindow.GraticulaFormFill;
          if (page && typeof page.submit === "function") { await page.submit(); return; }
        } catch { /* the page's Submit is still there */ }
        intoForm();
      });
      const stay = () => { hush(); release(); intoForm(); };
      keep.addEventListener("click", stay);
      bar.addEventListener("keydown", e => { if (e.key === "Escape") { e.preventDefault(); stay(); } });
      hold.go = go;
    };
    const show = async picked => {
      const n = ++asked;
      let rec = picked;
      if (picked && linked) {
        try {
          const answer = await api(`${layer.url}/query`, { f: "json", objectIds: String(picked.objectId), outFields: "*", returnGeometry: "false" });
          const feature = ((answer && answer.features) || [])[0];
          rec = { ...picked, attributes: feature ? feature.attributes : {} };
        } catch { rec = { ...picked, attributes: {} }; }
      }
      // Several selected: which one is shown, by the name a reader knows it by (UX review 48).
      const note = picked && picked.count > 1 ? t("{0} records are selected. Showing {1}.", picked.count, await nameOf(picked)) : "";
      if (n !== asked || !wrap.isConnected) return;
      const url = X.surveyUrl(o, rec, { scheme: scheme() });
      if (f && url !== shown && unsent()) { await ask(url, note, picked); return; }
      const sel = lastSource && Dash.state.selections ? Dash.state.selections[lastSource] || null : null;
      place(url, note, picked, sel ? JSON.parse(JSON.stringify(sel)) : null);
    };
    /**
     * A record sent in the frame (ADR-362 §5.3: the page posts `graticula-form-sent` to this origin): every widget of the
     * experience reading the form's layer is drawn again, and the maps asked again, so a table shows the new record or
     * the changed one; the selection stays, so the record changed stays selected (UX review 48). A record held back by
     * the unsent answers is opened now that they are sent.
     */
    const refresh = async () => {
      if (!client.publication || typeof Dash.refreshLayer !== "function") return;
      const found = new Set();
      for (const widget of (Dash.state.model && Dash.state.model.widgets ? Dash.state.model.widgets.values() : [])) {
        for (const d of widget.datasets || []) {
          if (!d || !d.source) continue;
          try {
            const u = (await Dash.layerFor(d.source)).url;
            if (X.surveyLayerMatches(client.publication, u, location.origin)) found.add(u);
          } catch { /* said in the widget */ }
        }
      }
      const top = (client.publication.layers || []).find(l => l && !l.repeat);
      if (!found.size && top && top.url) found.add(top.url);
      for (const u of found) await Dash.refreshLayer(u);
    };
    const sent = e => {
      if (!wrap.isConnected) { window.removeEventListener("message", sent); return; }
      if (!f || e.source !== f.contentWindow || e.origin !== location.origin) return;
      const d = e.data;
      if (!d || typeof d !== "object" || d.type !== "graticula-form-sent") return;
      // Told only where the widget asks to be (`embeds: onSubmitted`, step 82).
      const refreshed = o.onSubmitted ? refresh().catch(() => { /* each widget says its own failure */ }) : Promise.resolve();
      if (hold) {
        const held = hold;
        // Said before the form changes under the reader (UX review 48, round 2), by the name the record has now, read
        // after the send, not the one it was opened with (round 4); a new response is not "changes to" its source.
        const sentPick = o.mode !== "new" ? shownPick : null;
        refreshed.then(() => (sentPick ? nameOf({ ...sentPick, label: "" }) : "")).then(was => {
          // With no record waiting (a selection cleared), nothing is "shown" next (UX review 48, round 3).
          heard(held.url && held.name ? (was ? t("Changes to {0} were sent. Showing {1}.", was, held.name) : t("Your answers were sent. Showing {0}.", held.name))
            : was ? t("Changes to {0} were sent.", was) : t("Your answers were sent."));
          return held.go(held);
        }).catch(() => { /* the frame stays as it is */ });
      }
    };
    window.addEventListener("message", sent);
    await show(record || linked ? await current() : null);
    if (!record && !linked) return;
    const heardIt = e => {
      if (!wrap.isConnected) { window.removeEventListener("graticula-selection", heardIt); return; }
      if (own) return;
      const id = e.detail && e.detail.sourceId;
      urlOf(id).then(async u => { if (u && u === bare(layer.url)) { lastSource = id; await show(await current()); } });
    };
    window.addEventListener("graticula-selection", heardIt);
  }

  /** Embedded content by address: this server's in a frame, another site's as a link (ADR-320 §5.3). */
  DRAW["common/embed"] = (w, frame) => {
    const c = w.config || {};
    const url = c.embedType === "url" ? D.safeUrl(String(c.staticUrl || c.expression || c.url || "")) : null;
    if (!url || !/^(https?:|\/)/i.test(url)) { frame.innerHTML = `<p class="xbBox">${h(t("No address to show yet."))}</p>`; return; }
    const own = ownUrl(url);
    if (!own) { offsite(frame, "A page from another site is embedded here.", url); return; }
    const f = document.createElement("iframe");
    f.className = "xbEmbed";
    f.src = own.href;
    f.title = D.stripTags(w.label || "") || t("Embedded content");
    f.sandbox.add("allow-scripts", "allow-popups", "allow-forms");
    f.referrerPolicy = "no-referrer";
    frame.appendChild(f);
  };

  /**
   * A link from a widget's `linkParam` (format §5): a web address, a page of this experience, the top of the page, or a
   * window, which opens. A view is not opened yet; the element is drawn without a link rather than with a dead one.
   */
  function linked(el, link, asButton = false) {
    const l = link && typeof link === "object" ? link : {};
    if (l.linkType === "DIALOG" && state.model.dialogs[l.value]) {
      const b = document.createElement("button");
      b.type = "button";
      b.setAttribute("aria-haspopup", "dialog");
      if (asButton) { b.className = el.className; b.append(...el.childNodes); } else { b.className = "xbOpens"; b.appendChild(el); }
      if (el.getAttribute("aria-label")) b.setAttribute("aria-label", el.getAttribute("aria-label"));
      b.addEventListener("click", () => openDialog(l.value, b));
      return b;
    }
    let href = null, target = null;
    if (l.linkType === "WEB_ADDRESS" && D.safeUrl(l.value)) { href = D.safeUrl(l.value); target = l.openType === "_self" ? null : "_blank"; }
    else if (l.linkType === "PAGE" && state.model.pages[l.value]) {
      // A link to a link page goes to its address; to a folder, to the folder's first page (ADR-361 §5.35 step 41).
      const p = state.model.pages[l.value];
      if (X.pageKind(p) === "LINK") { href = X.linkAddress(p); target = href && X.opensNewTab(p) && !/^mailto:/i.test(href) ? "_blank" : null; }
      else href = `#page=${encodeURIComponent(X.shownPage(state.model, l.value))}`;
    }
    else if (l.linkType === "PAGE_TOP") href = "#";
    else if (l.linkType === "VIEW") {
      // `"<page>,<view>"`: that page, showing that view (format §3.2).
      const v = X.viewLink(state.model, l.value);
      if (v) href = `#page=${encodeURIComponent(v.page)}&view=${encodeURIComponent(v.view)}`;
    }
    if (!href) {
      if (!asButton) return el;
      const b = document.createElement("button");
      b.type = "button";
      b.disabled = true;
      b.className = el.className;
      return b;
    }
    const a = document.createElement("a");
    a.href = href;
    if (target) { a.target = target; a.rel = "noopener noreferrer"; }
    if (asButton) { a.className = el.className; return a; }
    a.appendChild(el);
    return a;
  }

  // --------------------------------------------------------------------------------------------- the page

  /** A band above or below the page: the header or the footer, its own layout at this size, its own height and colour. */
  function band(spec, cls) {
    const el = document.createElement(cls === "xbHeader" ? "header" : "footer");
    el.className = cls;
    // In the builder the page's header is part of the canvas, not a second banner beside the builder's own bar (step 47).
    if (state.designing) el.setAttribute("role", "none");
    const hgt = X.length(X.layoutFor(spec.height, state.size, state.model.mainSize) || (spec.height && spec.height.LARGE)) || "60px";
    el.style.height = hgt;
    const bg = colour(spec.backgroundColor);
    if (bg) el.style.background = bg;
    const ink = colour(spec.textColor);
    if (ink) el.style.color = ink;
    // A sticky header stays at the top of a page that scrolls (format §3: `sticky`, 200 of 2,119 headers).
    if (cls === "xbHeader" && spec.sticky === true) el.classList.add("xbSticky");
    const id = X.layoutFor(spec.layout, state.size, state.model.mainSize);
    if (id) el.appendChild(drawLayout(id, document.createElement("div")));
    return el;
  }

  /** The view the address asks a section of its page to show (`#page=…&view=…`), as { section, view }, or null. */
  function viewFromAddress() {
    const m = /(?:^|[#&])view=([^&]+)/.exec(location.hash);
    return m ? X.viewLink(state.model, [state.page, decodeURIComponent(m[1])].join(",")) : null;
  }

  function pageFromAddress() {
    const m = /(?:^|[#&])page=([^&]+)/.exec(location.hash);
    const id = m ? decodeURIComponent(m[1]) : null;
    if (!id || !state.model.pages[id]) return state.model.home;
    // The builder edits a folder's or a link's settings with it in the address; a reader is shown a page (step 41).
    return state.designing ? id : X.shownPage(state.model, id);
  }

  /** An address naming a folder, a link or no page shows another; the address says which (ux round 23, A8). */
  function addressSaysPage() {
    if (state.designing) return;
    const named = /(?:^|[#&])page=([^&]+)/.exec(location.hash);
    if (named && decodeURIComponent(named[1]) !== state.page) history.replaceState(null, "", location.hash.replace(/page=[^&]*/, `page=${encodeURIComponent(state.page)}`));
  }

  function render() {
    state.model = X.read(!state.designing && state.shown ? state.shown : state.raw);
    // The map sources a reader switched to (step 88) are the page's, laid again on each model read.
    for (const [wid, ds] of Object.entries(state.activeSources || {})) X.setActiveMapSource(state.model, wid, ds);
    // The builder edits the large layout (ADR-361 §5.3); a reader gets the size of their window.
    state.size = state.designing ? state.editSize || "LARGE" : X.sizeFor(window.innerWidth);
    const before = state.page;
    state.page = pageFromAddress();
    addressSaysPage();
    const asked = viewFromAddress();
    if (asked) state.views.set(asked.section, asked.view);
    // Portal's `?views=`, once, where Studio's own `#view=` names none (step 82).
    else if (state.url && state.url.views.length && !state.urlViewsDone) {
      state.urlViewsDone = true;
      for (const v of state.url.views) { const l = X.viewLink(state.model, [state.page, v].join(",")); if (l) state.views.set(l.section, l.view); }
    }
    const app = $("xbApp");
    app.innerHTML = "";
    app.dataset.size = state.size;
    app.classList.toggle("xbDark", !state.designing && state.mode === "dark");
    // The experience's words are in its language, which may not be the page's (WCAG 3.1.2) — but only its words: the
    // buttons and messages around them are in the reader's Studio language, which the whole app once claimed was the
    // experience's (ux review 21). Each element that holds the author's text says it itself (`authored`).
    app.removeAttribute("lang");
    const m = state.model;
    // The data widgets as a dashboard, handed to the dashboard runtime before anything asks it to draw (ADR-361 §5.4).
    // Portal's address parameters (step 82), read once a page load: a reader's later change is the reader's own.
    if (!state.url) state.url = state.designing ? X.urlParameters("", "") : X.urlParameters(location.search, location.hash);
    // `active_datasource_id` (step 87): the web map or scene a map widget holding two opens on, once.
    if (!state.urlSourcesSet) {
      state.urlSourcesSet = true;
      for (const [wid, p] of Object.entries(state.url.widgets)) {
        const mw = m.widgets[wid];
        if (p.activeDataSource && mw && X.mapSources(m, mw).some(x => x.id === p.activeDataSource)) {
          (state.activeSources = state.activeSources || {})[wid] = p.activeDataSource;
          X.setActiveMapSource(m, wid, p.activeDataSource);
        }
      }
    }
    state.dash = X.toDashboard(m, state.url.filters);
    Dash.embed({ item: state.item, raw: state.dash.raw, me: state.me, manages: state.manages, onSay: (text, bad, own) => {
      if (bad) { say(text, true); return; }
      if (!own) return;
      // The runtime speaks English; the one sentence it hands over for the reader is said in the page's language.
      const rec = /^Record (\d+) of (\d+)\.$/.exec(text);
      heard(rec ? t("Record {0} of {1}.", Number(rec[1]).toLocaleString(document.documentElement.lang || "en"), Number(rec[2]).toLocaleString(document.documentElement.lang || "en")) : text);
    } });
    // The builder shows each filter as the experience opens with it, so a change to "on when it opens" shows at once.
    if (state.designing) state.filterOn.clear();
    presetFilters();
    const page = m.pages[state.page];
    const pageName = page ? D.stripTags(page.label || "") : "";
    const many = Object.keys(m.pages).length > 1;
    document.title = [many && pageName ? pageName : "", state.item.title || t("Experience"), "Graticula"].filter(Boolean).join(" · ");
    if (!page) { say("This experience has no page yet.", true); return; }
    const bg = colour(page.bodyBackgroundColor);
    app.style.background = bg || "var(--light)";
    app.classList.toggle("scrolls", page.mode && page.mode !== "FIT_WINDOW");
    const bandOnly = state.designing && (state.band === "header" || state.band === "footer") && isObj(m[state.band]) ? state.band : null;
    if (m.header && page.header !== false && !bandOnly) app.appendChild(band(m.header, "xbHeader"));
    const main = document.createElement(state.designing ? "div" : "main");
    main.className = "xbPage";
    main.tabIndex = -1;
    main.dataset.page = state.page;
    main.setAttribute("aria-label", D.stripTags(page.label || "") || state.item.title || t("Experience"));
    // The page's level-one heading is the experience's name, for a screen reader (ux round 23, A-2.1); inside the
    // main region, so it is not content outside every landmark.
    if (!state.designing) {
      const h1 = document.createElement("h1");
      h1.className = "xbSr";
      h1.setAttribute("translate", "no");
      h1.textContent = state.item.title || t("Experience");
      main.appendChild(h1);
    }
    // In the builder the canvas is the builder's main region, holding the page with its header and footer; the page
    // itself is a group in it, so nothing on the canvas is outside a landmark and there is one main (step 47).
    if (state.designing) { main.setAttribute("role", "group"); app.setAttribute("role", "main"); } else app.removeAttribute("role");
    if (state.designing && !X.isDrawnPage(m, state.page) && !state.window && !state.view && !state.screen && !state.held && !state.band) {
      // A folder or a link has no page to place widgets on: the canvas says what it is instead (ADR-361 §5.35 step 41).
      main.classList.add("xbAsWindow", "xbPageNote");
      main.setAttribute("aria-label", pageName || state.page);
      const note = document.createElement("p");
      const empty = X.pageKind(page) === "FOLDER" && X.shownPage(m, state.page) === m.home && !(m.pageTree.find(n => n.id === state.page) || { under: [] }).under.length;
      note.textContent = t(X.pageKind(page) !== "FOLDER"
        ? "A link opens an address from a menu. It has no page of its own to place widgets on: set its address in its settings."
        : empty ? "A folder holds pages in a menu. This one has none yet: put a page under it from that page's settings."
        : "A folder holds pages in a menu. It has no page of its own to place widgets on: choose a page under it to edit.");
      main.appendChild(note);
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    // The builder edits a window as it opens: its own layout at its own size, on the page's colour (ADR-361 §5.13).
    // The builder edits what a widget holds — a card, a sidebar's pane, a row — at the size it has (ADR-361 §5.16).
    const holder = state.designing && state.held && isObj(m.widgets[state.held.widget]) ? m.widgets[state.held.widget] : null;
    if (holder) {
      main.classList.add("xbAsWindow");
      main.style.width = state.held.width || "600px";
      main.style.height = state.held.height || "400px";
      main.dataset.held = state.held.widget;
      main.setAttribute("aria-label", D.stripTags(holder.label || "") || X.kindName(X.kindOf(holder.uri)));
      // A controller's widgets are a list while designing: they open one at a time beside it, never side by side, and
      // a legend drawn without its map only waits (third ux review). Their order is the list's.
      if (X.kindOf(holder.uri) === "common/controller") {
        main.style.height = "auto";
        main.classList.add("xbCtlHeld");
        const list = document.createElement("ol");
        list.className = "xbCtlList";
        for (const id of X.controllerWidgets(m, holder, state.held.size || "LARGE")) {
          const kind = X.kindOf(m.widgets[id].uri);
          const li = document.createElement("li");
          const frame = document.createElement("div");
          frame.className = "xbWidget";
          frame.dataset.widget = id;
          frame.dataset.kind = kind;
          frame.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true">${X.iconOf(kind)}</svg><span translate="no">${h(D.stripTags(m.widgets[id].label || "") || X.kindName(kind))}</span>`;
          li.appendChild(frame);
          list.appendChild(li);
        }
        main.appendChild(list);
      } else main.appendChild(drawLayout(X.widgetLayout(holder, state.held.slot, state.held.size || "LARGE", "LARGE"), document.createElement("div"), holder));
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    // The builder edits a screen's stage or panel on its own, at the size it has on the page (ADR-361 §5.35 step 72).
    const screen = state.designing && state.screen && isObj(m.screens[state.screen.screen]) ? m.screens[state.screen.screen] : null;
    if (screen) {
      const panel = state.screen.part === "panel" && isObj(screen.panel);
      const part = panel ? screen.panel : isObj(screen.main) ? screen.main : {};
      main.classList.add("xbAsWindow");
      main.style.width = state.screen.width || "800px";
      main.style.height = state.screen.height || "500px";
      main.dataset.screen = state.screen.screen;
      viewLookOn(main, X.screenLook(part));
      const pad = panel ? X.padding(part.padding) : null;
      if (pad) { main.style.padding = pad; main.style.boxSizing = "border-box"; }
      main.setAttribute("aria-label", t(panel ? "The panel of “{0}”" : "The stage of “{0}”", D.stripTags(screen.label || "") || state.screen.screen));
      main.appendChild(drawLayout(X.layoutFor(part.layout, state.size, m.mainSize), document.createElement("div")));
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    // The builder edits a view of a section at the size the section has on the page (ADR-361 §5.15).
    const view = state.designing && state.view && isObj(m.views[state.view.view]) ? m.views[state.view.view] : null;
    if (view) {
      main.classList.add("xbAsWindow");
      main.style.width = state.view.width || "800px";
      main.style.height = state.view.height || "400px";
      main.dataset.view = state.view.view;
      viewLookOn(main, view);
      main.setAttribute("aria-label", viewName(state.view.section, state.view.view));
      // At the size edited (step 43): its own layout there, or the larger one it follows, read top to bottom on a phone.
      const stack = state.size === "SMALL" && X.viewLayoutFollows(view, "SMALL");
      main.appendChild(drawLayout(X.layoutFor(view.layout, state.size, m.mainSize), document.createElement("div"), null, stack));
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    // The builder edits the header or the footer alone, at the page's width and its own height (ADR-361 §5.35 step 4).
    if (bandOnly) {
      main.classList.add("xbAsWindow", "xbAsBand");
      main.dataset.band = bandOnly;
      main.setAttribute("aria-label", t(bandOnly === "header" ? "Page header" : "Page footer"));
      main.appendChild(band(m[bandOnly], bandOnly === "header" ? "xbHeader" : "xbFooter"));
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    const editing = state.designing && state.window && m.dialogs[state.window];
    if (editing) {
      // The window at the screen size being edited: its own size there, or the larger one it takes.
      const size = X.dialogSize(editing, state.editSize || "LARGE");
      main.classList.add("xbAsWindow");
      main.style.width = (state.editSize || "LARGE") === "LARGE" ? size.width : `min(${size.width}, 96%)`;
      main.style.height = size.height;
      main.dataset.window = state.window;
      main.setAttribute("aria-label", D.stripTags(editing.label || "") || t("Window"));
      const asks = X.dialogAsks(editing);
      if (asks) {
        // What the reader is asked, drawn under the window's own height as the reader's page draws it (ux review 23, W1).
        main.style.height = "auto";
        main.classList.add("xbAsks");
        const body = document.createElement("div");
        body.className = "xbDialogBody";
        body.style.height = size.height;
        body.appendChild(drawLayout(X.layoutFor(editing.layout, state.editSize || "LARGE"), document.createElement("div")));
        const foot = document.createElement("div");
        foot.className = `xbDialogAsk ${asks.layout === "BUTTON_BLOCK" ? "block" : "inline"}`;
        foot.setAttribute("role", "group");
        foot.setAttribute("aria-label", t("What the reader is asked before it closes"));
        foot.innerHTML = `<label class="xbDialogAskBox"><input type="checkbox" disabled><span${asks.text ? ' translate="no" dir="auto"' : ""}>${asks.text ? h(asks.text) : h(t(asks.confirm ? "I have read this and agree" : "Don't show this again"))}</span></label>`
          + (asks.confirm ? `<p class="xbDialogAskWhy hint">${h(t("Tick the box to close this window."))}</p>` : "")
          + (asks.layout === "NO_BUTTON" ? "" : `<button type="button" class="xbDialogAskGo" disabled${asks.button ? ' translate="no"' : ""}>${asks.button ? h(asks.button) : h(t("Okay"))}</button>`);
        if (asks.text) authored(foot.querySelector(".xbDialogAskBox span"));
        if (asks.button) authored(foot.querySelector(".xbDialogAskGo"));
        main.append(body, foot);
      } else main.appendChild(drawLayout(X.layoutFor(editing.layout, state.editSize || "LARGE"), document.createElement("div")));
      app.appendChild(main);
      if (typeof state.onRendered === "function") state.onRendered();
      return;
    }
    const id = X.layoutFor(page.layout, state.size, m.mainSize);
    // A phone with no layout of its own reads the larger one top to bottom (ADR-361 §5.5, INFERRED (g)).
    const stack = state.size === "SMALL" && !(page.layout && page.layout.SMALL);
    app.classList.toggle("stacked", stack);
    main.appendChild(drawLayout(id, document.createElement("div"), null, stack));
    app.appendChild(main);
    if (m.footer && page.footer === true) app.appendChild(band(m.footer, "xbFooter"));
    const unknown = app.querySelectorAll(".xbUnknown").length;
    if (!state.designing) say(state.draft ? (unknown ? "Draft. Some widgets are not drawn in Studio yet." : "Draft.") : "");
    drawEditLink();
    splash();
    // Another page: the focus and the announcement go with it, not left on the link that is no longer there.
    if (!state.designing && before && before !== state.page) {
      main.focus({ preventScroll: true });
      heard(t("Page “{0}”.", pageName || state.item.title || t("Experience")));
    }
    if (typeof state.onRendered === "function") state.onRendered();
  }

  // ------------------------------------------------------------------------------------------ language and theme

  /** Where a reader's choice of language and of light or dark is kept for this experience, in this browser. */
  const KEPT = what => `graticula-xb-${what}:${ITEM_ID}`;
  const kept = what => { try { return localStorage.getItem(KEPT(what)); } catch { return null; } };
  const keep = (what, value) => { try { if (value) localStorage.setItem(KEPT(what), value); else localStorage.removeItem(KEPT(what)); } catch { /* private mode */ } };

  /**
   * The experience in the language the reader asked for (ADR-361 §5.35 step 2, format §5.26): `?locale=`, else the one
   * they chose here before, when the experience is written in it. Its words are the item's resource
   * `translations/<locale>.json` (`draft/translations/` for a draft); a key left empty, or missing, keeps the main
   * language's text. The page's own words — buttons, messages — stay in the reader's Studio language (ADR-351).
   */
  async function readTranslation() {
    state.shown = null;
    const langs = X.languagesOf(state.raw);
    state.locale = X.readerLocale(state.raw, QUERY.get("locale"), kept("locale"));
    if (state.locale === langs.main) return;
    const where = `${state.draft ? "draft/" : ""}translations/${encodeURIComponent(state.locale)}.json`;
    try {
      const words = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/resources/${where}`);
      state.shown = X.translated(state.raw, words).raw;
    } catch (e) {
      say(t("This experience has no words in {0} yet; it is shown in {1}.", langLabel(state.locale), langLabel(langs.main)));
      state.locale = langs.main;
    }
  }

  const langLabel = v => (X.languagesOf(state.raw).list.find(l => l.value === v) || {}).label || v;

  /** Light or dark, as the reader chose it here; the experience's own default is light (format §5.27). */
  const storedMode = () => (kept("mode") === "dark" ? "dark" : "light");
  function themeMode(mode) {
    const app = $("xbApp");
    if (app) app.classList.toggle("xbDark", mode === "dark");
    state.mode = mode;
  }

  async function start() {
    if (!ITEM_ID || !/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) {
      say("This page opens an experience: its address needs ?id= and the experience item's id.", true);
      return;
    }
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    if (state.me && state.me.authenticated && !token) await exchangeSession();
    try {
      state.item = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}`, { f: "json" });
    } catch (e) {
      say(e.status === 403 || e.status === 401 || e.status === 498
        ? (state.me && state.me.authenticated ? "This experience is not shared with you." : "This experience is not shared publicly. Sign in to Studio to open it.")
        : e.status === 404 || e.status === 400 ? "There is no experience with this id." : `The experience could not be read: ${e.message}`, true);
      return;
    }
    if (state.item.type !== "Web Experience") {
      say(`This item is a ${state.item.type || "different kind of item"}, not an experience.`, true);
      return;
    }
    try {
      const doc = await api(`/content/documents/${encodeURIComponent(ITEM_ID)}`);
      state.manages = !!(doc && doc.manages);
    } catch { state.manages = false; }

    // The published configuration is the item's data; the draft is the resource the builder saves (format §1).
    let data = null;
    try { data = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/data`, { f: "json" }); } catch { data = null; }
    const published = data && typeof data === "object" && !data.__not_publish && data.pages ? data : null;
    let draft = null;
    const editing = EDITING() && state.manages;
    if (WANT_DRAFT || editing || !published) {
      try { draft = await api(`/sharing/rest/content/items/${encodeURIComponent(ITEM_ID)}/resources/config/config.json`); } catch { draft = null; }
    }
    state.hasDraft = !!(draft && draft.pages);
    // What is published, as text, so the builder can tell whether the draft differs from it.
    state.publishedText = published ? JSON.stringify(published) : null;
    state.published = !!published;
    // The builder edits the draft; with none yet, a copy of what is published, and with neither a blank page (format §1).
    if (editing) { state.raw = state.hasDraft ? draft : published ? JSON.parse(JSON.stringify(published)) : X.blank(); state.draft = true; }
    else if (WANT_DRAFT && state.hasDraft && state.manages) { state.raw = draft; state.draft = true; }
    else if (published) state.raw = published;
    else if (state.hasDraft && state.manages) { state.raw = draft; state.draft = true; }
    else { say(state.manages ? "This experience is empty." : "This experience has not been published yet.", true); return; }

    if (!editing) await readTranslation();
    themeMode(storedMode());
    if (editing && window.GraticulaExperienceBuilder) { state.designing = true; window.GraticulaExperienceBuilder.open(page); }
    render();
    if (!editing) urlSelection().catch(() => { /* the page is shown without it */ });
    if (!editing) urlWidgets().catch(() => { /* the page is shown without it */ });
    try {
      const back = sessionStorage.getItem("graticula-xb-refocus") || "";
      sessionStorage.removeItem("graticula-xb-refocus");
      if (back.startsWith("lang:")) document.querySelector(`.xbLangBtn[data-lang-of="${CSS.escape(back.slice(5))}"]`)?.focus();
    } catch { /* private mode */ }
    let last = state.size;
    // The whole page is drawn again at a size step (a phone turned across 600 px); the focus goes back to the widget
    // and the control it was on, and the scroll to where it was, not to the page's start (minor finding, review 30, B5).
    const redrawKeepingFocus = () => {
      const a = document.activeElement;
      const frame = a && a !== document.body ? a.closest("[data-widget]") : null;
      const slot = a && a.closest ? a.closest("[data-screen]") : null;
      const at = frame ? focusablesOf(frame).indexOf(a) : -1;
      const id = frame ? frame.dataset.widget : null, screen = slot ? slot.dataset.screen : null;
      const y = window.scrollY;
      render();
      if (!id && !screen) return;
      const put = () => {
        const f = id ? document.querySelector(`[data-widget="${CSS.escape(id)}"]`) : null;
        const all = f ? focusablesOf(f) : [];
        const to = all[Math.max(0, at)] || all[0] || f || (screen ? document.querySelector(`[data-screen="${CSS.escape(screen)}"]`) : null);
        if (!to) return false;
        if (to.tabIndex < 0 && !to.matches("a[href],button,input,select,textarea,summary")) to.setAttribute("tabindex", "-1");
        to.focus({ preventScroll: true });
        window.scrollTo(0, y);
        return document.activeElement === to;
      };
      // A widget may draw its controls a moment later (a map's); a second try then.
      if (!put()) requestAnimationFrame(() => setTimeout(put, 120));
    };
    window.addEventListener("resize", () => { if (state.designing) return; const now = X.sizeFor(window.innerWidth); if (now !== last) { last = now; redrawKeepingFocus(); } });
    window.addEventListener("hashchange", () => {
      if (pageFromAddress() !== state.page) { render(); return; }
      // The same page under another name — its folder — is still the page shown; the address says it by its own.
      addressSaysPage();
      const v = viewFromAddress();
      if (v) showView(v.section, v.view);
    });
  }

  /**
   * The records the page's address selects (Portal's `data_s`, ADR-361 §5.35 step 76), once the page is drawn: each
   * layer's are its selection — outlined on the maps that show it and handed to the tables, lists and Feature Infos
   * that read it, as a selection made on the page is — and a Near Me that says so (`urlParametersEnabled`) searches
   * from them, as Portal's guide has it: "runs automatically for features selected with URL parameters".
   */
  /** The records of a layer an address names (`data_s`), by ids, a condition or a shape, under `base`; in degrees. */
  async function urlQuery(layer, s, base) {
    const idField = (layer.info || {}).objectIdField || "OBJECTID";
    const params = { f: "json", outFields: idField, returnGeometry: "true", outSR: "4326", resultRecordCount: "1000", where: base };
    if (s.type === "id") params.objectIds = s.ids.join(",");
    else if (s.type === "where") params.where = `(${base}) AND (${s.where})`;
    else {
      const sr = (s.geometry.spatialReference && (s.geometry.spatialReference.latestWkid || s.geometry.spatialReference.wkid)) || 4326;
      Object.assign(params, { geometry: JSON.stringify(s.geometry), geometryType: s.geometryType, inSR: String(sr), spatialRel: "esriSpatialRelIntersects" });
    }
    const answer = await Dash.api(`${layer.url}/query`, params);
    return (answer && answer.features) || [];
  }

  /**
   * An output's first result, with an address that selects in it (step 78): its records the address names, among the
   * result, become the selection of every widget reading the output. Once: a later result is the reader's own.
   */
  async function urlOutputChosen(out, where) {
    const s = urlOutputs.get(out);
    if (!s || !where || where === "1=0") return;
    urlOutputs.delete(out);
    const src = X.layerSource(state.model, { dataSourceId: out, mainDataSourceId: out });
    if (!src) return;
    try {
      const layer = await Dash.layerFor(src);
      const idField = (layer.info || {}).objectIdField || "OBJECTID";
      const feats = await urlQuery(layer, s, `(${layer.definitionExpression || "1=1"}) AND (${where})`);
      const ids = feats.map(f => recordId(f.attributes, idField)).filter(v => v !== undefined && v !== null && v !== "");
      const geometries = feats.map(f => f.geometry && { ...f.geometry, spatialReference: { wkid: 4326 } }).filter(Boolean);
      for (const id of X.outputReaders(state.model, out)) {
        try { await Dash.select(id, ids.length ? { objectIds: ids, idField, geometries, label: (layer.info || {}).name || "" } : null, geometries, { quiet: true, act: false }); }
        catch { /* a reader that cannot take it keeps its own */ }
      }
      heard(ids.length === 0 ? t("No records match this page's address.") : ids.length === 1 ? t("One record is selected by this page's address.")
        : t("{0} records are selected by this page's address.", ids.length.toLocaleString(document.documentElement.lang || undefined)));
    } catch { /* the output's layer could not be read: nothing is selected */ }
  }

  /**
   * Portal's address parameters for a window and for each map (step 82): `?dlg=` opens the window it names (by id or
   * by its label); a map's `center`, `scale` or `level`, `rotation` and `marker` set its view once it is drawn, the
   * marker a pin with its title said. A widget the page does not have, or a map not drawn, is left out.
   */
  async function urlWidgets() {
    const u = state.url;
    if (!u || !state.model) return;
    // `print_preview` (step 87): the page as it prints — no edit link, no passing messages, the page's own colours on
    // white — with a bar that prints it or leaves the preview. INFERRED (xxxxxxx): Esri's page says only that it turns
    // print preview mode on.
    if (u.printPreview && !document.querySelector(".xbPrintBar")) {
      document.body.classList.add("xbPrintPreview");
      const bar = document.createElement("div");
      bar.className = "xbPrintBar";
      bar.setAttribute("role", "region");
      bar.setAttribute("aria-label", t("Print preview"));
      bar.innerHTML = `<p>${h(t("Print preview"))}</p><button type="button" data-pp="print">${h(t("Print"))}</button><button type="button" data-pp="leave">${h(t("Leave the preview"))}</button>`;
      document.body.prepend(bar);
      bar.querySelector('[data-pp="print"]').addEventListener("click", () => window.print());
      bar.querySelector('[data-pp="leave"]').addEventListener("click", () => {
        document.body.classList.remove("xbPrintPreview");
        bar.remove();
        const q = new URLSearchParams(location.search);
        q.delete("print_preview");
        history.replaceState(null, "", `${location.pathname}${q.toString() ? `?${q}` : ""}${location.hash}`);
        heard(t("The preview is closed."));
      });
    }
    // `block_id` (step 87): the layout and its item are split where the page has both; the block is scrolled to and
    // given the focus, as a link to it would.
    if (u.block && !state.urlBlockDone) {
      state.urlBlockDone = true;
      const parts = u.block.split("_");
      for (let i = parts.length - 1; i > 0; i--) {
        const layoutId = parts.slice(0, i).join("_"), key = parts.slice(i).join("_");
        const host = [...document.querySelectorAll("[data-layout]")].find(e => e.dataset.layout === layoutId);
        const cell = host && [...host.querySelectorAll("[data-key]")].find(e => e.dataset.key === key && e.closest("[data-layout]") === host);
        if (!cell) continue;
        if (!cell.hasAttribute("tabindex")) cell.setAttribute("tabindex", "-1");
        cell.scrollIntoView({ block: "start", behavior: calmReader() ? "auto" : "smooth" });
        if (u.dialogFocus) cell.focus({ preventScroll: true });
        break;
      }
    }
    if (u.dialog) {
      const ds = state.model.dialogs || {};
      const id = ds[u.dialog] ? u.dialog : Object.keys(ds).find(k => D.stripTags((ds[k] && ds[k].label) || "") === u.dialog);
      if (id) openDialog(id, null, !u.dialogFocus);
    }
    for (const [id, p] of Object.entries(u.widgets)) {
      const w = state.model.widgets[id];
      if (!w || X.kindOf(w.uri) !== "arcgis/arcgis-map") continue;
      if (!(await whenMap(id))) continue;
      const ctx = await Dash.state.maps.get(id);
      if (!ctx) continue;
      const view = ctx.map.getView(), proj = view.getProjection();
      const at = c => {
        try {
          const code = c.wkid === 102100 || c.wkid === 3857 || c.wkid === 102113 ? "EPSG:3857" : `EPSG:${c.wkid}`;
          return ol.proj.transform([c.x, c.y], code, proj);
        } catch { return null; }
      };
      // `viewpoint` first (step 87); a center, scale or rotation of its own overrides it.
      if (p.viewpoint) {
        const vp = p.viewpoint;
        if (vp.center) { const c = at(vp.center); if (c) view.setCenter(c); }
        else if (vp.extent) {
          const a = at({ x: vp.extent.xmin, y: vp.extent.ymin, wkid: vp.extent.wkid }), b = at({ x: vp.extent.xmax, y: vp.extent.ymax, wkid: vp.extent.wkid });
          if (a && b) view.fit([Math.min(a[0], b[0]), Math.min(a[1], b[1]), Math.max(a[0], b[0]), Math.max(a[1], b[1])], { size: ctx.map.getSize() });
        }
        if (vp.scale && !p.scale && p.level === undefined) view.setResolution(vp.scale * 0.0254 / 96 / (proj.getMetersPerUnit() || 1));
        if (vp.rotation !== undefined && p.rotation === undefined) view.setRotation(-vp.rotation * Math.PI / 180);
      }
      // `layer_visibility`: a layer is named by its data source's id and its own, `<data source>-<layer id>`.
      if (p.layerVisibility) {
        for (const layers of Object.values(p.layerVisibility)) {
          for (const [name, on] of Object.entries(layers)) {
            for (const l of ctx.layers ? ctx.layers.values() : []) {
              const lid = l.op && l.op.id;
              if (lid && (name === lid || name.endsWith(`-${lid}`)) && l.layer) l.layer.setVisible(on);
            }
          }
        }
        document.dispatchEvent(new CustomEvent("xb:layers-changed", { detail: { map: ctx.map } }));
      }
      if (p.center) { const c = at(p.center); if (c) view.setCenter(c); }
      if (p.scale) view.setResolution(p.scale * 0.0254 / 96 / (proj.getMetersPerUnit() || 1));
      else if (p.level !== undefined) view.setZoom(p.level);
      if (p.rotation !== undefined) view.setRotation(-p.rotation * Math.PI / 180);
      if (p.marker) {
        const c = at(p.marker);
        if (!c) continue;
        const pin = new ol.layer.Vector({ source: new ol.source.Vector({ features: [new ol.Feature(new ol.geom.Point(c))] }), zIndex: 74,
          style: new ol.style.Style({ image: new ol.style.Circle({ radius: 8, fill: new ol.style.Fill({ color: "#c81d6d" }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }),
            text: p.marker.label ? new ol.style.Text({ text: p.marker.label, offsetY: -18, font: ["600", "13px", "sans-serif"].join(" "), fill: new ol.style.Fill({ color: "#1b1b1b" }), stroke: new ol.style.Stroke({ color: "#fff", width: 3 }) }) : undefined }) });
        ctx.map.addLayer(pin);
        if (!p.center) view.setCenter(c);
        if (p.marker.title || p.marker.label) heard(t("The map is marked: {0}.", `\u2068${p.marker.title || p.marker.label}\u2069`));
      }
    }
  }

  async function urlSelection() {
    const wanted = X.urlSelections(location.hash);
    if (!wanted.length || !state.model || typeof Dash.select !== "function") return;
    const maps = async () => (await Promise.all([...Dash.state.maps.values()].map(p => Promise.resolve(p).catch(() => null)))).filter(Boolean);
    await maps();
    const shapes = [];
    let chosen = 0, asked = 0;
    // The outline drawn from the address goes when the reader chooses anything else in that layer (ux review 30, D1):
    // the readers whose selection is its, and the maps it was drawn on.
    const drawnFor = [];
    for (const s of wanted) {
      // Another widget's output (a Query's or a Near Me's results, step 78) holds nothing until its producer runs: the
      // selection waits for that first result, as Portal selects in an output once it is made.
      const out = X.urlSelectionOutput(state.model, s.ds);
      if (out) { urlOutputs.set(out, s); continue; }
      const use = X.urlSelectionUse(state.model, s.ds);
      const src = use && X.layerSource(state.model, use);
      if (!src) continue;
      let layer;
      try { layer = await Dash.layerFor(src); } catch { continue; }
      const info = layer.info || {};
      const idField = info.objectIdField || "OBJECTID";
      let feats = [];
      try { feats = await urlQuery(layer, s, layer.definitionExpression || "1=1"); } catch { continue; }
      const ids = feats.map(f => recordId(f.attributes, idField)).filter(v => v !== undefined && v !== null && v !== "");
      asked++;
      chosen += ids.length;
      const geometries = feats.map(f => f.geometry && { ...f.geometry, spatialReference: { wkid: 4326 } }).filter(Boolean);
      shapes.push(...geometries);
      const label = (info && info.name) || "";
      if (src.type === "layerDataSource") {
        const drawn = { readers: new Set(X.layerReaders(state.model, src.itemId, src.layerId).map(String)), maps: [] };
        drawnFor.push(drawn);
        for (const id of X.layerReaders(state.model, src.itemId, src.layerId)) {
          try { await Dash.select(id, ids.length ? { objectIds: ids, idField, geometries, label } : null, geometries, { quiet: true, act: false }); }
          catch { /* a reader that cannot take it keeps its own */ }
        }
        for (const ctx of await maps()) {
          if (!ctx.widget || !ctx.widget.raw || String(ctx.widget.raw.itemId) !== String(src.itemId) || !ctx.layers || !ctx.layers.has(src.layerId)) continue;
          if (!ctx.xbUrlChosen) {
            ctx.xbUrlChosen = new ol.layer.Vector({ source: new ol.source.Vector(), zIndex: 61, style: new ol.style.Style({
              image: new ol.style.Circle({ radius: 9, fill: new ol.style.Fill({ color: selectionTint(ctx).fill }), stroke: new ol.style.Stroke({ color: selectionTint(ctx).stroke, width: 3 }) }),
              stroke: new ol.style.Stroke({ color: selectionTint(ctx).stroke, width: 4 }), fill: new ol.style.Fill({ color: selectionTint(ctx).fill }) }) });
            ctx.map.addLayer(ctx.xbUrlChosen);
          }
          if (geometries.length) { ctx.xbUrlChosen.getSource().addFeatures(ctx.geometriesToExtent(geometries).features); drawn.maps.push(ctx); }
        }
      }
    }
    if (drawnFor.some(d => d.maps.length)) {
      // Added only now, after this function's own selections were made, so they do not take the outline away again.
      const gone = e => {
        const id = String((e.detail || {}).sourceId || "");
        for (const d of drawnFor) if (d.readers.has(id)) { for (const ctx of d.maps) ctx.xbUrlChosen && ctx.xbUrlChosen.getSource().clear(); d.maps = []; }
        if (!drawnFor.some(d => d.maps.length)) window.removeEventListener("graticula-selection", gone);
      };
      setTimeout(() => window.addEventListener("graticula-selection", gone), 0);
    }
    // Said once, so a reader who did not watch the map knows why records arrive chosen (ux D, data_s).
    // Nothing matched: a sighted reader following an old link is told too, on the page's own line (ux review 30, D6).
    // Gone after a while, or as soon as the reader chooses something: it must not stay over the data (ux review 31, D2).
    if (asked && chosen === 0) {
      say("No records match this page's address.");
      const line = $("xbSays"), mine = line && line.textContent;
      const off = () => { window.removeEventListener("graticula-selection", off); if (line && line.textContent === mine) say(""); };
      window.addEventListener("graticula-selection", off);
      setTimeout(off, 8000);
    }
    if (asked) heard(chosen === 0 ? t("No records match this page's address.") : chosen === 1 ? t("One record is selected by this page's address.")
      : t("{0} records are selected by this page's address.", chosen.toLocaleString(document.documentElement.lang || undefined)));
    if (!shapes.length) return;
    urlShapes = shapes;
    // `zoom_to_selection` (step 82): true zooms each map to what the address selected, false pans to it.
    if (state.url && state.url.zoomToSelection !== null) {
      for (const p of Dash.state.maps.values()) {
        const ctx = await Promise.resolve(p).catch(() => null);
        if (ctx && ctx.xbUrlChosen && ctx.xbUrlChosen.getSource().getFeatures().length) (state.url.zoomToSelection ? ctx.zoom : ctx.pan)(shapes);
      }
    }
    // A Near Me already drawn searches now; one drawn later (a panel opened after) when it is, at its drawing's end.
    for (const [id, w] of Object.entries(state.model.widgets || {})) {
      if (!w || !/near-me/.test(String(w.uri || "")) || urlNearDone.has(id) || !nearSetters.has(id)) continue;
      if (!X.nearMeOptions(w, "").fromUrl) continue;
      urlNearDone.add(id);
      try { await nearSetters.get(id)(shapes); } catch { /* it says its own failure */ }
    }
  }

  /** Edit, for someone who may change the experience: the builder on its draft (ADR-361 §5.3). */
  function drawEditLink() {
    let link = $("xbEdit");
    document.body.classList.toggle("hasEdit", !!(state.manages && !state.designing));
    if (!state.manages || state.designing) { if (link) (link.closest("#xbEditNav") || link).remove(); return; }
    if (!link) {
      link = document.createElement("a");
      link.id = "xbEdit";
      link.href = `/studio/experience.html?id=${encodeURIComponent(ITEM_ID)}&draft=true#mode=edit`;
      link.textContent = t("Edit this experience");
      // In a landmark of its own, so that no part of the page is outside one (step 47, axe `region`).
      const nav = document.createElement("nav");
      nav.id = "xbEditNav";
      nav.setAttribute("aria-label", t("Edit"));
      nav.appendChild(link);
      document.body.appendChild(nav);
    }
  }

  const page = { state, api, render, say, drawWidget, scenes, sceneTops, viewNow, get itemId() { return ITEM_ID; } };
  window.GraticulaExperiencePage = page;
  start();
})();
