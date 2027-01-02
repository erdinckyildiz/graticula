/*
  What the pages of a workflow and of a knowledge graph are both made with: elements, what is said at the top, requests, dialogs,
  fields and maps. A page gives its own state, in which `me` is who reads it and `out` whether they are signed out meanwhile.
  Its elements are the ones both pages have: #wfHead, #wfSays, #wfHeard and #wfMain, in workflow.css.
*/
window.GraticulaPageKit = function (state, page) {
  "use strict";

  const signIn = page.signIn;
  const $ = id => document.getElementById(id);

  function el(name, attrs = {}, ...kids) {
    const [tag, ...classes] = name.split(".");
    const e = document.createElement(tag || "div");
    if (classes.length) e.className = classes.join(" ");
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else if (k === "value") e.value = v; else e.setAttribute(k, v === true ? "" : v);
    }
    return add(e, ...kids);
  }
  /** Children put in a box, those that are nothing left out: `append` itself writes "null". */
  function add(box, ...kids) { box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false)); return box; }
  /** A part of a line kept from the parts beside it: an Arabic date next to an English name changed places with it. */
  const apart = text => `\u2068${text}\u2069`;
  const theirs = text => el("bdi", { translate: "no" }, text);
  /** A sentence in the reader's language with somebody's words in it, which the page's translator is kept from. */
  const tl = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s, ...a) : String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m)));
  const said = (name, s, ...a) => el(name, { translate: "no" }, tl(s, ...a));

  const say = (text, bad = false, ...ways) => {
    const p = $("wfSays");
    p.textContent = text;
    for (const w of ways.filter(Boolean)) p.append(" ", w);
    if (text) p.append(" ", el("button.wfPlain", { type: "button", "aria-label": "Close this message", onclick: () => { const at = p.contains(document.activeElement); say(""); if (at) $("wfMain").focus(); } }, "×"));
    p.hidden = !text;
    p.classList.toggle("bad", bad);
  };
  /** What stays at the top, measured for the style sheet: what is scrolled to stands under it. */
  const measure = () => requestAnimationFrame(() => {
    const set = (k, e, on) => document.documentElement.style.setProperty(k, `${on && e && getComputedStyle(e).position === "sticky" ? Math.round(e.getBoundingClientRect().height) : 0}px`), bar = document.querySelector(".wfDesignBar");
    set("--wf-top", $("wfHead"), true); set("--wf-said", $("wfSays"), !$("wfSays").hidden); set("--wf-bar", bar, true);
  });
  if (typeof ResizeObserver === "function") { const seen = new ResizeObserver(measure); for (const id of ["wfHead", "wfSays", "wfMain"]) seen.observe($(id)); }
  window.addEventListener("resize", measure);
  const signInLink = () => el("a", { href: `/rest/login?return=${encodeURIComponent(signIn)}`, target: "_blank", rel: "opener" }, "Sign in in a new tab");
  /** Why something failed, in the reader's language: the server says it in English, and before it which item was not changed. */
  const reason = e => {
    const own = String(e.message).replace(/^'.*?' was not changed: /, "").replace(/\.+$/, "") + ".", I = window.GraticulaI18n;
    return I && typeof I.say === "function" ? I.say(own) : own;
  };
  const went = (words, e) => (state.out ? say("You are no longer signed in. Sign in and do it again: nothing you wrote here is lost.", true, signInLink()) : say(words ? tl(words, reason(e)) : reason(e), true));
  const heard = text => { const p = $("wfHeard"); p.textContent = ""; setTimeout(() => { p.textContent = text; }, 40); };

  let token = (() => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } })();
  /** Trades the browsing cookie for a token of this tab's own, as the map viewer does (ADR-023 §4c). */
  async function exchangeSession() {
    try {
      const r = await fetch("/rest/auth/session", { method: "POST", credentials: "same-origin" });
      const body = r.ok ? await r.json() : null;
      if (!body || typeof body.token !== "string" || !body.token) return;
      token = body.token;
      try { sessionStorage.setItem("gis-token", token); } catch { /* private mode */ }
    } catch { /* not signed in */ }
  }

  /** A request of this server's: its answer, or an Error in the server's words. */
  async function api(url, { method, json, form, blob, signal, seen } = {}) {
    if (state.out) { state.out = false; await exchangeSession(); }
    const headers = { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
    let body;
    if (json !== undefined) { headers["Content-Type"] = "application/json"; body = JSON.stringify(json); }
    else if (form) body = form instanceof FormData ? form : new URLSearchParams({ f: "json", ...form });
    let r;
    try { r = await fetch(url, { method: method || (body !== undefined ? "POST" : "GET"), headers, body, credentials: "same-origin", signal }); }
    catch (e) { if (e.name === "AbortError") throw e; throw new Error("The server did not answer"); }
    if (blob && r.ok && seen) return arriving(r, seen);
    if (blob && r.ok) return r.blob();
    const got = await r.json().catch(() => null);
    if (!r.ok || (got && got.error)) {
      const status = got?.error?.code || r.status;
      if ([401, 498, 499].includes(status) && state.me && state.me.authenticated) state.out = true;
      throw Object.assign(new Error((got && got.error && got.error.message) || `${r.status} ${r.statusText}`.trim()), { status, at: (got && got.error && got.error.at) || null });
    }
    return got;
  }

  /** A file as it arrives, `seen` told how much of it there is. */
  async function arriving(r, seen) {
    const parts = [], from = r.body.getReader();
    for (let size = 0; ;) {
      const { done, value } = await from.read();
      if (done) return new Blob(parts, { type: r.headers.get("Content-Type") || "" });
      parts.push(value); size += value.length; seen(size);
    }
  }

  const locale = () => document.documentElement.lang || undefined;
  const clock = ms => new Intl.DateTimeFormat(locale(), { dateStyle: "medium", timeStyle: "short" }).format(new Date(ms));
  const day = iso => new Intl.DateTimeFormat(locale(), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(`${iso}T00:00:00Z`));
  const number = n => new Intl.NumberFormat(locale()).format(n);
  const today = (days = 0) => { const d = new Date(); d.setDate(d.getDate() + days); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
  const size = n => (n < 1024 ? tl("{0} bytes", number(n)) : n < 1048576 ? tl("{0} KB", number(Math.round(n / 1024))) : tl("{0} MB", new Intl.NumberFormat(locale(), { maximumFractionDigits: 1 }).format(n / 1048576)));

  const hasToken = () => !!token;

  /** Something drawn again without taking the reader's place away: the focus, and where they were in a field. */
  function keep(draw, otherwise) {
    const at = document.activeElement, id = at && at.id, near = at && at.closest && at.closest(".wfNow")?.querySelector("h4")?.id, from = at && "selectionStart" in at ? (() => { try { return [at.selectionStart, at.selectionEnd]; } catch { return null; } })() : null;
    const inside = at && $("wfMain").contains(at);
    draw();
    if (!inside || (at.isConnected && document.activeElement === at && at.checkVisibility())) return;
    const again = id ? $(id) : null;
    if (again && !again.disabled && again.checkVisibility()) { again.focus({ preventScroll: true }); if (from && from[0] !== null) try { again.setSelectionRange(...from); } catch { /* not a field of text */ } }
    // What they used is gone: the step it belonged to, or the top, and it is brought into sight.
    else if (otherwise) ((near && $(near)) || $(otherwise))?.focus();
  }

  let dialogs = 0;
  function dialog(title, body, buttons, { wide = false, written = null } = {}) {
    const back = document.activeElement, backId = back && back.id, id = `wfDialog${++dialogs}`;
    const says = el("p.wfDialogSays", { role: "status", "aria-live": "polite" });
    const box = el(`dialog.wfDialog${wide ? ".wide" : ""}`, { "aria-labelledby": id },
      el("header", {}, el("h2", { id }, title), el("button.wfPlain", { type: "button", "aria-label": "Close", onclick: () => box.leave() }, "×")),
      el("div.wfDialogBody", {}, body), el("footer", {}, says, buttons));
    box.says = (text, bad = false) => { says.textContent = text; says.classList.toggle("bad", bad); if (text && box.open) says.scrollIntoView({ block: "nearest" }); };
    box.addEventListener("close", () => {
      const on = document.activeElement, lost = !on || on === document.body || box.contains(on);
      box.remove();
      if (lost) (back && back.isConnected ? back : (backId && $(backId)) || $("wfJobName") || $("wfMain")).focus();
    });
    // What was written is not lost with one key.
    box.leave = async () => { if (!written || !written() || (await ask("Leave what you wrote?", ["What you wrote here is not saved."], "Leave it", true))) box.close(); };
    box.addEventListener("cancel", e => { e.preventDefault(); box.leave(); });
    box.addEventListener("keydown", e => {
      if (e.key === "Escape" && !e.defaultPrevented) { e.preventDefault(); e.stopPropagation(); box.leave(); return; }
      if (e.key !== "Enter" || e.isComposing || !e.target.matches('input:not([type="checkbox"], [type="radio"], [type="file"])')) return;
      const go = box.querySelector("footer button.primary");
      if (go && !go.disabled && !go.hidden) { e.preventDefault(); go.click(); }
    });
    // What was refused is over once it is being mended.
    box.addEventListener("input", () => { if (says.classList.contains("bad")) box.says(""); });
    document.body.append(box);
    box.showModal();
    (box.querySelector(".wfDialogBody :is(input, select, textarea, button):not(:disabled, [hidden])") || box.querySelector("footer button"))?.focus();
    return box;
  }
  const closes = (words = "Cancel") => el("button", { type: "button", onclick: e => e.currentTarget.closest("dialog").leave() }, words);
  function wrong(input, words) {
    well(input);
    // Whoever is in the field already hears nothing of what it is described by from now on.
    const why = el("p.bad.wfWhyNot", { id: `${input.id}Why`, role: document.activeElement === input ? "alert" : null }, words);
    (input.closest(".wfCheck, .srAsk") || input).after(why);
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", why.id);
    for (const e of ["input", "change"]) input.addEventListener(e, () => well(input), { once: true });
    input.focus();
    // The focus brings the field into sight and not what is said below it, which the foot of a dialog then covers.
    why.scrollIntoView({ block: "nearest" });
  }
  function well(input) { $(`${input.id}Why`)?.remove(); input.removeAttribute("aria-invalid"); input.removeAttribute("aria-describedby"); }

  const field = (id, label, input, hint) => {
    input.id = id;
    if (hint) input.setAttribute("aria-describedby", `${id}Hint`);
    return el("div.wfField", {}, el("label", { for: id }, label), hint ? el("p.wfHint", { id: `${id}Hint` }, hint) : null, input);
  };
  const check = (id, label, on, changed) => { const box = el("input", { type: "checkbox", id, onchange: () => changed && changed(box.checked) }); box.checked = !!on; return el("div.wfCheck", {}, box, el("label", { for: id }, label)); };
  const select = (options, value, changed) => { const s = el("select", { onchange: () => changed && changed(s.value) }, options.map(([v, words, own]) => el("option", { value: v, translate: own ? "no" : null }, words))); s.value = value ?? ""; return s; };

  const mapped = new Set();
  /** A map under one's own hands, taken down with its element. */
  function mapIn(target, layers, { read = false } = {}) {
    const map = new ol.Map({ target, layers: [window.Graticula.osmLayer(ol), ...layers], view: new ol.View({ center: [0, 0], zoom: 1 }), controls: ol.control.defaults.defaults({ rotate: false }),
      ...(read ? { interactions: ol.interaction.defaults.defaults({ mouseWheelZoom: false }) } : {}) });
    mapped.add([map, target]);
    return map;
  }
  /** The maps whose place left the page: called whenever something is drawn. */
  const sweep = () => { for (const pair of [...mapped]) if (!pair[1].isConnected) { pair[0].setTarget(null); mapped.delete(pair); } };
  const geo = () => new ol.format.GeoJSON({ dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" });
  const ink = name => getComputedStyle(document.documentElement).getPropertyValue(name).trim() || "#1565d8";
  function look(color) {
    return [new ol.style.Style({ stroke: new ol.style.Stroke({ color: "#fff", width: 6 }), image: new ol.style.Circle({ radius: 9, fill: new ol.style.Fill({ color: "#fff" }) }) }),
      new ol.style.Style({ stroke: new ol.style.Stroke({ color, width: 3 }), fill: new ol.style.Fill({ color: color + "33" }), image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color }) }) })];
  }
  function fit(map, source, most = 16) { map.updateSize(); if (!source.isEmpty()) map.getView().fit(source.getExtent(), { padding: [40, 40, 40, 64], maxZoom: most }); }

  /** A place drawn or written: `{ box, read, show }`, a GeoJSON geometry or null. */
  function placer(id, value) {
    let place = value || null;
    const source = new ol.source.Vector(), target = el("div.wfMap", { id: `${id}Map`, "aria-label": "Map to set the place on", role: "group" });
    const says = el("p.wfHint", { role: "status" });
    const x = el("input", { type: "text", inputmode: "decimal", autocomplete: "off", dir: "ltr" }), y = el("input", { type: "text", inputmode: "decimal", autocomplete: "off", dir: "ltr" });
    let map = null, draw = null, shape = value ? value.type.replace("Multi", "") : "Point";
    /** Said once and not again with every letter: what a live region is given anew is read anew. */
    const tellPlace = words => { if (says.dataset.said !== words) { says.dataset.said = words; says.textContent = words; } };
    let half = null;
    const put = (g, from, quiet = false) => {
      place = g; half = null;
      source.clear();
      if (g) source.addFeature(new ol.Feature(geo().readGeometry(g)));
      if (!["fields", "letters"].includes(from)) { well(x); well(y); x.value = g && g.type === "Point" ? String(g.coordinates[0]) : ""; y.value = g && g.type === "Point" ? String(g.coordinates[1]) : ""; }
      if (!quiet) tellPlace(!g ? "No place is set. Click the map, or write the longitude and latitude." : g.type === "Point" ? "The place is set." : g.type === "LineString" ? "The place is set: a line." : "The place is set: an area.");
      if (g && from !== "map" && from !== "letters" && map) fit(map, source);
    };
    const arm = () => {
      if (draw) map.removeInteraction(draw);
      draw = new ol.interaction.Draw({ type: shape, stopClick: true });
      draw.on("drawend", e => { const g = geo().writeGeometryObject(e.feature.getGeometry(), { decimals: 7 }); if (g.type === "Point") g.coordinates[0] = ((g.coordinates[0] + 180) % 360 + 360) % 360 - 180; put(g, "map"); });
      map.addInteraction(draw);
    };
    /** What the two fields say: a point, null when both are empty, or which of them is no coordinate. */
    const typed = from => {
      const one = (input, most) => { const text = input.value.trim().replace(",", "."), n = Number(text); return /^[-+]?(\d+\.?\d*|\.\d+)$/.test(text) && Math.abs(n) <= most ? n : null; };
      if (!x.value.trim() && !y.value.trim()) { if (half || (place && place.type === "Point")) put(null, from); return; }
      const a = one(x, 180), b = one(y, 90);
      if (a !== null && b !== null) { put({ type: "Point", coordinates: [a, b] }, from); return; }
      // The old point is not what is written any more.
      put(null, from, true);
      half = a === null ? [x, "Longitude is a number from -180 to 180."] : [y, "Latitude is a number from -90 to 90."];
      tellPlace("No place is set. Write both the longitude and the latitude.");
    };
    for (const input of [x, y]) { input.addEventListener("input", () => typed("letters")); input.addEventListener("change", () => typed("fields")); }
    const here = navigator.geolocation ? el("button", { type: "button", onclick: () => { tellPlace("Finding where you are…"); navigator.geolocation.getCurrentPosition(p => put({ type: "Point", coordinates: [p.coords.longitude, p.coords.latitude].map(n => Math.round(n * 1e7) / 1e7) }), () => tellPlace("This device did not say where you are."), { enableHighAccuracy: true, timeout: 15000 }); } }, "Where I am") : null;
    const kind = select([["Point", "A point"], ["LineString", "A line"], ["Polygon", "An area"]], shape, v => { shape = v; arm(); tellPlace(v === "Point" ? "Click the map." : "Click the map for each corner, and twice for the last."); });
    const box = el("fieldset.wfPlace", {}, el("legend", {}, "Location"), el("div.wfPair", {}, field(`${id}Kind`, "Drawn as", kind), field(`${id}X`, "Longitude", x), field(`${id}Y`, "Latitude", y)),
      el("p.wfRow", {}, here, el("button", { type: "button", onclick: () => put(null) }, "No place")), target, says);
    /** The place, null for none, or undefined when what is written is no place, having said so beside the field. */
    const read = () => { if (half) { wrong(half[0], half[1]); return undefined; } return place; };
    return { box, read, touched: () => !!(place || half), changed: () => !!half || JSON.stringify(place) !== JSON.stringify(value || null), show() { map = mapIn(target, [new ol.layer.Vector({ source, style: look(ink("--c2")) })]); arm(); put(place); } };
  }

  /** A question; with `go`, what is answered is done while it stands, so that what is refused loses nothing that was written. */
  const ask = (title, words, yes, danger = false, reasonLabel = null, go = null) => new Promise(done => {
    let answer = false;
    const why = reasonLabel ? el("textarea", { rows: 2, maxlength: 1000, dir: "auto" }) : null;
    const box = dialog(title, [words.map(w => el("p", { translate: w === words[0] && !/[.?]$/.test(w) ? "no" : null, dir: "auto" }, w)), why ? field("wfWhy", reasonLabel, why) : null], [closes(reasonLabel ? "Go back" : "Cancel"),
      el(`button.${danger ? "wfDanger" : "primary"}`, { type: "button", onclick: async e => {
        const button = e.currentTarget, said = why ? { why: why.value.trim() } : true;
        if (go) { button.setAttribute("aria-disabled", "true"); try { await go(said); } catch (x) { button.removeAttribute("aria-disabled"); box.says(reason(x), true); return; } }
        answer = said; box.close();
      } }, yes)]);
    box.addEventListener("close", () => done(answer));
    if (why) why.focus(); else box.querySelector("footer button").focus();
  });

  return { $, hasToken, el, add, apart, theirs, tl, said, say, measure, went, reason, heard, exchangeSession, api, locale, clock, day, number, today, size, keep, dialog, closes, wrong, well, field, check, select, mapIn, sweep, geo, ink, look, fit, placer, ask };
};
