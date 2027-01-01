/*
  Studio's notebook page — ADR-385 §5.7. The cells of a Notebook item, drawn over notebook-core.js: written, run in the Python
  process the server holds for this reader, and saved with what they answered; the item's whole runs, and its schedule.

  Nothing of a run is held here: the cells are queued in the server's store and their answers read back by version, so a page
  that is closed and opened again finds its notebook still running.
*/
(function () {
  "use strict";

  const N = window.GraticulaNotebook;
  const D = window.GraticulaDashboard;
  const $ = id => document.getElementById(id);
  // English, filled in; i18n.js translates what reaches the page, patterns included, as on every Studio page.
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  const ITEM_ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const HERE = `/content/notebooks/${encodeURIComponent(ITEM_ID)}`;

  const state = {
    item: null, doc: null, me: null, manages: false, about: null, dirty: false, saving: false, overwrite: false,
    session: null, version: 0, sequences: new Map(), states: new Map(), chosen: null, editing: null, trusted: false, gone: [], polling: 0,
    wrote: false, misses: 0, out: false, ranAny: false, failed: null, left: null,
  };
  const views = new Map();  // a cell's id → its elements

  // --------------------------------------------------------------------------------------------- the page's own helpers

  function el(name, attrs = {}, ...kids) {
    const [tag, ...classes] = name.split(".");
    const e = document.createElement(tag || "div");
    if (classes.length) e.className = classes.join(" ");
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === "html") e.innerHTML = v; else if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v === true ? "" : v);
    }
    return add(e, ...kids);
  }
  /** Children put in a box, those that are nothing left out: `append` itself writes "null". */
  function add(box, ...kids) { box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false)); return box; }
  const theirs = text => el("bdi", { translate: "no" }, text);

  /** What stands under the bar; a way on, a link or a button, may follow the words. */
  const say = (text, bad = false, ...ways) => { const p = $("nbSays"); p.textContent = text; for (const w of ways.filter(Boolean)) p.append(" ", w);
    // It stays in sight over the cells, so it can be put away.
    if (text) p.append(" ", el("button.nbPlain", { type: "button", "aria-label": "Close this message", onclick: () => { const at = p.contains(document.activeElement); say(""); if (at) (views.get(state.chosen)?.box || $("nbCells")).focus(); } }, "×"));
    p.hidden = !text; p.classList.toggle("bad", bad); };
  /** A sentence in the reader's language, for where the page's own translation does not look: a label on someone's words, a part of a sentence. */
  const tl = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s, ...a) : t(s, ...a));
  const signInLink = () => el("a", { href: "/rest/login?return=%2Fstudio%2Fnotebooks", target: "_blank", rel: "opener" }, "Sign in in a new tab");
  /** What failed, in its own words — or, when the sign-in is what ended, how to go on without losing the page. */
  const went = (words, e, again) => (state.out ? say(again, true, signInLink()) : say(t(words, String(e.message).replace(/\.+$/, "")), true));
  const heard = text => { const p = $("nbHeard"); p.textContent = ""; setTimeout(() => { p.textContent = text; }, 40); };

  const ICONS = {
    run: '<path d="M7 5l11 7-11 7z" fill="currentColor" stroke="none"/>', stop: '<rect x="7" y="7" width="10" height="10" fill="currentColor" stroke="none"/>',
    up: '<path d="M12 19V6M6 12l6-6 6 6"/>', down: '<path d="M12 5v13M6 12l6 6 6-6"/>', bin: '<path d="M5 7h14M10 7V4.5h4V7M7 7l1 12.5h8L17 7"/>',
    plus: '<path d="M12 5v14M5 12h14"/>', more: '<path d="M12 6h.01M12 12h.01M12 18h.01" stroke-width="3"/>', data: '<path d="M12 4l8 4-8 4-8-4zM4 12l8 4 8-4M4 16l8 4 8-4"/>',
    pen: '<path d="M4 20l1-4L16 5l3 3L8 19zM14 7l3 3"/>',
  };
  const icon = name => { const s = document.createElement("span"); s.className = "nbIcon"; s.setAttribute("aria-hidden", "true");
    s.innerHTML = `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" focusable="false">${ICONS[name]}</svg>`; return s; };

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
    // Signed in again in another tab: this one takes that sign-in up before it asks anything more.
    if (state.out) { state.out = false; await exchangeSession(); }
    const headers = { Accept: "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) };
    let body;
    if (json !== undefined) { headers["Content-Type"] = "application/json"; body = JSON.stringify(json); }
    else if (form) body = form instanceof FormData ? form : new URLSearchParams({ f: "json", ...form });
    let r;
    try { r = await fetch(url, { method: method || (body !== undefined ? "POST" : "GET"), headers, body, credentials: "same-origin" }); }
    catch { throw new Error("the server did not answer"); }
    if (blob && r.ok) return r.blob();
    const said = await r.json().catch(() => null);
    if (!r.ok || (said && said.error)) {
      const status = said?.error?.code || r.status;
      if ([401, 498, 499].includes(status) && state.me && state.me.authenticated) state.out = true;
      throw Object.assign(new Error((said && said.error && said.error.message) || `${r.status} ${r.statusText}`.trim()), { status });
    }
    return said;
  }
  const fetchBytes = async url => (await api(url, { blob: true })).arrayBuffer();
  const signed = (url, init = {}) => fetch(url, { ...init, credentials: "same-origin", headers: { ...(init.headers || {}), ...(token ? { Authorization: "Bearer " + token } : {}) } });

  const cellOf = id => state.doc.cells.find(c => c.id === id);
  const placeOf = id => state.doc.cells.findIndex(c => c.id === id) + 1;
  const locale = () => document.documentElement.lang || undefined;
  const clock = ms => new Intl.DateTimeFormat(locale(), { dateStyle: "medium", timeStyle: "short" }).format(new Date(ms));
  const lasted = s => (s < 10 ? t("{0} s", new Intl.NumberFormat(locale(), { maximumFractionDigits: 1 }).format(s)) : s < 90 ? t("{0} s", Math.round(s)) : t("{0} min", Math.round(s / 60)));

  /** The notebook differs from the one that is kept; `wrote` when it is the reader's own doing and not a cell's answer. */
  function touched(wrote = true) {
    const first = wrote && !state.wrote && !state.manages;
    state.dirty = true;
    state.wrote = state.wrote || wrote;
    state.overwrite = false;
    drawSaved();
    if (first) heard($("nbSaved").textContent);
  }
  const signedIn = () => !!(state.me && state.me.authenticated);
  function drawSaved() {
    $("nbSaved").textContent = !state.manages ? (!state.wrote ? "" : signedIn() ? t("Your changes are not kept. Save a copy to keep them.") : t("Your changes are not kept. Download the notebook to keep them.")) : state.saving ? "Saving…" : state.dirty ? "Unsaved changes" : "Saved";
    $("nbSaved").classList.toggle("dirty", state.manages ? state.dirty : state.wrote);
  }

  // ------------------------------------------------------------------------------------------------- a dialog

  /** A dialog: its title, its body and its buttons; `close` answers with what it was closed with. */
  function dialog(title, body, buttons, { wide = false } = {}) {
    const back = document.activeElement, id = `nbd${Math.random().toString(36).slice(2, 8)}`;
    const says = el("p.nbDialogSays", { role: "status", "aria-live": "polite" });
    const box = el(`dialog.nbDialog${wide ? ".wide" : ""}`, { "aria-labelledby": id },
      el("header", {}, el("h2", { id }, title), el("button.nbPlain", { type: "button", "aria-label": "Close", onclick: () => box.close() }, "×")),
      el("div.nbDialogBody", {}, body), el("footer", {}, says, buttons));
    // The foot of a low window's dialog can be out of sight: what is said there is brought to where it is read.
    box.says = (text, bad = false) => { says.textContent = text; says.classList.toggle("bad", bad); if (text && box.open) says.scrollIntoView({ block: "nearest" }); };
    box.addEventListener("close", () => {
      const on = document.activeElement, lost = !on || on === document.body || box.contains(on);
      box.remove();
      // Whoever closed it may have put the focus in a new cell since: only a lost focus goes back.
      if (lost && back && back.isConnected) back.focus();
    });
    // Enter in a field is its form's own button, as everywhere else.
    box.addEventListener("keydown", e => {
      if (e.key !== "Enter" || e.isComposing || !e.target.matches('input:not([type="checkbox"], [type="search"])')) return;
      const go = e.target.closest(".nbTaskForm")?.querySelector("button.primary") || box.querySelector("footer button.primary");
      if (go && !go.disabled && !go.hidden) { e.preventDefault(); go.click(); }
    });
    document.body.append(box);
    box.showModal();
    return box;
  }
  /** What is wrong with a field stands beside it: a low window's dialog foot is out of sight. */
  function wrong(input, words) {
    well(input);
    const why = el("p.bad.nbWhyNot", { id: `${input.id}Why` }, words);
    input.after(why);
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", why.id);
    input.addEventListener("input", () => well(input), { once: true });
    input.focus();
  }
  function well(input) {
    $(`${input.id}Why`)?.remove();
    input.removeAttribute("aria-invalid");
    input.removeAttribute("aria-describedby");
  }
  /** A question with one way on: true when it is taken. */
  const ask = (title, words, yes, danger = false) => new Promise(done => {
    let answer = false;
    const box = dialog(title, words.map(w => el("p", {}, w)), [el("button", { type: "button", onclick: () => box.close() }, "Cancel"),
      el(`button.${danger ? "nbDanger" : "primary"}`, { type: "button", onclick: () => { answer = true; box.close(); } }, yes)]);
    box.addEventListener("close", () => done(answer));
    // Each of these questions is before something that cannot be taken back.
    box.querySelector("footer button").focus();
  });

  // ------------------------------------------------------------------------------------------------- the cells

  function draw() {
    const main = $("nbCells");
    main.replaceChildren();
    views.clear();
    for (const c of state.doc.cells) main.append(cellView(c));
    if (!state.doc.cells.length) main.append(emptyNote());
    if (!cellOf(state.chosen)) state.chosen = state.doc.cells[0]?.id || null;
    drawChosen();
  }
  const emptyNote = () => el("p.nbNone", {}, "This notebook has no cells.");

  /** The cells in their order again, those that are drawn kept: a map or a place in a text is not lost to a move. */
  function arrange() {
    const main = $("nbCells");
    for (const [id, v] of views) if (!cellOf(id)) { v.box.remove(); views.delete(id); }
    state.doc.cells.forEach((c, i) => {
      const box = views.get(c.id)?.box || cellView(c);
      if (main.children[i] !== box) main.insertBefore(box, main.children[i] || null);
    });
    main.querySelector(".nbNone")?.remove();
    if (!state.doc.cells.length) main.append(emptyNote());
    for (const c of state.doc.cells) nameCell(c);
    drawChosen();
  }

  function nameCell(c) {
    const v = views.get(c.id);
    v.box.setAttribute("aria-label", c.type === "code" ? t("Code cell {0} of {1}", placeOf(c.id), state.doc.cells.length) : t("Text cell {0} of {1}", placeOf(c.id), state.doc.cells.length));
  }

  function cellView(c) {
    const code = c.type === "code";
    const v = {
      gutter: el("div.nbGutter"), work: el("div.nbWork"), out: el("div.nbOut"), mark: el("p.nbMark", { hidden: true }),
    };
    v.skipped = el("p.nbMark", { hidden: true }, "Not run: a cell before it did not finish.");
    v.box = el(`div.nbCell.${code ? "code" : "text"}`, { role: "group", tabindex: "-1", "data-id": c.id }, v.gutter, el("div.nbBody", {}, v.mark, v.work, code ? [v.skipped, v.out] : null));
    views.set(c.id, v);
    v.box.addEventListener("focusin", () => choose(c.id));
    v.box.addEventListener("mousedown", () => choose(c.id));
    v.box.addEventListener("keydown", e => cellKey(e, c));
    if (code) {
      v.run = el("button.nbRun", { type: "button", "aria-label": "Run this cell", title: "Run this cell", onclick: () => (state.states.get(c.id) === "running" ? stop() : runCells([c.id])) }, icon("run"));
      v.count = el("span.nbCount");
      add(v.gutter, v.run, v.count);
      v.edit = editor(c, v);
      add(v.work, v.edit.box);
      drawOutputs(c);
    } else {
      drawText(c, state.editing === c.id);
    }
    drawMark(c);
    drawState(c);
    nameCell(c);
    return v.box;
  }

  function drawMark(c) {
    const v = views.get(c.id), on = c.type === "code" && N.isParameters(c);
    v.mark.hidden = !on;
    v.mark.textContent = on ? "Values: a whole run may give these names other values." : "";
  }

  /** The number beside a code cell, and whether it waits or runs. */
  function drawState(c) {
    const v = views.get(c.id);
    if (!v || !v.count) return;
    const now = state.states.get(c.id);
    v.box.classList.toggle("running", now === "running");
    v.box.classList.toggle("queued", now === "queued");
    v.box.classList.toggle("failed", now === "error" || (!now && c.outputs.some(o => o.output_type === "error" && o.ename !== "Stopped")));
    v.skipped.hidden = now !== "skipped";
    // The cell that runs is stopped where it was started: on a phone the toolbar may be far from it.
    const label = now === "running" ? "Stop this cell" : "Run this cell";
    if (v.run.getAttribute("aria-label") !== label) { v.run.setAttribute("aria-label", label); v.run.title = label; v.run.replaceChildren(icon(now === "running" ? "stop" : "run")); }
    v.count.replaceChildren(now === "running" ? el("span", { class: "nbSpin", role: "img", "aria-label": "Running" }) : now === "queued" ? el("span", { title: "Waiting", role: "img", "aria-label": "Waiting" }, "…")
      : c.count === null ? "" : el("bdi", { translate: "no", title: t("Run as number {0}", c.count) }, `[${c.count}]`));
  }

  function choose(id) {
    if (state.chosen === id) return;
    state.chosen = id;
    drawChosen();
  }
  function drawChosen() {
    for (const [id, v] of views) v.box.classList.toggle("chosen", id === state.chosen);
    drawTools();
  }
  const focusCell = (id, inside = false) => {
    const v = views.get(id);
    if (!v) return;
    choose(id);
    (inside && v.edit ? v.edit.area : v.box).focus({ preventScroll: false });
    v.box.scrollIntoView({ block: "nearest" });
  };

  // ------------------------------------------------------------------------------------------------- the editor

  /**
   * A text area with its colours painted under it: what is typed is a plain field to a screen reader, to a phone's keyboard
   * and to the browser's undo. Tab sets lines in, as in every code editor, and Escape leaves the field for its cell, from
   * where Tab goes on through the page.
   */
  function editor(c, v) {
    const paint = el("code", { "aria-hidden": "true" });
    const area = el("textarea.nbCode", { spellcheck: "false", autocapitalize: "off", autocomplete: "off", autocorrect: "off", rows: "1", translate: "no", dir: c.type === "code" ? "ltr" : "auto",
      "aria-label": c.type === "code" ? "Code" : "Markdown text", "aria-describedby": "nbKeys" });
    const box = el(`div.nbEdit${c.type === "code" ? "" : ".words"}`, {}, el("pre", { translate: "no", dir: c.type === "code" ? "ltr" : "auto" }, paint), area);
    const show = () => { if (c.type === "code") paint.innerHTML = N.painted(area.value) + "\n"; else paint.textContent = area.value + "\n"; };
    area.value = c.source;
    show();
    area.addEventListener("input", () => { c.source = area.value; show(); shutNames(); if (c.type === "code" && N.isParameters(c)) drawTools(); touched(); });
    area.addEventListener("blur", () => setTimeout(shutNames, 150));
    /** Written through the browser's own editing, so that undo has it. */
    const put = (text, from, to, start, end) => {
      area.setSelectionRange(from, to);
      if (!document.execCommand("insertText", false, text)) area.setRangeText(text, from, to, "end");
      if (start !== undefined) area.setSelectionRange(start, end ?? start);
      c.source = area.value;
      show();
      touched();
    };
    const e = { box, area, put, show };
    area.addEventListener("keydown", event => editKey(event, c, e));
    return e;
  }

  function editKey(event, c, e) {
    const { area, put } = e, from = area.selectionStart, to = area.selectionEnd;
    if (event.isComposing) return;
    if (names.open && namesKey(event)) return;
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      if (c.type !== "code") endText(c);
      focusCell(c.id);
      leave(c);
      return;
    }
    if (event.key === "Tab" && !event.ctrlKey && !event.altKey && !event.metaKey) {
      event.preventDefault();
      const next = N.indent(area.value, from, to, event.shiftKey);
      if (next.code !== area.value) put(next.code, 0, area.value.length, next.from, next.to);
      return;
    }
    if (event.key === "Enter" && !event.shiftKey && !event.ctrlKey && !event.altKey && !event.metaKey && c.type === "code") {
      event.preventDefault();
      put(N.newline(area.value, from), from, to);
      return;
    }
    if (event.key === " " && event.ctrlKey && c.type === "code") { event.preventDefault(); openNames(c, e); return; }
    if ((event.key === "/" || event.code === "Slash" && event.key !== "7" && !event.shiftKey) && (event.ctrlKey || event.metaKey) && c.type === "code") {
      event.preventDefault();
      const start = area.value.lastIndexOf("\n", from - 1) + 1, stop = area.value.indexOf("\n", to) < 0 ? area.value.length : area.value.indexOf("\n", to);
      const lines = area.value.slice(start, stop).split("\n"), off = lines.every(l => !l.trim() || /^\s*#/.test(l));
      const next = lines.map(l => (!l.trim() ? l : off ? l.replace(/^(\s*)# ?/, "$1") : l.replace(/^(\s*)/, "$1# "))).join("\n");
      put(next, start, stop, start, start + next.length);
    }
  }

  /**
   * Tab after Escape goes on from the cell: its button and its field, which come after the cell itself, are passed over
   * until the focus is elsewhere. Without this Tab would lead into the field that was just left.
   */
  function leave(c) {
    const v = views.get(c.id), over = [v.run, v.edit && v.edit.area].filter(Boolean);
    if (c.type !== "code") return;
    for (const x of over) x.tabIndex = -1;
    const back = e => { if (e.target === v.box) return; document.removeEventListener("focusin", back); for (const x of over) x.removeAttribute("tabindex"); };
    document.addEventListener("focusin", back);
  }

  // ---------- the names a cell may go on with

  const names = { open: false, list: null, at: 0, all: [], from: 0, to: 0, e: null };
  async function openNames(c, e) {
    const area = e.area, at = area.selectionStart, code = area.value;
    if (!state.session || state.session.state !== "ready") { note(e, t("Run the notebook first: names are offered from what it has run.")); return; }
    let got = null;
    try { got = await api(`${HERE}/session/complete`, { json: { code, at } }); } catch { /* nothing is offered */ }
    if (area.value !== code || area.selectionStart !== at || document.activeElement !== area) return;
    if (!got || !got.names.length) { note(e, t("No names to offer.")); return; }
    if (got.names.length === 1) { e.put(got.names[0], got.from, at); return; }
    shutNames();
    names.list = el("ul.nbNames", { role: "listbox", id: "nbNames", "aria-label": "Names", translate: "no" }, got.names.map((n, i) =>
      el("li", { role: "option", id: `nbName${i}`, onmousedown: ev => { ev.preventDefault(); names.at = i; takeName(); } }, n)));
    Object.assign(names, { open: true, all: got.names, at: 0, from: got.from, to: at, e });
    under(e, names.list, got.from);
    area.setAttribute("aria-controls", "nbNames");
    area.setAttribute("aria-autocomplete", "list");
    showName();
    heard(t("{0} names. The arrows choose, Enter writes.", got.names.length));
  }
  /** A box under a place in the code. */
  function under(e, box, at) {
    const before = e.area.value.slice(0, at), line = before.split("\n").length, column = before.length - before.lastIndexOf("\n") - 1;
    box.style.insetBlockStart = `${line * parseFloat(getComputedStyle(e.area).lineHeight) + 12}px`;
    box.style.setProperty("--column", column);
    e.box.append(box);
  }
  /** Why no names are offered, where they would have been. */
  function note(e, text) {
    e.box.querySelector(".nbNote")?.remove();
    const p = el("p.nbNames.nbNote", { dir: "auto", "aria-hidden": "true" }, text);
    under(e, p, e.area.selectionStart);
    heard(text);
    const gone = () => { p.remove(); e.area.removeEventListener("keydown", gone); e.area.removeEventListener("blur", gone); };
    e.area.addEventListener("keydown", gone);
    e.area.addEventListener("blur", gone);
    setTimeout(gone, 4000);
  }
  function showName() {
    [...names.list.children].forEach((li, i) => li.setAttribute("aria-selected", i === names.at ? "true" : "false"));
    names.list.children[names.at].scrollIntoView({ block: "nearest" });
    names.e.area.setAttribute("aria-activedescendant", `nbName${names.at}`);
  }
  function takeName() { const { e, all, at, from, to } = names; shutNames(); e.put(all[at], from, to); e.area.focus(); }
  function shutNames() {
    if (!names.open) return;
    names.open = false;
    names.list.remove();
    for (const a of ["aria-controls", "aria-autocomplete", "aria-activedescendant"]) names.e.area.removeAttribute(a);
  }
  function namesKey(event) {
    const n = names.all.length, step = { ArrowDown: 1, ArrowUp: -1, PageDown: 8, PageUp: -8 }[event.key];
    if (step) { event.preventDefault(); names.at = Math.abs(step) === 1 ? (names.at + step + n) % n : Math.max(0, Math.min(n - 1, names.at + step)); showName(); return true; }
    if (event.key === "Enter" || event.key === "Tab") { event.preventDefault(); takeName(); return true; }
    if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); shutNames(); return true; }
    return false;
  }

  // ---------- text cells

  function drawText(c, editing) {
    const v = views.get(c.id);
    v.work.replaceChildren();
    v.edit = null;
    v.gutter.replaceChildren();
    if (editing) {
      state.editing = c.id;
      v.edit = editor(c, v);
      add(v.work, v.edit.box);
      add(v.gutter, el("button.nbRun", { type: "button", "aria-label": "Show the text", title: "Show the text", onclick: () => { endText(c); focusCell(c.id); } }, icon("run")));
      return;
    }
    if (state.editing === c.id) state.editing = null;
    const words = el("div.nbText", { translate: "no", dir: "auto", html: N.safe(N.markdown(c.source, c.attachments), D.sanitizeHtml) });
    if (c.type === "raw") { words.innerHTML = ""; words.append(el("pre", {}, c.source)); }
    if (!c.source.trim()) words.replaceChildren(el("p.nbEmptyText", { translate: "yes" }, "An empty text cell."));
    for (const table of words.querySelectorAll("table")) wrap(table);
    add(v.work, words);
    words.addEventListener("dblclick", () => startText(c));
    add(v.gutter, el("button.nbRun", { type: "button", "aria-label": "Edit this text", title: "Edit this text", onclick: () => startText(c) }, icon("pen")));
  }
  function startText(c) {
    if (c.type === "raw") c.type = "raw";
    drawText(c, true);
    const area = views.get(c.id).edit.area;
    area.focus();
    area.setSelectionRange(area.value.length, area.value.length);
  }
  const endText = c => drawText(c, false);

  /** A wide table scrolls in a box of its own, which the keyboard reaches. */
  function wrap(table, name = "Table") {
    const box = el("div.nbWide", { tabindex: "0", role: "region", "aria-label": name });
    table.replaceWith(box);
    box.append(table);
  }

  // ------------------------------------------------------------------------------------------------- outputs

  function drawOutputs(c) {
    const v = views.get(c.id);
    const mark = JSON.stringify([c.outputs, c.count]);
    if (v.drawn === mark) return;
    v.drawn = mark;
    v.out.replaceChildren(...outputsOf(c.outputs, c.count));
    v.out.hidden = !c.outputs.length;
  }

  /** `number`: the one the reader sees beside the cell, which tells its outputs' regions from the others'. */
  function outputsOf(outputs, number = null) {
    const named = label => (number ? tl("{0}, cell {1}", tl(label), `[${number}]`) : tl(label));
    return outputs.map(o => {
      if (o.output_type === "stream") return el(`pre.nbPrinted${o.name === "stderr" ? ".err" : ""}`, { translate: "no", dir: "ltr", tabindex: "0", role: "region", "aria-label": named(o.name === "stderr" ? "Warnings" : "Printed") }, N.plain(N.textOf(o.text)));
      if (o.output_type === "error") {
        const trace = N.plain((o.traceback || []).join("\n")).trim(), short = o.evalue ? `${o.ename}: ${N.plain(o.evalue)}` : String(o.ename || "");
        // What ended the cell first; where it happened under it. A refusal in a sentence has no other place.
        return el(`div.nbError${o.ename === "Stopped" ? ".stopped" : ""}`, { role: "group", "aria-label": named(o.ename === "Stopped" ? "Stopped" : "Error") }, el("p", { translate: "no", dir: "auto" }, o.ename === "Stopped" || o.ename === "Not run" || trace === N.plain(o.evalue) ? el("span", { translate: "yes" }, trace) : short),
          trace && trace !== short && trace !== N.plain(o.evalue) && o.ename !== "Stopped" && o.ename !== "Not run" ? el("details", { open: trace.split("\n").length < 12 }, el("summary", {}, "Where it happened"), el("pre", { translate: "no", dir: "ltr" }, trace)) : null);
      }
      const s = N.shown(o);
      if (!s) return null;
      if (s.form === N.MAP) return mapOutput(s.value, named("Map"));
      if (s.form === "text/html" || s.form === "text/markdown") {
        const box = el("div.nbHtml", { translate: "no", dir: s.form === "text/html" ? "ltr" : "auto", html: N.safe(s.form === "text/html" ? s.value : N.markdown(s.value), D.sanitizeHtml) });
        for (const table of box.querySelectorAll("table")) wrap(table, named("Table"));
        return box;
      }
      if (/^image\//.test(s.form)) {
        const data = s.form === "image/svg+xml" ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(s.value)}` : `data:${s.form};base64,${s.value.replace(/\s/g, "")}`;
        // The cell's words for the picture where it gave any: `metadata.alt`, or what the value prints as when that says something.
        const alt = o.metadata && typeof o.metadata.alt === "string" ? o.metadata.alt : null;
        return el("img.nbPicture", { src: data, alt: alt || "Picture drawn by this cell" });
      }
      return el("pre.nbValue", { translate: "no", dir: "ltr", tabindex: "0", role: "region", "aria-label": named("Value") }, s.form === "application/json" ? JSON.stringify(s.value, null, 2) : N.plain(s.value));
    }).filter(Boolean);
  }

  /** `graticula.map(…)`: the layers by their addresses, read as the reader, and the shapes the cell gave. */
  function mapOutput(m, name) {
    const target = el("div.nbMap", { role: "region", "aria-label": name, tabindex: "0" });
    target.style.blockSize = `${Math.max(160, Math.min(900, Number(m.height) || 420))}px`;
    const says = el("p.nbMapSays", { role: "status" }), box = el("div", {}, target, says);
    const start = () => {
      const G = window.Graticula, ol = window.ol, bad = [];
      const map = new ol.Map({ target, layers: [G.osmLayer(ol)], view: new ol.View({ center: [0, 0], zoom: 1 }), controls: ol.control.defaults.defaults({ rotate: false }) });
      for (const [sel, name] of [[".ol-zoom-in", "Zoom in"], [".ol-zoom-out", "Zoom out"], [".ol-attribution button", "Map credits"]]) for (const b of target.querySelectorAll(sel)) { b.setAttribute("aria-label", name); b.title = name; }
      // The page scrolls past a map; Ctrl and the wheel is what a map on a page takes.
      for (const i of map.getInteractions().getArray().slice()) if (i instanceof ol.interaction.MouseWheelZoom) { map.removeInteraction(i); map.addInteraction(new ol.interaction.MouseWheelZoom({ condition: e => e.originalEvent.ctrlKey || e.originalEvent.metaKey })); }
      new ResizeObserver(() => map.updateSize()).observe(target);
      let all = ol.extent.createEmpty();
      const fit = extent => {
        if (!extent || ol.extent.isEmpty(extent) || !extent.every(Number.isFinite)) return;
        all = ol.extent.extend(all, extent);
        map.updateSize();
        map.getView().fit(all, { padding: [24, 24, 24, 24], maxZoom: 17 });
      };
      const failed = (l, e) => { bad.push(l); says.textContent = t("A layer could not be read: {0}", e.message || ""); };
      const colours = ["#1f5fa8", "#b8422e", "#2f7a55", "#92620d", "#6b3fa0", "#0b6157"];
      (Array.isArray(m.layers) ? m.layers : []).slice(0, 20).forEach((l, i) => {
        const colour = colours[i % colours.length];
        if (l.geojson) {
          try {
            const source = new ol.source.Vector({ features: new ol.format.GeoJSON().readFeatures(l.geojson, { dataProjection: "EPSG:4326", featureProjection: "EPSG:3857" }) });
            map.addLayer(new ol.layer.Vector({ source, zIndex: i + 1, style: new ol.style.Style({ stroke: new ol.style.Stroke({ color: colour, width: 2 }), fill: new ol.style.Fill({ color: colour + "33" }),
              image: new ol.style.Circle({ radius: 5, fill: new ol.style.Fill({ color: colour }), stroke: new ol.style.Stroke({ color: "#fff", width: 1.5 }) }) }) }));
            fit(source.getExtent());
          } catch (e) { failed(l, e); }
          return;
        }
        // Only this server's own services: an address elsewhere in the file is not one a notebook wrote.
        const path = String(l.address || "");
        if (!/^\/rest\/services\/[^?#]+$/.test(path)) return;
        api(`${path}?f=json`).then(about => {
          fit(G.mercatorExtent(ol, about.fullExtent || about.extent));
          if (/\/ImageServer$/i.test(path)) { const made = G.imageLayer(ol, { kind: "imagery", url: path, fetchFn: signed }); made.layer.setZIndex(i + 1); map.addLayer(made.layer); return; }
          const source = G.featureSource(ol, { url: path, readJson: u => api(u), idField: about.objectIdField || "objectid", fields: ["*"], onError: e => failed(l, e) });
          const look = G.rendererLook(ol, about.drawingInfo, colour);
          map.addLayer(new ol.layer.Vector({ source, zIndex: i + 1, style: look.style }));
        }).catch(e => failed(l, e));
      });
    };
    // Drawn when it comes near: a long notebook may hold many.
    const seen = new IntersectionObserver(on => { if (on.some(e => e.isIntersecting)) { seen.disconnect(); start(); } }, { rootMargin: "400px" });
    seen.observe(target);
    return box;
  }

  // ------------------------------------------------------------------------------------------------- the toolbar

  const busy = () => [...state.states.values()].some(s => s === "queued" || s === "running");
  const mayRun = () => !!(state.about && state.about.mayRun);

  function drawTools() {
    const bar = $("nbTools");
    if (!bar.firstChild) {
      const button = (id, label, mark, act, words = true) => el("button", { type: "button", id, "aria-label": words ? null : label, title: words ? null : label, onclick: act }, icon(mark), words ? el("span", {}, label) : null);
      add(bar, el("div.nbRow", {},
        el("span.nbGroup", {}, button("nbAddCode", "Code", "plus", () => insert("code")), button("nbAddText", "Text", "plus", () => insert("markdown")), button("nbAddData", "Data", "data", dataDialog)),
        el("span.nbGroup", {}, button("nbUp", "Move the cell up", "up", () => shift(-1), false), button("nbDown", "Move the cell down", "down", () => shift(1), false), button("nbDelete", "Delete the cell", "bin", removeCell, false), menu("nbCellMenu", "Cell", cellMenu))),
        el("div.nbRow.nbRunRow", {},
        el("span.nbGroup", {}, button("nbRunAll", "Run all", "run", () => runCells(state.doc.cells.filter(c => c.type === "code").map(c => c.id))), button("nbStop", "Stop", "stop", stop), menu("nbPython", "Python", pythonMenu)),
        el("p.nbPythonSays", { id: "nbPythonSays" })));
      if (!mayRun()) $("nbPython").parentNode.hidden = true;
    }
    const c = cellOf(state.chosen), i = c ? placeOf(c.id) : 0, off = (id, no) => { $(id).disabled = no; };
    off("nbUp", !c || i === 1); off("nbDown", !c || i === state.doc.cells.length); off("nbDelete", !c);
    off("nbRunAll", !mayRun() || !state.doc.cells.some(x => x.type === "code")); off("nbStop", !busy());
    for (const v of views.values()) if (v.count) v.run.disabled = !mayRun();
    const s = state.session, lost = state.misses > 1, waits = s && s.state === "starting" && s.waits && Date.now() - s.started > 3000;
    $("nbPythonSays").textContent = !state.about ? "" : !mayRun() ? "" : lost ? "The server does not answer" : waits ? "Waiting: the server has no room for another notebook yet" : !s ? "Python is not running" : s.state === "starting" ? "Python is starting…" : s.state === "ended" ? "Python has stopped" : busy() ? "Python is running a cell" : "Python is ready";
    $("nbPythonSays").dataset.state = lost || !s || s.state === "ended" ? "off" : s.state === "starting" || busy() ? "busy" : "on";
  }

  /** A button and the list under it: arrows go through it, Escape leaves it. */
  function menu(id, label, items) {
    const list = el("div.nbMenuList", { role: "menu", "aria-labelledby": id, tabindex: "-1", hidden: true });
    const button = el("button", { type: "button", id, "aria-haspopup": "menu", "aria-expanded": "false" }, el("span", {}, label), el("span.nbCaret", { "aria-hidden": "true" }, "▾"));
    const box = el("span.nbMenu", {}, button, list);
    const shut = back => { list.hidden = true; button.setAttribute("aria-expanded", "false"); if (back) button.focus(); };
    const open = last => {
      list.replaceChildren(...items().filter(Boolean).map(([words, act, how = {}]) => el("button", { type: "button", role: how.checked === undefined ? "menuitem" : "menuitemcheckbox", "aria-checked": how.checked === undefined ? null : String(how.checked), tabindex: "-1", disabled: how.off || null,
        onclick: () => { shut(true); act(); } }, words)));
      list.hidden = false;
      button.setAttribute("aria-expanded", "true");
      list.style.translate = "";
      list.style.maxBlockSize = "";
      const r = list.getBoundingClientRect(), over = r.right > innerWidth - 4 ? innerWidth - 4 - r.right : 0;
      list.style.translate = `${Math.max(4 - r.left, over)}px 0`;
      list.style.maxBlockSize = `${Math.max(150, innerHeight - r.top - 8)}px`;
      const on = [...list.querySelectorAll("button:not(:disabled)")];
      (on[last ? on.length - 1 : 0] || list).focus();
    };
    button.addEventListener("click", () => (list.hidden ? open() : shut()));
    button.addEventListener("keydown", e => { if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); open(e.key === "ArrowUp"); } });
    list.addEventListener("keydown", e => {
      const on = [...list.querySelectorAll("button:not(:disabled)")], i = on.indexOf(document.activeElement);
      const to = { ArrowDown: (i + 1) % on.length, ArrowUp: (i - 1 + on.length) % on.length, Home: 0, End: on.length - 1 }[e.key];
      if (to !== undefined) { e.preventDefault(); on[to]?.focus(); }
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); shut(true); }
      if (e.key === "Tab") shut();
    });
    box.addEventListener("focusout", e => { if (!box.contains(e.relatedTarget)) shut(); });
    return box;
  }

  const cellMenu = () => {
    const c = cellOf(state.chosen);
    if (!c) return [["No cell is chosen", () => {}, { off: true }]];
    const code = c.type === "code";
    return [
      ["Copy the cell below", () => { const twin = N.duplicate(state.doc, c.id); touched(); arrange(); focusCell(twin.id); }],
      [code ? "Make it text" : "Make it code", () => { state.states.delete(c.id); N.retype(c, code ? "markdown" : "code"); if (state.editing === c.id) state.editing = null; views.get(c.id).box.remove(); views.delete(c.id); touched(); arrange(); focusCell(c.id); }],
      code ? ["Its values may be set by a run", () => {
        const on = !N.isParameters(c);
        for (const x of state.doc.cells) if (N.isParameters(x)) { N.setParameters(x, false); drawMark(x); }
        N.setParameters(c, on);
        drawMark(c);
        touched();
      }, { checked: N.isParameters(c) }] : null,
      code ? ["Run it and all below", () => runCells(state.doc.cells.slice(placeOf(c.id) - 1).filter(x => x.type === "code").map(x => x.id)), { off: !mayRun() }] : null,
      code ? ["Clear its output", () => clear([c]), { off: !c.outputs.length }] : null,
      ["Clear every output", () => clear(state.doc.cells), { off: !state.doc.cells.some(x => x.outputs.length) }],
      state.gone.length ? ["Bring back the deleted cell", bringBack] : null,
      ["Keyboard shortcuts", keysDialog],
      ["Download the notebook", download],
    ];
  };
  const pythonMenu = () => {
    const off = !state.session || state.session.state === "ended";
    return [
      ["Restart", () => restart(false), { off: off || !mayRun() }],
      ["Restart and run all", () => restart(true), { off: !mayRun() }],
      ["Shut down", shutDown, { off }],
      state.about && state.about.packages && state.about.packages.length ? ["Packages", packagesDialog] : null,
    ];
  };
  /** What a cell may import where notebooks run (ADR-396): the server's own packages and the ones an administrator added. */
  function packagesDialog() {
    const all = state.about.packages, count = el("p.nbHint", { role: "status" }), list = el("ul.nbPackages", { tabindex: "0", "aria-label": "Packages" });
    const find = el("input", { type: "search", id: "nbPackageFind", autocomplete: "off", spellcheck: "false" });
    const draw = () => {
      const words = find.value.trim().toLowerCase(), some = all.filter(p => p.name.toLowerCase().includes(words));
      list.replaceChildren(...some.map(p => el("li", { translate: "no" }, el("b", {}, p.name), el("span", { dir: "ltr" }, p.version))));
      list.hidden = !some.length;
      count.textContent = some.length ? t("{0} of {1} packages", some.length, all.length) : t("No package here has that in its name.");
    };
    find.addEventListener("input", draw);
    draw();
    dialog(t("Packages of Python {0}", state.about.python), [
      el("p.nbHint", {}, "A cell may import any of these. An administrator can add others."),
      el("div.nbField", {}, el("label", { for: "nbPackageFind" }, "Find a package"), find), count, list], []);
    find.focus();
  }

  function insert(type, source = "", where = state.chosen) {
    const c = N.insert(state.doc, type, where ?? undefined, source);
    if (type === "markdown") state.editing = c.id;
    touched();
    arrange();
    focusCell(c.id, true);
    return c;
  }
  function shift(by) {
    const c = cellOf(state.chosen);
    if (!c || !N.move(state.doc, c.id, by)) return;
    const back = document.activeElement;
    touched();
    arrange();
    views.get(c.id).box.scrollIntoView({ block: "nearest" });
    // At the end of the list the button that was pressed is off, and would drop the focus.
    if (back && back.disabled) focusCell(c.id); else back?.focus?.({ preventScroll: true });
    heard(t("Cell {0} of {1}", placeOf(c.id), state.doc.cells.length));
  }
  function removeCell() {
    const c = cellOf(state.chosen);
    if (!c) return;
    const from = N.remove(state.doc, c.id);
    state.gone.push(from);
    state.states.delete(c.id);
    state.chosen = (state.doc.cells[from.at] || state.doc.cells[from.at - 1])?.id || null;
    touched();
    arrange();
    if (state.chosen) focusCell(state.chosen); else $("nbAddCode").focus();
    heard(t("The cell was deleted. Bring back the deleted cell is in the Cell menu."));
  }
  function bringBack() {
    const g = state.gone.pop();
    if (!g) return;
    state.doc.cells.splice(Math.min(g.at, state.doc.cells.length), 0, g.cell);
    touched();
    arrange();
    focusCell(g.cell.id);
  }
  function clear(cells) {
    for (const c of cells) if (c.type === "code") { c.outputs = []; c.count = null; drawOutputs(c); drawState(c); }
    touched();
    heard(t("Cleared."));
  }
  function download() {
    const url = URL.createObjectURL(new Blob([JSON.stringify(N.write(state.doc), null, 1)], { type: "application/x-ipynb+json" }));
    const a = el("a", { href: url, download: `${state.item.title.replace(/[\\/:*?"<>|]+/g, " ").trim() || "notebook"}.ipynb` });
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  // ---------- keys on a cell, as notebooks have them

  let last = { key: "", at: 0 };
  function cellKey(event, c) {
    const enter = event.key === "Enter", keys = event.ctrlKey || event.metaKey;
    if (enter && (event.shiftKey || keys || event.altKey)) {
      event.preventDefault();
      if (c.type === "code") { if (!runCells([c.id])) return; } else if (state.editing === c.id) endText(c);
      if (event.altKey) { insert("code", "", c.id); return; }
      if (event.shiftKey) {
        const next = state.doc.cells[placeOf(c.id)];
        if (next) focusCell(next.id, next.type === "code" && event.target.matches("textarea")); else insert("code", "", c.id);
      } else if (c.type !== "code") focusCell(c.id);
      return;
    }
    // One key alone acts only while the cell itself has the focus, not a field or a button in it.
    if (event.target !== views.get(c.id).box || keys || event.altKey) return;
    // Another alphabet's keyboard gives its own letters: then the key's place on the board is what counts.
    const key = event.key.length > 1 ? event.key : /^[a-z]$/i.test(event.key) ? event.key.toLowerCase() : /^Key[A-Z]$/.test(event.code) ? event.code.slice(3).toLowerCase() : event.key;
    const twice = last.key === key && Date.now() - last.at < 800;
    last = { key: twice ? "" : key, at: Date.now() };
    const go = by => { const to = state.doc.cells[placeOf(c.id) - 1 + by]; if (to) focusCell(to.id); };
    const act = {
      Enter: () => (c.type === "code" ? focusCell(c.id, true) : startText(c)), ArrowUp: () => go(-1), ArrowDown: () => go(1), k: () => go(-1), j: () => go(1),
      a: () => insert("code", "", placeOf(c.id) > 1 ? state.doc.cells[placeOf(c.id) - 2].id : null), b: () => insert("code", "", c.id), z: bringBack,
      d: () => { if (twice) removeCell(); }, m: () => (c.type === "code" ? cellMenu()[1][1]() : null), y: () => (c.type !== "code" ? cellMenu()[1][1]() : null),
    }[key];
    if (act) { event.preventDefault(); act(); }
  }

  function keysDialog() {
    const rows = [["Shift + Enter", "Run the cell and go to the next"], ["Ctrl + Enter", "Run the cell and stay"], ["Alt + Enter", "Run the cell and add one below"], ["Ctrl + S", "Save"],
      ["Ctrl + Space", "Offer names, from what the notebook has run"], ["Tab", "Set the lines in, inside a cell's code"], ["Ctrl + /", "Make the lines a comment, or no longer one"], ["Esc", "Leave the code for its cell; Tab then goes on through the page"],
      ["Enter", "On a cell: write in it"], ["↑ ↓", "On a cell: the one above or below"], ["A, B", "On a cell: add one above or below"], ["D, D", "On a cell: delete it"], ["Z", "On a cell: bring back the deleted one"], ["M, Y", "On a cell: make it text, or code"]];
    const box = dialog("Keyboard shortcuts", el("dl.nbKeys", {}, rows.map(([k, w]) => [el("dt", {}, k.split(" + ").map((p, i) => [i ? " + " : null, el("kbd", { translate: "no" }, p)])), el("dd", {}, w)])),
      el("button.primary", { type: "button", onclick: () => box.close() }, "Close"));
  }

  // ------------------------------------------------------------------------------------------------- running

  /** Whether the reader takes a notebook that is somebody else's as their own to run: asked once, before its first cell. */
  async function trust() {
    if (state.trusted) return true;
    state.trusted = await ask("Run this notebook as you?", [
      t("Another member wrote it, and its cells run with what you may do: they can read what you can read, and change and publish as you."),
      t("Read its code first. This is asked once each time you open it."),
    ], "Run it");
    return state.trusted;
  }

  function runCells(ids) {
    if (!mayRun() || !ids.length) return false;
    send(ids);
    return true;
  }
  async function send(ids) {
    if (!(await trust())) return;
    const cells = ids.map(cellOf).filter(c => c && c.source.trim());
    if (!cells.length) return;
    state.failed = null;
    for (const c of state.doc.cells) if (state.states.get(c.id) === "skipped") { state.states.delete(c.id); drawState(c); }
    for (const c of cells) { state.states.set(c.id, "queued"); state.sequences.set(c.id, Infinity); drawState(c); }
    drawTools();
    try {
      await start();
      try { await api(`${HERE}/session/cells`, { json: { cells: cells.map(c => ({ id: c.id, code: c.source })) } }); }
      catch (e) {
        // It ended between two looks — an idle hour, a server restarted — and is started again once.
        if (e.status !== 409) throw e;
        state.session = null;
        await start();
        await api(`${HERE}/session/cells`, { json: { cells: cells.map(c => ({ id: c.id, code: c.source })) } });
      }
      say("");
      for (const c of cells) state.sequences.set(c.id, 0);
      poll(true);
    } catch (e) {
      for (const c of cells) { state.states.delete(c.id); state.sequences.delete(c.id); drawState(c); }
      drawTools();
      went("The cells were not run: {0}", e, t("You are no longer signed in. Sign in in another tab, then run the cells again."));
      if (e.full) await openDialog(t("Run the cells again."));
    }
  }
  /** As many run as one member may have: which they are, and a way to end one. `then` is what to do when there is room. */
  async function openDialog(then) {
    let about;
    try { about = await api("/content/notebooks"); } catch { return; }
    if (about.open.length < about.perMember) return;
    say("");
    const list = el("ul.nbOpen"), many = el("p", {}, t("You have {0} running, which is as many as one member may. Shut one down to go on.", about.open.length)), box = dialog("Too many notebooks are running", [many, list],
      el("button", { type: "button", onclick: () => box.close() }, "Close"));
    const draw = () => list.replaceChildren(...about.open.map(o => el("li", {},
      el("span", {}, o.title ? el("a", { href: `/studio/notebook.html?id=${encodeURIComponent(o.item)}`, target: "_blank", rel: "opener", translate: "no", dir: "auto" }, o.title) : el("span", {}, "A notebook that is no longer shared with you"), o.run ? [" ", el("span.nbChip", {}, "Whole run")] : null),
      el("button", { type: "button", "aria-label": o.title ? t("Shut down {0}", o.title) : null, onclick: async () => {
        try { await api(`/content/notebooks/${o.item}/${o.run ? `runs/${o.run}` : "session"}`, { method: "DELETE" }); }
        catch (e) { box.says(t("It could not be stopped: {0}", e.message), true); return; }
        about.open = about.open.filter(x => x !== o);
        draw();
        many.hidden = about.open.length < about.perMember;
        box.says(`${tl("There is room now.")} ${tl(then)}`);
        box.querySelector("footer button").focus();
      } }, "Shut down"))));
    draw();
  }
  async function start() {
    if (state.session && state.session.state !== "ended") return;
    state.session = { state: "starting" };
    drawTools();
    heard(t("Python is starting…"));
    try { state.session = (await api(`${HERE}/session`, { method: "POST" })).session; } catch (e) { state.session = null; e.full = e.status === 409; throw e; }
    state.version = 0;
    state.sequences = new Map([...state.sequences].map(([k]) => [k, 0]));
  }

  async function stop() {
    try { await api(`${HERE}/session/stop`, { method: "POST" }); say(""); heard(t("Stopping…")); poll(true); } catch (e) { say(t("It could not be stopped: {0}", e.message), true); }
  }
  async function shutDown() {
    if ((state.ranAny || busy()) && !(await ask("Shut Python down?", [t("What the cells have named is forgotten. The cells and what is under them stay.")], "Shut down"))) return;
    try { await api(`${HERE}/session`, { method: "DELETE" }); } catch (e) { say(t("It could not be stopped: {0}", e.message), true); return; }
    ended(null);
    heard(t("Python has stopped"));
  }
  async function restart(all) {
    if (state.session && state.session.state !== "ended" && (state.ranAny || busy())
      && !(await ask("Restart Python?", [t("What the cells have named is forgotten. The cells and what is under them stay.")], all ? "Restart and run all" : "Restart"))) return;
    try {
      if (state.session) await api(`${HERE}/session`, { method: "DELETE" });
      ended(null);
      if (all) runCells(state.doc.cells.filter(c => c.type === "code").map(c => c.id));
      else { if (!(await trust())) return; await start(); poll(true); }
    } catch (e) { say(t("Python was not restarted: {0}", e.message), true); }
  }
  /** Python is gone: what waited does not run, and why is said when nobody asked for it. */
  function ended(why) {
    state.session = null;
    state.ranAny = false;
    state.misses = 0;
    state.version = 0;
    state.sequences.clear();
    state.states.clear();
    for (const c of state.doc.cells) drawState(c);
    drawTools();
    say(why || "", !!why);
  }

  /** Reads what is new of the session: soon again while cells run, seldom while none do. */
  async function poll(now = false) {
    clearTimeout(state.polling);
    if (!state.session) return;
    if (!now) { state.polling = setTimeout(() => poll(true), state.session.state === "starting" || busy() ? 350 : 15000); return; }
    const asked = state.session.id;
    let got;
    try { got = await api(`${HERE}/session/cells?after=${state.version}${asked ? `&session=${asked}` : ""}`); }
    catch (e) {
      if (state.out) { ended(null); say(t("You are no longer signed in. Sign in in another tab, then run the cells again."), true, signInLink()); return; }
      if (e.status === 403) { ended(e.message); return; }
      state.misses++;
      // Once may be a moment; twice is told, and Python is no longer shown as if it went on.
      if (state.misses === 2) { say(t("The server does not answer. Trying again…"), true); drawTools(); }
      state.polling = setTimeout(() => poll(true), 3000);
      return;
    }
    if (state.misses > 1) say("");
    state.misses = 0;
    if (!state.session || state.session.id !== asked) return;
    take(got.cells);
    state.version = got.version;
    if (!got.session || got.session.state === "ended") { ended(got.session ? got.session.why : null); return; }
    if (state.session.state === "starting" && got.session.state === "ready") heard(t("Python is ready"));
    state.session = got.session;
    drawTools();
    poll();
  }

  /** What the server says of the cells, put in the notebook. A cell sent twice answers with its last sending. */
  function take(cells) {
    const was = busy();
    for (const a of cells) {
      const c = cellOf(a.cell);
      if (!c || c.type !== "code" || a.sequence < (state.sequences.get(c.id) || 0)) continue;
      state.sequences.set(c.id, a.sequence);
      const before = state.states.get(c.id);
      if (a.state === "queued" || a.state === "running") state.states.set(c.id, a.state);
      else if (a.state === "skipped") { state.states.set(c.id, "skipped"); drawState(c); continue; }
      else { state.states.set(c.id, a.state === "ok" ? "" : a.state === "stopped" ? "stopped" : "error"); state.ranAny = true; if (a.state !== "ok" && before) state.failed = c.id; }
      if (a.state === "queued") { drawState(c); continue; }
      const outputs = joined(a.outputs);
      if (JSON.stringify([c.outputs, c.count]) !== JSON.stringify([outputs, a.count])) { c.outputs = outputs; c.count = a.count; touched(false); }
      drawOutputs(c);
      drawState(c);
    }
    if (!was || busy()) return;
    const failed = cellOf(state.failed), stopped = failed && state.states.get(failed.id) === "stopped", number = failed && `[${failed.count}]`;
    if (!failed) heard(t("Finished."));
    else if (![...state.states.values()].includes("skipped")) heard(stopped ? t("Cell {0} was stopped.", number) : t("Cell {0} failed.", number));
    // It may be far from where the reader looks: said in sight, with the way to it.
    else say(stopped ? t("Cell {0} was stopped. The cells after it were not run.", number) : t("Cell {0} failed. The cells after it were not run.", number), !stopped,
      el("button", { type: "button", onclick: () => focusCell(failed.id) }, "Go to the cell"));
  }
  /** Printed text comes in pieces; the file keeps it as one. */
  function joined(outputs) {
    const made = [];
    for (const o of outputs) {
      const p = made[made.length - 1];
      if (o.output_type === "stream" && p && p.output_type === "stream" && p.name === o.name) p.text = N.textOf(p.text) + N.textOf(o.text); else made.push({ ...o });
    }
    return made;
  }

  // ------------------------------------------------------------------------------------------------- the item

  const root = owner => `/sharing/rest/content/users/${encodeURIComponent(owner)}`;

  /** A notebook as a file of the form: with its pictures it is often larger than a field may be. */
  function filed(text, fields = {}) {
    const form = new FormData();
    for (const [k, v] of Object.entries({ f: "json", ...fields })) form.append(k, v);
    form.append("file", new Blob([text], { type: "application/x-ipynb+json" }), "notebook.ipynb");
    return form;
  }

  async function save() {
    if (!state.manages) { if (signedIn()) copyDialog(); else say(t("Your changes are not kept. Download the notebook to keep them."), true); return; }
    if (state.saving) return;
    state.saving = true;
    drawSaved();
    try {
      const now = await api(`/sharing/rest/content/items/${ITEM_ID}?f=json`);
      if (now.modified !== state.item.modified && !state.overwrite) {
        state.overwrite = true;
        say(t("Not saved: this notebook was changed in another tab, by a run or by someone else since you opened it. Press Save again to put yours in its place, or reload the page to go on from theirs."), true);
        return;
      }
      const text = JSON.stringify(N.write(state.doc));
      await api(`${root(state.item.owner)}/items/${ITEM_ID}/update`, { form: filed(text) });
      state.item = { ...state.item, modified: (await api(`/sharing/rest/content/items/${ITEM_ID}?f=json`)).modified };
      state.overwrite = false;
      state.dirty = state.wrote = JSON.stringify(N.write(state.doc)) !== text;
      say("");
      heard(t("Saved"));
    } catch (e) {
      went("Not saved: {0}. Your changes are still here; try Save again.", e, t("Not saved: you are no longer signed in. Sign in in another tab, then press Save again."));
    } finally {
      state.saving = false;
      drawSaved();
    }
  }

  function copyDialog() {
    const name = el("input", { type: "text", id: "nbCopyName", maxlength: "250", value: t("Copy of {0}", state.item.title), dir: "auto" });
    const box = dialog("Save a copy", [el("p", {}, "The copy is yours: only you see it until you share it."), el("div.nbField", {}, el("label", { for: "nbCopyName" }, "Title"), name)],
      [el("button", { type: "button", onclick: () => box.close() }, "Cancel"), el("button.primary", { type: "button", onclick: async event => {
        const title = name.value.trim(), button = event.currentTarget;
        if (!title) { wrong(name, "Give the copy a title."); return; }
        button.disabled = true;
        box.says("Saving…");
        try {
          const made = await api(`${root(state.me.name)}/addItem`, { form: filed(JSON.stringify(N.write(state.doc)), { type: "Notebook", title, typeKeywords: "Notebook, Python" }) });
          state.dirty = state.wrote = false;
          location.assign(`/studio/notebook.html?id=${encodeURIComponent(made.id)}`);
        } catch (e) {
          if (state.out) { box.says(t("The copy was not made: you are no longer signed in. Sign in in another tab, then press Save the copy again."), true); box.querySelector(".nbDialogSays").append(" ", signInLink()); }
          else box.says(t("The copy was not made: {0}", e.message), true);
          button.disabled = false;
        }
      } }, "Save the copy")]);
    name.select();
  }

  /** Adds a cell that reads a layer or an image: found by its words, written by its address. */
  function dataDialog() {
    const words = el("input", { type: "search", id: "nbDataWords", autocomplete: "off", dir: "auto" }), list = el("ul.nbFound");
    const box = dialog("Add data", [el("div.nbField", {}, el("label", { for: "nbDataWords" }, "Search the layers and images you may read"), words), list], el("button", { type: "button", onclick: () => box.close() }, "Close"));
    let asked = 0;
    const look = async () => {
      const mine = ++asked, text = words.value.trim().replace(/["():]/g, " ");
      box.says("Searching…");
      try {
        const got = await api("/sharing/rest/search", { form: { q: `${text ? `(${text}) AND ` : ""}(type:"Feature Service" OR type:"Image Service")`, num: "30", sortField: "modified", sortOrder: "desc" } });
        if (mine !== asked) return;
        const here = (got.results || []).filter(r => r.url && new URL(r.url, location.href).origin === location.origin);
        list.replaceChildren(...here.map(r => el("li", {}, el("button", { type: "button", onclick: () => { box.close(); insert("code", snippet(r)); } },
          el("strong", { translate: "no", dir: "auto" }, r.title), el("span", {}, r.type === "Image Service" ? "Image" : "Layer"), " ", el("span.nbOwner", { translate: "no" }, r.owner)))));
        box.says(here.length ? "" : "Nothing was found.");
      } catch (e) { if (mine === asked) box.says(t("The search failed: {0}", e.message), true); }
    };
    let wait = 0;
    words.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 300); });
    words.focus();
    look();
  }
  function snippet(r) {
    const address = decodeURIComponent(new URL(r.url, location.href).pathname.replace(/^.*?\/rest\/services\//, "")).replace(/\/(Feature)Server$/, "");
    const name = (r.title.normalize("NFKD").replace(/[^A-Za-z0-9]+/g, "_").replace(/^_+|_+$/g, "").toLowerCase().replace(/^(\d)/, "_$1") || "data").slice(0, 30);
    return r.type === "Image Service" ? `import graticula, rasterio\n\n${name} = rasterio.open(graticula.raster(${JSON.stringify(address)}))\n${name}.profile`
      : `import graticula\n\n${name} = graticula.layer(${JSON.stringify(address)})\n${name}.head()`;
  }

  // ------------------------------------------------------------------------------------------------- whole runs

  /** The fields for the values a run may be given: `{ box, read }`; an empty list has none. */
  function valueFields(given = {}) {
    const all = N.parametersOf(state.doc);
    const inputs = all.map((p, i) => {
      const value = given[p.name] ?? p.value, id = `nbValue${i}`;
      return { p, id, input: p.kind === "yes" ? el("input", { type: "checkbox", id, checked: value === true || null }) : el("input", { type: p.kind === "number" ? "number" : "text", step: "any", id, value: String(value), dir: "auto" }) };
    });
    const box = inputs.length ? el("fieldset.nbValues", {}, el("legend", {}, "Values"), inputs.map(({ p, id, input }) => (p.kind === "yes" ? el("div.nbCheck", {}, input, el("label", { for: id, translate: "no" }, p.name)) : el("div.nbField", {}, el("label", { for: id, translate: "no" }, p.name), input))))
      : el("p.nbHint", {}, "To run it with other values, choose a cell that names them and set “Its values may be set by a run” in the Cell menu.");
    return { box, read: () => {
      const values = {};
      for (const { p, input } of inputs) {
        const v = p.kind === "yes" ? input.checked : p.kind === "number" ? (input.value.trim() === "" ? NaN : Number(input.value)) : input.value;
        if (p.kind === "number" && !Number.isFinite(v)) { wrong(input, t("{0} needs a number.", p.name)); return null; }
        if (v !== p.value) values[p.name] = v;
      }
      return values;
    } };
  }
  const runState = r => (r.state === "starting" ? "Waiting" : r.state === "ready" ? (r.stopping ? "Stopping…" : "Running") : r.failed ? "Failed" : "Finished");

  function runsDialog() {
    const values = valueFields(), keep = el("input", { type: "checkbox", id: "nbKeep" }), rows = el("div.nbRunRows"), shown = el("div", { hidden: true });
    const form = el("div", {}, el("p", {}, "A whole run starts Python anew, runs every cell in order and stops at the first that fails. It goes on when you close this page."),
      state.dirty ? el("p.nbWarn", {}, state.manages ? "It runs the notebook as it was last saved, without your unsaved changes." : "It runs the notebook as its owner saved it, without your changes.") : null,
      mayRun() ? values.box : null, mayRun() && state.manages ? el("div.nbCheck", {}, keep, el("label", { for: "nbKeep" }, "Write what the cells answer into the notebook")) : null,
      !mayRun() && state.about.why ? el("p.nbHint", { id: "nbRunsWhy" }, state.about.why) : null);
    const go = el("button.primary", { type: "button", onclick: async () => {
      const parameters = values.read();
      if (!parameters || !(await trust())) return;
      go.disabled = true;
      try { await api(`${HERE}/runs`, { json: { parameters, keep: keep.checked } }); begun = true; box.says("The run has started."); }
      catch (e) { box.says(t("It was not run: {0}", e.message), true); if (e.status === 409) await openDialog(t("Run it whole again.")); }
      go.disabled = false;
      read();
    } }, "Run it whole");
    if (!mayRun()) { go.disabled = true; go.setAttribute("aria-describedby", "nbRunsWhy"); }
    const list = el("div", {}, form, el("h3", {}, "Whole runs"), rows);
    const box = dialog("Whole runs", [list, shown], [el("button", { type: "button", onclick: () => box.close() }, "Close"), go], { wide: true });
    let timer = 0, mark = "", begun = false;
    const read = async () => {
      clearTimeout(timer);
      if (!box.isConnected) return;
      let runs;
      try { runs = (await api(`${HERE}/runs`)).runs; } catch (e) { rows.replaceChildren(el("p.bad", {}, t("The runs could not be read: {0}", e.message))); return; }
      if (runs.some(r => r.state !== "ended")) timer = setTimeout(read, 1500);
      const next = JSON.stringify(runs);
      if (next === mark) return;
      if (mark && !runs.some(r => r.state !== "ended")) { box.says(!begun || !runs[0] ? "" : runs[0].failed ? "The run failed." : "The run has finished.", begun && !!runs[0]?.failed); begun = false; }
      mark = next;
      const at = rows.contains(document.activeElement) ? document.activeElement.dataset.key : null;
      rows.replaceChildren(runs.length ? el("table.nbTable", {}, el("thead", {}, el("tr", {}, ["Started", "By", "State", "Took", ""].map(w => el("th", { scope: "col" }, w || el("span.vh", {}, "Actions"))))),
        el("tbody", {}, runs.map(r => el("tr", {}, el("td", {}, clock(r.started), r.task ? [" ", el("span.nbChip", {}, "Scheduled")] : null), el("td", {}, theirs(r.by)),
          el("td", {}, el("span.nbRunState", { "data-state": r.state === "ended" ? (r.failed ? "bad" : "good") : "now" }, runState(r)), r.why ? el("span.nbWhy", {}, r.why) : null), el("td", {}, r.ended ? lasted((r.ended - r.started) / 1000) : ""),
          el("td.nbActsCell", {}, el("div.nbRowActs", {}, r.state === "ended" ? el("button", { type: "button", "data-key": "o" + r.id, onclick: () => open(r) }, "Open") : el("button", { type: "button", "data-key": "s" + r.id, onclick: async () => { try { await api(`${HERE}/runs/${r.id}`, { method: "DELETE" }); } catch (e) { box.says(e.message, true); } read(); } }, "Stop")))))))
        : el("p.nbHint", {}, "It has not been run whole yet."));
      if (at) (rows.querySelector(`[data-key="${at}"]`) || rows.querySelector(`[data-key="o${at.slice(1)}"]`))?.focus();
    };
    const open = async r => {
      box.says("Loading…");
      try {
        const got = await api(`${HERE}/runs/${r.id}`);
        const given = r.parameters && Object.keys(r.parameters).length ? el("dl.nbGiven", { translate: "no" }, Object.entries(r.parameters).map(([k, v]) => [el("dt", {}, k), el("dd", {}, String(v))])) : null;
        const back = el("button", { type: "button", onclick: () => { shown.hidden = true; shown.replaceChildren(); list.hidden = false; go.hidden = false; rows.querySelector(`[data-key="o${r.id}"]`)?.focus(); } }, "Back to the runs");
        shown.replaceChildren(back, el("h3", {}, clock(r.started)), r.why ? el("p.nbWarn", {}, r.why) : "", given || "",
          ...got.cells.filter(c => c.cell !== "given-parameters").map(c => el("div.nbRunCell", {}, c.state !== "skipped" && c.count ? el("p.nbCount", {}, el("bdi", { translate: "no", title: t("Run as number {0}", c.count) }, `[${c.count}]`)) : null, el("pre.nbRunCode", { translate: "no", dir: "ltr", tabindex: "0", role: "region", "aria-label": c.count ? tl("{0}, cell {1}", tl("Code"), `[${c.count}]`) : tl("Code"), html: N.painted(c.code) }), c.state === "skipped" ? el("p.nbHint", {}, "Not run.") : outputsOf(c.outputs, c.count))));
        list.hidden = true;
        go.hidden = true;
        shown.hidden = false;
        box.says("");
        back.focus();
      } catch (e) { box.says(t("The run could not be read: {0}", e.message), true); }
    };
    read();
  }

  // ------------------------------------------------------------------------------------------------- the schedule

  const DAYS = [["MON", "Monday"], ["TUE", "Tuesday"], ["WED", "Wednesday"], ["THU", "Thursday"], ["FRI", "Friday"], ["SAT", "Saturday"], ["SUN", "Sunday"]];
  const two = n => String(n).padStart(2, "0");
  function whenSaid(c) {
    const w = N.whenOf(c);
    if (!w) return t("Cron {0} (UTC)", [c.minute, c.hour, c.dayOfMonth, c.month, c.dayOfWeek].join(" "));
    const at = `${two(w.hour ?? 0)}:${two(w.minute)}`;
    return w.every === "hour" ? t("Every hour at minute {0}", w.minute) : w.every === "day" ? t("Every day at {0} UTC", at) : w.every === "month" ? t("Every month on day {0} at {1} UTC", w.day, at)
      : ({ MON: t("Every Monday at {0} UTC", at), TUE: t("Every Tuesday at {0} UTC", at), WED: t("Every Wednesday at {0} UTC", at), THU: t("Every Thursday at {0} UTC", at), FRI: t("Every Friday at {0} UTC", at), SAT: t("Every Saturday at {0} UTC", at), SUN: t("Every Sunday at {0} UTC", at) })[w.weekday];
  }

  function scheduleDialog() {
    const T = `/sharing/rest/community/users/${encodeURIComponent(state.me.name)}`, list = el("div.nbTasks"), place = el("div");
    const box = dialog("Schedule", [el("p", {}, "The notebook as it is saved runs whole at these times, as you, whether or not this page is open."), list, place], [el("button", { type: "button", onclick: () => box.close() }, "Close")], { wide: true });
    const act = async (path, form, done) => { try { await api(`${T}/${path}`, { form: form || {} }); box.says(done); await read(); return true; } catch (e) { box.says(e.message, true); return false; } };
    const read = async () => {
      let tasks;
      try { tasks = (await api(`${T}/tasks?f=json&num=100&item=${ITEM_ID}`)).tasks; } catch (e) { box.says(t("The schedule could not be read: {0}", e.message), true); return; }
      const held = list.contains(document.activeElement) ? [document.activeElement.dataset.key, document.activeElement.dataset.act] : null;
      list.replaceChildren(...tasks.map(k => el("section.nbTask", { "aria-label": k.title },
        el("div", {}, el("h3", { translate: "no", dir: "auto" }, k.title), el("p", {}, whenSaid(k.cronSchedule)),
          el("p.nbHint", {}, k.taskState !== "active" ? (k.maxOccurrences && k.occurrences >= k.maxOccurrences ? t("Finished: it has run {0} times", k.occurrences) : "Paused") : k.nextRun ? t("Next: {0}, your time", clock(k.nextRun)) : ""),
          k.lastRun ? el("p.nbHint", {}, t("Last: {0}", clock(k.lastRun))) : null),
        el("div.nbRowActs", {},
          el("button", { type: "button", "data-key": k.id, "data-act": "run", onclick: () => act(`tasks/${k.id}/run`, null, "The run has started. It is listed in Whole runs.") }, "Run now"),
          el("button", { type: "button", onclick: () => edit(k) }, "Change"),
          el("button", { type: "button", "data-key": k.id, "data-act": "turn", onclick: () => act(`tasks/${k.id}/update`, { taskState: k.taskState === "active" ? "paused" : "active" }, k.taskState === "active" ? "Paused." : "It is on again.") }, k.taskState === "active" ? "Pause" : "Turn on"),
          el("button", { type: "button", onclick: async () => { if (await ask("Remove this schedule?", [t("It does not run again. Its runs stay in Whole runs for 30 days.")], "Remove", true)) { if (await act(`tasks/${k.id}/delete`, null, "Removed.")) add1.focus(); } } }, "Remove")))));
      if (held && held[0]) list.querySelector(`[data-key="${held[0]}"][data-act="${held[1]}"]`)?.focus();
      if (!tasks.length) list.replaceChildren(el("p.nbHint", {}, "It is not scheduled."));
    };
    const add1 = el("button", { type: "button", onclick: () => edit(null) }, "Add a schedule");
    const idle = () => place.replaceChildren(add1);
    const edit = k => {
      const w = (k && N.whenOf(k.cronSchedule)) || { every: "day", hour: 2, minute: 0 }, odd = k && !N.whenOf(k.cronSchedule);
      const field = (id, label, input) => { input.id = id; return el("div.nbField", {}, el("label", { for: id }, label), input); };
      const pick = (options, chosen) => el("select", {}, options.map(([v, words]) => el("option", { value: v, selected: v === chosen || null }, words)));
      const title = el("input", { type: "text", maxlength: "250", value: k ? k.title : state.item.title, dir: "auto" });
      const every = pick([...(odd ? [["same", "As it is now"]] : []), ["hour", "Every hour"], ["day", "Every day"], ["week", "Every week"], ["month", "Every month"]], odd ? "same" : w.every);
      const weekday = pick(DAYS, w.weekday || "MON"), day = el("input", { type: "number", min: "1", max: "28", value: String(w.day || 1) });
      const time = el("input", { type: "time", value: `${two(w.hour ?? 2)}:${two(w.minute ?? 0)}` }), minute = el("input", { type: "number", min: "0", max: "59", value: String(w.minute ?? 0) });
      const most = el("input", { type: "number", min: "1", value: k && k.maxOccurrences ? String(k.maxOccurrences) : "" }), keep = el("input", { type: "checkbox", id: "nbTaskKeep", checked: (k && k.parameters && k.parameters.saveInstances) || null });
      const values = valueFields((k && k.parameters && k.parameters.notebookParameters) || {});
      const boxes = { weekday: field("nbTaskDay", "Day of the week", weekday), day: field("nbTaskDate", "Day of the month (1 to 28)", day), time: field("nbTaskTime", "Time, in UTC", time), minute: field("nbTaskMinute", "Minute of the hour", minute) };
      const local = el("p.nbHint", { role: "status" });
      const show = () => {
        boxes.weekday.hidden = every.value !== "week"; boxes.day.hidden = every.value !== "month"; boxes.time.hidden = every.value === "hour" || every.value === "same"; boxes.minute.hidden = every.value !== "hour";
        const m = /^(\d\d):(\d\d)/.exec(time.value), d = new Date();
        if (m) d.setUTCHours(Number(m[1]), Number(m[2]), 0, 0);
        local.textContent = !m || boxes.time.hidden ? "" : tl("{0} UTC is {1} where you are.", `${m[1]}:${m[2]}`, near(d, d.getDate() !== d.getUTCDate()));
      };
      // Near midnight the reader's day is another than UTC's: then it is named, or the wrong morning is looked at.
      const near = (d, other) => {
        const clockOnly = new Intl.DateTimeFormat(locale(), { timeStyle: "short" }).format(d);
        if (!other) return clockOnly;
        const later = Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) > Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate());
        if (every.value === "week") {
          const at = (DAYS.findIndex(x => x[0] === weekday.value) + (later ? 1 : 6)) % 7;
          return `${tl(DAYS[at][1])} ${clockOnly}`;
        }
        return later ? tl("{0} (the day after)", clockOnly) : tl("{0} (the day before)", clockOnly);
      };
      for (const i of [every, time, weekday]) i.addEventListener("input", show);
      const keepButton = el("button.primary", { type: "button", onclick: async () => {
        const bad = wrong;
        for (const i of [title, time, minute, day, most]) well(i);
        if (!title.value.trim()) return bad(title, "Give the schedule a title.");
        const m = /^(\d\d):(\d\d)/.exec(time.value), whole = (i, low, high) => /^\d+$/.test(i.value) && Number(i.value) >= low && Number(i.value) <= high;
        if (!boxes.time.hidden && !m) return bad(time, "Give the time.");
        if (!boxes.minute.hidden && !whole(minute, 0, 59)) return bad(minute, "The minute is a number from 0 to 59.");
        if (!boxes.day.hidden && !whole(day, 1, 28)) return bad(day, "The day is a number from 1 to 28, which every month has.");
        if (most.value && !whole(most, 1, 1e6)) return bad(most, "How many times is a whole number, or empty for no end.");
        const given = values.read();
        if (!given || !(await trust())) return undefined;
        const c = every.value === "same" ? k.cronSchedule : N.fieldsOf({ every: every.value, hour: m ? Number(m[1]) : 0, minute: every.value === "hour" ? Number(minute.value) : m ? Number(m[2]) : 0, weekday: weekday.value, day: Number(day.value) });
        keepButton.disabled = true;
        const done = await act(k ? `tasks/${k.id}/update` : "createTask", { type: "ExecuteNotebook", item: ITEM_ID, title: title.value.trim(), ...c, maxOccurrences: most.value, parameters: JSON.stringify({ notebookParameters: given, saveInstances: keep.checked }) }, k ? "Changed." : "It is scheduled.");
        keepButton.disabled = false;
        if (done) { idle(); add1.focus(); }
        return undefined;
      } }, k ? "Keep the change" : "Schedule it");
      place.replaceChildren(el("section.nbTaskForm", { "aria-label": k ? "Change the schedule" : "New schedule" }, el("h3", {}, k ? "Change the schedule" : "New schedule"),
        field("nbTaskTitle", "Title", title), el("div.nbPair", {}, field("nbTaskEvery", "How often", every), boxes.weekday, boxes.day, boxes.time, boxes.minute), local,
        field("nbTaskMost", "Stop after this many runs (optional)", most), values.box, state.manages ? el("div.nbCheck", {}, keep, el("label", { for: "nbTaskKeep" }, "Write what the cells answer into the notebook")) : null,
        el("div.nbRowActs", {}, keepButton, el("button", { type: "button", onclick: () => { idle(); add1.focus(); } }, "Cancel"))));
      show();
      title.focus();
    };
    idle();
    read();
  }

  // ------------------------------------------------------------------------------------------------- opening

  async function open() {
    if (!token) await exchangeSession();
    const none = text => {
      say("");
      $("nbTitle").hidden = true;
      $("nbCells").replaceChildren(el("div.nbNone", {}, el("h1", {}, "No notebook is open"), el("p", {}, text), el("p", {}, el("a", { href: "/studio/notebooks" }, "Go to your notebooks"))));
      heard(text);
    };
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = signedIn();
    $("nbSignIn").hidden = known;
    $("nbSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { none(t("This address names no notebook.")); return; }
    try {
      const [item, data] = await Promise.all([api(`/sharing/rest/content/items/${ITEM_ID}?f=json`), api(`/sharing/rest/content/items/${ITEM_ID}/data?f=json`)]);
      if (item.type !== "Notebook") { none(t("This item is not a notebook.")); return; }
      state.item = item;
      const got = N.read(data);
      if (got.why) { none(got.why === "old" ? t("This notebook is of a format before 4. Open and save it in Jupyter, which brings it up to date.") : t("This item holds no notebook.")); return; }
      state.doc = got;
    } catch (e) {
      none(known || (e.status !== 401 && e.status !== 403 && e.status !== 404 && e.status !== 400) ? t("The notebook could not be opened: {0}", e.message) : t("Sign in to open this notebook, or ask its owner to share it."));
      return;
    }
    const mine = known && state.item.owner === state.me.name;
    state.manages = mine || state.item.itemControl === "admin" || state.item.itemControl === "update";
    state.trusted = mine;
    $("nbTitle").textContent = state.item.title;
    document.title = `${state.item.title} · Graticula`;
    $("nbItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    $("nbItem").hidden = !known;
    $("nbSave").hidden = !state.manages;
    $("nbCopy").hidden = !known;
    try { state.about = await api("/content/notebooks"); } catch { state.about = { mayRun: false, why: null }; }
    $("nbRuns").hidden = !known;
    $("nbSchedule").hidden = !known || !mayRun();
    // On a phone these four would push the cells out of the first screen: one button there holds them.
    const more = menu("nbMore", "More", () => [["nbSchedule", "Schedule", scheduleDialog], ["nbRuns", "Whole runs", runsDialog], ["nbCopy", "Save a copy", copyDialog], ["nbItem", "Item details", () => location.assign($("nbItem").href)]]
      .filter(([id]) => !$(id).hidden).map(([, words, act]) => [words, act]));
    more.classList.add("nbMoreBox");
    more.hidden = !known;
    $("nbSave").before(more);
    say(!mayRun() && state.about.why ? state.about.why : "");
    $("nbTools").hidden = false;
    $("nbHead").append(el("p.vh", { id: "nbKeys" }, "Tab sets lines in. Press Escape, then Tab, to leave the field."));
    draw();
    drawSaved();
    if (known && mayRun()) {
      try {
        const got = await api(`${HERE}/session`);
        // Left running when the page was last closed: what it answered since is read, and it goes on.
        if (got.session) { state.session = got.session; state.trusted = state.ranAny = true; drawTools(); poll(true); }
      } catch { /* started when a cell is run */ }
    }
  }

  $("nbSave").addEventListener("click", save);
  $("nbCopy").addEventListener("click", copyDialog);
  $("nbRuns").addEventListener("click", runsDialog);
  $("nbSchedule").addEventListener("click", scheduleDialog);
  document.addEventListener("keydown", e => { if ((e.ctrlKey || e.metaKey) && !e.altKey && (e.key.toLowerCase() === "s" || e.code === "KeyS" && !/^[a-z]$/i.test(e.key)) && state.doc && !document.querySelector("dialog[open]")) { e.preventDefault(); save(); } });
  window.addEventListener("beforeunload", e => { if ((state.dirty && state.manages) || state.wrote) { e.preventDefault(); e.returnValue = ""; } });
  /** What stays at the top, measured for the style sheet: the message stands under it, and a cell reached by the keyboard under both. */
  const measure = () => requestAnimationFrame(() => {
    const row = document.querySelector(".nbRunRow"), narrow = getComputedStyle($("nbHead")).display === "contents", top = (narrow ? row : $("nbHead")) || null, set = (k, v) => document.documentElement.style.setProperty(k, `${Math.round(v)}px`);
    set("--nb-top", top ? top.getBoundingClientRect().height : 0);
    set("--nb-said", $("nbSays").hidden ? 0 : $("nbSays").getBoundingClientRect().height);
  });
  if (typeof ResizeObserver === "function") { const seen = new ResizeObserver(measure); for (const id of ["nbHead", "nbTools", "nbSays", "nbCells"]) seen.observe($(id)); }
  window.addEventListener("resize", measure);
  open();
})();
