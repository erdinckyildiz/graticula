/*
  Studio's workflow page — ADR-387 §5.6: the jobs of a Workflow item, one job with what waits on the reader first, and, with no
  item, everything that waits on them. The design of a workflow is workflow-design.js, over the same helpers.

  The server says of every job what the reader may do with it, so that nothing is offered here that would be refused.
*/
(function () {
  "use strict";

  const W = window.GraticulaWorkflow;
  const $ = id => document.getElementById(id);
  const ITEM_ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const HERE = `/content/workflows/${encodeURIComponent(ITEM_ID)}`;
  const PAGE = 50;

  const state = {
    me: null, about: null, out: false, jobs: [], total: 0, more: false, show: "me", text: "", template: "", priority: "", overdue: false, sort: "new", listed: false,
    job: null, drafts: {}, comment: "", map: false, asked: 0,
  };

  // --------------------------------------------------------------------------------------------- the page's own helpers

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
  const said = (name, s, ...a) => el(name, { translate: "no", dir: "auto" }, tl(s, ...a));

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
  const signInLink = () => el("a", { href: "/rest/login?return=%2Fstudio%2Fworkflows", target: "_blank", rel: "opener" }, "Sign in in a new tab");
  const reason = e => String(e.message).replace(/\.+$/, "") + ".";
  const went = (words, e) => (state.out ? say("You are no longer signed in. Sign in and do it again: nothing you wrote here is lost.", true, signInLink()) : say(words ? tl(words, tl(reason(e))) : reason(e), true));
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
  async function api(url, { method, json, form, blob } = {}) {
    if (state.out) { state.out = false; await exchangeSession(); }
    const headers = { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
    let body;
    if (json !== undefined) { headers["Content-Type"] = "application/json"; body = JSON.stringify(json); }
    else if (form) body = form instanceof FormData ? form : new URLSearchParams({ f: "json", ...form });
    let r;
    try { r = await fetch(url, { method: method || (body !== undefined ? "POST" : "GET"), headers, body, credentials: "same-origin" }); }
    catch { throw new Error("The server did not answer"); }
    if (blob && r.ok) return r.blob();
    const got = await r.json().catch(() => null);
    if (!r.ok || (got && got.error)) {
      const status = got?.error?.code || r.status;
      if ([401, 498, 499].includes(status) && state.me && state.me.authenticated) state.out = true;
      throw Object.assign(new Error((got && got.error && got.error.message) || `${r.status} ${r.statusText}`.trim()), { status });
    }
    return got;
  }

  const locale = () => document.documentElement.lang || undefined;
  const clock = ms => new Intl.DateTimeFormat(locale(), { dateStyle: "medium", timeStyle: "short" }).format(new Date(ms));
  const day = iso => new Intl.DateTimeFormat(locale(), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(`${iso}T00:00:00Z`));
  const number = n => new Intl.NumberFormat(locale()).format(n);
  const today = (days = 0) => { const d = new Date(); d.setDate(d.getDate() + days); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
  const size = n => (n < 1024 ? tl("{0} bytes", number(n)) : n < 1048576 ? tl("{0} KB", number(Math.round(n / 1024))) : tl("{0} MB", new Intl.NumberFormat(locale(), { maximumFractionDigits: 1 }).format(n / 1048576)));

  const PRIORITY = { low: "Low priority", medium: "Medium priority", high: "High priority", critical: "Critical priority" };
  const STATUS = { open: "In progress", held: "On hold", done: "Done", cancelled: "Cancelled" };
  const KIND = {
    manual: "Something to do", question: "Question", open: "Open an address", location: "Say where it is", decide: "Decide by a rule", set: "Set values", webhook: "Call an address",
    tool: "Run an analysis tool", notebook: "Run a notebook", job: "Create a job",
  };
  /** Whom something is given to, in words. */
  function whom(who) {
    if (!who || who.to === "anyone") return tl("Anyone");
    if (who.to === "owner") return tl("Whoever has the job");
    if (who.to === "creator") return tl("Whoever created the job");
    return who.to === "group" ? tl("Group {0}", who.title || who.name) : who.title || who.name;
  }

  /** Whom a job is given to: whoever created it is somebody by now. */
  const holder = j => (j.assigned.to === "creator" ? j.creator : whom(j.assigned));

  /** Something drawn again without taking the reader's place away: the focus, and where they were in a field. */
  function keep(draw, otherwise) {
    const at = document.activeElement, id = at && at.id, from = at && "selectionStart" in at ? (() => { try { return [at.selectionStart, at.selectionEnd]; } catch { return null; } })() : null;
    const inside = at && $("wfMain").contains(at);
    draw();
    if (!inside || (at.isConnected && document.activeElement === at)) return;
    const again = id ? $(id) : null;
    if (again && !again.disabled) { again.focus({ preventScroll: true }); if (from && from[0] !== null) try { again.setSelectionRange(...from); } catch { /* not a field of text */ } }
    else if (otherwise) $(otherwise)?.focus({ preventScroll: true });
  }

  // ------------------------------------------------------------------------------------------------- a dialog

  let dialogs = 0;
  function dialog(title, body, buttons, { wide = false } = {}) {
    const back = document.activeElement, backId = back && back.id, id = `wfDialog${++dialogs}`;
    const says = el("p.wfDialogSays", { role: "status", "aria-live": "polite" });
    const box = el(`dialog.wfDialog${wide ? ".wide" : ""}`, { "aria-labelledby": id },
      el("header", {}, el("h2", { id }, title), el("button.wfPlain", { type: "button", "aria-label": "Close", onclick: () => box.close() }, "×")),
      el("div.wfDialogBody", {}, body), el("footer", {}, says, buttons));
    box.says = (text, bad = false) => { says.textContent = text; says.classList.toggle("bad", bad); if (text && box.open) says.scrollIntoView({ block: "nearest" }); };
    box.addEventListener("close", () => {
      const on = document.activeElement, lost = !on || on === document.body || box.contains(on);
      box.remove();
      if (lost) (back && back.isConnected ? back : (backId && $(backId)) || $("wfJobName") || $("wfMain")).focus();
    });
    box.addEventListener("keydown", e => {
      if (e.key !== "Enter" || e.isComposing || !e.target.matches('input:not([type="checkbox"], [type="radio"], [type="file"])')) return;
      const go = box.querySelector("footer button.primary");
      if (go && !go.disabled && !go.hidden) { e.preventDefault(); go.click(); }
    });
    // What was refused is over once it is being mended.
    box.addEventListener("input", () => { if (says.classList.contains("bad")) box.says(""); });
    document.body.append(box);
    box.showModal();
    return box;
  }
  const closes = (words = "Cancel") => el("button", { type: "button", onclick: e => e.currentTarget.closest("dialog").close() }, words);

  function wrong(input, words) {
    well(input);
    const why = el("p.bad.wfWhyNot", { id: `${input.id}Why` }, words);
    (input.closest(".wfCheck") || input).after(why);
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", why.id);
    for (const e of ["input", "change"]) input.addEventListener(e, () => well(input), { once: true });
    input.focus();
  }
  function well(input) { $(`${input.id}Why`)?.remove(); input.removeAttribute("aria-invalid"); input.removeAttribute("aria-describedby"); }

  const field = (id, label, input, hint) => {
    input.id = id;
    if (hint) input.setAttribute("aria-describedby", `${id}Hint`);
    return el("div.wfField", {}, el("label", { for: id }, label), hint ? el("p.wfHint", { id: `${id}Hint` }, hint) : null, input);
  };
  const check = (id, label, on, changed) => { const box = el("input", { type: "checkbox", id, onchange: () => changed && changed(box.checked) }); box.checked = !!on; return el("div.wfCheck", {}, box, el("label", { for: id }, label)); };
  const select = (options, value, changed) => { const s = el("select", { onchange: () => changed && changed(s.value) }, options.map(([v, words, own]) => el("option", { value: v, translate: own ? "no" : null }, words))); s.value = value ?? ""; return s; };

  // --------------------------------------------------------------------------------------------- whom it is given to

  let people = null;
  const everyone = q => api(`${HERE}/people${q ? `?q=${encodeURIComponent(q)}` : ""}`);
  /** The reader's groups, once. */
  const groups = async () => (people ||= everyone("").catch(() => { people = null; return { members: [], groups: [] }; }));

  /** A choice of whom: `{ box, read }`. `read` answers undefined when it says nobody, having said so beside the field. */
  function picker(id, label, value, { own = false, changed = null } = {}) {
    const now = { ...(value || { to: "anyone" }) };
    const told = () => changed && changed({ ...now });
    const more = el("div.wfWhom");
    const to = select([["anyone", tl("Anyone"), true], ...(own ? [["owner", tl("Whoever has the job"), true], ["creator", tl("Whoever created the job"), true]] : []), ["member", tl("A member"), true], ["group", tl("A group"), true]], now.to,
      v => { now.to = v; delete now.name; delete now.title; draw(); told(); });
    to.id = id;
    function draw() {
      more.replaceChildren();
      if (now.to === "member") {
        const names = el("datalist", { id: `${id}Names` });
        const name = el("input", { type: "text", id: `${id}Name`, list: `${id}Names`, autocomplete: "off", spellcheck: "false", dir: "auto", "aria-label": "Member's user name", placeholder: tl("Member's user name"), value: now.name || "" });
        let wait = 0;
        const look = async () => { try { const got = await everyone(name.value.trim()); names.replaceChildren(...got.members.map(m => el("option", { value: m.name }, m.title && m.title !== m.name ? m.title : ""))); } catch { /* typed whole, it is still taken */ } };
        name.addEventListener("focus", look, { once: true });
        name.addEventListener("input", () => { now.name = name.value.trim(); delete now.title; clearTimeout(wait); wait = setTimeout(look, 250); told(); });
        more.append(name, names);
      } else if (now.to === "group") {
        const which = select([["", tl("Choose a group"), true]], "", v => { now.name = v; now.title = which.selectedOptions[0].textContent; if (!v) { delete now.name; delete now.title; } told(); });
        which.id = `${id}Group`;
        which.setAttribute("aria-label", "Group");
        more.append(which);
        groups().then(got => {
          const all = got.groups.slice();
          if (now.name && !all.some(g => g.id === now.name)) all.unshift({ id: now.name, title: now.title || now.name });
          which.append(...all.map(g => el("option", { value: g.id, translate: "no" }, g.title)));
          which.value = now.name || "";
        });
      }
    }
    draw();
    return {
      box: el("div.wfField", {}, el("label", { for: id }, label), to, more),
      read() {
        if (["member", "group"].includes(now.to) && !now.name) { wrong($(now.to === "member" ? `${id}Name` : `${id}Group`), now.to === "member" ? "Write the member's user name." : "Choose the group."); return undefined; }
        return { ...now };
      },
    };
  }

  // ------------------------------------------------------------------------------------------------- where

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
  function fit(map, source, most = 16) { map.updateSize(); if (!source.isEmpty()) map.getView().fit(source.getExtent(), { padding: [40, 40, 40, 40], maxZoom: most }); }

  /** A place drawn or written: `{ box, read, show }`, a GeoJSON geometry or null. */
  function placer(id, value) {
    let place = value || null;
    const source = new ol.source.Vector(), target = el("div.wfMap", { id: `${id}Map`, "aria-label": "Map to set the place on", role: "group" });
    const says = el("p.wfHint", { role: "status" });
    const x = el("input", { type: "text", inputmode: "decimal", autocomplete: "off", dir: "ltr" }), y = el("input", { type: "text", inputmode: "decimal", autocomplete: "off", dir: "ltr" });
    let map = null, draw = null, shape = "Point";
    const put = (g, from) => {
      place = g;
      source.clear();
      if (g) source.addFeature(new ol.Feature(geo().readGeometry(g)));
      if (from !== "fields") { x.value = g && g.type === "Point" ? String(g.coordinates[0]) : ""; y.value = g && g.type === "Point" ? String(g.coordinates[1]) : ""; }
      says.textContent = !g ? "No place is set. Click the map, or write the longitude and latitude." : g.type === "Point" ? "The place is set." : g.type === "LineString" ? "The place is set: a line." : "The place is set: an area.";
      if (g && from !== "map" && map) fit(map, source);
    };
    const arm = () => {
      if (draw) map.removeInteraction(draw);
      draw = new ol.interaction.Draw({ type: shape, stopClick: true });
      draw.on("drawend", e => { const g = geo().writeGeometryObject(e.feature.getGeometry(), { decimals: 7 }); if (g.type === "Point") g.coordinates[0] = ((g.coordinates[0] + 180) % 360 + 360) % 360 - 180; put(g, "map"); });
      map.addInteraction(draw);
    };
    const typed = () => {
      const a = parseFloat(x.value.replace(",", ".")), b = parseFloat(y.value.replace(",", "."));
      if (Number.isFinite(a) && Number.isFinite(b) && Math.abs(a) <= 180 && Math.abs(b) <= 90) put({ type: "Point", coordinates: [a, b] }, "fields");
    };
    x.addEventListener("change", typed); y.addEventListener("change", typed);
    const here = navigator.geolocation ? el("button", { type: "button", onclick: () => { says.textContent = "Finding where you are…"; navigator.geolocation.getCurrentPosition(p => put({ type: "Point", coordinates: [p.coords.longitude, p.coords.latitude].map(n => Math.round(n * 1e7) / 1e7) }), () => { says.textContent = "This device did not say where you are."; }, { enableHighAccuracy: true, timeout: 15000 }); } }, "Where I am") : null;
    const kind = select([["Point", "A point"], ["LineString", "A line"], ["Polygon", "An area"]], "Point", v => { shape = v; arm(); says.textContent = v === "Point" ? "Click the map." : "Click the map for each corner, and twice for the last."; });
    const box = el("fieldset.wfPlace", {}, el("legend", {}, "Location"), el("div.wfPair", {}, field(`${id}Kind`, "Drawn as", kind), field(`${id}X`, "Longitude", x), field(`${id}Y`, "Latitude", y)),
      el("p.wfRow", {}, here, el("button", { type: "button", onclick: () => put(null) }, "No place")), target, says);
    return { box, read: () => place, show() { map = mapIn(target, [new ol.layer.Vector({ source, style: look(ink("--c2")) })]); arm(); put(place); } };
  }

  // ------------------------------------------------------------------------------------------------- the list

  const SHOWS = [["me", "Waiting on me"], ["open", "In progress"], ["held", "On hold"], ["mine", "Created by me"], ["done", "Done"], ["cancelled", "Cancelled"], ["all", "All jobs"]];
  const chosen = () => { const m = /^#job=(\d+)$/.exec(location.hash); return m ? Number(m[1]) : null; };
  const wide = matchMedia("(min-width: 1000px)");

  function asking(skip) {
    const q = new URLSearchParams({ sort: state.sort, skip, take: PAGE });
    if (state.show === "me") { q.set("waits", "me"); q.set("status", "open"); }
    else if (state.show === "mine") q.set("creator", "me");
    else if (state.show !== "all") q.set("status", state.show);
    if (state.text) q.set("text", state.text);
    if (state.template) q.set("template", state.template);
    if (state.priority) q.set("priority", state.priority);
    if (state.overdue) q.set("overdue", "true");
    return `${HERE}/jobs?${q}`;
  }
  async function list(more = false) {
    const mine = ++state.asked;
    try {
      const got = await api(ITEM_ID ? asking(more ? state.jobs.length : 0) : "/content/workflows/work");
      if (mine !== state.asked) return;
      state.jobs = more ? [...state.jobs, ...got.jobs.filter(j => !state.jobs.some(k => k.id === j.id))] : got.jobs;
      state.total = got.total;
      state.more = !!got.more;
      state.listed = true;
      keep(drawRows, more ? null : "wfText");
    } catch (e) { if (mine === state.asked) went("The jobs could not be read: {0}", e); }
  }

  const chip = (words, kind) => el("span.wfChip", { "data-is": kind }, words);
  const stands = j => (j.status !== "open" && j.status !== "held" ? null : j.at.map(a => (a.state === "failed" ? tl("{0} failed", a.name) : a.state === "working" ? tl("{0} is running", a.name) : a.state === "waiting" ? tl("{0} waits for other steps", a.name) : a.taken ? tl("{0}, taken by {1}", a.name, a.taken) : a.name)).map(apart).join(" · "));
  function row(j) {
    const to = ITEM_ID ? `#job=${j.number}` : `/studio/workflow.html?id=${encodeURIComponent(j.item)}#job=${j.number}`;
    const failed = j.at.some(a => a.state === "failed") && ["open", "held"].includes(j.status);
    return el("li", {}, el("a.wfRowLink", { href: to, id: `wfRow${j.id}`, "aria-current": ITEM_ID && chosen() === j.number ? "true" : null },
      el("span.wfRowName", {}, el("span.wfNumber", { translate: "no" }, `#${j.number}`), " ", el("bdi.wfRowTitle", { translate: "no" }, j.title)),
      el("span.wfRowChips", {}, j.status !== "open" ? chip(STATUS[j.status], j.status) : null, ["high", "critical"].includes(j.priority) ? chip(PRIORITY[j.priority], j.priority) : null, failed ? chip("A step failed", "failed") : null, j.overdue ? chip("Overdue", "overdue") : null),
      el("span.wfRowSays", { translate: "no" }, [ITEM_ID ? null : j.workflow, j.template, stands(j) || (j.closed ? clock(j.closed) : null), j.due && ["open", "held"].includes(j.status) ? tl("Due {0}", day(j.due)) : null, j.assigned.to !== "anyone" ? holder(j) : null].filter(Boolean).map(apart).join(" — "))));
  }

  function drawRows() {
    const box = $("wfRows");
    if (!box) return;
    const n = state.jobs.length, filtered = state.text || state.template || state.priority || state.overdue;
    const count = !n ? "" : state.more ? tl("The first {0}: more wait on you.", number(n)) : state.total === 1 ? tl("1 job") : n < state.total ? tl("{0} of {1} jobs", number(n), number(state.total)) : tl("{0} jobs", number(state.total));
    // Said when it changes, and not each time a job is drawn again.
    if ($("wfCount").textContent !== count) $("wfCount").textContent = count;
    box.replaceChildren(...(n ? [el("ul.wfList", {}, state.jobs.map(row))] : [el("p.wfNone", {}, filtered ? "No job matches." : state.show === "me" ? "Nothing waits on you." : state.show === "all" ? "There are no jobs yet." : "There are none.",
      state.show === "me" && ITEM_ID ? [" ", el("button", { type: "button", id: "wfShowAll", onclick: () => { state.show = "all"; drawList(); list(); $("wfShow").focus(); } }, "Show all jobs")] : null)]));
    if (ITEM_ID && n < state.total) box.append(el("p", {}, el("button", { type: "button", id: "wfMore", onclick: () => list(true) }, "Show more")));
    drawListMap();
  }
  let listMap = null;
  function drawListMap() {
    const target = $("wfListMap");
    if (!target) { listMap = null; return; }
    target.hidden = !state.map;
    if (!state.map) return;
    if (!listMap || listMap.target !== target) {
      const source = new ol.source.Vector(), color = { open: ink("--c1"), held: ink("--c4"), done: ink("--c3"), cancelled: ink("--c8") };
      const map = mapIn(target, [new ol.layer.Vector({ source, style: f => look(color[f.get("job").status]) })]);
      map.on("singleclick", e => { const f = map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 6 }); if (f) location.hash = `#job=${f.get("job").number}`; });
      map.on("pointermove", e => { target.style.cursor = !e.dragging && map.hasFeatureAtPixel(e.pixel, { hitTolerance: 6 }) ? "pointer" : ""; });
      listMap = { target, source, map };
    }
    listMap.source.clear();
    const placed = state.jobs.filter(j => j.location);
    listMap.source.addFeatures(placed.map(j => new ol.Feature({ geometry: geo().readGeometry(j.location), job: j })));
    fit(listMap.map, listMap.source, 15);
    $("wfMapSays").textContent = placed.length ? "" : "None of these jobs has a place.";
  }

  let wait = 0;
  function drawList() {
    const side = $("wfSide");
    if (!side) return;
    if (!ITEM_ID) {
      side.replaceChildren(el("h2.vh", {}, "Jobs that wait on you"), el("p.wfCount", { id: "wfCount", role: "status" }), el("div", { id: "wfRows" }));
      return;
    }
    const text = el("input", { type: "search", id: "wfText", autocomplete: "off", dir: "auto", placeholder: tl("Title or number"), "aria-label": "Search the jobs", value: state.text, oninput: () => { state.text = text.value.trim(); clearTimeout(wait); wait = setTimeout(list, 250); } });
    const more = el("details.wfFilters", { id: "wfFilters" }, el("summary", { id: "wfFiltersHead" }, "Filter and order"),
      state.about.workflow.templates.length > 1 ? field("wfTemplate", "Template", select([["", "Every template"], ...state.about.workflow.templates.map(t => [t.id, t.name, true])], state.template, v => { state.template = v; list(); })) : null,
      field("wfPriority", "Priority", select([["", "Every priority"], ...W.PRIORITIES.slice().reverse().map(p => [p, PRIORITY[p]])], state.priority, v => { state.priority = v; list(); })),
      field("wfSort", "Order", select([["new", "Newest first"], ["due", "Due soonest first"], ["priority", "Highest priority first"], ["changed", "Changed last first"]], state.sort, v => { state.sort = v; list(); })),
      check("wfOverdue", "Overdue only", state.overdue, on => { state.overdue = on; list(); }));
    more.open = !!$("wfFilters")?.open;
    side.replaceChildren(el("h2.vh", {}, "Jobs"),
      el("div.wfListTools", {}, el("label.vh", { for: "wfShow" }, "Which jobs"), Object.assign(select(SHOWS, state.show, v => { state.show = v; list(); }), { id: "wfShow" }), text,
        el("button", { type: "button", id: "wfMapOn", "aria-pressed": String(state.map), onclick: e => { state.map = !state.map; e.currentTarget.setAttribute("aria-pressed", String(state.map)); $("wfMapSays").textContent = ""; drawListMap(); } }, "Map")),
      more, el("div.wfMap", { id: "wfListMap", hidden: true, role: "group", "aria-label": "Map of the jobs in the list" }), el("p.wfHint", { id: "wfMapSays", role: "status" }),
      el("p.wfCount", { id: "wfCount", role: "status" }), el("div", { id: "wfRows" }));
  }

  // ------------------------------------------------------------------------------------------------- a job

  const jobUrl = (job, path = "") => `${HERE}/jobs/${job.id}${path}`;
  const values = () => ({ ...(state.job ? state.job.fields : {}), ...state.drafts });
  const drafted = () => Object.keys(state.drafts).some(k => (state.drafts[k] || "") !== (state.job.fields[k] || ""));

  function take(job) {
    state.job = job;
    const at = state.jobs.findIndex(j => j.id === job.id);
    if (at >= 0) { const was = state.jobs[at]; state.jobs[at] = { ...was, title: job.title, status: job.status, priority: job.priority, due: job.due, overdue: job.overdue, assigned: job.assigned, location: job.location, closed: job.closed, at: job.at }; }
    keep(() => { drawJob(); drawRows(); }, "wfJobName");
  }
  /** Something done to the job: what the server answers is what is drawn, and what failed is said. */
  async function act(path, json, done, { method = "POST", form } = {}) {
    if (state.busy) return false;
    state.busy = true;
    for (const b of document.querySelectorAll("#wfJob button")) if (!b.disabled) { b.dataset.was = "on"; b.setAttribute("aria-disabled", "true"); }
    try {
      const got = await api(jobUrl(state.job, path), form ? { form, method } : { json: json || {}, method });
      state.busy = false;
      say("");
      if (got && got.id) take(got);
      if (done) heard(done);
      return true;
    } catch (e) {
      state.busy = false;
      for (const b of document.querySelectorAll('#wfJob [data-was="on"]')) b.removeAttribute("aria-disabled");
      went(null, e);
      // Somebody else moved the job meanwhile: what is on the page is no longer so.
      if (e.status === 409 || e.status === 404) refresh(true);
      return false;
    }
  }
  const sentFields = () => Object.fromEntries(Object.entries(state.drafts).filter(([k, v]) => (v || "") !== (state.job.fields[k] || "")));
  async function saveFields(quiet = false) {
    if (!drafted()) return true;
    const sent = sentFields();
    const ok = await act("", { fields: sent }, quiet ? null : tl("Saved."));
    if (ok) { state.drafts = {}; keep(drawJob, "wfJobName"); }
    return ok;
  }

  async function finish(a, answer) {
    // What the step needs is asked for where it is written, before the server refuses it.
    const has = values(), lacks = (a.needs || []).find(n => !String(has[n] || "").trim());
    if (lacks) { const input = $(`wfField_${lacks}`); if (input) { wrong(input, tl("“{0}” needs this.", a.name)); input.scrollIntoView({ block: "center" }); return; } }
    if (a.needsFile && !state.job.files.length) { say(tl("“{0}” needs a file: add one first.", a.name), true); $("wfAddFile")?.focus(); return; }
    if (a.kind === "location" && !state.job.location) { placeDialog(() => finish(state.job.at.find(b => b.step === a.step) || a, answer)); return; }
    if (!(await saveFields(true))) return;
    const name = a.name;
    if (await act(`/steps/${a.step}/finish`, answer === undefined ? {} : { answer }, tl("“{0}” is done.", name))) { drawBar(); $("wfJobName")?.focus({ preventScroll: true }); }
  }

  /** One step the job is at: what is to be done, and by whom. */
  function standing(j, a) {
    const heldHere = j.status === "held", box = el("section.wfNow", { "data-state": a.state, "aria-labelledby": `wfNow_${a.step}` });
    add(box, el("h4", { id: `wfNow_${a.step}`, translate: "no", dir: "auto" }, a.name));
    const who = a.taken ? tl("Taken by {0}", a.taken) : ["active"].includes(a.state) ? tl("For: {0}", a.assign.to === "creator" ? j.creator : a.assign.to === "owner" && j.assigned.to !== "owner" ? holder(j) : whom(a.assign)) : null;
    add(box, el("p.wfHint", {}, el("span", {}, KIND[a.kind]), " · ", who ? [el("bdi", { translate: "no" }, who), " · "] : null, el("bdi", { translate: "no" }, tl("Since {0}", clock(a.since)))));
    if (a.instructions) add(box, a.instructions.split(/\n{2,}/).map(p => el("p.wfWords", { translate: "no", dir: "auto" }, p)));
    if (a.url) add(box, el("p", {}, el("a.wfGo", { href: a.url, target: "_blank", rel: "noopener noreferrer" }, "Open the address"), " ", el("span.wfHint", { translate: "no", dir: "ltr" }, a.url)));
    const labels = (a.needs || []).map(n => j.template.fields.find(f => f.name === n)).filter(Boolean);
    if (labels.length && a.does) add(box, el("p.wfHint", { translate: "no", dir: "auto" }, tl("Needs: {0}", labels.map(f => f.label).join(", "))));
    if (a.needsFile && a.does && !j.files.length) add(box, el("p.wfHint", {}, "Needs a file."));
    const row = el("p.wfRow");
    if (a.state === "working") add(box, el("p.wfWorking", {}, "The server is doing it."));
    if (a.state === "waiting") add(box, el("p", {}, "It waits for the other steps before it."));
    if (a.state === "failed") {
      add(box, el("p.bad", { dir: "auto" }, a.why || "It failed."));
      if (j.may.steer && !heldHere) add(row, el("button.primary", { type: "button", id: `wfRetry_${a.step}`, onclick: () => act(`/steps/${a.step}/retry`, {}, tl("Trying again.")) }, "Try again"));
    }
    if (a.state === "active" && heldHere) add(box, el("p", {}, "The job is on hold."));
    if (a.does && a.state === "active") {
      if (a.kind === "question") for (const [i, answer] of (a.answers || []).entries()) add(row, el("button.primary", { type: "button", id: `wfAnswer_${a.step}_${i}`, translate: "no", dir: "auto", onclick: () => finish(a, answer) }, answer));
      else add(row, el("button.primary", { type: "button", id: `wfDone_${a.step}`, onclick: () => finish(a) }, a.kind === "location" && !j.location ? "Set the place" : "Done"));
      if (a.takes) add(row, el("button", { type: "button", id: `wfTake_${a.step}`, onclick: () => act(`/steps/${a.step}/take`, {}, tl("It is yours.")) }, "Take it"));
      if (a.taken) add(row, el("button", { type: "button", id: `wfRelease_${a.step}`, onclick: () => act(`/steps/${a.step}/release`, {}, tl("It is anybody's again.")) }, "Give it back"));
    }
    if (j.may.manage && j.status === "open" && a.state === "active") add(row, el("button", { type: "button", id: `wfGive_${a.step}`, onclick: () => giveDialog(a) }, "Give to…"));
    if (j.may.manage && j.status === "open" && a.state !== "waiting" && a.kind !== "decide") add(row, el("button", { type: "button", id: `wfSkip_${a.step}`, onclick: () => skipDialog(a) }, "Skip…"));
    if (row.childElementCount) add(box, row);
    return box;
  }

  function giveDialog(a) {
    const who = picker("wfGiveTo", "Give the step to", { to: "member" });
    who.box.querySelector("select").replaceChildren(el("option", { value: "member" }, "A member"));
    const box = dialog(tl("Give “{0}”", a.name), [who.box], [closes(), el("button.primary", { type: "button", onclick: async () => {
      const to = who.read();
      if (!to) return;
      try { const got = await api(jobUrl(state.job, `/steps/${a.step}/give`), { json: { member: to.name } }); box.close(); take(got); heard(tl("It is given.")); } catch (e) { box.says(reason(e), true); }
    } }, "Give the step")]);
    box.querySelector("h2").translate = false;
  }
  function skipDialog(a) {
    let answer;
    const ways = a.kind === "question" ? el("fieldset", {}, el("legend", {}, "Go on as if the answer were"), a.answers.map((w, i) => { const r = el("input", { type: "radio", name: "wfSkipTo", id: `wfSkip${i}`, onchange: () => { answer = w; } }); if (!i) { r.checked = true; answer = w; } return el("div.wfCheck", {}, r, el("label", { for: `wfSkip${i}`, translate: "no", dir: "auto" }, w)); })) : null;
    const box = dialog(tl("Skip “{0}”?", a.name), [el("p", {}, "The job goes on as if the step were done. Its history says that you skipped it."), ways],
      [closes(), el("button.primary", { type: "button", onclick: async () => { box.close(); if (await act(`/steps/${a.step}/skip`, answer === undefined ? {} : { answer }, tl("Skipped."))) $("wfJobName")?.focus({ preventScroll: true }); } }, "Skip the step")]);
    box.querySelector("h2").translate = false;
  }

  /** A field of a job, to be written: the input for its kind. */
  function entry(f, value, changed) {
    if (f.type === "long") return el("textarea", { rows: 4, maxlength: 10000, dir: "auto", value, oninput: e => changed(e.target.value) });
    if (f.type === "choice") return select([["", tl("Not chosen"), true], ...f.options.map(o => [o, o, true])], value, changed);
    if (f.type === "yesno") return select([["", tl("Not chosen"), true], ["yes", tl("Yes"), true], ["no", tl("No"), true]], value, changed);
    return el("input", { type: f.type === "date" ? "date" : "text", inputmode: f.type === "number" ? "decimal" : null, maxlength: 1000, autocomplete: "off", dir: f.type === "number" ? "ltr" : "auto", value, oninput: e => changed(f.type === "number" ? e.target.value.trim().replace(/^(-?\d+),(\d+)$/, "$1.$2") : e.target.value) });
  }
  const shown = (f, v) => (v === undefined || v === null || v === "" ? "—" : f.type === "date" ? day(v) : f.type === "yesno" ? tl(v === "yes" ? "Yes" : "No") : f.type === "number" && Number.isFinite(Number(v)) ? new Intl.NumberFormat(locale(), { maximumFractionDigits: 12, useGrouping: false }).format(Number(v)) : v);

  function drawFields(j) {
    if (!j.template.fields.length) return null;
    const changes = j.may.change, now = values();
    const box = el("section.wfPart", { "aria-labelledby": "wfFieldsHead" }, el("h3", { id: "wfFieldsHead" }, "Fields"));
    if (!changes) return add(box, el("dl.wfFacts", { translate: "no" }, j.template.fields.map(f => [el("dt", { dir: "auto" }, f.label), el("dd", { dir: "auto" }, shown(f, j.fields[f.name]))])));
    const save = el("button", { type: "button", id: "wfSaveFields", onclick: () => saveFields() }, "Save the fields"), says = el("span.wfHint", { role: "status" });
    const check = () => { const on = drafted(); save.disabled = !on; says.textContent = on ? "Not saved yet. Finishing a step saves them too." : ""; };
    add(box, el("div.wfPair", {}, j.template.fields.map(f => {
      const input = entry(f, now[f.name] || "", v => { state.drafts[f.name] = v; check(); }), id = `wfField_${f.name}`;
      input.id = id;
      if (f.required) input.setAttribute("aria-required", "true");
      return el(`div.wfField${f.type === "long" ? ".whole" : ""}`, {}, el("label", { for: id, translate: "no", dir: "auto" }, f.label, f.required ? ` (${tl("Required")})` : ""), input);
    })), el("p.wfRow", {}, save, says));
    check();
    return box;
  }

  function drawPlace(j) {
    if (!j.location && !j.may.change) return null;
    const box = el("section.wfPart", { "aria-labelledby": "wfPlaceHead" }, el("h3", { id: "wfPlaceHead" }, "Location"));
    if (j.location) {
      const target = el("div.wfMap", { role: "group", "aria-label": "Map of the job's place" }), source = new ol.source.Vector({ features: [new ol.Feature(geo().readGeometry(j.location))] });
      add(box, target);
      if (j.location.type === "Point") add(box, el("p.wfHint", { translate: "no", dir: "ltr" }, `${j.location.coordinates[1]}, ${j.location.coordinates[0]}`));
      requestAnimationFrame(() => { if (target.isConnected) fit(mapIn(target, [new ol.layer.Vector({ source, style: look(ink("--c2")) })], { read: true }), source, 15); });
    } else add(box, el("p.wfHint", {}, "No place is set."));
    if (j.may.change) add(box, el("p", {}, el("button", { type: "button", id: "wfPlace", onclick: () => placeDialog() }, j.location ? "Change the place…" : "Set the place…")));
    return box;
  }
  function placeDialog(then) {
    const where = placer("wfWhere", state.job.location);
    const box = dialog("The job's place", [where.box], [closes(), el("button.primary", { type: "button", onclick: async () => {
      const place = where.read();
      if (!place && !state.job.location) { box.says("Set a place first.", true); return; }
      try { const got = await api(jobUrl(state.job), { json: { location: place ?? false } }); box.close(); take(got); heard(tl("Saved.")); if (then && place) then(); } catch (e) { box.says(reason(e), true); }
    } }, "Save the place")], { wide: true });
    where.show();
  }

  function drawFiles(j) {
    if (!j.files.length && !j.may.change) return null;
    const pick = el("input", { type: "file", id: "wfFile", hidden: true, onchange: async () => { const f = pick.files[0]; if (!f) return; if (f.size > 25 * 1048576) { say("A job's file is at most 25 MB.", true); return; } const form = new FormData(); form.append("file", f); say(tl("Adding {0}…", f.name)); await act("/files", null, tl("The file is added."), { form }); } });
    return el("section.wfPart", { "aria-labelledby": "wfFilesHead" }, el("h3", { id: "wfFilesHead" }, "Files"),
      j.files.length ? el("ul.wfFiles", {}, j.files.map(f => el("li", {}, el("button.wfLink", { type: "button", id: `wfGet_${f.id}`, translate: "no", dir: "auto", onclick: () => download(f) }, f.name), el("span.wfHint", { translate: "no" }, [size(f.size), f.by, clock(f.at)].map(apart).join(" · ")),
        f.removes && ["open", "held"].includes(j.status) ? el("button", { type: "button", id: `wfDrop_${f.id}`, "aria-label": tl("Remove the file {0}", f.name), onclick: () => ask("Remove the file?", [f.name], "Remove", true).then(yes => yes && act(`/files/${f.id}`, undefined, tl("The file is removed."), { method: "DELETE" })) }, "Remove") : null))) : el("p.wfHint", {}, "No files."),
      j.may.change ? el("p", {}, pick, el("button", { type: "button", id: "wfAddFile", onclick: () => pick.click() }, "Add a file…"), " ", el("span.wfHint", {}, "At most 25 MB.")) : null);
  }
  async function download(f) {
    try {
      const url = URL.createObjectURL(await api(jobUrl(state.job, `/files/${f.id}`), { blob: true })), a = el("a", { href: url, download: f.name });
      document.body.append(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) { went("The file could not be downloaded: {0}", e); }
  }

  const ask = (title, words, yes, danger = false, reasonLabel = null) => new Promise(done => {
    let answer = false;
    const why = reasonLabel ? el("textarea", { rows: 2, maxlength: 1000, dir: "auto" }) : null;
    const box = dialog(title, [words.map(w => el("p", { translate: w === words[0] && !/[.?]$/.test(w) ? "no" : null, dir: "auto" }, w)), why ? field("wfWhy", reasonLabel, why) : null], [closes(reasonLabel ? "Go back" : "Cancel"),
      el(`button.${danger ? "wfDanger" : "primary"}`, { type: "button", onclick: () => { answer = why ? { why: why.value.trim() } : true; box.close(); } }, yes)]);
    box.addEventListener("close", () => done(answer));
    if (why) why.focus(); else box.querySelector("footer button").focus();
  });

  /** The way of the job, drawn: where it was, where it is. The words beside say the same. */
  function drawWay(j) {
    const at = new Map(j.at.map(a => [a.step, a.state]));
    const live = ["open", "held"].includes(j.status);
    const names = s => j.template.steps.find(x => x.id === s)?.name;
    const label = tl("Passed: {0}. Now at: {1}.", j.template.steps.filter(s => s.passed).map(s => s.name).join(", ") || "—", live ? j.at.map(a => names(a.step)).join(", ") : "—");
    return el("section.wfPart", { "aria-labelledby": "wfWayHead" }, el("h3", { id: "wfWayHead" }, "Progress"),
      el("div.wfWay", { tabindex: 0, role: "group", "aria-labelledby": "wfWayHead" }, diagram(j.template, { label, mark: s => (live && at.has(s.id) ? (at.get(s.id) === "failed" ? "failed" : "here") : s.passed ? "passed" : "") })),
      el("p.wfHint.wfLegend", {}, el("span", { "data-is": "passed" }, "Passed"), el("span", { "data-is": "here" }, "Right now"), el("span", { "data-is": "" }, "Not yet")));
  }
  const SVG = "http://www.w3.org/2000/svg";
  const svg = (name, attrs, ...kids) => { const e = document.createElementNS(SVG, name); for (const [k, v] of Object.entries(attrs)) if (v !== null && v !== undefined) e.setAttribute(k, v); e.append(...kids.flat().filter(Boolean)); return e; };
  let drawn = 0;
  const rounded = s => ["question", "decide", "end"].includes(s.kind);
  /** A template as a drawing. `mark` says how a step stands; `press` is what a click on one does. */
  function diagram(t, { label = null, mark = () => "", press = null } = {}) {
    const id = `wfArrow${++drawn}`, kind = new Map([...t.steps.map(s => [s.id, s]), ["", { id: "", name: tl("The end"), kind: "end" }]]);
    const l = W.layout(t, { label: p => p.label || (p.when ? shortly(t, p.when) : kind.get(p.from)?.kind === "decide" ? tl("Otherwise") : "") });
    const line = pts => pts.map(([x, y], i) => `${i ? "L" : "M"}${x} ${y}`).join("");
    const pic = svg("svg", { viewBox: `0 0 ${l.width} ${l.height}`, width: l.width, height: l.height, class: "wfPicture", role: label ? "img" : null, "aria-label": label, "aria-hidden": label ? null : "true", translate: "no", direction: "ltr" },
      svg("defs", {}, svg("marker", { id, viewBox: "0 0 10 10", refX: 9, refY: 5, markerWidth: 7, markerHeight: 7, orient: "auto" }, svg("path", { d: "M0 0L10 5L0 10z", class: "wfTip" }))),
      l.edges.map(e => svg("path", { d: line(e.points), class: "wfEdge", "marker-end": `url(#${id})` })),
      l.edges.map(e => (e.says ? svg("text", { x: e.says.x, y: e.says.y, class: "wfEdgeSays", "text-anchor": e.says.anchor }, e.says.text) : null)),
      l.nodes.map(n => {
        const s = kind.get(n.id), rows = W.lines(s.name || "…", 23), state = mark(s), start = t.start === s.id;
        const g = svg("g", { class: `wfNode${W.AUTOMATIC.has(s.kind) ? " auto" : s.kind === "end" ? " end" : ""}`, "data-is": state || null, transform: `translate(${n.x} ${n.y})` },
          svg("rect", { width: n.w, height: n.h, rx: rounded(s) ? 26 : 5 }), start ? svg("circle", { cx: 0, cy: n.h / 2, r: 5, class: "wfStart" }) : null,
          rows.map((r, i) => svg("text", { x: n.w / 2, y: n.h / 2 + 4.5 + (i - (rows.length - 1) / 2) * 16, "text-anchor": "middle" }, r)),
          state === "passed" ? svg("path", { d: rounded(s) ? `M${n.w - 30} 12l4 4 7-8` : `M${n.w - 18} 8l4 4 7-8`, class: "wfTick" }) : null);
        if (press && s.id) g.addEventListener("click", () => press(s.id));
        return g;
      }));
    return pic;
  }
  const IS = { "=": "= {0}", "!=": "≠ {0}", "<": "< {0}", "<=": "≤ {0}", ">": "> {0}", ">=": "≥ {0}", contains: "contains the text {0}", empty: "is empty", filled: "is filled in" };
  function property(t, p) {
    if (p.startsWith("field.")) return t.fields.find(f => f.name === p.slice(6))?.label || p.slice(6);
    if (p.startsWith("answer.")) return tl("answer to {0}", t.steps.find(s => s.id === p.slice(7))?.name || p.slice(7));
    return tl({ "job.priority": "priority", "job.title": "title", "job.owner": "who has the job", "job.due": "due day" }[p] || p);
  }
  const shortly = (t, w) => `${property(t, w.property)} ${tl(IS[w.is] || w.is, w.property === "job.priority" && PRIORITY[w.value] ? tl(PRIORITY[w.value]) : ["yes", "no"].includes(w.value) ? tl(w.value === "yes" ? "Yes" : "No") : w.value || "")}`;

  /** What happened, as a sentence; what somebody or the server wrote stands apart. */
  function happened(e, j) {
    const by = e.by, step = e.step ? `“${e.step}”` : "";
    const line = {
      created: ["{0} created the job", by], finished: by ? ["{0} finished {1}", by, step] : ["{0} is done", step], answered: ["{0} answered {1}", by, step], skipped: ["{0} skipped {1}", by, step],
      decided: e.text ? ["{0} led to {1}", step, `“${e.text}”`] : ["{0} led to the end", step], set: ["{0} set values", step], failed: ["{0} failed", step], retried: ["{0} tried {1} again", by, step], moved: ["{0} moved the job to {1}", by, step], taken: ["{0} took {1}", by, step], released: ["{0} gave {1} back", by, step],
      given: ["{0} gave {1} to {2}", by, step, e.text], held: ["{0} put the job on hold", by], resumed: ["{0} resumed the job", by], cancelled: ["{0} cancelled the job", by], reopened: ["{0} opened the job again", by], done: ["The job was done"],
      changed: ["{0} changed the job", by], comment: ["{0} wrote", by], file: ["{0} added a file", by], unfile: ["{0} removed a file", by], child: ["{0} created a job", step],
    }[e.kind] || [e.kind];
    const more = [];
    if (["set", "changed"].includes(e.kind)) {
      let all = [];
      try { all = JSON.parse(e.text || "[]"); } catch { /* an older text, shown as it is */ if (e.text) more.push(el("p", { translate: "no", dir: "auto" }, e.text)); }
      for (const c of all) {
        const f = c.what === "field" ? j.template.fields.find(x => x.label === c.label) : null, v = c.value;
        const words = c.what === "field" ? `${c.label}: ${f ? shown(f, v) : v || "—"}` : c.what === "priority" ? tl(PRIORITY[v] || v) : c.what === "due" ? (v ? tl("Due {0}", day(v)) : tl("No due day")) : c.what === "owner" ? (v ? tl("Given to {0}", v) : tl("Given to anyone")) : c.what === "location" ? tl(v ? "The place was set" : "The place was removed") : c.what === "title" ? tl("Title: {0}", v) : v;
        more.push(el("p", { translate: "no", dir: "auto" }, words));
      }
    } else if (e.text && e.kind === "failed") more.push(el("p.bad", { dir: "auto" }, e.text));
    else if (e.text && !["given", "decided"].includes(e.kind)) more.push(...e.text.split(/\n{2,}/).map(p => el(`p${e.kind === "comment" ? ".wfWords" : ""}`, { translate: "no", dir: "auto" }, p)));
    return el("li", { "data-kind": e.kind }, el("p.wfDid", { translate: "no", dir: "auto" }, tl(...line)), more, el("time.wfHint", { datetime: new Date(e.at).toISOString(), translate: "no" }, clock(e.at)));
  }
  function drawHistory(j) {
    const words = el("textarea", { rows: 3, maxlength: 10000, dir: "auto", value: state.comment, oninput: () => { state.comment = words.value; send.disabled = !words.value.trim(); } });
    const send = el("button", { type: "button", id: "wfSend", onclick: async () => { const text = state.comment.trim(); if (!text) return; state.comment = ""; if (!(await act("/comments", { text }, tl("Your comment is added.")))) { state.comment = text; words.value = text; } else $("wfComment")?.focus(); } }, "Add the comment");
    send.disabled = !state.comment.trim();
    // That a step was reached says no more than that the one before it was done: left out, so that what people did can be read.
    return el("section.wfPart", { "aria-labelledby": "wfHistoryHead" }, el("h3", { id: "wfHistoryHead" }, "Comments and history"), field("wfComment", "Comment", words), el("p.wfRow", {}, send),
      el("ol.wfHistory", {}, j.events.filter(e => e.kind !== "started").slice().reverse().map(e => happened(e, j))));
  }

  async function removeJob(j) {
    if (!(await ask("Remove the job?", [`#${j.number} ${j.title}`, "The job goes with its comments, files and history, and cannot be brought back. Cancelling it keeps them."], "Remove the job", true))) return;
    try { await api(jobUrl(j), { method: "DELETE" }); } catch (e) { went(null, e); return; }
    state.jobs = state.jobs.filter(x => x.id !== j.id);
    state.total--;
    location.hash = "#";
    heard(tl("The job is removed."));
  }

  function drawJob() {
    const box = $("wfJob"), j = state.job;
    if (!box) return;
    if (!j) { box.replaceChildren(); return; }
    const live = ["open", "held"].includes(j.status), way = [];
    const button = (id, words, act2) => way.push(el("button", { type: "button", id, onclick: act2 }, words));
    if (j.may.change) button("wfChange", "Change…", changeDialog);
    if (j.may.steer && j.status === "open") button("wfHold", "Put on hold…", async () => { const got = await ask("Put the job on hold?", ["Nobody goes on with it until it is resumed. What the server has already started is finished."], "Put on hold", false, "Why (optional)"); if (got) act("/hold", { text: got.why }, tl("The job is on hold.")); });
    if (j.may.steer && j.status === "held") button("wfResume", "Resume", () => act("/resume", {}, tl("The job goes on.")));
    if (j.may.manage) button("wfMove", live ? "Move to a step…" : "Open again at a step…", () => moveDialog(!live));
    if (j.may.steer && live) button("wfCancel", "Cancel the job…", async () => { const got = await ask("Cancel the job?", ["It is no longer to be done. It keeps its history, and can be opened again."], "Cancel the job", true, "Why (optional)"); if (got) act("/cancel", { text: got.why }, tl("The job is cancelled.")); });
    if (j.may.steer && j.status === "cancelled") button("wfReopen", "Open again", () => act("/reopen", {}, tl("The job is open again.")));
    if (j.may.manage) button("wfRemove", "Remove…", () => removeJob(j));
    const linked = [j.parent, ...j.children].filter(Boolean);
    const facts = [["Template", j.template.name], ["Given to", holder(j)], ["Due", j.due ? day(j.due) : "—"], ["Created", `${apart(clock(j.created))} · ${apart(j.creator)}`], j.closed ? ["Closed", clock(j.closed)] : null].filter(Boolean);
    box.replaceChildren(...add(el("div"),
      el("p.wfBack", {}, el("a", { href: "#", id: "wfBack" }, "All jobs")),
      el("h2", { id: "wfJobName", tabindex: -1, translate: "no", dir: "auto" }, el("span.wfNumber", {}, `#${j.number}`), " ", j.title),
      el("p.wfChips", {}, chip(STATUS[j.status], j.status), chip(PRIORITY[j.priority], j.priority), j.overdue ? chip("Overdue", "overdue") : null),
      live ? el("section", { "aria-labelledby": "wfNowHead" }, el("h3.vh", { id: "wfNowHead" }, "Right now"), j.at.map(a => standing(j, a))) : null,
      way.length ? el("div.wfActs", { role: "group", "aria-label": "The job" }, way) : null,
      el("dl.wfFacts", {}, facts.map(([k, v]) => [el("dt", {}, k), el("dd", { translate: "no", dir: "auto" }, v)])),
      linked.length ? el("section.wfPart", { "aria-labelledby": "wfLinkedHead" }, el("h3", { id: "wfLinkedHead" }, "Jobs it belongs with"), el("ul", {}, linked.map((k, i) => el("li", {}, el("a", { href: `#job=${k.number}`, translate: "no", dir: "auto" }, `#${k.number} ${k.title}`), " ", chip(STATUS[k.status], k.status), " ", el("span.wfHint", {}, j.parent && !i ? "It was created by this one" : "Created by this job"))))) : null,
      drawFields(j), drawPlace(j), drawFiles(j), drawWay(j), drawHistory(j)).childNodes);
    sweep();
  }

  function changeDialog() {
    const j = state.job, title = el("input", { type: "text", maxlength: 300, autocomplete: "off", dir: "auto", value: j.title }), priority = select(W.PRIORITIES.map(p => [p, PRIORITY[p]]), j.priority), due = el("input", { type: "date", value: j.due || "" });
    const who = picker("wfTo", "Given to", j.assigned);
    const box = dialog("Change the job", [field("wfNameOf", "Title", title), field("wfPriorityOf", "Priority", priority), field("wfDueOf", "Due", due), who.box], [closes(), el("button.primary", { type: "button", onclick: async () => {
      if (!title.value.trim()) { wrong(title, "Give the job a title."); return; }
      const to = who.read();
      if (!to) return;
      const same = to.to === j.assigned.to && (to.name || null) === (j.assigned.name || null);
      try { const got = await api(jobUrl(j), { json: { title: title.value.trim(), priority: priority.value, due: due.value, ...(same || ["owner", "creator"].includes(to.to) ? {} : { assigned: to }) } }); box.close(); take(got); heard(tl("Saved.")); } catch (e) { box.says(reason(e), true); }
    } }, "Save")]);
    title.focus();
  }
  function moveDialog(reopen) {
    const j = state.job, to = select(j.template.steps.map(s => [s.id, s.name, true]), reopen ? j.template.start : j.at[0]?.step);
    const box = dialog(reopen ? "Open the job again" : "Move the job", [el("p", {}, reopen ? "The job goes on from the step you choose." : "The job leaves every step it is at and goes on from the step you choose. What the server is doing for it is stopped."), field("wfMoveTo", "Step", to)],
      [closes(), el("button.primary", { type: "button", onclick: async () => { box.close(); if (reopen ? await act("/reopen", { step: to.value }, tl("The job is open again.")) : await act(`/steps/${to.value}/move`, {}, tl("The job is moved."))) $("wfJobName")?.focus({ preventScroll: true }); } }, reopen ? "Open again" : "Move")]);
    to.focus();
  }

  // ------------------------------------------------------------------------------------------------- a new job

  function newDialog() {
    const all = state.about.workflow.templates;
    if (!all.length) { say("This workflow has no templates yet.", true); return; }
    let t = all.find(x => x.id === state.template) || all[0], drafts = {}, who, where;
    const body = el("div"), title = el("input", { type: "text", maxlength: 300, autocomplete: "off", dir: "auto" });
    let priority, due;
    const pickT = all.length > 1 ? field("wfNewTemplate", "Template", select(all.map(x => [x.id, x.name, true]), t.id, v => { t = all.find(x => x.id === v); drafts = {}; draw(); })) : null;
    function draw() {
      priority = select(W.PRIORITIES.map(p => [p, PRIORITY[p]]), t.priority || "medium");
      due = el("input", { type: "date", value: Number.isInteger(t.dueDays) ? today(t.dueDays) : "" });
      who = picker("wfNewTo", "Given to", t.assign);
      where = t.asksLocation ? placer("wfNewWhere", null) : null;
      body.replaceChildren(...add(el("div"), t.description ? el("p", { translate: "no", dir: "auto" }, t.description) : null, field("wfNewTitle", "Title", title, tl("Left empty, it is “{0}”.", t.name)),
        el("div.wfPair", {}, field("wfNewPriority", "Priority", priority), field("wfNewDue", "Due", due)), who.box,
        (t.fields || []).length ? el("fieldset.wfPlace", {}, el("legend", {}, "Fields"), el("div.wfPair", {}, t.fields.map(f => { const input = entry({ options: [], ...f }, drafts[f.name] || "", v => { drafts[f.name] = v; }); input.id = `wfNew_${f.name}`; if (f.required) input.setAttribute("aria-required", "true"); return el(`div.wfField${f.type === "long" ? ".whole" : ""}`, {}, el("label", { for: input.id, translate: "no", dir: "auto" }, f.label, f.required ? ` (${tl("Required")})` : ""), input); }))) : null, where ? where.box : null).childNodes);
      if (where && body.isConnected) where.show();
      sweep();
    }
    draw();
    const box = dialog("New job", [pickT, body], [closes(), el("button.primary", { type: "button", onclick: async e => {
      const lacks = (t.fields || []).find(f => f.required && !String(drafts[f.name] || "").trim());
      if (lacks) { wrong($(`wfNew_${lacks.name}`), "This has to be filled in."); return; }
      const to = who.read();
      if (!to) return;
      const button = e.currentTarget;
      button.disabled = true;
      box.says(tl("Creating…"));
      try {
        const job = await api(`${HERE}/jobs`, { json: { template: t.id, title: title.value.trim() || null, priority: priority.value, due: due.value || null, fields: drafts, location: where ? where.read() : null, assigned: ["owner", "creator"].includes(to.to) ? null : to } });
        box.close();
        state.drafts = {}; state.comment = ""; state.job = job;
        list();
        location.hash = `#job=${job.number}`;
        heard(tl("Job {0} is created.", `#${job.number}`));
      } catch (x) { button.disabled = false; box.says(reason(x), true); }
    } }, "Create the job")], { wide: true });
    if (where) where.show();
    title.focus();
  }

  // ------------------------------------------------------------------------------------------------- where the page is

  let shownJob = null;
  /** The bar says where one is, and how many wait. */
  function drawBar() {
    const design = location.hash.startsWith("#design");
    $("wfToJobs").toggleAttribute("aria-current", false); $("wfToDesign").toggleAttribute("aria-current", false);
    $(design ? "wfToDesign" : "wfToJobs").setAttribute("aria-current", "page");
    $("wfNew").hidden = design || !state.about || !state.about.me.creates;
  }
  async function route() {
    if (!state.about) return;
    const D = window.GraticulaWorkflowDesign, number = chosen();
    drawBar();
    if (location.hash.startsWith("#design") && state.about.me.edits) { shownJob = null; state.job = null; document.body.classList.remove("wfOne"); document.title = `${state.about.item.title} · Graticula`; if (!$("wfDesign")) { listMap = null; $("wfMain").replaceChildren(el("div", { id: "wfDesign" })); D.open($("wfDesign")); } sweep(); return; }
    if (!$("wfSide")) { $("wfMain").replaceChildren(el("section", { id: "wfSide", "aria-label": "Jobs" }), el("section", { id: "wfJob", "aria-label": "Job" })); drawList(); list(); }
    document.body.classList.toggle("wfOne", number !== null);
    for (const a of document.querySelectorAll(".wfRowLink")) if (a.getAttribute("href") === `#job=${number}`) a.setAttribute("aria-current", "true"); else a.removeAttribute("aria-current");
    if (number === null) { const was = shownJob; shownJob = null; state.job = null; state.drafts = {}; state.comment = ""; drawJob(); document.title = `${state.about.item.title} · Graticula`; if (was) list(); if (was) ($(`wfRow${was}`) || $("wfShow"))?.focus({ preventScroll: true }); requestAnimationFrame(() => listMap && listMap.map.updateSize()); return; }
    if (!state.job || state.job.number !== number) {
      state.drafts = {}; state.comment = ""; state.job = null;
      $("wfJob").replaceChildren(el("p.wfHint", {}, "Loading…"));
      try {
        const known = state.jobs.find(j => j.number === number) || (await api(`${HERE}/jobs?number=${number}&take=1`)).jobs[0];
        if (!known) throw Object.assign(new Error("There is no such job in this workflow. It may have been removed."), { status: 404 });
        const got = await api(jobUrl(known));
        if (chosen() !== number) return;
        state.job = got;
      } catch (e) { if (chosen() === number) { $("wfJob").replaceChildren(el("p.wfBack", {}, el("a", { href: "#", id: "wfBack" }, "All jobs")), el("p.bad", { id: "wfJobName", tabindex: -1 }, reason(e))); $("wfJobName").focus({ preventScroll: true }); } return; }
    }
    shownJob = state.job.id;
    document.title = `#${state.job.number} ${state.job.title} · ${state.about.item.title}`;
    drawJob();
    scrollTo(0, 0);
    $("wfJobName").focus({ preventScroll: true });
  }

  /** The job as it is now: read again while the server works on it, and now and then for what others did. */
  let read = 0;
  async function refresh(now = false) {
    if (!state.about || document.hidden || state.busy || document.querySelector("dialog[open]") || $("wfDesign")) return;
    const j = state.job, working = j && j.at.some(a => a.state === "working") && ["open", "held"].includes(j.status);
    if (!now && Date.now() - read < (working ? 2500 : 30000)) return;
    read = Date.now();
    try {
      if (j) { const got = await api(jobUrl(j)); if (state.job && state.job.id === got.id && !state.busy && (now || got.version !== state.job.version || got.events.length !== state.job.events.length)) take(got); }
      else if (!state.more && state.jobs.length <= PAGE) await list();
    } catch { /* said when something is done */ }
  }
  setInterval(refresh, 1000);
  document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(true); });

  async function open() {
    if (!token) await exchangeSession();
    const none = (title, text) => { say(""); $("wfTitle").textContent = ""; $("wfTitle").hidden = true; $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h1", {}, title), el("p", {}, text), el("p", {}, el("a", { href: "/studio/workflows" }, "Go to your workflows")))); heard(text); };
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = !!(state.me && state.me.authenticated);
    $("wfSignIn").hidden = known;
    $("wfSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    if (!known) { none("Sign in first", "Jobs name people and say what they did, so they are shown to signed-in members only."); return; }
    if (!ITEM_ID) {
      $("wfTitle").textContent = "My work";
      document.title = `${tl("My work")} · Graticula`;
      $("wfMain").replaceChildren(el("section", { id: "wfSide", "aria-label": "Jobs" }));
      document.body.classList.add("wfMineOnly");
      drawList();
      say("");
      state.about = { me: {}, item: { title: "" }, workflow: { templates: [] } };
      await list();
      return;
    }
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { none("No workflow is open", "This address names no workflow."); return; }
    $("wfItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    try { state.about = await api(HERE); }
    catch (e) { none("No workflow is open", e.status === 404 ? "There is no workflow here that you may open. Ask its owner to share it." : reason(e)); return; }
    $("wfTitle").textContent = state.about.item.title;
    $("wfTitle").translate = false;
    document.title = `${state.about.item.title} · Graticula`;
    $("wfItem").hidden = $("wfMine").hidden = false;
    $("wfTabs").hidden = !state.about.me.edits;
    // Nothing waits on them: they see what there is instead of an empty list.
    if (!state.about.me.waiting) state.show = state.about.me.manages ? "open" : "all";
    say("");
    await route();
  }

  $("wfNew").addEventListener("click", newDialog);
  window.addEventListener("hashchange", route);
  window.addEventListener("beforeunload", e => { if ((state.job && drafted()) || state.comment.trim() || window.GraticulaWorkflowDesign?.dirty()) { e.preventDefault(); e.returnValue = ""; } });
  wide.addEventListener("change", () => listMap && listMap.map.updateSize());
  document.addEventListener("click", e => {
    // Another job, or the design, with fields written and not saved: asked first.
    const a = e.target instanceof Element ? e.target.closest('a[href^="#"]') : null;
    if (!a || !$("wfMain") || a.classList.contains("wfSkip")) return;
    const leaves = state.job && (drafted() || state.comment.trim()), design = $("wfDesign") && window.GraticulaWorkflowDesign?.dirty() && !a.getAttribute("href").startsWith("#design");
    if (!leaves && !design) return;
    e.preventDefault();
    ask("Leave what you wrote?", [design ? "The design has changes that are not saved." : "The job has fields or a comment that are not saved."], "Leave it", true).then(yes => { if (!yes) return; state.drafts = {}; state.comment = ""; if (design) window.GraticulaWorkflowDesign.forget(); location.hash = a.getAttribute("href") === "#" ? "" : a.getAttribute("href"); });
  });

  window.GraticulaWorkflowPage = { $, ITEM_ID, HERE, state, el, add, theirs, tl, said, say, went, reason, heard, api, dialog, closes, wrong, well, field, check, select, picker, groups, ask, diagram, keep, whom, property, shortly, KIND, PRIORITY, IS, clock,
    reload: async () => { state.about = await api(HERE); $("wfTitle").textContent = state.about.item.title; } };
  document.addEventListener("DOMContentLoaded", open);
})();
