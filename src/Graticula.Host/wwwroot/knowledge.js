/*
  Studio's knowledge graph page — ADR-388 §5.6: a chart of entities and what ties them, tables and a map of them by type, and
  questions. The types of a graph and the loading of data are knowledge-types.js, over the same helpers.
*/
(function () {
  "use strict";

  const K = window.GraticulaKnowledge;
  const $ = id => document.getElementById(id);
  const ITEM_ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const HERE = `/content/knowledge/${encodeURIComponent(ITEM_ID)}`;
  const MOST = 500, PAGE = 100;

  const state = {
    me: null, out: false, about: null, g: null,
    chart: { nodes: new Map(), entities: new Map(), links: new Map(), way: new Set(), on: null, x: 0, y: 0, k: 1, saved: "" },
    list: { type: "", text: "", order: "", down: false, rows: [], more: false, map: false, asked: 0 }, ask: { text: "", got: null },
  };
  const { hasToken, el, add, apart, tl, say, went, reason, heard, exchangeSession, api, locale, clock, day, number, keep, size, dialog, closes, wrong, well, field, select, mapIn, sweep, geo, ink, fit, placer, ask } = window.GraticulaPageKit(state, { signIn: "/studio/knowledge" });

  // ------------------------------------------------------------------------------------------------- what things are called

  const INK = ["--c1", "--c2", "--c3", "--c4", "--c5", "--c6", "--c7", "--c8"];
  const colour = type => { const i = state.g.entityTypes.findIndex(t => t.name === type); return i < 0 ? "--c8" : INK[i % INK.length]; };
  const typeLabel = type => K.typeOf(state.g, type)?.label || type;
  const tieLabel = type => K.relationOf(state.g, type)?.label || type;
  const letter = type => [...typeLabel(type)][0]?.toLocaleUpperCase(locale()) || "?";
  const named = e => K.titleOf(state.g, e) || tl("{0} without a name", typeLabel(e.type));
  const dot = type => el("span.kgDot", { style: `--kg: var(${colour(type)})`, "aria-hidden": "true", translate: "no" }, letter(type));
  const kind = type => el("span.kgKind", { translate: "no" }, dot(type), el("bdi", {}, typeLabel(type)));
  const decimals = v => new Intl.NumberFormat(locale(), { maximumFractionDigits: 10, useGrouping: false }).format(v);

  /** A value of a property as text. */
  function text(p, v) {
    if (v === null || v === undefined || v === "") return "";
    if (p.type === "yesno") return tl(v === true ? "Yes" : "No");
    if (p.type === "date") return /^\d{4}-\d\d-\d\d$/.test(v) ? day(v) : String(v);
    if (p.type === "datetime") return Number.isFinite(Date.parse(v)) ? clock(Date.parse(v)) : String(v);
    if (["integer", "number"].includes(p.type)) return typeof v === "number" ? decimals(v) : String(v);
    if (p.type === "place") return v.type === "Point" ? `${decimals(+v.coordinates[1].toFixed(6))}, ${decimals(+v.coordinates[0].toFixed(6))}` : tl(/Line/.test(v.type) ? "A line" : /Point/.test(v.type) ? "Several points" : "An area");
    return typeof v === "object" ? JSON.stringify(v) : String(v);
  }
  const shown = (p, v) => (p.type === "link" && /^https?:\/\//i.test(v || "") ? el("a", { href: v, target: "_blank", rel: "noopener noreferrer", translate: "no", dir: "ltr" }, v) : el(["date", "datetime"].includes(p.type) ? "span.kgWhen" : "span", { translate: "no", dir: ["place", "integer", "number"].includes(p.type) ? "ltr" : "auto" }, text(p, v)));
  const values = (properties, of) => {
    const rows = properties.filter(p => text(p, of[p.name]) !== "");
    return rows.length ? el("dl.kgValues", {}, rows.map(p => [el("dt", { translate: "no", dir: "auto" }, p.label), el("dd", {}, shown(p, of[p.name]))])) : el("p.wfHint", {}, "Nothing is written about it.");
  };

  // ------------------------------------------------------------------------------------------------- the server

  const post = (path, json) => api(HERE + path, { json });
  const edit = json => post("/edits", json);
  async function recount() { const got = await api(HERE); state.about.entities = got.entities; state.about.relationships = got.relationships; }
  const total = of => Object.values(of || {}).reduce((s, n) => s + n, 0);

  /**
   * Changes the item's own content over what is there now, so that what somebody else saved meanwhile stays; `change` gets the
   * graph as it is and changes it.
   */
  async function saveGraph(change) {
    const now = await api(HERE), g = K.read(now.graph);
    change(g);
    const item = await api(`/sharing/rest/content/items/${ITEM_ID}?f=json`);
    await api(`/sharing/rest/content/users/${encodeURIComponent(item.owner)}/items/${ITEM_ID}/update`, { form: { text: JSON.stringify(K.written(g)) } });
    state.g = g;
    state.about.graph = K.written(g);
  }

  // ------------------------------------------------------------------------------------------------- the chart: what is on it

  const chart = state.chart;
  const nodes = () => [...chart.nodes.values()];
  const links = () => [...chart.links.values()];

  /** Puts entities on the chart, with every relationship between those on it; what is there already stays where it is. */
  function put(entities, how) { const turn = puts.then(() => puttingOn(entities, how)); puts = turn.catch(() => {}); return turn; }
  let puts = Promise.resolve();
  async function puttingOn(entities, { free = false, at = null } = {}) {
    const fresh = entities.filter(e => !chart.nodes.has(e.id));
    const room = MOST - chart.nodes.size, taken = fresh.slice(0, Math.max(0, room)), ids = [...chart.nodes.keys(), ...taken.map(e => e.id)];
    if (ids.length) {
      // Nothing is on the chart before all of it is known: the chart may be drawn while the server answers.
      const got = await post("/find", { ids }), found = new Map(got.entities.map(e => [e.id, e]));
      for (const id of [...chart.nodes.keys()]) if (!found.has(id)) lose(id); else chart.entities.set(id, found.get(id));
      for (const { id } of taken) if (found.has(id)) { chart.nodes.set(id, { id, ...(at && at.get(id)) }); chart.entities.set(id, found.get(id)); }
      chart.links = new Map(got.relationships.filter(r => chart.nodes.has(r.from) && chart.nodes.has(r.to)).map(r => [r.id, r]));
    }
    K.arrange(nodes(), links(), { free });
    if (taken.length < fresh.length) say(tl("A chart holds {0} entities. {1} were not put on it.", number(MOST), number(fresh.length - taken.length)), true);
    return taken.length;
  }
  function lose(id) {
    chart.nodes.delete(id); chart.entities.delete(id);
    for (const l of links()) if (l.from === id || l.to === id) chart.links.delete(l.id);
    if (chart.on === id || (chart.on && !chart.nodes.has(chart.on) && !chart.links.has(chart.on))) chart.on = null;
  }
  function clear() { chart.nodes.clear(); chart.entities.clear(); chart.links.clear(); chart.way.clear(); chart.on = null; chart.saved = ""; say(""); }

  /** Something to begin with: what has the most ties, and what it is tied to. */
  async function begin() {
    if (!total(state.about.entities)) return;
    // As many as can be told apart in the room there is.
    const some = innerWidth < 700 ? 10 : innerWidth < 1100 ? 16 : 25;
    let first = null;
    if (total(state.about.relationships) && total(state.about.relationships) <= 200000) {
      const got = await post("/query", { query: "MATCH (a)-[r]-() RETURN a, count(r) AS n ORDER BY n DESC LIMIT 1", limit: 1 }).catch(() => null);
      if (got && got.rows.length) first = got.rows[0][0];
    }
    if (!first) { const got = await api(`${HERE}/entities?take=${Math.min(12, some)}`); await put(got.entities, { free: true }); return; }
    const near = await post("/neighbours", { ids: [first.id], take: some });
    await put(near.entities, { free: true });
  }

  // ------------------------------------------------------------------------------------------------- the chart: how it is drawn

  const SVG = "http://www.w3.org/2000/svg";
  const svg = (name, attrs, ...kids) => { const e = document.createElementNS(SVG, name); for (const [k, v] of Object.entries(attrs)) if (v !== null && v !== undefined && v !== false) e.setAttribute(k, v); e.append(...kids.flat().filter(Boolean)); return e; };
  const short = (s, n) => ([...s].length > n ? [...s].slice(0, n - 1).join("") + "…" : s);

  function drawPicture() {
    const target = $("kgChart");
    if (!target) return;
    const all = nodes(), said = all.length < 120 && chart.links.size <= 160;
    const words = tl("A chart of {0} entities and {1} relationships. The lists beside it say the same.", number(all.length), number(chart.links.size));
    const pic = svg("svg", { role: "img", "aria-label": words, translate: "no", direction: "ltr" },
      svg("defs", {}, ["", "near"].map(c => svg("marker", { id: `kgArrow${c}`, viewBox: "0 0 10 10", refX: 9, refY: 5, markerWidth: c ? 13 : 10, markerHeight: c ? 13 : 10, markerUnits: "userSpaceOnUse", orient: "auto" }, svg("path", { d: "M0 0L10 5L0 10z", class: `kgTip ${c}` })))),
      svg("g", { id: "kgWorld" },
        K.lines(all, links()).map(l => svg("g", { class: "kgLink", "data-id": l.link.id, "data-on": chart.on === l.link.id, "data-way": chart.way.has(l.link.id) },
          svg("path", { d: l.path, class: "kgHit" }), svg("path", { d: l.path, "marker-end": `url(#kgArrow${chart.way.has(l.link.id) || chart.on === l.link.id ? "near" : ""})` }),
          said ? svg("text", { "data-room": l.length ?? 80, x: l.x, y: l.y - 4, transform: l.angle ? `rotate(${l.angle} ${l.x} ${l.y})` : null }, short(tieLabel(l.link.type), 18)) : null)),
        all.map(n => {
          const e = chart.entities.get(n.id);
          return svg("g", { class: "kgNode", "data-id": n.id, "data-on": chart.on === n.id, transform: `translate(${n.x} ${n.y})` },
            svg("g", { class: "kgBody" }, svg("circle", { r: 25, class: "kgRing" }), svg("circle", { r: 20, style: `fill: var(${colour(e.type)})` }), svg("text", { y: 5, class: "kgLetter" }, letter(e.type))), svg("text", { y: 36, class: "kgCalled" }, short(named(e), 24)), svg("title", {}, `${named(e)} — ${typeLabel(e.type)}`));
        })));
    target.replaceChildren(pic);
    if (!all.length) target.append(blank());
    zoomed = 0;
    hands(pic);
    moved();
  }
  /** What an empty chart says, with the way on for whoever can do something about it. */
  function blank() {
    const some = total(state.about.entities) > 0, edits = state.about.edits, types = state.g.entityTypes.length > 0;
    return el("div.kgBlank", {}, el("p", {}, some ? "The chart is empty. Find an entity to put on it." : "There is nothing in the graph yet."),
      !some && edits ? el("p.wfRow", {}, types ? [el("button.primary", { type: "button", id: "kgBlankLoad", onclick: () => window.GraticulaKnowledgeTypes.load() }, "Load data…"), el("button", { type: "button", id: "kgBlankNew", onclick: () => creating() }, "New entity…")] : el("button.primary", { type: "button", id: "kgBlankTypes", onclick: () => { location.hash = "#types"; } }, "Make the types")) : null);
  }
  let zoomed = 0;
  /** Where the chart is looked at from. Names, letters and lines keep the size they are read and hit at when the chart is small. */
  function moved() {
    const world = $("kgWorld");
    if (!world) return;
    world.setAttribute("transform", `translate(${chart.x} ${chart.y}) scale(${chart.k})`);
    if (Math.abs(zoomed - chart.k) < .001) return;
    zoomed = chart.k;
    world.style.setProperty("--larger", Math.max(1, 1 / chart.k).toFixed(3));
    write(world);
  }
  /** Which names there is room for: of the chosen one first, then of who has the most ties. */
  function write(world) {
    const larger = Math.max(1, 1 / chart.k), ties = new Map();
    for (const l of links()) for (const id of [l.from, l.to]) ties.set(id, (ties.get(id) || 0) + 1);
    const rank = id => (id === chart.on ? 1e6 : ties.get(id) || 0);
    const names = [...world.querySelectorAll(".kgNode")].map(g => ({ g, id: g.dataset.id, t: g.querySelector(".kgCalled") })).filter(({ id }) => chart.nodes.has(id));
    // 25 points of the screen across at least, so that it can be pressed; less where two would cover one another.
    const size = K.roomy(nodes(), Math.max(20, 12.5 / chart.k), Math.min(12, 4 / chart.k));
    for (const { g, id } of names) {
      const r = size.get(id);
      g.style.setProperty("--body", (r / 20).toFixed(3));
      g.classList.toggle("small", r * chart.k < 8);
    }
    // The middle of a name is under its circle, where the style sheet puts it.
    const boxes = names.map(({ id, t }) => { const n = chart.nodes.get(id); return { id, x: n.x, y: n.y + 16 + size.get(id) + (larger - 1) * 14 - 4 * larger, width: ([...t.textContent].length * 6.6 + 6) * larger, height: 15 * larger }; }).sort((a, b) => rank(b.id) - rank(a.id));
    const room = K.legible(boxes, nodes().map(n => ({ id: n.id, x: n.x, y: n.y, r: size.get(n.id) }))), written = boxes.filter(b => room.has(b.id));
    for (const { id, t } of names) t.classList.toggle("quiet", !room.has(id));
    for (const t of world.querySelectorAll(".kgLink text")) {
      const long = [...t.textContent].length * 5.8, x = Number(t.getAttribute("x")), y = Number(t.getAttribute("y")), turn = Number(/rotate\(([-\d.]+)/.exec(t.getAttribute("transform") || "")?.[1] || 0) * Math.PI / 180;
      const stands = [-.5, -.25, 0, .25, .5].some(s => { const px = x + Math.cos(turn) * long * larger * s, py = y + Math.sin(turn) * long * larger * s; return written.some(b => Math.abs(b.x - px) < b.width / 2 && Math.abs(b.y - py) < b.height / 2 + 5 * larger); });
      t.classList.toggle("quiet", stands || Number(t.dataset.room) * chart.k < long);
    }
    // The chosen one's name is written whatever it stands on, so it is drawn over the others.
    const on = names.find(({ id }) => id === chart.on);
    if (on) world.append(on.g);
  }
  /** All of it in sight; `opening` leaves out what is far rather than showing all of it too small to be read. */
  function whole(opening = false) {
    const target = $("kgChart"), b = K.box(nodes());
    if (!target || !b) { chart.x = (target?.clientWidth || 0) / 2; chart.y = (target?.clientHeight || 0) / 2; chart.k = 1; moved(); return; }
    // The room around the outermost ones is in points of the screen: what is written under them does not shrink with the chart.
    const w = target.clientWidth - 90, h = target.clientHeight - 84;
    chart.k = Math.max(.05, Math.min(1.25, w / Math.max(1, b.width), h / Math.max(1, b.height)));
    chart.x = 45 + (w - b.width * chart.k) / 2 - b.x * chart.k; chart.y = 32 + (h - b.height * chart.k) / 2 - b.y * chart.k;
    if (opening && chart.k < .4) {
      const tied = id => links().filter(l => l.from === id || l.to === id).length, at = chart.nodes.get(chart.on) || nodes().map(n => [n, tied(n.id)]).sort((a, c) => c[1] - a[1])[0][0];
      chart.k = .4; chart.x = target.clientWidth / 2 - at.x * .4; chart.y = target.clientHeight / 2 - at.y * .4;
    }
    moved();
  }
  function zoom(by, px, py) {
    const target = $("kgChart"), x = px ?? target.clientWidth / 2, y = py ?? target.clientHeight / 2, k = Math.min(4, Math.max(.05, chart.k * by));
    chart.x = x - (x - chart.x) * k / chart.k; chart.y = y - (y - chart.y) * k / chart.k; chart.k = k;
    moved();
  }
  const inSight = n => { const t = $("kgChart"), x = chart.x + n.x * chart.k, y = chart.y + n.y * chart.k; return !!t && x > 0 && y > 0 && x < t.clientWidth && y < t.clientHeight; };
  /** Brings something of the chart into sight, moving no more than it takes. */
  function seen(id) {
    const n = chart.nodes.get(id), target = $("kgChart");
    if (!n || !target) return;
    const x = chart.x + n.x * chart.k, y = chart.y + n.y * chart.k, w = target.clientWidth, h = target.clientHeight;
    if (x < 40) chart.x += 40 - x; else if (x > w - 40) chart.x -= x - w + 40;
    if (y < 30) chart.y += 30 - y; else if (y > h - 44) chart.y -= y - h + 44;
    moved();
  }
  // The picture is drawn again between the two presses of a double one, so what was pressed last is kept beside it.
  let pressed = { id: null, at: 0 }, inHand = false, wheeled = 0;
  document.addEventListener("pointerdown", e => { inHand = !!(e.target.closest && e.target.closest("#kgChart")); });
  /** The chart under the hand: it is drawn along, an entity is moved, a second finger makes it larger. */
  function hands(pic) {
    const down = new Map();
    let held = null, went = false, apartWas = 0;
    const spot = e => { const r = pic.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    // A name that is written only while the pointer is on its circle is drawn over the others then.
    pic.addEventListener("pointerover", e => { const g = !down.size && e.pointerType === "mouse" && e.target.closest(".kgNode"); if (g && g !== g.parentNode.lastElementChild) g.parentNode.append(g); });
    pic.addEventListener("pointerdown", e => {
      if (e.button) return;
      down.set(e.pointerId, spot(e));
      const g = e.target.closest("[data-id]");
      if (down.size === 1) { held = g ? g.dataset.id : null; went = false; } else { held = null; went = true; }
      pic.setPointerCapture(e.pointerId);
    });
    pic.addEventListener("pointermove", e => {
      const was = down.get(e.pointerId);
      if (!was) return;
      const [x, y] = spot(e), dx = x - was[0], dy = y - was[1];
      if (!went && Math.hypot(dx, dy) < 4) return;
      went = true;
      down.set(e.pointerId, [x, y]);
      pic.classList.add("dragging");
      if (down.size === 2) {
        const [a, b] = [...down.values()], d = Math.hypot(a[0] - b[0], a[1] - b[1]);
        if (apartWas) zoom(d / apartWas, (a[0] + b[0]) / 2, (a[1] + b[1]) / 2);
        apartWas = d;
        return;
      }
      const n = held && chart.nodes.get(held);
      if (n) { n.x += dx / chart.k; n.y += dy / chart.k; redrawAround(n); } else { chart.x += dx; chart.y += dy; moved(); }
    });
    const up = e => {
      if (!down.delete(e.pointerId)) return;
      apartWas = 0;
      if (down.size) return;
      pic.classList.remove("dragging");
      if (!went && e.type === "pointerup") {
        const again = held && pressed.id === held && e.timeStamp - pressed.at < 450 && chart.nodes.has(held);
        pressed = again ? { id: null, at: 0 } : { id: held, at: e.timeStamp };
        if (again) grow([held]); else choose(held);
      }
      held = null;
    };
    pic.addEventListener("pointerup", up);
    pic.addEventListener("pointercancel", up);
    pic.addEventListener("wheel", e => {
      // The page under the chart is scrolled past it, until the chart is what somebody is at.
      if (!e.ctrlKey && !inHand) {
        const tip = $("kgWheel");
        if (tip) { tip.hidden = false; clearTimeout(wheeled); wheeled = setTimeout(() => { tip.hidden = true; }, 1600); }
        return;
      }
      e.preventDefault(); zoom(Math.exp(-Math.max(-60, Math.min(60, e.deltaY)) * .006), ...spot(e));
    }, { passive: false });
  }
  /** An entity that is being moved, and the lines to it, without drawing the rest again. */
  function redrawAround(n) {
    const world = $("kgWorld");
    world.querySelector(`.kgNode[data-id="${n.id}"]`)?.setAttribute("transform", `translate(${n.x} ${n.y})`);
    for (const l of K.lines(nodes(), links())) {
      if (l.link.from !== n.id && l.link.to !== n.id) continue;
      const g = world.querySelector(`.kgLink[data-id="${l.link.id}"]`);
      if (!g) continue;
      for (const p of g.querySelectorAll("path")) p.setAttribute("d", l.path);
      const t = g.querySelector("text");
      if (t) { t.setAttribute("x", l.x); t.setAttribute("y", l.y - 4); t.setAttribute("transform", `rotate(${l.angle} ${l.x} ${l.y})`); }
    }
  }

  // ------------------------------------------------------------------------------------------------- the chart: the page around it

  /** A field that finds entities by their words, and a list of what it found: `{ box, input }`. */
  function finder(id, label, pick, { type = null, hint = null, clear: empties = false } = {}) {
    const input = el("input", { type: "search", autocomplete: "off", spellcheck: "false", dir: "auto" }), rows = el("ul.kgList", { id: `${id}Found` }), says = el("p.wfHint", { role: "status", id: `${id}Says` });
    let asked = 0, wait = 0;
    const look = async () => {
      const mine = ++asked, words = input.value.trim();
      if (!words) { rows.replaceChildren(); says.textContent = ""; return; }
      try {
        const got = await api(`${HERE}/entities?${new URLSearchParams({ text: words, take: 20, ...(type ? { type } : {}) })}`);
        if (mine !== asked) return;
        rows.replaceChildren(...got.entities.map(e => el("li", {}, el("button", { type: "button", id: `${id}_${e.id}`, onclick: () => { if (empties) { input.value = ""; look(); } pick(e); } }, dot(e.type), el("span.kgName", { translate: "no", dir: "auto" }, named(e)), el("span.wfHint", { translate: "no" }, el("bdi", {}, typeLabel(e.type)))))));
        says.textContent = got.entities.length ? (got.more ? tl("The first {0}. Write more of the name to find others.", number(got.entities.length)) : "") : tl("Nothing in the graph has “{0}”.", words);
      } catch (e) { if (mine === asked) says.textContent = reason(e); }
    };
    input.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    input.addEventListener("keydown", e => { if (e.key !== "Enter" || e.isComposing) return; e.preventDefault(); e.stopPropagation(); clearTimeout(wait); look().then(() => { if (rows.children.length === 1) rows.querySelector("button").click(); }); });
    return { box: el("div", {}, field(id, label, input, hint), says, rows), input };
  }

  function drawExplore() {
    const main = $("wfMain");
    if (!$("kgChart")) {
      const f = finder("kgFindText", "Find an entity", async e => { await adding([e], e.id); $("kgOneHead")?.focus({ preventScroll: true }); });
      main.replaceChildren(el("div.kgExplore", {},
        el("section.kgFind", { "aria-label": "Find an entity" }, f.box, el("div", { id: "kgOn" })),
        el("section.kgBox", { "aria-label": "Chart" }, el("div.kgTools", { id: "kgTools" }), el("div.kgStage", {}, el("div", { id: "kgChart", tabindex: -1 }), el("p.kgWheel", { id: "kgWheel", hidden: true, "aria-hidden": "true" }, "Click the chart, or hold Ctrl, to zoom with the wheel.")), el("div", { id: "kgChosen" }), el("div.kgLegend", { id: "kgLegend" })),
        el("section.kgOne", { id: "kgOne", "aria-label": "What is chosen" })));
    }
    drawTools(); drawPicture(); drawOn(); drawOne();
  }
  const redraw = () => { if ($("kgChart")) keep(() => { drawTools(); drawPicture(); drawOn(); drawOne(); }, "kgOneHead"); };

  function drawTools() {
    const tools = $("kgTools"), some = chart.nodes.size > 0, charts = state.g.charts;
    tools.hidden = !some && !total(state.about.entities);
    const button = (id, words, act, attrs = {}) => el("button", { type: "button", id, onclick: act, disabled: !some, ...attrs }, words);
    const pick = charts.length ? select([["", "Saved charts", false], ...charts.map(c => [c.id, c.name, true])], chart.saved, openChart) : null;
    if (pick) { pick.id = "kgCharts"; pick.setAttribute("aria-label", "Saved charts"); }
    tools.replaceChildren();
    add(tools, button("kgIn", "+", () => zoom(1.25), { class: "kgZoom", "aria-label": "Larger" }), button("kgOut", "−", () => zoom(.8), { class: "kgZoom", "aria-label": "Smaller" }), button("kgFit", "Show all", () => whole()),
      button("kgArrange", "Arrange", () => { const back = asItWas(); K.arrange(nodes(), links(), { free: true }); drawPicture(); whole(); say("The chart is arranged.", false, back("kgArrange")); }),
      button("kgClear", "Empty the chart", () => { const back = asItWas(); clear(); history.replaceState(null, "", location.pathname + location.search); redraw(); say("The chart is empty.", false, back("kgClear")); $("kgFindText").focus(); }), pick,
      state.about.edits ? button("kgSave", "Save the chart…", saveChart) : null, state.about.edits && chart.saved ? el("button", { type: "button", id: "kgForget", onclick: forgetChart }, "Remove the saved chart…") : null);
    const types = new Map();
    for (const e of chart.entities.values()) types.set(e.type, (types.get(e.type) || 0) + 1);
    $("kgLegend").replaceChildren(...[...types].map(([t, n]) => el("span.kgKind", { translate: "no" }, dot(t), el("span", {}, el("bdi", {}, typeLabel(t)), ` (${number(n)})`))));
  }

  /** The chart as it is now, and a button that brings it back: `asItWas()("the button to go back to")`. */
  function asItWas() {
    const all = nodes().map(n => ({ id: n.id, x: n.x, y: n.y })), { on, saved, x, y, k } = chart, way = new Set(chart.way);
    return id => el("button", { type: "button", id: "kgUndo", onclick: async () => {
      try {
        clear();
        await put(all, { at: new Map(all.map(n => [n.id, n])) });
        Object.assign(chart, { on: chart.nodes.has(on) || chart.links.has(on) ? on : null, saved, way, x, y, k });
        redraw();
        ($(id) || $("kgFindText")).focus();
        heard(tl("The chart is as it was."));
      } catch (e) { went(null, e); }
    } }, "Undo");
  }

  /** What is on the chart, in words: the way to it for whoever does not see or point at the picture. */
  function drawOn() {
    const all = nodes().map(n => chart.entities.get(n.id)).sort((a, b) => typeLabel(a.type).localeCompare(typeLabel(b.type)) || named(a).localeCompare(named(b), locale(), { numeric: true }));
    $("kgOn").replaceChildren();
    if (all.length) add($("kgOn"), el("h2", {}, `${tl("On the chart")} (${number(all.length)})`),
      el("ul.kgList", {}, all.map(e => el("li", {}, el("button", { type: "button", id: `kgOn_${e.id}`, "aria-current": chart.on === e.id ? "true" : null, onclick: () => { choose(e.id); seen(e.id); $("kgOneHead")?.focus({ preventScroll: true }); $("kgOneHead")?.scrollIntoView({ block: "nearest" }); } }, dot(e.type), el("span.kgName", { translate: "no", dir: "auto" }, named(e)), el("span.vh", { translate: "no" }, `, ${typeLabel(e.type)}`))))));
  }

  /** Puts entities on the chart as somebody asked for it, and says how many came. */
  async function adding(entities, on = null, free = false) {
    try {
      const blank = !chart.nodes.size, n = await put(entities, { free: free || blank });
      if (on && chart.nodes.has(on)) chart.on = on;
      redraw();
      if (blank || n > 1) whole(); else if (on) seen(on);
      heard(n ? tl("Put on the chart: {0}.", number(n)) : tl("It is on the chart already."));
      if (on) near(on);
    } catch (e) { went(null, e); }
  }
  /** What is one relationship away, put on the chart. */
  async function grow(ids, type = null) {
    try {
      const room = MOST - chart.nodes.size;
      if (room <= 0) { say(tl("A chart holds {0} entities. Take some off to put others on it.", number(MOST)), true); return; }
      const got = await post("/neighbours", { ids, take: Math.min(300, room), without: [...chart.nodes.keys()], ...(type ? { type } : {}) });
      await adding(got.entities);
      if (ids.length === 1 && chart.on === ids[0]) near(ids[0]);
    } catch (e) { went(null, e); }
  }

  function choose(id) {
    if (chart.on === id) return;
    chart.on = id;
    redraw();
    const e = id && chart.entities.get(id), l = id && chart.links.get(id);
    history.replaceState(null, "", e ? `#entity=${id}` : location.pathname + location.search);
    if (e) { heard(`${named(e)}, ${typeLabel(e.type)}`); near(id); } else if (l) heard(tieLabel(l.type));
  }

  // ------------------------------------------------------------------------------------------------- what is chosen

  let around = { id: null, got: null };
  /** What an entity is tied to, on the chart or not. */
  async function near(id) {
    try {
      const got = await post("/neighbours", { ids: [id], take: 200 });
      // Of what has many ties, the first ones may all be of one type: each type gives some.
      if (got.more) {
        const some = await Promise.all([...new Set(got.ties.map(t => t.type))].map(type => post("/neighbours", { ids: [id], take: 24, type })));
        for (const s of some) { for (const e of s.entities) if (!got.entities.some(x => x.id === e.id)) got.entities.push(e); for (const r of s.relationships) if (!got.relationships.some(x => x.id === r.id)) got.relationships.push(r); }
      }
      if (chart.on !== id) return;
      around = { id, got };
      if ($("kgOne")) keep(drawOne, "kgOneHead");
    } catch { /* what is on the chart is shown without it */ }
  }

  function drawOne() {
    const box = $("kgOne"), e = chart.entities.get(chart.on), l = chart.links.get(chart.on);
    box.replaceChildren();
    // Where what is chosen is told below the chart and out of sight, a line under it says so.
    $("kgChosen").replaceChildren(...(e || l ? [el("button", { type: "button", id: "kgToOne", translate: "no", onclick: () => { $("kgOneHead").focus({ preventScroll: true }); $("kgOne").scrollIntoView({ block: "start" }); } }, e ? dot(e.type) : null, el("bdi.kgName", {}, e ? named(e) : tieLabel(l.type)), el("span", {}, tl("Details")))] : []));
    if (!e && !l) { add(box, el("p.wfHint", {}, chart.nodes.size ? "Choose an entity or a relationship on the chart to see what is written about it. Twice on an entity puts what it is tied to on the chart." : "What is chosen on the chart is shown here.")); return; }
    if (l) {
      const type = K.relationOf(state.g, l.type), end = id => { const x = chart.entities.get(id); return el("button.wfLink", { type: "button", id: `kgEnd_${id}`, translate: "no", dir: "auto", onclick: () => { choose(id); seen(id); $("kgOneHead").focus({ preventScroll: true }); } }, named(x)); };
      add(box, el("p.wfHint", {}, "Relationship"), el("h2", { id: "kgOneHead", tabindex: -1, translate: "no", dir: "auto" }, tieLabel(l.type)),
        el("dl.kgValues", {}, el("dt", {}, "It begins at"), el("dd", {}, end(l.from)), el("dt", {}, "It ends at"), el("dd", {}, end(l.to))), type?.properties.length ? [el("h3", {}, "Properties"), values(type.properties, l.properties)] : null,
        state.about.edits ? el("div.kgActs", {}, type?.properties.length ? el("button", { type: "button", id: "kgEdit", onclick: () => editing(l, true) }, "Edit…") : null, el("button.wfRemove", { type: "button", id: "kgDelete", onclick: () => removing(l, true) }, "Delete…")) : null);
      return;
    }
    const type = K.typeOf(state.g, e.type), got = around.id === e.id ? around.got : null;
    add(box, kind(e.type), el("h2", { id: "kgOneHead", tabindex: -1, translate: "no", dir: "auto" }, named(e)), values(type?.properties || [], e.properties));
    add(box, el("div.kgActs", {}, state.about.edits ? [el("button", { type: "button", id: "kgEdit", onclick: () => editing(e) }, "Edit…"), el("button", { type: "button", id: "kgRelate", onclick: () => relating(e) }, "Relate it to…")] : null,
      el("button", { type: "button", id: "kgWay", onclick: () => wayTo(e) }, "Find the way to…"), el("button", { type: "button", id: "kgOff", onclick: () => { lose(e.id); redraw(); history.replaceState(null, "", location.pathname + location.search); heard(tl("It is off the chart.")); $("kgFindText").focus(); } }, "Take off the chart"),
      state.about.edits ? el("button.wfRemove", { type: "button", id: "kgDelete", onclick: () => removing(e) }, "Delete…") : null));
    add(box, el("h3", { id: "kgTies" }, "Tied to"));
    if (!got) { add(box, el("p.wfHint", {}, "Loading…")); return; }
    if (!got.relationships.length) { add(box, el("p.wfHint", {}, "Nothing yet.")); return; }
    const others = new Map(got.entities.map(x => [x.id, x])), groups = new Map(got.ties.map(t => [`${t.out ? ">" : "<"}${t.type}`, { ...t, all: [] }]));
    for (const r of got.relationships) groups.get(`${r.from === e.id ? ">" : "<"}${r.type}`)?.all.push([r, others.get(r.from === e.id ? r.to : r.from)]);
    // What is left is counted by relationships: those between two that are on the chart are on it too.
    const drawn = (type, out) => links().filter(x => (out !== false && x.from === e.id || out !== true && x.to === e.id && x.from !== e.id) && (!type || x.type === type)).length;
    const room = MOST - chart.nodes.size, left = got.ties.reduce((s, t) => s + t.count, 0) - drawn(null);
    const off = got.more ? left : got.entities.filter(x => !chart.nodes.has(x.id)).length;
    if (off > 0) add(box, room > 0 ? el("p", {}, el("button", { type: "button", id: "kgGrow", onclick: () => grow([e.id]) }, tl("Put {0} more on the chart", number(Math.min(off, 300, room))))) : el("p.wfHint", {}, tl("A chart holds {0} entities. Take some off to put others on it.", number(MOST))));
    for (const { type: t, out, count, all } of groups.values()) {
      const more = count - drawn(t, out), label = out ? apart(tieLabel(t)) : tl("{0}, to this one", apart(tieLabel(t)));
      add(box, el("section.kgTie", {}, el("h4", { translate: "no" }, label, ` (${number(count)})`),
        el("ul.kgList", {}, all.filter(([, x]) => x).slice(0, 12).map(([r, x]) => el("li", {},
          el("button", { type: "button", id: `kgTo_${r.id}`, onclick: async () => { if (chart.nodes.has(x.id)) { choose(x.id); seen(x.id); } else await adding([x], x.id); toOne(); } }, dot(x.type), el("span.kgName", { translate: "no", dir: "auto" }, named(x)), chart.nodes.has(x.id) ? null : el("span.wfHint", {}, "Not on the chart")),
          el("button.kgTieOpen", { type: "button", id: `kgTie_${r.id}`, title: tl("The relationship itself"), "aria-label": tl("The relationship {0}, {1} to {2}", tieLabel(t), named(out ? e : x), named(out ? x : e)), onclick: () => tie(r, x) }, icon())))),
        count > 12 ? el("p.kgMoreTies", {}, el("span.wfHint", {}, tl("{0} of {1} are listed.", number(Math.min(12, all.length)), number(count))), more > 0 && room > 0 ? el("button.wfLink", { type: "button", id: `kgAll_${out ? "o" : "i"}_${t.replace(/\W/g, "_")}`, onclick: () => grow([e.id], t) }, tl("Put {0} more on the chart", number(Math.min(more, 300, room)))) : null) : null));
    }
  }
  const icon = () => { const s = svg("svg", { viewBox: "0 0 20 20", width: 18, height: 18, "aria-hidden": "true", focusable: "false" }); s.innerHTML = '<g fill="none" stroke="currentColor" stroke-width="1.6"><circle cx="4.5" cy="10" r="2.6"/><circle cx="15.5" cy="10" r="2.6"/><path d="M7.1 10h5.8"/></g>'; return s; };
  const toOne = () => { const h = $("kgOneHead"); if (h) { h.focus({ preventScroll: true }); h.scrollIntoView({ block: "nearest" }); } };
  /** A relationship chosen from a list rather than on the picture: both its ends are put on the chart first. */
  async function tie(r, ...ends) {
    try {
      const missing = ends.filter(x => !chart.nodes.has(x.id));
      if (missing.length) { const blank = !chart.nodes.size; await put(missing); redraw(); if (blank) whole(true); }
      if (!chart.links.has(r.id)) return;
      choose(r.id); seen(r.from); seen(r.to); toOne();
    } catch (x) { went(null, x); }
  }

  // ------------------------------------------------------------------------------------------------- changing

  /** A field for a property: `{ box, read, show }`. `read` gives undefined when it said that something is wrong. */
  function writes(p, value, at) {
    const id = `kgV_${at}`, label = `${p.label}${p.required ? ` (${tl("Required")})` : ""}`;
    const made = input => { const box = field(id, label, input); box.querySelector("label").setAttribute("translate", "no"); if (p.type === "long") box.classList.add("whole"); return box; };
    if (p.type === "place") {
      const kept = value ? { type: value.type, coordinates: value.coordinates } : null, where = placer(id, kept);
      where.box.querySelector("legend").textContent = p.label; where.box.querySelector("legend").setAttribute("translate", "no");
      return { box: where.box, whole: true, show: where.show, changed: where.changed, raw: () => { const v = where.read(); return v || null; }, read: () => { const v = where.read(); return v === undefined ? undefined : v; }, focus: () => $(`${id}X`) };
    }
    let input;
    if (p.type === "yesno") input = select([["", "—", true], ["true", tl("Yes"), true], ["false", tl("No"), true]], value === undefined || value === null ? "" : String(value));
    else if (p.type === "choice" && p.options.length) input = select([["", "—", true], ...p.options.map(o => [o, o, true]), ...(value && !p.options.includes(value) ? [[value, value, true]] : [])], value || "");
    else if (p.type === "long") input = el("textarea", { rows: 4, dir: "auto", value: value ?? "" });
    else if (p.type === "date") input = el("input", { type: "date", value: value ?? "" });
    else if (p.type === "datetime") input = el("input", { type: "datetime-local", value: value ? here(value) : "" });
    else input = el("input", { type: p.type === "link" ? "url" : "text", inputmode: ["integer", "number"].includes(p.type) ? (p.type === "integer" ? "numeric" : "decimal") : null, autocomplete: "off", dir: ["integer", "number", "link"].includes(p.type) ? "ltr" : "auto", value: value ?? "" });
    const was = input.value;
    return { box: made(input), changed: () => input.value !== was, raw: () => input.value.trim() || null, focus: () => input, read: () => {
      const v = input.value.trim();
      if (!v) { if (p.required) { wrong(input, "This has to be filled in."); return undefined; } return null; }
      if (["integer", "number"].includes(p.type)) { const n = v.replace(",", "."); if (!(p.type === "integer" ? /^[-+]?\d+$/ : /^[-+]?(\d+\.?\d*|\.\d+)$/).test(n)) { wrong(input, p.type === "integer" ? "This is a whole number." : "This is a number."); return undefined; } return Number(n); }
      if (p.type === "link" && !/^https?:\/\/\S+$/i.test(v)) { wrong(input, "An address begins with https://"); return undefined; }
      return p.type === "yesno" ? v === "true" : p.type === "datetime" ? new Date(v).toISOString().replace(/\.\d+Z$/, "Z") : v;
    } };
  }
  const here = iso => { const d = new Date(iso); return Number.isFinite(+d) ? new Date(d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16) : ""; };
  /** The fields of a type: `{ box, read, show, changed, said }`. */
  function form(properties, of) {
    const all = properties.map((p, i) => ({ p, w: writes(p, of[p.name], i) }));
    return {
      box: el("div.wfPair", {}, all.map(({ w }) => { if (w.whole) w.box.style.gridColumn = "1 / -1"; return w.box; })), show: () => all.forEach(({ w }) => w.show && w.show()), changed: () => all.some(({ w }) => w.changed()),
      /** What is written, right or wrong, by property: for another form that has the same ones. */
      raw: () => Object.fromEntries(all.map(({ p, w }) => [p.name, { type: p.type, value: w.raw() }])),
      read(whole = false) { const got = {}; for (const { p, w } of all) { const v = w.read(); if (v === undefined) return undefined; if (whole ? v !== null : w.changed()) got[p.name] = v; } return got; },
      /** What the server refused, beside the field it is about. */
      said(e) { const at = all.find(({ p }) => e.message.includes(`“${p.label}”`) || e.message.includes(` ${p.label} `)); if (!at) return false; wrong(at.w.focus(), reason(e)); return true; },
    };
  }
  /** A button of a dialog that is not pressed twice while the server answers. */
  const doing = (words, act) => el("button.primary", { type: "button", onclick: async e => { const b = e.currentTarget; if (b.getAttribute("aria-disabled")) return; b.setAttribute("aria-disabled", "true"); try { await act(b.closest("dialog")); } finally { b.removeAttribute("aria-disabled"); } } }, words);

  async function changed(ids = []) {
    await recount();
    const got = await post("/find", { ids: [...new Set([...chart.nodes.keys(), ...ids])] });
    for (const e of got.entities) if (chart.nodes.has(e.id)) chart.entities.set(e.id, e);
    chart.links = new Map(got.relationships.filter(r => chart.nodes.has(r.from) && chart.nodes.has(r.to)).map(r => [r.id, r]));
    if (state.list.rows.length || location.hash.startsWith("#entities")) readList();
    return got;
  }

  function editing(of, tie = false) {
    const type = tie ? K.relationOf(state.g, of.type) : K.typeOf(state.g, of.type), f = form(type.properties, of.properties);
    const box = dialog(tie ? tieLabel(of.type) : tl("Edit “{0}”", named(of)), [f.box], [closes(), doing("Save", async box => {
      const values = f.read();
      if (!values) return;
      if (!Object.keys(values).length) { box.close(); return; }
      try { await edit({ updates: { [tie ? "relationships" : "entities"]: [{ id: of.id, version: of.version, properties: values }] } }); await changed(); box.close(); redraw(); heard(tl("Saved.")); }
      catch (e) { if (!f.said(e)) box.says(e.status === 409 ? tl("Somebody else changed it after you opened it. Close this and open it again.") : reason(e), true); }
    })], { wide: true, written: f.changed });
    f.show();
    box.querySelector(".wfDialogBody :is(input, select, textarea)")?.focus();
  }

  function creating(first = null, done = null) {
    if (!state.g.entityTypes.length) { location.hash = "#types"; say("Make a type of entity first: a graph says what its entities are."); return; }
    let f = null, wrote = false, had = {};
    // What was written before the type was changed is for the properties the other type has too.
    const place = el("div"), draw = name => {
      const properties = K.typeOf(state.g, name).properties;
      if (f) { wrote = wrote || f.changed(); had = { ...had, ...Object.fromEntries(Object.entries(f.raw()).filter(([, v]) => v.value !== null)) }; }
      f = form(properties, Object.fromEntries(properties.filter(p => had[p.name]?.type === p.type).map(p => [p.name, had[p.name].value])));
      place.replaceChildren(f.box); f.show();
    };
    const which = select(state.g.entityTypes.map(t => [t.name, t.label, true]), first || state.list.type || state.g.entityTypes[0].name, draw);
    dialog("New entity", [field("kgNewType", "Type", which), place], [closes(), doing("Add it", async box => {
      const values = f.read(true);
      if (!values) return;
      try {
        const got = await edit({ adds: { entities: [{ type: which.value, properties: values }] } });
        const made = (await changed([got.entities[0]])).entities.find(e => e.id === got.entities[0]);
        box.close();
        if (done) done(made); else if ($("kgChart")) await adding([made], made.id); else heard(tl("“{0}” is added.", named(made)));
        drawBar();
      } catch (e) { if (!f.said(e)) box.says(reason(e), true); }
    })], { wide: true, written: () => wrote || f.changed() });
    draw(which.value);
    which.focus();
  }

  function relating(e) {
    let other = null, f = null;
    const place = el("div", { id: "kgWhom" }), rest = el("div");
    /** The types that may be between the two, in both directions. */
    const ways = () => [...K.between(state.g, e.type, other.type).map(r => [`>${r.name}`, r]), ...(other.id === e.id ? [] : K.between(state.g, other.type, e.type).map(r => [`<${r.name}`, r]))];
    let which = null;
    const draw = () => {
      if (!other) { const find = finder("kgOther", "The other entity", x => { other = x; draw(); which?.focus(); }); place.replaceChildren(find.box); rest.replaceChildren(); find.input.focus(); return; }
      place.replaceChildren(el("div.kgPicked", {}, dot(other.type), el("span.kgName", { translate: "no", dir: "auto" }, named(other)), el("button", { type: "button", onclick: () => { other = null; draw(); } }, "Another one")));
      if (other.id === e.id) place.append(el("p.wfHint", {}, "This is the same entity: the relationship would go from it to itself."));
      const all = ways();
      if (!all.length) { which = null; rest.replaceChildren(el("p.bad", { style: "margin-block-start: 12px" }, tl("No type of relationship goes between “{0}” and “{1}”. Add one in Types.", typeLabel(e.type), typeLabel(other.type)))); return; }
      const fields = el("div"), props = v => { const r = all.find(([k]) => k === v)[1]; f = form(r.properties, {}); fields.replaceChildren(f.box); f.show(); };
      which = select(all.map(([k, r]) => [k, k[0] === ">" ? `${apart(named(e))} — ${apart(r.label)} → ${apart(named(other))}` : `${apart(named(other))} — ${apart(r.label)} → ${apart(named(e))}`, true]), all[0][0], props);
      rest.replaceChildren(el("div", { style: "margin-block-start: 12px" }, field("kgTieType", "Relationship", which), fields));
      props(all[0][0]);
    };
    dialog(tl("Relate “{0}”", named(e)), [place, rest], [closes(), doing("Relate them", async box => {
      if (!other) { box.says("Find the other entity first.", true); $("kgOther").focus(); return; }
      if (!which) return;
      const values = f.read(true);
      if (!values) return;
      const out = which.value[0] === ">";
      try {
        await edit({ adds: { relationships: [{ type: which.value.slice(1), from: out ? e.id : other.id, to: out ? other.id : e.id, properties: values }] } });
        await put([other]);
        await changed();
        box.close();
        redraw();
        near(e.id);
        heard(tl("They are related."));
      } catch (x) { if (!f.said(x)) box.says(reason(x), true); }
    })], { wide: true, written: () => !!other });
    draw();
  }

  async function removing(of, tie = false) {
    // Counted by kind and direction, so one that goes from it to itself is in both.
    const ties = !tie && around.id === of.id && around.got ? around.got.ties.reduce((s, t) => s + t.count, 0) - around.got.relationships.filter(r => r.from === r.to).length : 0;
    await ask(tie ? "Delete the relationship?" : "Delete the entity?", [tie ? tieLabel(of.type) : named(of), ...(ties ? [tl("Relationships that go with it: {0}.", number(ties))] : []), "This cannot be undone."], "Delete", true, null, async () => {
      await edit({ deletes: { [tie ? "relationships" : "entities"]: [of.id] } });
      if (!tie) lose(of.id); else { chart.links.delete(of.id); chart.on = null; }
      await changed();
      history.replaceState(null, "", location.pathname + location.search);
      setTimeout(() => { redraw(); drawBar(); $("kgFindText")?.focus(); heard(tl("It is deleted.")); });
    });
  }

  function wayTo(e) {
    let steps = 6, wanted = null;
    const looks = async other => {
      wanted = other;
      box.says("Looking for the way…");
      try {
        const got = await post("/path", { from: e.id, to: other.id, most: steps });
        if (!got.entities.length) { box.says(tl("There is no way of at most {0} relationships between them.", number(steps)), true); return; }
        box.close();
        await put(got.entities);
        chart.way = new Set(got.relationships.map(r => r.id));
        redraw(); whole();
        heard(tl("The way: {0}.", got.entities.map(named).join(", ")));
        say(tl("The way: {0}", got.entities.map(x => apart(named(x))).join(" → ")));
      } catch (x) { box.says(reason(x), true); }
    };
    const find = finder("kgWayTo", "The way to", looks);
    const most = select([3, 6, 10, 20].map(n => [String(n), number(n), true]), "6", v => { steps = Number(v); if (wanted) looks(wanted); });
    const box = dialog(tl("From “{0}”", named(e)), [field("kgWayMost", "At most this many relationships", most), find.box], [closes()], {});
    find.input.focus();
  }

  // ------------------------------------------------------------------------------------------------- saved charts

  function saveChart() {
    const was = state.g.charts.find(c => c.id === chart.saved), name = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: was ? was.name : "" });
    dialog("Save the chart", [el("p", {}, "It keeps which entities are on it and where. Whoever opens the graph can open it."), field("kgChartName", "Name", name)], [closes(), doing("Save", async box => {
      const called = name.value.trim();
      if (!called) { wrong(name, "Give the chart a name."); return; }
      const same = state.g.charts.find(c => c.name.toLocaleLowerCase() === called.toLocaleLowerCase()), id = same ? same.id : `c${Date.now().toString(36)}`;
      const kept = { id, name: called, nodes: nodes().map(n => ({ id: n.id, x: Math.round(n.x), y: Math.round(n.y) })) };
      try { await saveGraph(g => { const i = g.charts.findIndex(c => c.id === id); if (i >= 0) g.charts[i] = kept; else g.charts.push(kept); }); chart.saved = id; box.close(); redraw(); heard(tl("The chart “{0}” is saved.", called)); }
      catch (e) { box.says(reason(e), true); }
    })]);
    name.select();
  }
  async function openChart(id) {
    const c = state.g.charts.find(x => x.id === id);
    if (!c) { chart.saved = ""; redraw(); return; }
    try {
      clear();
      await put(c.nodes, { at: new Map(c.nodes.map(n => [n.id, { x: n.x, y: n.y }])) });
      chart.saved = id;
      redraw(); whole();
      const gone = c.nodes.length - chart.nodes.size;
      if (gone) say(tl("Entities of this chart that are not in the graph any more: {0}.", number(gone)));
      heard(tl("The chart “{0}” is open.", c.name));
    } catch (e) { went(null, e); }
  }
  async function forgetChart() {
    const c = state.g.charts.find(x => x.id === chart.saved);
    await ask("Remove the saved chart?", [c.name, "The entities on it stay in the graph."], "Remove", true, null, async () => { await saveGraph(g => { g.charts = g.charts.filter(x => x.id !== c.id); }); chart.saved = ""; setTimeout(() => { redraw(); $("kgSave")?.focus(); heard(tl("The saved chart is removed.")); }); });
  }

  // ------------------------------------------------------------------------------------------------- entities as tables

  const wanted = () => { const m = /^#entities(?:=(.*))?$/.exec(location.hash); return m ? decodeURIComponent(m[1] || "") : null; };

  function drawEntities() {
    const l = state.list, types = state.g.entityTypes;
    const type = types.some(t => t.name === wanted()) ? wanted() : l.type && types.some(t => t.name === l.type) ? l.type : types[0]?.name || "";
    if (type !== l.type) Object.assign(l, { type, order: K.typeOf(state.g, type)?.title || K.typeOf(state.g, type)?.key || "", down: false, rows: [], more: false });
    if (!types.length) { $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h2", {}, "No types yet"), el("p", {}, state.about.edits ? "A graph says first what its entities are, such as people, pipes or reports." : "Whoever edits this graph has not said yet what is in it."), state.about.edits ? el("p", {}, el("a", { href: "#types" }, "Make the types")) : null)); return; }
    if (!$("kgRows")) {
      const which = select(types.map(t => [t.name, `${apart(t.label)} (${number(state.about.entities[t.name] || 0)})`, true]), type, v => { location.hash = `#entities=${encodeURIComponent(v)}`; });
      let wait = 0;
      const words = el("input", { type: "search", autocomplete: "off", dir: "auto", value: l.text, oninput: () => { clearTimeout(wait); wait = setTimeout(() => { l.text = words.value.trim(); readList(); }, 250); } });
      $("wfMain").replaceChildren(el("div.kgRows", { id: "kgRows" }, el("div.kgBar", {}, field("kgType", "Type", which), field("kgWords", "Search", words), el("button", { type: "button", id: "kgAsMap", hidden: true, onclick: () => { l.map = !l.map; drawRows(); } }), el("button", { type: "button", id: "kgCsv", onclick: download }, arriving ? "Stop the download" : "Download as CSV"), el("p.wfHint", { id: "kgCsvSays", role: "status" })),
        el("p.wfCount", { id: "kgCount", role: "status" }), el("div", { id: "kgTableBox" })));
    }
    if ($("kgType").value !== type) $("kgType").value = type;
    readList();
  }
  const query = (skip, take) => new URLSearchParams({ type: state.list.type, skip, take, ...(state.list.text ? { text: state.list.text } : {}), ...(state.list.order ? { order: state.list.order, down: state.list.down } : {}) });
  async function readList(more = false) {
    const l = state.list, mine = ++l.asked;
    if (!$("kgRows")) return;
    try {
      const got = await api(`${HERE}/entities?${query(more ? l.rows.length : 0, l.map ? 1000 : PAGE)}`);
      if (mine !== l.asked) return;
      l.rows = more ? [...l.rows, ...got.entities.filter(e => !l.rows.some(x => x.id === e.id))] : got.entities; l.more = got.more;
      const from = more ? document.querySelectorAll("#kgTable tbody a").length : 0;
      keep(drawRows, "kgWords");
      if (more) document.querySelectorAll("#kgTable tbody a")[from]?.focus();
    } catch (e) { if (mine === l.asked) went("The entities could not be read: {0}", e); }
  }
  let placed = false;
  function drawRows() {
    if (!$("kgRows")) return;
    const l = state.list, type = K.typeOf(state.g, l.type), spot = type.properties.find(p => p.type === "place"), all = state.about.entities[l.type] || 0;
    if (!spot) l.map = false;
    $("kgAsMap").hidden = !spot; $("kgAsMap").textContent = l.map ? "Table" : "Map"; $("kgCsv").disabled = !l.rows.length && !arriving;
    $("kgCount").textContent = l.rows.length ? (l.more ? tl("The first {0}", number(l.rows.length)) : l.text ? tl("Found: {0}", number(l.rows.length)) : tl("{0} in all", number(all))) : l.text ? tl("Nothing in the graph has “{0}”.", l.text) : "";
    const box = $("kgTableBox");
    if (!l.rows.length) { box.replaceChildren(l.text ? "" : el("p.wfNone", {}, tl("There is no “{0}” yet.", type.label), " ", state.about.edits ? el("button.wfLink", { type: "button", onclick: () => creating(type.name) }, "Add one") : null)); sweep(); return; }
    if (l.map) {
      if (!placed) { placed = true; if (l.rows.length === PAGE && l.more) { readList(); return; } }
      drawPlaces(box, spot); return;
    }
    placed = false;
    const head = p => { const on = l.order === p.name; return el("th", { scope: "col", "aria-sort": on ? (l.down ? "descending" : "ascending") : null }, ["place", "long"].includes(p.type) ? el("span", { translate: "no", dir: "auto" }, p.label) : el("button", { type: "button", id: `kgBy_${type.properties.indexOf(p)}`, translate: "no", dir: "auto", onclick: () => { l.down = on ? !l.down : false; l.order = p.name; readList(); } }, p.label, on ? (l.down ? " ↓" : " ↑") : "")); };
    const first = type.properties.find(p => p.name === (type.title || type.key)) || type.properties[0], rest = type.properties.filter(p => p !== first);
    box.replaceChildren(el("div.kgTable", { tabindex: 0, role: "group", "aria-label": type.label, translate: "no", id: "kgTable" }, el("table", {}, el("thead", {}, el("tr", {}, first ? head(first) : el("th", { scope: "col" }, tl("Entity")), rest.map(head))),
      el("tbody", {}, l.rows.map(e => el("tr", {}, el("th", { scope: "row" }, el("a", { href: `#entity=${e.id}`, dir: "auto" }, named(e))), rest.map(p => el("td", { class: ["integer", "number"].includes(p.type) ? "number" : null }, p.type === "long" ? el("div.kgCut", { dir: "auto" }, text(p, e.properties[p.name])) : shown(p, e.properties[p.name])))))))));
    if (l.more) add(box, el("p.wfRow", {}, el("button", { type: "button", id: "kgMore", onclick: () => readList(true) }, "Show more")));
    sweep();
  }
  /** Where the entities of a type are; one that is pressed is opened on the chart. */
  function drawPlaces(box, spot) {
    const with_ = state.list.rows.filter(e => e.properties[spot.name]), target = el("div.wfMap", { id: "kgPlaces", role: "group", "aria-label": tl("Map of “{0}”", state.g.entityTypes.find(t => t.name === state.list.type).label), translate: "no" });
    const source = new ol.source.Vector({ features: with_.map(e => { const f = new ol.Feature(geo().readGeometry(e.properties[spot.name])); f.setId(e.id); return f; }) }), color = ink(colour(state.list.type));
    const style = new ol.style.Style({ stroke: new ol.style.Stroke({ color, width: 3 }), fill: new ol.style.Fill({ color: color + "33" }), image: new ol.style.Circle({ radius: 7, fill: new ol.style.Fill({ color }), stroke: new ol.style.Stroke({ color: "#fff", width: 2 }) }) });
    const tip = el("p.wfHint", { id: "kgPlaceSays", role: "status", translate: "no", dir: "auto" }, with_.length === state.list.rows.length ? "" : tl("{0} of them have no place.", number(state.list.rows.length - with_.length)));
    box.replaceChildren(target, tip);
    const map = mapIn(target, [new ol.layer.Vector({ source, style })]);
    map.on("pointermove", e => { const f = map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 5 }); target.style.cursor = f ? "pointer" : ""; target.title = f ? named(state.list.rows.find(x => x.id === f.getId())) : ""; });
    map.on("click", e => { const f = map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 8 }); if (f) location.hash = `#entity=${f.getId()}`; });
    fit(map, source);
    sweep();
  }

  function save(name, content) {
    const url = URL.createObjectURL(new Blob([content], { type: "text/csv;charset=utf-8" })), a = el("a", { href: url, download: `${name.replace(/[\\/:*?"<>|]+/g, "_")}.csv` });
    document.body.append(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  }
  let arriving = null;
  /** Every entity that is found, and not only those shown: the server writes the table, however long. */
  async function download() {
    if (arriving) { arriving.abort(); return; }
    const type = K.typeOf(state.g, state.list.type), button = $("kgCsv"), l = state.list, mine = arriving = new AbortController();
    const says = words => { if ($("kgCsvSays")) $("kgCsvSays").textContent = words; };
    button.textContent = "Stop the download";
    says(tl("The table is being made…"));
    let told = 0;
    try {
      const file = await api(`${HERE}/entities.csv?${new URLSearchParams({ type: l.type, ...(l.text ? { text: l.text } : {}), ...(l.order ? { order: l.order, down: l.down } : {}) })}`, { blob: true, signal: mine.signal,
        seen: n => { if (Date.now() - told > 1000) { told = Date.now(); says(tl("Downloaded so far: {0}", size(n))); } } });
      save(type.label, file);
      says(tl("The table is downloaded: {0}.", size(file.size)));
    } catch (e) { says(e.name === "AbortError" ? tl("The download is stopped.") : ""); if (e.name !== "AbortError") went(null, e); }
    arriving = null;
    if ($("kgCsv")) $("kgCsv").textContent = "Download as CSV";
  }

  // ------------------------------------------------------------------------------------------------- questions

  const HELP = [["MATCH (a:Type)-[r:Relationship]->(b)", "What is looked for: entities in ( ), relationships in [ ]."], ["-[*1..3]-", "One to three relationships away, whichever way they go."], ["WHERE a.name CONTAINS 'x' AND b.size > 5", "What has to hold."], ["OPTIONAL MATCH", "Kept with nothing where nothing is found."], ["RETURN b, count(a) AS total", "What is answered; count, sum, avg, min, max and collect reckon over the rest."], ["ORDER BY total DESC LIMIT 25", "In which order, and how many."], ["inBox(a.place, 28, 40, 30, 42)", "Places in a box: west, south, east, north."]];
  function drawAsk() {
    const examples = K.examples(state.g);
    if (!state.ask.text && examples.length) state.ask.text = examples[Math.min(1, examples.length - 1)][1];
    const words = el("textarea", { rows: 6, spellcheck: "false", autocapitalize: "off", dir: "ltr", value: state.ask.text, oninput: () => { state.ask.text = words.value; }, onkeydown: e => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); run(); } } });
    const props = t => (t.properties.length ? el("span.kgProps", {}, `: ${t.properties.map(p => p.name).join(", ")}`) : null);
    $("wfMain").replaceChildren(el("div.kgAsk", {}, el("div", {},
      field("kgText", "A question, in openCypher", words, "It reads and changes nothing. Ctrl+Enter asks it."),
      el("div.wfRow", {}, el("button.primary", { type: "button", id: "kgRun", onclick: run }, "Ask"), examples.length ? (() => { const s = select([["", "Examples", false], ...examples.map(([n], i) => [String(i), n, false])], "", v => { if (v === "") return; words.value = state.ask.text = examples[v][1]; s.value = ""; words.focus(); }); s.id = "kgExamples"; s.setAttribute("aria-label", "Examples"); return s; })() : null),
      el("p.wfHint", { id: "kgAskSays", role: "status" }), el("div", { id: "kgAnswer" })),
    el("aside.kgHelp", { "aria-label": "Help with questions" }, el("h2", {}, "What the graph has"), el("ul", { translate: "no", dir: "ltr" }, state.g.entityTypes.map(t => el("li", {}, el("code", {}, `(:${K.quoted(t.name)})`), props(t))), state.g.relationshipTypes.map(t => el("li", {}, el("code", {}, `[:${K.quoted(t.name)}]`), props(t)))),
      el("h2", {}, "How to ask"), el("ul", {}, HELP.map(([code, says]) => el("li", {}, el("code", { translate: "no", dir: "ltr" }, code), el("br"), says))))));
    if (state.ask.got) drawAnswer();
  }
  let running = null;
  async function run() {
    if (running) return;
    const says = $("kgAskSays"), q = state.ask.text.trim();
    well($("kgText"));
    if (!q) { wrong($("kgText"), "Write a question first."); return; }
    running = q;
    $("kgRun").setAttribute("aria-disabled", "true");
    says.textContent = tl("Looking for the answer…");
    try { state.ask.got = { q, ...(await post("/query", { query: q, limit: 1000 })) }; if ($("kgAnswer")) drawAnswer(); }
    catch (e) { state.ask.got = null; if ($("kgAnswer")) { $("kgAnswer").replaceChildren(); $("kgAskSays").textContent = ""; if (state.out) went(null, e); else wrong($("kgText"), reason(e)); } }
    running = null;
    $("kgRun")?.removeAttribute("aria-disabled");
  }
  /** A value of an answer: an entity as a way to it, the rest as text. */
  function cell(v) {
    if (v === null || v === undefined) return "";
    if (typeof v !== "object") return typeof v === "boolean" ? tl(v ? "Yes" : "No") : typeof v === "number" ? el("span", { dir: "ltr" }, decimals(v)) : v;
    if (v.object === "entity") return el("a", { href: `#entity=${v.id}` }, named(v));
    if (v.object === "relationship") return v.from ? el("button.wfLink", { type: "button", onclick: () => toTie(v) }, tieLabel(v.type)) : tieLabel(v.type);
    if (v.object === "path") return v.path.map((x, i) => [i ? " → " : "", cell(x)]);
    if (Array.isArray(v)) return v.map((x, i) => [i ? ", " : "", cell(x)]);
    return typeof v.type === "string" && v.coordinates ? text({ type: "place" }, v) : JSON.stringify(v);
  }
  /** A relationship of an answer, on the chart between its two ends. */
  async function toTie(v) {
    try {
      const got = await post("/find", { ids: [v.from, v.to] });
      history.pushState(null, "", location.pathname + location.search);
      await route();
      await tie(v, ...got.entities);
    } catch (e) { went(null, e); }
  }
  const flat = v => (v && typeof v === "object" ? (v.object === "entity" ? named(v) : v.object === "relationship" ? tieLabel(v.type) : v.object === "path" ? v.path.map(flat).join(" → ") : Array.isArray(v) ? v.map(flat).join(", ") : JSON.stringify(v)) : v);
  function drawAnswer() {
    const got = state.ask.got, found = K.found(got.rows), box = $("kgAnswer");
    $("kgAskSays").textContent = got.rows.length ? tl(got.more ? "The first {0} rows, in {1} ms" : "{0} rows, in {1} ms", number(got.rows.length), number(got.milliseconds)) : tl("Nothing answers it.");
    box.replaceChildren();
    if (got.notes.length) add(box, el("div.kgNotes", { role: "status" }, got.notes.map(n => el("p", {}, n))));
    if (!got.rows.length) return;
    add(box, el("div.wfRow", { style: "margin-block-end: 10px" }, found.entities.length ? el("button", { type: "button", id: "kgToChartToo", onclick: async () => { history.pushState(null, "", location.pathname + location.search); await route(); await adding(found.entities, null, true); $("kgChart").focus({ preventScroll: true }); } }, tl("Put the entities on the chart ({0})", number(found.entities.length))) : null,
      el("button", { type: "button", id: "kgAnswerCsv", onclick: () => save(state.about.item.title, K.sheet(got.columns, got.rows.map(r => r.map(flat)))) }, "Download as CSV")),
    el("div.kgTable", { tabindex: 0, role: "group", "aria-label": "Answer", id: "kgAnswerTable" }, el("table", { translate: "no" }, el("thead", {}, el("tr", {}, got.columns.map(c => el("th", { scope: "col" }, el("bdi", {}, c))))), el("tbody", {}, got.rows.map(r => el("tr", {}, r.map(v => el("td", { class: typeof v === "number" ? "number" : null, dir: "auto" }, cell(v)))))))));
  }

  // ------------------------------------------------------------------------------------------------- where the page is

  let routed = Promise.resolve();
  const TABS = [["kgToChart", ["", "#", "#entity"]], ["kgToEntities", ["#entities"]], ["kgToAsk", ["#ask"]], ["kgToTypes", ["#types"]]];
  function drawBar() {
    const at = location.hash.split("=")[0];
    for (const [id, all] of TABS) if (all.includes(at)) $(id).setAttribute("aria-current", "page"); else $(id).removeAttribute("aria-current");
    const edits = !!state.about?.edits, types = at === "#types";
    $("kgNew").hidden = !edits || types || !state.g.entityTypes.length; $("kgLoad").hidden = !edits;
  }
  let was = null;
  const route = () => (routed = (async () => {
    if (!state.about) return;
    drawBar();
    const at = location.hash.split("=")[0], T = window.GraticulaKnowledgeTypes;
    if (was !== null && at !== was && !(["", "#", "#entity"].includes(at) && ["", "#", "#entity"].includes(was))) say("");
    document.title = `${state.about.item.title} · Graticula`;
    if (at === "#types") { if (!$("kgTypes")) { $("wfMain").replaceChildren(el("div", { id: "kgTypes" })); T.open($("kgTypes")); } }
    else if (at === "#entities") drawEntities();
    else if (at === "#ask") drawAsk();
    else {
      if (!$("kgChart")) drawExplore();
      const id = /^#entity=([0-9a-f-]{36})$/i.exec(location.hash)?.[1];
      try {
        if (id && !chart.nodes.has(id)) { const got = await post("/find", { ids: [id] }); if (!got.entities.length) say("That entity is not in the graph any more.", true); else await adding(got.entities, id); }
        else if (id) { chart.on = id; redraw(); seen(id); near(id); }
        else if (!chart.nodes.size && was === null) { await begin(); redraw(); whole(true); }
        // Back from another tab: it is looked at from where it was left.
        else if (nodes().some(inSight)) moved(); else whole(true);
        if (id && was !== null && !["", "#", "#entity"].includes(was)) $("kgOneHead")?.focus({ preventScroll: true });
      } catch (e) { went(null, e); }
    }
    was = at;
    sweep();
  })());

  async function open() {
    if (!hasToken()) await exchangeSession();
    const none = (title, words) => { say(""); $("wfTitle").textContent = ""; $("wfTitle").hidden = true; $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h1", {}, title), el("p", {}, words), el("p", {}, el("a", { href: "/studio/knowledge" }, "Go to your knowledge graphs")))); heard(words); };
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = !!(state.me && state.me.authenticated);
    $("wfSignIn").hidden = known;
    $("wfSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { none("No knowledge graph is open", "This address names no knowledge graph."); return; }
    try { state.about = await api(HERE); }
    catch (e) { none("No knowledge graph is open", e.status === 404 ? (known ? "There is no knowledge graph here that you may open. Ask its owner to share it." : "There is no knowledge graph here for everybody. Sign in to see whether it is shared with you.") : reason(e)); return; }
    state.g = K.read(state.about.graph);
    $("wfItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    $("wfItem").hidden = !known;
    $("wfTitle").textContent = state.about.item.title;
    $("wfTitle").translate = false;
    $("wfTabs").hidden = false;
    // A graph with no types begins with them.
    if (!state.g.entityTypes.length && state.about.edits && !location.hash) history.replaceState(null, "", "#types");
    say("");
    await route();
  }

  $("kgNew").addEventListener("click", () => creating());
  $("kgLoad").addEventListener("click", () => window.GraticulaKnowledgeTypes.load());
  window.addEventListener("hashchange", route);
  window.addEventListener("beforeunload", e => { if (window.GraticulaKnowledgeTypes?.dirty()) { e.preventDefault(); e.returnValue = ""; } });

  window.GraticulaKnowledgePage = { $, HERE, state, el, add, apart, tl, say, went, reason, heard, api, dialog, closes, wrong, well, field, select, ask, keep, number, dot, edit, recount, creating, total, saveGraph, drawBar, doing, redraw, clear,
    refresh: async () => { await recount(); if (chart.nodes.size) { await put([]); redraw(); } else if ($("kgChart")) { await begin(); redraw(); whole(true); } if ($("kgRows")) { $("kgRows").remove(); drawEntities(); } drawBar(); } };
  document.addEventListener("DOMContentLoaded", open);
})();
