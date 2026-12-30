/*
  Studio's story builder — ADR-384 §5.6. It works over the page story.js draws, in place: words are typed where they are
  read, every other block is chosen there and set in the panel beside it. The document is changed only through
  story-core.js; this file is the hands. It saves by itself into the item's draft, and Publish writes what readers get.
*/
(function () {
  "use strict";

  const S = window.GraticulaStory, Dash = window.GraticulaDashboardPage, Charts = window.GraticulaCharts;
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  let P = null, st = null, el = null, theirs = null;
  let sel = null, mode = "block";
  let past = [], ahead = [], lastKey = null, lastAt = 0;
  let dirty = false, saving = null, timer = 0, stamp = null, stopped = false;
  const touched = new Set();      // files this session's documents named: the ones publishing may delete
  let bar = null, panel = null, tools = null, status = null, range = null;

  const node = id => S.nodeOf(st.doc, id);
  const data = id => S.dataOf(node(id));
  const typeOf = id => (node(id) || {}).type;
  const elOf = id => (id ? document.querySelector(`#stMain [data-node="${CSS.escape(id)}"]`) : null);
  const main = () => document.getElementById("stMain");

  // ------------------------------------------------------------------------------------------------------- names

  const NAMES = {
    text: "Text", button: "Button", "action-button": "Map button", separator: "Separator", code: "Code", table: "Table", image: "Picture", video: "Video", audio: "Sound",
    gallery: "Gallery", image360: "360° picture", embed: "Page", webmap: "Map", expressmap: "Drawn map", swipe: "Swipe", immersive: "Sidecar", "immersive-slide": "Slide",
    timeline: "Timeline", "timeline-event": "Event", tour: "Map tour", "large-number": "Large number", chart: "Chart", grid: "Columns", quiz: "Quiz", storycover: "Cover",
    "collection-cover": "Cover", credits: "Credits", attribution: "Credit line", carousel: "Media", "briefing-slide": "Slide", pictograph: "Pictograph", "word-cloud": "Word cloud", "mobile-package": "Map package",
  };
  const TEXTS = { paragraph: "Paragraph", "large-paragraph": "Large paragraph", h2: "Section heading", h3: "Subheading", h4: "Small heading", quote: "Quote", "bullet-list": "Bulleted list", "numbered-list": "Numbered list" };
  /** What a block is called, in the page's language: it also stands in sentences, and beside words the translation leaves alone. */
  const nameOf = id => tr(kindName(id));
  /** A sentence with values in the reader's language, for what the page's own translation leaves alone: names, and labels of words written in place. */
  const tl = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s, ...a) : t(s, ...a));
  function kindName(id) {
    const n = node(id), d = S.dataOf(n);
    if (!n) return "";
    if (n.type === "text") return TEXTS[d.type] || "Text";
    if (n.type === "webmap") { const r = S.resourceOf(st.doc, d.map); return r && S.dataOf(r).itemType === "Web Scene" ? "Scene" : "Map"; }
    if (n.type === "immersive" && d.subtype === "slideshow") return "Slideshow";
    return NAMES[n.type] || "Block";
  }

  /** The blocks that can be added, by group; `deep` ones are for the story itself and not inside another block. */
  const PALETTE = [
    ["Text", [["paragraph"], ["h2"], ["h3"], ["quote"], ["bullet-list"], ["numbered-list"], ["button"], ["separator"], ["large-number"], ["table"], ["code"]]],
    ["Media", [["image"], ["gallery"], ["video"], ["audio"], ["image360"], ["embed"]]],
    ["Maps and data", [["webmap"], ["webscene"], ["expressmap"], ["swipe"], ["chart"], ["app"]]],
    ["Layouts", [["sidecar", "deep"], ["floating", "deep"], ["slideshow", "deep"], ["tour", "deep"], ["explorer", "deep"], ["timeline", "deep"], ["grid", "deep"], ["quiz", "deep"]]],
  ];
  const WHAT = {
    paragraph: ["Paragraph", "Words."], h2: ["Section heading", "A part of the story; it can stand in the bar at the top."], h3: ["Subheading", "A smaller part."], quote: ["Quote", "Words set apart."],
    "bullet-list": ["Bulleted list", "Points in any order."], "numbered-list": ["Numbered list", "Steps in order."], button: ["Button", "A link that stands out."], separator: ["Separator", "A line between parts."],
    "large-number": ["Large number", "One figure and what it is."], table: ["Table", "Rows and columns of words."], code: ["Code", "Text in fixed width."],
    image: ["Picture", "From this computer or by its address."], gallery: ["Gallery", "Several pictures together."], video: ["Video", "A video file."], audio: ["Sound", "A sound file."],
    image360: ["360° picture", "A picture taken all around, to look about in."], embed: ["Page from another site", "A web page or a video by its address."],
    webmap: ["Map", "A web map from Studio."], webscene: ["Scene", "A 3D scene from Studio."], expressmap: ["Map you draw", "Points, lines and areas you draw here."], swipe: ["Swipe", "Two maps or two pictures, one over the other."],
    chart: ["Chart", "Columns, lines or a pie from values you type."], app: ["App from Studio", "A dashboard, an experience, a form or another story."],
    sidecar: ["Sidecar", "Words that pass beside a map or a picture."], floating: ["Floating sidecar", "Words that pass over a map or a picture."], slideshow: ["Slideshow", "Slides turned one at a time."],
    tour: ["Guided map tour", "Places visited in order."], explorer: ["Map tour to explore", "Places as cards beside a map."], timeline: ["Timeline", "Events in order of time."], grid: ["Columns", "Blocks side by side."], quiz: ["Quiz", "A question with answers."],
  };

  // ------------------------------------------------------------------------------------------------------- undo and saving

  /** Every change passes here: remembered for Undo, drawn, and saved a moment later. `key` joins changes of one field. */
  function change(fn, { key = null, draw = true, redrawPanel = true } = {}) {
    if (stopped) { P.heard(tr(HALTED)); return; }
    const now = Date.now();
    if (!key || key !== lastKey || now - lastAt > 4000) { past.push({ doc: JSON.stringify(st.doc), sel }); if (past.length > 80) past.shift(); }
    lastKey = key; lastAt = now; ahead = [];
    fn();
    after(draw, redrawPanel);
  }
  /**
   * The draft was changed elsewhere, so nothing more is saved here. That stands on the page until it is loaded again, the
   * story no longer takes words that would be lost, and what this page holds can be taken along.
   */
  const HALTED = "This story was changed in another tab or by someone else, so saving stopped here. Reload the page to go on from that version.";
  function halt() {
    if (document.getElementById("sbHalt")) return;
    if (document.activeElement && document.activeElement.isContentEditable) document.activeElement.blur();
    const note = el("span", { role: "status" });
    const strip = el("div", { id: "sbHalt" }, el("p", { role: "alert" }, HALTED), el("div.sbRow", {}, el("button.primary", { type: "button", onclick: () => { dirty = false; location.reload(); } }, "Reload the page"),
      el("button", { type: "button", onclick: async () => { try { await navigator.clipboard.writeText(P.wordsOf()); note.textContent = "The words of this page are copied."; } catch { note.textContent = "The browser did not allow copying."; } } }, "Copy the words of this page"), note));
    bar.after(strip);
    say("Not saved.", true);
    document.body.classList.add("halted");
    tools.hidden = true;
    P.forget();
    P.render();
    for (const e of main().querySelectorAll("[contenteditable]")) e.removeAttribute("contenteditable");
    sel = null;
    drawPanel();
  }
  function after(draw, redrawPanel) {
    syncNav();
    noteFiles(st.doc);
    dirty = true;
    if (sel && !String(sel).startsWith("entry:") && !node(sel)) sel = null;
    if (draw) redraw();
    if (redrawPanel) drawPanel();
    buttons();
    // While the connection is away the bar goes on saying so.
    if (!tries) say("Changes not saved yet.");
    clearTimeout(timer);
    timer = setTimeout(save, 1500);
  }
  function redraw() {
    const y = scrollY;
    P.render();
    if (scrollY !== y) window.scrollTo(0, y);
  }
  function back(from, to, words) {
    if (stopped) { P.heard(tr(HALTED)); return; }
    const was = from.pop();
    if (!was) return;
    to.push({ doc: JSON.stringify(st.doc), sel });
    st.doc = JSON.parse(was.doc);
    sel = was.sel && (String(was.sel).startsWith("entry:") || node(was.sel)) ? was.sel : null;
    lastKey = null;
    P.forget();
    after(true, true);
    P.heard(words);
  }
  const undo = () => back(past, ahead, t("Undone."));
  const redo = () => back(ahead, past, t("Done again."));

  /** The state of the draft. It saves by itself every few seconds, so only what went wrong is read out. */
  const say = (words, bad = false) => { const same = said === words; said = words; if (!same) { status.textContent = words; status.classList.toggle("bad", !!bad); if (bad) P.heard(tr(words)); } };
  let said = "";
  const owner = () => encodeURIComponent((st.item && st.item.owner) || (st.me && st.me.name) || "");
  const path = op => `/sharing/rest/content/users/${owner()}/items/${encodeURIComponent(P.itemId)}/${op}`;

  /** A text file among the item's resources, replaced or added. */
  async function put(name, text) {
    const params = { f: "json", fileName: name, text };
    try { await Dash.api(path("updateResources"), params, { method: "POST" }); }
    catch (e) { if ([400, 404, 409].includes(e.status)) await Dash.api(path("addResources"), params, { method: "POST" }); else throw e; }
  }
  const itemNow = () => Dash.api(`/sharing/rest/content/items/${encodeURIComponent(P.itemId)}`, { f: "json" });

  /**
   * A draft written since this page last read or wrote it, by another tab or somebody else: writing over it would lose
   * their words. A resource's writing leaves the item's own date where it was, so the draft itself is what is compared.
   */
  let known = null;       // the draft as this page last read or wrote it
  let sent = null;        // what it last sent, for a writing whose answer never came
  async function movedOn() {
    if (!st.draftName) return false;
    let now;
    try { now = await Dash.api(P.fileUrl(st.draftName)); }
    catch (e) { if (e.status === 404 || e.status === 400) return false; throw e; }
    if (!S.kindOf(now)) return false;
    return !(known && Dash.same(now, known)) && !(sent && Dash.same(now, sent));
  }
  const elsewhere = () => { stopped = true; return Object.assign(new Error("this story was changed elsewhere"), { elsewhere: true }); };

  /** What this page writes to the item, one thing after another. A change since the last one that is not this page's stops it. */
  let chain = Promise.resolve();
  function write(fn) {
    const run = chain.then(async () => {
      if (stopped) throw Object.assign(new Error(HALTED), { elsewhere: true });
      const item = await itemNow();
      if (stamp !== null && item.modified !== stamp) throw elsewhere();
      try { return await fn(item); } finally { try { const next = await itemNow(); stamp = next.modified; st.item = next; } catch { /* the next writing asks again */ } }
    });
    chain = run.catch(() => {});
    return run;
  }

  /** The draft, written beside what is published. What fails is tried again after 5, 15 and then every 30 seconds, and once the connection is back. */
  let again = 0, tries = 0;
  async function save() {
    clearTimeout(timer);
    clearTimeout(again);
    if (stopped || !dirty) return !dirty;
    if (saving) { await saving; return save(); }
    const text = JSON.stringify(st.doc);
    dirty = false;
    if (!tries) say("Saving…");
    saving = write(async item => {
      if (await movedOn()) throw elsewhere();
      if (!st.draftName) st.draftName = `draft_${Date.now()}.json`;
      sent = JSON.parse(text);
      await put(st.draftName, text);
      // Two pages that looked at the same moment both found nothing new and both wrote: the one whose words are not there a moment later is told.
      await new Promise(r => setTimeout(r, 400));
      const there = await Dash.api(P.fileUrl(st.draftName)).catch(() => null);
      if (there && S.kindOf(there) && !Dash.same(there, sent)) throw elsewhere();
      known = sent;
      const keys = S.keywords(item.typeKeywords, { kind: st.kind, draft: st.draftName });
      if ([...keys].sort().join() !== [...(item.typeKeywords || [])].sort().join()) await Dash.api(path("update"), { f: "json", typeKeywords: keys.join(",") }, { method: "POST" });
    });
    try {
      await saving;
      tries = 0;
      say(dirty ? "Changes not saved yet." : "Draft saved.");
      return true;
    } catch (e) {
      dirty = true;
      if (e.elsewhere) halt();
      // A failed fetch has no answer to quote; a server's refusal is said in its own words.
      else say(e.status ? t("Not saved: {0}. Trying again.", String(e.message || "").replace(/\.+$/, "")) : "Not saved: no connection. Trying again.", true);
      if (!e.elsewhere) again = setTimeout(save, [5000, 15000, 30000][Math.min(tries++, 2)]);
      return false;
    } finally { saving = null; }
  }

  const filesOf = doc => Object.values((doc && doc.resources) || {}).map(r => S.dataOf(r)).filter(d => d.provider !== "uri").map(d => d.resourceId || (d.itemId && /\.\w+$/.test(d.itemId) ? d.itemId : null)).filter(Boolean);
  const noteFiles = doc => { for (const f of filesOf(doc)) touched.add(f); };

  /** Publish: the document becomes the item's data and its published copy; files nothing names any more are deleted. */
  async function publish(says) {
    dirty = true;
    if (!(await save())) return false;
    const doc = S.copy(st.doc);
    noteFiles(st.published);
    S.sweep(doc);
    const text = JSON.stringify(doc), at = Date.now();
    says.textContent = "Publishing…";
    const item = st.item, root = S.configOf(S.nodeOf(doc, doc.root));
    const cover = Object.values(doc.nodes).find(n => /cover$/.test(n.type)), c = S.dataOf(cover);
    const words = { f: "json", text, typeKeywords: S.keywords(item.typeKeywords, { kind: st.kind, draft: st.draftName, published: true, at }).join(",") };
    // The story's own title and summary are the item's, unless its author keeps them apart.
    if (root.shouldPushMetaToAGOItemDetails !== false) { if (S.plain(c.title)) words.title = S.plain(c.title); if (S.plain(c.summary)) words.snippet = S.plain(c.summary).slice(0, 2048); }
    await write(async () => { await Dash.api(path("update"), words, { method: "POST" }); await put("published_data.json", text); });
    const kept = new Set(filesOf(doc));
    const gone = [...touched].filter(f => !kept.has(f));
    if (gone.length) await write(async () => { for (const f of gone) { try { await Dash.api(path("removeResources"), { f: "json", resource: f }, { method: "POST" }); touched.delete(f); } catch { /* it is deleted at a later publication */ } } });
    // What was deleted cannot be undone back into the story.
    if (gone.length) { past = []; ahead = []; buttons(); }
    st.published = doc;
    theirs(document.getElementById("sbTitle"), S.esc(st.item.title || ""));
    say("Published.");
    return true;
  }

  // ------------------------------------------------------------------------------------------------------- places

  /** Where a block could follow another: the list the other is in, one place on; or null where nothing can follow. */
  function slotAfter(id) {
    const h = S.homeOf(st.doc, id);
    if (!h || h.fixed) return null;
    const own = typeOf(h.owner);
    if (own === "immersive-slide" || own === "swipe" || own === "storycover" || own === "quiz" || own === "carousel" || own === "gallery") return null;
    return { owner: h.owner, key: h.key ?? null, place: h.place ?? null, at: h.items ? h.at + 1 : 1 };
  }
  /** Whether a slot is inside another block, where the large layouts do not go. */
  const inside = slot => slot.owner !== st.doc.root || slot.key !== null;

  function putAt(slot, id) {
    const n = node(slot.owner);
    if (slot.place !== null && slot.place !== undefined) { S.dataOf(n).places.find(p => p.id === slot.place).contents.splice(slot.at, 0, id); return; }
    S.insert(st.doc, slot.owner, id, slot.at, slot.key ?? null);
    if (n.type === "grid") regrid(n);
  }
  /** Columns are filled in order, row after row. */
  function regrid(n, cols = null) {
    const c = cols || n.data.cols || 2, count = (n.children || []).length;
    n.data.cols = c; n.data.rows = Math.max(1, Math.ceil(count / c));
    n.data.items = Array.from({ length: count }, (_, i) => ({ colStart: i % c, colEnd: (i % c) + 1, rowStart: Math.floor(i / c), rowEnd: Math.floor(i / c) + 1 }));
  }
  const tidy = id => { const n = node(id); if (n && n.type === "grid") regrid(n); };

  /** The headings the bar shows follow the story's own; those its author hid stay hidden. */
  function syncNav() {
    if (S.kindOf(st.doc) !== "story") return;
    const nav = S.readStory(st.doc).navigation, n = node(nav);
    if (!n || S.configOf(n).isHidden === true) return;
    const had = new Map((n.data.links || []).filter(l => l && l.nodeId).map(l => [l.nodeId, l])), heads = S.headingsOf(st.doc);
    const rest = [...had.values()].filter(l => !heads.includes(l.nodeId) && node(l.nodeId) && !/^h2$/.test(data(l.nodeId).type || ""));
    n.data.links = [...heads.map(id => had.get(id) || { nodeId: id, linkType: "story-heading" }), ...rest];
  }

  // ------------------------------------------------------------------------------------------------------- choosing blocks

  const OPEN = new Set(["immersive", "grid", "timeline", "tour", "credits", "carousel", "gallery"]);   // what is worked in, not only on

  /** The drawn page made ready to be worked on; every step may run again over what an earlier drawing left. */
  function decorate() {
    const m = main();
    if (stopped) return;
    for (const e of m.querySelectorAll("[data-node]")) {
      const id = e.dataset.node, n = node(id);
      if (!n) continue;
      if (n.type === "text") {
        e.contentEditable = "true"; e.spellcheck = true; e.setAttribute("role", "textbox"); e.setAttribute("aria-multiline", "true"); e.hidden = false;
        e.setAttribute("aria-label", nameOf(id));
        e.dataset.empty = n.data.type === "paragraph" ? tr("Type here, or press / to add a map, a picture or another block") : nameOf(id);
        e.classList.toggle("sbEmpty", !S.plain(n.data.text));
      } else if (n.type === "table") {
        e.querySelectorAll("tr").forEach((row, r) => row.querySelectorAll("th,td").forEach((c, k) => { c.contentEditable = "true"; c.dataset.cell = `${r},${k}`; c.setAttribute("role", "textbox"); c.setAttribute("aria-label", tl("Cell in row {0}, column {1}", r + 1, k + 1)); }));
      } else if (!/cover$/.test(n.type) && !/-slide$/.test(n.type)) {
        e.tabIndex = 0;
        if (!e.matches("section")) e.setAttribute("role", "group");
        e.setAttribute("aria-label", tl("{0} block", nameOf(id)));
        if (!OPEN.has(n.type) && n.type !== "timeline-event") for (const k of e.children) k.inert = true;
      } else { e.tabIndex = 0; e.setAttribute("role", "group"); e.setAttribute("aria-label", nameOf(id)); }
      if (n.type === "timeline-event") adder(e, () => ({ owner: id, key: null, place: null, at: (node(id).children || []).length }));
    }
    for (const e of m.querySelectorAll("[data-owner]")) if (e.dataset.owner) adder(e, () => ({ owner: e.dataset.owner, key: null, place: null, at: (node(e.dataset.owner).children || []).length }));
    for (const e of m.querySelectorAll("[data-area]")) {
      e.removeAttribute("tabindex");
      const slide = e.closest("[data-node]").dataset.node, key = e.dataset.area;
      if (!e.classList.contains("media")) adder(e, () => { const v = (data(slide).contents || {})[key]; return { owner: slide, key, place: null, at: Array.isArray(v) ? v.length : v ? 1 : 0 }; });
    }
    for (const e of m.querySelectorAll("[data-place]")) {
      const words = e.querySelector(".stPlaceWords"), tour = e.closest("section[data-node]").dataset.node;
      if (words) adder(words, () => ({ owner: tour, key: null, place: e.dataset.place, at: data(tour).places.find(p => p.id === e.dataset.place).contents.length }));
    }
    for (const e of m.querySelectorAll("a.stEntry")) e.setAttribute("draggable", "false");
    mark();
  }
  function adder(box, slot) {
    if (box.querySelector(":scope > .sbAdd")) return;
    const b = el("button.sbAdd", { type: "button", onclick: () => openAdd(slot()) }, el("span", { "aria-hidden": "true" }, "+"), " ", el("span", {}, "Add a block"));
    box.append(b);
  }

  function choose(id, { focusPanel = false, quiet = false } = {}) {
    if (id !== sel || mode !== "block") { sel = id; mode = id ? "block" : "design"; if (!quiet) drawPanel(); }
    mark();
    if (focusPanel) { openPanel(true); panel.querySelector("h2")?.focus(); }
  }
  function mark() {
    for (const e of main().querySelectorAll(".sbChosen")) e.classList.remove("sbChosen");
    const e = String(sel || "").startsWith("entry:") ? main().querySelector(`[data-entry="${sel.slice(6)}"]`) : elOf(sel);
    if (e) e.classList.add("sbChosen");
    placeTools(e);
  }

  /** The chosen block's own buttons, over its upper corner, so that what follows it can be reached. The panel has the same with their names, for the keyboard. */
  function placeTools(e) {
    // A slide fills the page, so its tools would stand on its own blocks: its panel has them.
    if (!e || !sel || String(sel).startsWith("entry:") || typeOf(sel) === "briefing-slide" || !movable(sel)) { tools.hidden = true; return; }
    const r = e.getBoundingClientRect(), slot = slotAfter(sel);
    tools.hidden = false;
    tools.querySelector("[data-act=add]").hidden = !slot;
    const w = tools.offsetWidth, rtl = document.documentElement.dir === "rtl", room = document.documentElement.clientWidth;
    const inline = Math.max(8, Math.min(room - w - 8, rtl ? r.left - 4 : r.right - w + 4));
    tools.style.left = `${inline + scrollX}px`;
    tools.style.top = `${Math.max(56, r.top + scrollY - tools.offsetHeight - 2)}px`;
  }
  /** Whether a block stands in a list its author orders. */
  function movable(id) {
    const n = node(id);
    if (!n || id === st.doc.root || ["storycover", "collection-cover", "credits", "navigation", "attribution"].includes(n.type)) return false;
    const h = S.homeOf(st.doc, id);
    return !!h && !h.fixed;
  }

  const focusBlock = (id, atEnd = false) => {
    const e = elOf(id);
    if (!e) return;
    e.focus({ preventScroll: true });
    if (e.isContentEditable) caret(e, atEnd);
    e.scrollIntoView({ block: "nearest" });
  };
  function caret(e, atEnd) {
    const r = document.createRange();
    r.selectNodeContents(e.tagName === "UL" || e.tagName === "OL" ? (atEnd ? e.lastElementChild : e.firstElementChild) || e : e);
    r.collapse(!atEnd);
    const s = getSelection(); s.removeAllRanges(); s.addRange(r);
  }

  const ACTS = {
    add: () => { const slot = slotAfter(sel); if (slot) openAdd(slot); },
    up: () => move(-1), down: () => move(1),
    copy: () => { let id = null; change(() => { const home = S.homeOf(st.doc, sel).owner; id = S.duplicate(st.doc, sel); tidy(home); if (id) sel = id; }); if (id) { focusBlock(sel); P.heard(t("Copied.")); } },
    remove: () => {
      const id = sel, h = S.homeOf(st.doc, id), name = nameOf(id);
      const next = h && h.items ? [h.items[h.at + 1], h.items[h.at - 1]].find(k => k && !["credits", "navigation", "storycover"].includes(typeOf(k))) : null;
      if (typeOf(id) === "briefing-slide" && h.items.length < 2) { P.heard(t("A briefing keeps one slide.")); return; }
      change(() => { S.remove(st.doc, id); tidy(h.owner); sel = next && node(next) ? next : null; if (!sel) mode = "design"; });
      if (sel) focusBlock(sel); else panel.querySelector("h2")?.focus();
      P.heard(t("{0} deleted. Undo brings it back.", name));
    },
  };
  function move(by) {
    const h = S.homeOf(st.doc, sel);
    let done = false;
    const probe = S.copy(st.doc);
    if (!S.move(probe, sel, by)) { P.heard(by < 0 ? t("It is the first already.") : t("It is the last already.")); return; }
    change(() => { done = S.move(st.doc, sel, by); tidy(h.owner); });
    if (done) { elOf(sel)?.scrollIntoView({ block: "nearest" }); P.heard(by < 0 ? t("Moved up.") : t("Moved down.")); }
  }

  // ------------------------------------------------------------------------------------------------------- words

  /** A text block's words as the document writes them; a quote's own credit line is drawn inside it and is not them. */
  function wordsIn(e) {
    const c = e.cloneNode(true);
    for (const f of c.querySelectorAll("footer")) f.remove();
    return S.unwords(c.innerHTML);
  }
  function typed(e) {
    const id = e.dataset.node, n = node(id);
    if (!n) return;
    const words = wordsIn(e);
    if (words === n.data.text) return;
    change(() => { n.data.text = words; const c = S.customColours(words); if (c.length) n.data.customTextColors = c.map(x => `#${x}`); else delete n.data.customTextColors; }, { key: `text:${id}`, draw: false, redrawPanel: false });
    e.classList.toggle("sbEmpty", !S.plain(words));
    placeTools(e);
  }
  const listKind = id => /-list$/.test(data(id).type || "");

  function splitAt(e) {
    const s = getSelection(), r = s.getRangeAt(0);
    r.deleteContents();
    const rest = document.createRange();
    rest.selectNodeContents(e);
    rest.setStart(r.endContainer, r.endOffset);
    const box = document.createElement("div");
    box.append(rest.extractContents());
    for (const f of box.querySelectorAll("footer")) f.remove();
    return S.unwords(box.innerHTML);
  }
  function addText(after, kind, text, start = true) {
    const slot = slotAfter(after), id = S.make(st.doc, kind, { text });
    putAt(slot, id);
    sel = id;
    return id;
  }

  function onKey(ev) {
    const e = ev.target.closest && ev.target.closest("[data-node]");
    const mod = ev.ctrlKey || ev.metaKey;
    if (mod && !ev.altKey && ev.key.toLowerCase() === "z" && !ev.target.closest("#sbPanel input, #sbPanel textarea, dialog")) { ev.preventDefault(); if (ev.shiftKey) redo(); else undo(); return; }
    if (mod && !ev.altKey && ev.key.toLowerCase() === "y" && !ev.target.closest("#sbPanel input, #sbPanel textarea, dialog")) { ev.preventDefault(); redo(); return; }
    if (mod && ev.key.toLowerCase() === "s") { ev.preventDefault(); save(); return; }
    if (!e || !main().contains(ev.target)) return;
    const id = e.dataset.node;
    if (ev.altKey && ev.key === "F10") { ev.preventDefault(); choose(id, { focusPanel: true }); return; }
    if (ev.target === e && !e.isContentEditable) {
      if (ev.key === "Enter" || ev.key === " ") { ev.preventDefault(); choose(id, { focusPanel: true }); }
      else if ((ev.key === "Delete" || ev.key === "Backspace") && movable(id)) { ev.preventDefault(); sel = id; ACTS.remove(); }
      return;
    }
    if (!e.isContentEditable || typeOf(id) !== "text") return;
    if (mod && ev.key.toLowerCase() === "k") { ev.preventDefault(); keepRange(); linkDialog(); return; }
    const empty = !S.plain(wordsIn(e));
    if (ev.key === "/" && empty && slotAfter(id)) { ev.preventDefault(); openAdd({ ...slotAfter(id), instead: id }); return; }
    if (ev.key === "Enter" && !ev.shiftKey && !ev.isComposing) {
      if (listKind(id)) {
        const li = getSelection().anchorNode && (getSelection().anchorNode.nodeType === 1 ? getSelection().anchorNode : getSelection().anchorNode.parentElement).closest("li");
        if (!li || li.textContent.trim() || li !== e.lastElementChild || e.children.length < 2 || !slotAfter(id)) return;
        ev.preventDefault(); li.remove(); typed(e);
        let made; change(() => { made = addText(id, "paragraph", ""); }); focusBlock(made);
        return;
      }
      ev.preventDefault();
      if (!slotAfter(id)) { nextText(e, 1); return; }
      const rest = splitAt(e);
      typed(e);
      let made; change(() => { data(id).text = wordsIn(e); made = addText(id, "paragraph", rest); });
      focusBlock(made);
      return;
    }
    if (ev.key === "Backspace" && getSelection().isCollapsed && atEdge(e, true)) {
      const h = S.homeOf(st.doc, id), before = h && h.items ? h.items[h.at - 1] : null;
      if (!h || !h.items) return;
      if (before && typeOf(before) === "text" && !listKind(before) && !listKind(id)) {
        ev.preventDefault();
        const mine = wordsIn(e), length = elOf(before).textContent.length;
        change(() => { data(before).text = `${data(before).text || ""}${mine}`; S.remove(st.doc, id); sel = before; });
        const b = elOf(before); b.focus(); caretAt(b, length);
      } else if (empty && h.items.length > 1) { ev.preventDefault(); sel = id; ACTS.remove(); }
      return;
    }
    if (ev.key === "ArrowDown" && atEdge(e, false)) { if (nextText(e, 1)) ev.preventDefault(); }
    else if (ev.key === "ArrowUp" && atEdge(e, true)) { if (nextText(e, -1)) ev.preventDefault(); }
  }
  function atEdge(e, start) {
    const s = getSelection();
    if (!s.rangeCount || !s.isCollapsed) return false;
    const r = document.createRange();
    r.selectNodeContents(e);
    if (start) r.setEnd(s.anchorNode, s.anchorOffset); else r.setStart(s.anchorNode, s.anchorOffset);
    return !r.toString().trim();
  }
  function nextText(e, by) {
    const all = [...main().querySelectorAll("[data-node][contenteditable=true]")].filter(x => x.getClientRects().length), n = all[all.indexOf(e) + by];
    if (!n) return false;
    n.focus(); caret(n, by < 0);
    return true;
  }
  function caretAt(e, chars) {
    const walk = document.createTreeWalker(e, NodeFilter.SHOW_TEXT);
    let left = chars, n;
    while ((n = walk.nextNode())) { if (left <= n.length) { const s = getSelection(); s.collapse(n, left); return; } left -= n.length; }
    caret(e, true);
  }

  /** What is pasted arrives as this editor's own blocks: headings, paragraphs and lists, with their links and emphasis. */
  function onPaste(ev) {
    const cell = ev.target.closest("[data-cell]"), e = ev.target.closest("[data-node]");
    if (!e || !main().contains(e) || !(cell || typeOf(e.dataset.node) === "text")) return;
    ev.preventDefault();
    const html = ev.clipboardData.getData("text/html"), plain = ev.clipboardData.getData("text/plain");
    const id = e.dataset.node, parts = [];
    if (html && !cell) {
      const doc = new DOMParser().parseFromString(html, "text/html");
      for (const b of doc.body.querySelectorAll("h1,h2,h3,h4,h5,h6,p,ul,ol,blockquote,div,td")) {
        if (b.querySelector("h1,h2,h3,h4,h5,h6,p,ul,ol,blockquote,div,td") || b.closest("ul ul, ul ol, ol ul, ol ol") || (b.tagName !== "UL" && b.tagName !== "OL" && b.closest("ul,ol"))) continue;
        const kind = /^H[12]$/.test(b.tagName) ? "h2" : b.tagName === "H3" ? "h3" : /^H/.test(b.tagName) ? "h4" : b.tagName === "UL" ? "bullet-list" : b.tagName === "OL" ? "numbered-list" : b.tagName === "BLOCKQUOTE" ? "quote" : "paragraph";
        const text = S.unwords(b.innerHTML.replace(/\s+/g, " "));
        if (S.plain(text)) parts.push([kind, text]);
      }
    }
    if (!parts.length) for (const line of plain.split(/\r?\n\s*\r?\n|\r?\n/)) if (line.trim()) parts.push(["paragraph", S.esc(line.trim())]);
    if (cell || parts.length < 2 || listKind(id) || !slotAfter(id)) { document.execCommand("insertText", false, cell || listKind(id) ? plain.replace(/\s*\r?\n\s*/g, " ") : plain.trim()); return; }
    const empty = !S.plain(wordsIn(e));
    let last = id;
    change(() => {
      if (empty) { const [kind, text] = parts.shift(); data(id).type = kind; data(id).text = text; }
      for (const [kind, text] of parts) last = addText(last, kind, text);
    });
    focusBlock(last, true);
  }

  const keepRange = () => { const s = getSelection(); if (s.rangeCount && main().contains(s.anchorNode)) range = s.getRangeAt(0).cloneRange(); };
  function withRange(fn) {
    if (!range || !range.startContainer.isConnected) return;
    const e = (range.startContainer.nodeType === 1 ? range.startContainer : range.startContainer.parentElement).closest("[contenteditable=true]");
    if (!e) return;
    e.focus();
    const s = getSelection(); s.removeAllRanges(); s.addRange(range);
    fn(e, s);
    keepRange();
    if (e.dataset.node) typed(e); else cellTyped(e);
  }
  const format = cmd => withRange(() => document.execCommand(cmd));
  /** The chosen words in a colour of the theme or one of the author's; null takes their colour away. */
  function paintWords(colour) {
    withRange((e, s) => {
      if (s.isCollapsed) return;
      const r = s.getRangeAt(0), box = document.createElement("span");
      box.append(r.extractContents());
      for (const x of box.querySelectorAll(".smc")) { x.removeAttribute("class"); x.removeAttribute("style"); delete x.dataset.colour; if (x.tagName === "SPAN") x.replaceWith(...x.childNodes); }
      if (colour) { box.className = "smc"; box.dataset.colour = colour.replace("#", ""); box.setAttribute("style", `color:${/^#/.test(colour) ? colour : `var(--st-c${colour.slice(-1)})`}`); }
      r.insertNode(box);
      r.selectNodeContents(box);
      s.removeAllRanges(); s.addRange(r);
    });
  }
  function linkDialog() {
    const now = range && (range.startContainer.nodeType === 1 ? range.startContainer : range.startContainer.parentElement).closest("a");
    const kept = range;
    const input = field("url", "Address", now ? now.getAttribute("href") : "", { hint: "https://… of a page, or mailto: and an e-mail address." });
    ask("Link", [input], [["Use the link", async () => {
      const href = S.safeHref(input.value());
      if (!href) return input.refuse("Give a web address, such as https://example.com.");
      range = kept;
      withRange((e, s) => { if (now) { const r = document.createRange(); r.selectNodeContents(now); s.removeAllRanges(); s.addRange(r); } if (s.isCollapsed) document.execCommand("insertHTML", false, `<a href="${S.esc(href)}">${S.esc(href)}</a>`); else document.execCommand("createLink", false, href); });
      return true;
    }], ...(now ? [["Remove the link", async () => { range = kept; withRange((e, s) => { const r = document.createRange(); r.selectNodeContents(now); s.removeAllRanges(); s.addRange(r); document.execCommand("unlink"); }); return true; }]] : [])]);
  }

  function cellTyped(c) {
    const e = c.closest("[data-node]"), id = e.dataset.node, [r, k] = c.dataset.cell.split(",").map(Number), d = data(id);
    const words = S.unwords(c.innerHTML);
    change(() => { d.cells = d.cells || {}; d.cells[r] = d.cells[r] || {}; d.cells[r][k] = { ...(d.cells[r][k] || {}), value: words }; }, { key: `cell:${id}:${r}:${k}`, draw: false, redrawPanel: false });
  }

  // ------------------------------------------------------------------------------------------------------- dialogs

  let fields = 0;
  /** A labelled field: `e` to place, `value()`, and `refuse(why)` which says why beside it and answers false. */
  function field(type, label, value, { hint = "", rows = 0, options = null, attrs = {}, on = null } = {}) {
    const id = `sbf${++fields}`;
    const input = options ? el("select", { id, ...attrs }, options.map(([v, name]) => el("option", { value: v, selected: String(v) === String(value) }, name)))
      : rows ? el("textarea", { id, rows: String(rows), dir: "auto", ...attrs }) : el("input", { id, type, dir: type === "text" ? "auto" : null, ...attrs });
    if (!options && type !== "file") { if (type === "checkbox") input.checked = !!value; else input.value = value ?? ""; }
    const says = el("p.sbWhy", { id: `${id}w`, role: "alert" }), note = hint ? el("p.sbHint", { id: `${id}h` }, hint) : null;
    input.setAttribute("aria-describedby", `${note ? `${id}h ` : ""}${id}w`);
    input.addEventListener(options || type === "checkbox" || type === "radio" || type === "file" ? "change" : "input", () => { says.textContent = ""; input.removeAttribute("aria-invalid"); if (on) on(type === "checkbox" ? input.checked : input.value, input); });
    const e = type === "checkbox" ? el("div.sbField.check", {}, el("label", { for: id }, input, " ", el("span", {}, label)), note, says) : el("div.sbField", {}, el("label", { for: id }, label), input, note, says);
    return { e, input, value: () => (type === "checkbox" ? input.checked : input.value.trim()), refuse: why => { says.textContent = why; input.setAttribute("aria-invalid", "true"); input.focus(); return false; } };
  }

  /** A dialog. An action answers true to close it; its last button is Cancel. */
  function ask(title, body, actions, { wide = false, onClose = null, cancel = "Cancel" } = {}) {
    const from = document.activeElement, head = `sbd${++fields}`, says = el("p.sbSays", { role: "status" });
    const box = el(wide ? "dialog.sbDialog.wide" : "dialog.sbDialog", { "aria-labelledby": head });
    const foot = el("div.sbFoot", {}, says, ...actions.map(([name, fn], i) => el(i === 0 ? "button.primary" : "button", { type: "button", onclick: async ev => {
      const b = ev.currentTarget;
      if (b.getAttribute("aria-disabled") === "true") return;
      b.setAttribute("aria-disabled", "true");
      // What an earlier try found wrong is asked again, so nothing of it stays beside a new answer.
      for (const w of box.querySelectorAll(".sbWhy")) w.textContent = "";
      for (const f of box.querySelectorAll("[aria-invalid]")) f.removeAttribute("aria-invalid");
      says.textContent = "";
      try { if (await fn(says)) { box.dataset.done = "1"; box.close(); } }
      catch (e) { says.textContent = t("That did not work: {0}", e.message || ""); }
      finally { b.removeAttribute("aria-disabled"); }
    } }, name)), el("button", { type: "button", onclick: () => box.close() }, cancel));
    box.append(el("h2", { id: head }, title), el("div.sbBody", {}, body.map(b => (b && b.e) || b)), foot);
    box.addEventListener("close", () => { box.remove(); if (onClose) onClose(box.dataset.done === "1"); if (!document.activeElement || document.activeElement === document.body) { if (from && from.isConnected) from.focus(); else (elOf(sel) || panel.querySelector("h2"))?.focus(); } });
    box.addEventListener("keydown", e => { if (e.key === "Enter" && e.target.matches("input:not([type=checkbox], [type=radio], [type=file], [type=button], [type=search])") && actions.length) { e.preventDefault(); foot.querySelector("button.primary").click(); } });
    document.body.append(box);
    box.showModal();
    box.querySelector(".sbBody :is(input, select, textarea, button):not([disabled])")?.focus();
    return { box, says, close: () => box.close() };
  }

  /** Add a block: found by its name, chosen, and given what it needs first. */
  function openAdd(slot) {
    if (stopped) { P.heard(tr(HALTED)); return; }
    const deep = !inside(slot);
    const find = field("search", "Find a block", ""), list = el("div.sbPalette"), none = el("p.sbHint", { role: "status" });
    const draw = () => {
      const q = find.value().toLocaleLowerCase();
      list.replaceChildren(...PALETTE.map(([group, kinds]) => {
        const some = kinds.filter(([k, d]) => (deep || !d) && (!q || `${tr(WHAT[k][0])} ${tr(WHAT[k][1])}`.toLocaleLowerCase().includes(q)));
        return some.length ? el("section", {}, el("h3", {}, group), el("ul", {}, some.map(([k]) => el("li", {}, el("button.sbKind", { type: "button", "data-kind": k, onclick: () => { d.box.close(); begin(k, slot); } }, el("strong", {}, WHAT[k][0]), el("span", {}, WHAT[k][1])))))) : null;
      }).filter(Boolean));
      none.textContent = list.children.length ? "" : "No block has that name.";
    };
    find.input.addEventListener("input", draw);
    find.input.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); list.querySelector("button")?.click(); } });
    const d = ask("Add a block", [find, none, list], [], { wide: true });
    draw();
  }
  /** A word as this page shows it, so a search finds it in the reader's language. */
  const tr = s => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s) : s);

  /** A block of a kind made in a slot, once what it is made of is chosen; the words it replaces, if any, go. */
  function begin(kind, slot) {
    const place = (make, focus = true) => {
      let id;
      change(() => { id = make(); if (Array.isArray(id)) { let s = slot; for (const x of id) { putAt(s, x); s = { ...s, at: s.at + 1 }; } id = id[0]; } else putAt(slot, id); if (slot.instead && node(slot.instead)) S.remove(st.doc, slot.instead); sel = id; mode = "block"; });
      if (focus) focusBlock(id);
      P.heard(t("{0} added.", nameOf(id)));
      return id;
    };
    const D = st.doc;
    if (kind === "image") return mediaDialog("image", r => place(() => S.make(st.doc, "image", { resource: S.addResource(st.doc, r[0]) })));
    if (kind === "gallery") return mediaDialog("image", r => place(() => S.make(st.doc, "gallery", { images: r.map(x => S.addResource(st.doc, x)) })), { many: true });
    if (kind === "video" || kind === "audio") return mediaDialog(kind, r => place(() => S.make(st.doc, kind, { resource: S.addResource(st.doc, r[0]) })));
    if (kind === "image360") return mediaDialog("image", r => place(() => S.addNode(st.doc, { type: "image360", data: { image360: S.addResource(st.doc, { type: "image360", data: { ...r[0].data, projectionType: "equirectangular" } }), caption: "", alt: "", autorotate: false }, config: { size: "wide" } })));
    if (kind === "embed") return embedDialog(null, v => place(() => S.make(st.doc, "embed", v)));
    if (kind === "webmap" || kind === "webscene") return itemDialog(kind === "webmap" ? "map" : "scene", i => { const id = place(() => S.make(st.doc, "webmap", { itemId: i.id, scene: kind === "webscene" })); viewDialog(id); });
    if (kind === "app") return itemDialog("app", i => place(() => S.make(st.doc, "app", { itemId: i.id, itemType: i.type, title: i.title })));
    if (kind === "expressmap") return drawDialog({}, async (json, name) => place(() => S.make(st.doc, "expressmap", { resource: name })));
    if (kind === "chart") return chartDialog(null, async (json, name) => place(() => S.make(st.doc, "chart", { resource: name })));
    if (kind === "swipe") return place(() => S.make(D, "swipe"));
    const id = place(() => (kind === "floating" ? S.make(D, "sidecar", { subtype: "floating-panel" }) : kind === "explorer" ? S.make(D, "tour", { explorer: true }) : S.make(D, kind)), false);
    const words = elOf(id)?.matches("[contenteditable=true]") ? elOf(id) : elOf(id)?.querySelector("[contenteditable=true]");
    if (words) { words.focus(); caret(words, false); } else focusBlock(id);
    return id;
  }

  // ------------------------------------------------------------------------------------------------------- files

  const LIMIT = 200 * 1024 * 1024;
  const KINDS_OF = { file: ["application/pdf", ".pdf", "a PDF", "Choose a PDF, up to 200 MB."], image: ["image/", ".jpg,.jpeg,.png,.gif,.webp,.svg", "a picture (JPG, PNG, GIF, WebP or SVG)", "Choose a picture (JPG, PNG, GIF, WebP or SVG), up to 200 MB."], video: ["video/", ".mp4,.webm,.mov,.m4v", "a video (MP4 or WebM)", "Choose a video (MP4 or WebM), up to 200 MB."], audio: ["audio/", ".mp3,.wav,.m4a,.ogg", "a sound (MP3, WAV, M4A or OGG)", "Choose a sound (MP3, WAV, M4A or OGG), up to 200 MB."] };

  async function upload(file, name) {
    const body = new FormData();
    body.append("f", "json"); body.append("fileName", name); body.append("file", file, name);
    await write(() => Dash.api(path("addResources"), body));
    touched.add(name);
    return name;
  }
  const sizeOf = src => new Promise(done => { const i = new Image(); i.onload = () => done({ width: i.naturalWidth, height: i.naturalHeight }); i.onerror = () => done({}); i.src = src; });

  /** A picture, a video or a sound: a file of this computer, or an address on a site the administrator allows. */
  function mediaDialog(kind, then, { many = false } = {}) {
    const [mime, accept, named, asked] = KINDS_OF[kind];
    const file = field("file", many ? "Files on this computer" : "File on this computer", "", { attrs: { accept, multiple: many }, hint: asked });
    const url = field("url", "Or its address on the web", "", { hint: "On a site your administrator allows in stories, starting with https://." }), pdf = kind === "file";
    ask(kind === "image" ? (many ? "Pictures" : "Picture") : kind === "video" ? "Video" : pdf ? "PDF file" : "Sound", pdf ? [file] : [file, url], [["Add", async says => {
      const chosen = [...file.input.files], out = [];
      if (!chosen.length) {
        const u = url.value();
        if (!u) return file.refuse(pdf ? "Choose a file." : "Choose a file, or give an address.");
        if (!/^https:\/\/[^\s]+$/i.test(u)) return url.refuse("Give an address that begins with https://.");
        if (!P.mayShow(u)) return url.refuse(t("{0} is not among the sites allowed in stories. Upload the file, or ask your administrator to allow the site.", new URL(u).host));
        out.push({ type: kind, data: { provider: "uri", src: u, ...(kind === "image" ? await sizeOf(u) : {}) } });
      }
      for (const f of chosen) {
        if (f.type && !f.type.startsWith(mime)) return file.refuse(t("{0} is not {1}.", f.name, named));
        if (f.size > LIMIT) return file.refuse(t("{0} is larger than 200 MB.", f.name));
        says.textContent = t("Uploading {0}…", f.name);
        const ext = (/\.[a-z0-9]{1,5}$/i.exec(f.name) || [".bin"])[0].toLowerCase(), src = URL.createObjectURL(f);
        const size = kind === "image" ? await sizeOf(src) : {};
        URL.revokeObjectURL(src);
        out.push({ type: pdf ? "file-item" : kind, data: { resourceId: await upload(f, `${S.uuid()}${ext}`), provider: "item-resource", ...(pdf ? { name: f.name } : size) } });
      }
      setTimeout(() => then(out));
      return true;
    }]]);
  }

  /** A JSON file of the item under a new name each time: what is published goes on reading the old one. */
  async function putJson(prefix, json) {
    const name = `${prefix}_${Date.now()}.json`;
    await write(() => put(name, JSON.stringify(json)));
    touched.add(name);
    return name;
  }

  function embedDialog(d, then) {
    const url = field("url", "Address", d ? d.url : "", { hint: "A web page, or a video of YouTube or Vimeo." });
    const title = field("text", "Title", d ? S.plain(d.title) : "", { hint: "What the reader finds there." });
    ask("Page from another site", [url, title], [[d ? "Use it" : "Add", async () => {
      const u = S.safeHref(url.value());
      if (!/^https?:/i.test(u)) return url.refuse("Give a web address, such as https://example.com.");
      const frame = S.framedUrl(u), shows = !!frame && P.mayShow(frame);
      setTimeout(() => then({ url: u, title: title.value() || new URL(u).host, providerUrl: new URL(u).origin, display: shows ? "inline" : "card" }));
      return true;
    }]]);
  }

  // ------------------------------------------------------------------------------------------------------- Studio's items

  const FIND = { map: ['type:"Web Map"', t => t === "Web Map", "Choose a map"], scene: ['type:"Web Scene"', t => t === "Web Scene", "Choose a scene"],
    app: ['(type:"Dashboard" OR type:"Web Experience" OR type:"StoryMap" OR type:"Form" OR type:"Web Mapping Application" OR type:"Web Map" OR type:"Web Scene")', t => /^(Dashboard|Web Experience|StoryMap|Form|Web Mapping Application|Web Map|Web Scene)$/.test(t), "Choose an app"] };
  function itemDialog(kind, then, named = "") {
    const [query, fits, own] = FIND[kind], title = named || own;
    const q = field("search", "Search by name", ""), mine = field("checkbox", "Only mine", true), list = el("ul.sbItems"), says = el("p.sbHint", { role: "status" });
    let turn = 0;
    const look = async () => {
      const me = ++turn, words = q.value().replace(/["()]/g, " ").trim();
      says.textContent = "Searching…";
      try {
        const got = await Dash.api("/sharing/rest/search", { f: "json", num: 50, sortField: "modified", sortOrder: "desc", q: [query, words, mine.value() && st.me && st.me.name ? `owner:"${st.me.name}"` : ""].filter(Boolean).join(" ") });
        if (me !== turn) return;
        const all = (got.results || []).filter(i => fits(i.type) && i.id !== P.itemId);
        list.replaceChildren(...all.map(i => {
          const pic = el("span.sbThumb", { "aria-hidden": "true" }); pic.innerHTML = P.typeMark(i.type);
          if (i.thumbnail) Dash.fileUrl(`/sharing/rest/content/items/${encodeURIComponent(i.id)}/info/${i.thumbnail}`, new Map()).then(u => { if (u) pic.replaceChildren(el("img", { src: u, alt: "" })); }).catch(() => {});
          return el("li", {}, el("button", { type: "button", onclick: () => { d.box.close(); then(i); } }, pic, theirs(el("strong"), S.esc(i.title || i.id)), el("span", {}, el("span", {}, i.type === "StoryMap" ? "Story" : i.type === "Web Experience" ? "Experience" : i.type), " · ", el("bdi", { translate: "no" }, i.owner || ""))));
        }));
        says.textContent = all.length ? (all.length === 1 ? t("1 item.") : t("{0} items.", all.length)) : mine.value() ? "None of yours match. Clear Only mine to search everything shared with you." : "Nothing matches.";
      } catch (e) { if (me === turn) says.textContent = t("The search did not work: {0}", e.message || ""); }
    };
    let wait = 0;
    q.input.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    q.input.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); clearTimeout(wait); look(); } });
    mine.input.addEventListener("change", look);
    const d = ask(title, [q, mine, says, list], [], { wide: true });
    look();
  }

  /** A map block's place and layers, set on the map itself. `given` starts it from elsewhere and `then` takes the result. */
  function viewDialog(id, given = null, then = null) {
    const m = S.mapOf(st.doc, id);
    if (!m) return;
    const now = given ? { ...m, ...given } : m;
    const box = P.mapBox({ ...now, search: true, legend: false, navigation: true, popup: false, alt: "" }, { quiet: true });
    const layers = el("fieldset.sbLayers", {}, el("legend", {}, "Layers shown")), wait = el("p.sbHint", {}, "Loading the map…");
    layers.append(wait);
    let read = null;
    const checks = (all, on) => {
      wait.remove();
      if (!all.length) { layers.append(el("p.sbHint", {}, "This map has no layers of its own.")); return; }
      for (const l of all) { const c = field("checkbox", l.title || l.id, on(l), { on: () => box.apply({ layers: listed() }) }); c.input.dataset.layer = l.id; c.e.querySelector("label > span").setAttribute("translate", "no"); layers.append(c.e); }
    };
    const all = [], listed = () => all.map(l => ({ id: l.id, title: l.title, visible: !!layers.querySelector(`[data-layer="${CSS.escape(l.id)}"]`)?.checked }));
    const d = ask(m.scene ? "The scene's place and layers" : "The map's place and layers", [el("p.sbHint", {}, "Move the map to what the reader should see first."), el("div.sbView", {}, box.host, layers)], [["Use this view", async () => {
      const v = read ? read() : null;
      if (!v) return false;
      if (then) { setTimeout(() => then(v)); return true; }
      change(() => { const x = data(id); for (const k of ["extent", "viewpoint", "mapLayers", "center", "zoom"]) { if (v[k] !== undefined && v[k] !== null) x[k] = v[k]; else delete x[k]; } if (v.extent) x.viewPlacement = "extent"; else if (v.viewpoint) x.viewPlacement = "viewpoint"; }, { key: null });
      return true;
    }]], { wide: true, onClose: () => box.drop() });
    if (m.scene) {
      const at = setInterval(() => {
        const f = box.host.querySelector("iframe"), g = f && f.contentWindow && f.contentWindow.GraticulaSceneFrame;
        if (!d.box.isConnected) { clearInterval(at); return; }
        const v = g && g.read && g.read();
        if (!v) return;
        clearInterval(at);
        const on = new Map((now.layers || []).map(l => [String(l.id), l.visible]));
        all.push(...v.layers);
        checks(all, l => (on.has(l.id) ? on.get(l.id) : l.visible));
        read = () => { const x = g.read(); return x && { viewpoint: x.viewpoint, mapLayers: all.length ? listed() : null }; };
      }, 250);
      return;
    }
    Promise.all([Dash.webmapOf(m.itemId), box.map()]).then(([w, ctx]) => {
      const walk = (ls, on = true) => { for (const l of ls || []) { if (Array.isArray(l.layers) && l.layerType === "GroupLayer") walk(l.layers, on && l.visibility !== false); else all.push({ id: String(l.id), title: l.title || String(l.id), visible: on && l.visibility !== false }); } };
      walk(w.operationalLayers);
      const own = new Map((now.layers || []).map(l => [String(l.id), l.visible]));
      checks(all, l => (own.has(l.id) ? own.get(l.id) : l.visible));
      if (!ctx) return;
      read = () => {
        const view = ctx.map.getView(), size = ctx.map.getSize(), [xmin, ymin, xmax, ymax] = view.calculateExtent(size), [x, y] = view.getCenter(), sr = { wkid: 102100, latestWkid: 3857 };
        return { extent: { xmin, ymin, xmax, ymax, spatialReference: sr }, viewpoint: { rotation: 0, scale: view.getResolution() * 96 * 39.37, targetGeometry: { x, y, spatialReference: sr } }, mapLayers: all.length ? listed() : null };
      };
    }).catch(e => { wait.textContent = t("The map could not be read: {0}", e.message || ""); });
  }

  // ------------------------------------------------------------------------------------------------------- drawing and points

  const lonLat = c => { const [a, b] = ol.proj.toLonLat(c); return [Math.round(a * 1e6) / 1e6, Math.round(b * 1e6) / 1e6]; };
  /** Two numbers for a place, for whoever cannot or would rather not point at it on the map. */
  function placeFields(at) {
    const lat = field("number", "Latitude", at ? at[1] : "", { attrs: { step: "any", min: "-90", max: "90" } }), long = field("number", "Longitude", at ? at[0] : "", { attrs: { step: "any", min: "-180", max: "180" } });
    return { lat, long, e: el("div.sbPair", {}, lat.e, long.e), set: p => { lat.input.value = p[1]; long.input.value = p[0]; },
      read: () => { const a = lat.value() === "" ? NaN : Number(lat.value()), b = long.value() === "" ? NaN : Number(long.value()); if (!(Math.abs(a) <= 90)) return lat.refuse("Give a latitude between -90 and 90."); if (!(Math.abs(b) <= 180)) return long.refuse("Give a longitude between -180 and 180."); return [b, a]; } };
  }

  function pointDialog(at, then) {
    const made = P.plainMap({}), two = placeFields(at);
    const show = (p, go) => { made.source.clear(); if (!p) return; const f = new ol.Feature(new ol.geom.Point(ol.proj.fromLonLat(p))); f.set("on", true); made.source.addFeature(f); if (go) made.map.getView().setCenter(ol.proj.fromLonLat(p)); };
    made.map.on("singleclick", e => { const p = lonLat(e.coordinate); two.set(p); show(p); });
    for (const f of [two.lat, two.long]) f.input.addEventListener("change", () => { const a = Number(two.lat.value()), b = Number(two.long.value()); if (two.lat.value() !== "" && two.long.value() !== "" && Math.abs(a) <= 90 && Math.abs(b) <= 180) show([b, a], true); });
    ask("Where is this place?", [el("p.sbHint", {}, "Click the map, or type the coordinates."), el("div.sbMap", {}, made.host), two.e], [["Use this place", async () => { const p = two.read(); if (!p) return false; setTimeout(() => then(p)); return true; }]], { wide: true, onClose: () => made.map.setTarget(null) });
    requestAnimationFrame(() => { made.map.updateSize(); if (at) { show(at); made.map.getView().setCenter(ol.proj.fromLonLat(at)); made.map.getView().setZoom(12); } else made.map.getView().setZoom(2); });
  }

  /** The map an author draws: shapes on a plain ground, each with a title and a few words. */
  function drawDialog(given, then) {
    const json = S.copy(given) || {};
    const drawn = new Map(S.drawingsOf(json).map(g => [g.id, g]));
    const made = P.plainMap(S.groundOf(json.basemap)), listBox = el("ol.sbDrawn"), says = el("p.sbHint", { role: "status" }), two = placeFields(null);
    const TYPES = { point: "POINT_REGULAR", polyline: "LINE_REGULAR", polygon: "POLYGON_REGULAR", arrow: "LINE_ARROW" }, SHAPES = { point: "Point", polyline: "Line", polygon: "Area", arrow: "Arrow" };
    let draw = null, tool = "none";
    const feature = g => { const f = new ol.Feature(P.shapeOf(g)); f.setProperties({ colour: g.colour, of: g }); g.f = f; made.source.addFeature(f); };
    const add = (shape, at) => { const g = { id: S.uuid(), shape, at, colour: "", title: "", description: "" }; drawn.set(g.id, g); feature(g); list(); says.textContent = `${tr(SHAPES[shape])} ✓`; listBox.lastElementChild?.querySelector("input")?.focus(); return g; };
    const list = () => {
      let i = 0;
      listBox.replaceChildren(...[...drawn.values()].map(g => {
        const n = ++i, title = field("text", t("Title of {0}", n), g.title, { on: v => { g.title = v; } }), words = field("text", t("Words of {0}", n), g.description, { rows: 2, on: v => { g.description = S.esc(v); } });
        words.input.value = S.plain(g.description);
        const colour = field("color", t("Colour of {0}", n), g.colour || "#0f6b5c", { on: v => { g.colour = v; g.f.set("colour", v); } });
        const li = el("li", {}, el("strong", {}, SHAPES[g.shape]), title.e, words.e, el("div.sbRow", {}, colour.e, el("button", { type: "button", "aria-label": t("Delete drawing {0}", n), onclick: () => { made.source.removeFeature(g.f); drawn.delete(g.id); list(); says.textContent = "Deleted."; (listBox.querySelector("button") || tools2.querySelector("input")).focus(); } }, "Delete")));
        li.addEventListener("focusin", () => { for (const x of drawn.values()) x.f.set("on", x === g); });
        return li;
      }));
    };
    const pick = v => {
      tool = v;
      if (draw) made.map.removeInteraction(draw);
      draw = null;
      if (v === "none") return;
      draw = new ol.interaction.Draw({ source: new ol.source.Vector(), type: v === "point" ? "Point" : v === "polygon" ? "Polygon" : "LineString", ...(v === "arrow" ? { maxPoints: 2 } : {}) });
      draw.on("drawend", e => { const c = e.feature.getGeometry().getCoordinates(); add(v, (v === "point" ? [c] : v === "polygon" ? c[0].slice(0, -1) : c).map(lonLat)); });
      made.map.addInteraction(draw);
      says.textContent = v === "point" ? "Click the map to put a point." : "Click the map for each corner, and double-click to finish.";
    };
    const tools2 = el("fieldset.sbTools2", {}, el("legend", {}, "Draw"), [["none", "Move the map"], ["point", "Point"], ["polyline", "Line"], ["polygon", "Area"], ["arrow", "Arrow"]].map(([v, name]) => { const r = el("input", { type: "radio", name: "sbDraw", value: v, checked: v === "none", onchange: () => pick(v) }); return el("label", {}, r, " ", el("span", {}, name)); }));
    const byNumber = el("details", {}, el("summary", {}, "Add a point by its coordinates"), two.e, el("button", { type: "button", onclick: () => { const p = two.read(); if (p) { add("point", [p]); made.map.getView().setCenter(ol.proj.fromLonLat(p)); } } }, "Add the point"));
    ask("Map you draw", [tools2, says, el("div.sbView", {}, el("div.sbMap", {}, made.host), el("div.sbSide", {}, byNumber, listBox))], [["Use this map", async note => {
      if (!drawn.size) { says.textContent = "Draw something first."; return false; }
      note.textContent = "Saving…";
      const v = made.map.getView(), [xmin, ymin, xmax, ymax] = v.calculateExtent(made.map.getSize());
      const out = { ...json, basemap: json.basemap || { type: "name", value: "community" }, drawings: {}, popups: {}, groups: [{ drawingIds: [...drawn.keys()] }], extent: { xmin, ymin, xmax, ymax, spatialReference: { wkid: 102100, latestWkid: 3857 } } };
      for (const g of drawn.values()) {
        const had = (json.drawings || json.geometries || {})[g.id] || {};
        out.drawings[g.id] = { ...had, id: g.id, type: had.type || TYPES[g.shape], nodes: g.at.map(([long, lat]) => ({ long, lat })), ...(g.colour ? { color: g.colour } : {}) };
        if (g.title || g.description) out.popups[g.id] = { ...((json.popups || {})[g.id] || {}), title: g.title, description: g.description };
      }
      const name = await putJson("expressmap", out);
      (st.express = st.express || new Map()).set(name, out);
      setTimeout(() => then(out, name));
      return true;
    }]], { wide: true, onClose: () => made.map.setTarget(null) });
    for (const g of drawn.values()) feature(g);
    list();
    requestAnimationFrame(() => { made.map.updateSize(); const e = json.extent && window.Graticula.mercatorExtent(ol, json.extent); if (e) made.map.getView().fit(e); else if (drawn.size) made.map.getView().fit(made.source.getExtent(), { padding: [40, 40, 40, 40], maxZoom: 14 }); else made.map.getView().setZoom(2); });
  }

  // ------------------------------------------------------------------------------------------------------- a chart from typed values

  const TS = (text, size = 14) => ({ type: "chartText", visible: !!text, content: { type: "esriTS", color: [60, 60, 60, 255], text, font: { family: "Arial, Helvetica, sans-serif", size } } });
  function chartJson(c) {
    const series = c.names.map((name, i) => ({ type: c.kind === "line" ? "lineSeries" : c.kind === "pie" || c.kind === "donut" ? "pieSeries" : "barSeries", id: `field${i + 1} Series`, name, query: {}, x: "category", y: `field${i + 1}`,
      ...(c.kind === "pie" ? { innerRadius: 0 } : c.kind === "donut" ? { innerRadius: 60 } : {}), dataLabels: { type: "chartText", visible: c.kind === "pie" || c.kind === "donut" || c.names.length === 1 } }));
    return {
      chartConfig: { version: "25.2.0", type: "chart", id: `Chart ${Date.now()}`, title: TS(c.title, 19), subtitle: TS(""), footer: TS(""), background: [0, 0, 0, 0], series: /pie|donut/.test(c.kind) ? series.slice(0, 1) : series,
        ...(/pie|donut/.test(c.kind) ? {} : { axes: [{ type: "chartAxis", visible: true, title: TS(c.label), valueFormat: { type: "category" } }, { type: "chartAxis", visible: true, title: TS(""), valueFormat: { type: "number", intlOptions: { style: "decimal" } } }], rotated: c.kind === "bar", stackedType: "sideBySide" }),
        legend: { type: "chartLegend", visible: c.names.length > 1 || /pie|donut/.test(c.kind), position: "bottom" } },
      type: c.kind === "column" ? "bar" : c.kind === "bar" ? "horizontal-bar" : c.kind, dataType: "inline",
      inlineData: { fieldDetails: { categoryField: { name: "category", type: "string", label: c.label }, valueFields: c.names.map((label, i) => ({ name: `field${i + 1}`, label })) },
        dataItems: c.rows.map(r => ({ category: r[0], ...Object.fromEntries(c.names.map((_, i) => [`field${i + 1}`, r[i + 1]]).filter(([, v]) => v !== "" && Number.isFinite(Number(v))).map(([k, v]) => [k, Number(v)])) })) },
    };
  }
  function chartDialog(json, then) {
    const was = json ? S.chartOf(json) : null, choice = was ? Charts.choiceOf(was.chart) : null;
    const used = was ? was.values.filter((v, i) => i === 0 || v.label || was.rows.some(r => r[v.name] !== undefined && r[v.name] !== null && r[v.name] !== "")) : [];
    const c = { kind: !was ? "column" : choice.kind === "line" ? "line" : choice.kind === "pie" ? (choice.donut ? "donut" : "pie") : choice.rotated ? "bar" : "column", title: choice ? choice.title : "", label: was ? String(was.cat.label || "") : "",
      names: was ? used.map(v => v.label || "") : [""], rows: was ? was.rows.map(r => [String(r[was.cat.name]), ...used.map(v => r[v.name] ?? "")]) : [["", ""], ["", ""], ["", ""]] };
    const grid = el("div.sbCells"), shown = el("div.sbChart", { "aria-live": "off" });
    const kind = field("", "Kind", c.kind, { options: [["column", "Columns"], ["bar", "Bars"], ["line", "Line"], ["pie", "Pie"], ["donut", "Ring"]], on: v => { c.kind = v; preview(); } });
    const title = field("text", "Title", c.title, { on: v => { c.title = v; preview(); } });
    const say2 = el("p.sbHint", { role: "status" });
    const cell = (label, value, on, r, k) => { const i = el("input", { type: "text", "aria-label": label, dir: "auto", inputmode: k > 0 && r > 0 ? "decimal" : null }); i.value = value; i.dataset.at = `${r},${k}`; i.addEventListener("input", () => { on(i.value); say2.textContent = ""; preview(); }); return i; };
    const draw = () => {
      grid.replaceChildren(el("table", {}, el("tbody", {}, [
        el("tr", {}, el("td", {}, cell(t("Name of the first column"), c.label, v => { c.label = v; }, 0, 0)), c.names.map((n, i) => el("td", {}, cell(t("Name of values {0}", i + 1), n, v => { c.names[i] = v; }, 0, i + 1)))),
        ...c.rows.map((row, r) => el("tr", {}, [0, ...c.names.map((_, i) => i + 1)].map(k => el("td", {}, cell(k === 0 ? t("Name in row {0}", r + 1) : t("Value {0} in row {1}", k, r + 1), row[k] ?? "", v => { row[k] = v; }, r + 1, k)))))])));
      grid.querySelector("[data-at='0,0']").placeholder = "Category"; for (const i of grid.querySelectorAll("[data-at^='0,']")) if (!i.placeholder) i.placeholder = "Values";
    };
    grid.addEventListener("paste", ev => {
      const text = ev.clipboardData.getData("text/plain");
      if (!/[\t\n]/.test(text.trim())) return;
      ev.preventDefault();
      const [r0, k0] = ev.target.dataset.at.split(",").map(Number), rows = text.replace(/\r/g, "").replace(/\n+$/, "").split("\n").map(l => l.split("\t"));
      const wide = Math.min(6, Math.max(...rows.map(x => x.length)) + k0 - 1);
      while (c.names.length < wide) c.names.push("");
      rows.forEach((cells, i) => cells.forEach((v, j) => { const r = r0 + i, k = k0 + j; if (k > 6 || r > 200) return; if (r === 0) { if (k === 0) c.label = v; else c.names[k - 1] = v; } else { while (c.rows.length < r) c.rows.push([""]); c.rows[r - 1][k] = k > 0 ? number(v) : v; } }));
      draw(); preview(); say2.textContent = "The pasted values are in the table.";
    });
    /** 1.234,5 and 1,234.5 both, as a spreadsheet of either language pastes them. */
    const number = v => { let s = String(v).trim().replace(/[\s\u00a0%]/g, ""); if (/,\d{1,2}$/.test(s) || (/,/.test(s) && !/\./.test(s) && !/,\d{3}(,|$)/.test(s))) s = s.replace(/\./g, "").replace(",", "."); else s = s.replace(/,/g, ""); return s !== "" && Number.isFinite(Number(s)) ? s : v; };
    const clean = () => ({ ...c, rows: c.rows.map(r => r.map((v, k) => (k ? number(v ?? "") : v))).filter(r => String(r[0] ?? "").trim() && r.slice(1).some(v => v !== "" && v !== undefined && Number.isFinite(Number(v)))) });
    let turn = 0;
    const preview = async () => {
      const me = ++turn, made = S.chartOf(chartJson(clean()));
      if (!made || !made.rows.length) { shown.replaceChildren(el("p.sbHint", {}, "The chart appears once a row has a name and a number.")); return; }
      try {
        const got = await Charts.read(made.chart, { ask: made.ask, info: made.info });
        if (me !== turn) return;
        const w = Math.max(240, shown.clientWidth || 420);
        shown.innerHTML = got.empty || got.need ? "" : Charts.draw(made.chart, got, w, Math.round(w * 0.6), { number: v => (Number.isFinite(Number(v)) ? Number(v).toLocaleString(document.documentElement.lang || undefined, { maximumFractionDigits: 2 }) : String(v ?? "")) }).svg;
      } catch { /* the next key draws it */ }
    };
    ask("Chart", [el("div.sbView", {}, el("div", {}, kind.e, title.e, el("p.sbHint", {}, "Type the values, or paste them from a spreadsheet."), grid, el("div.sbRow", {}, el("button", { type: "button", onclick: () => { c.rows.push(["", ...c.names.map(() => "")]); draw(); grid.querySelector(`[data-at='${c.rows.length},0']`).focus(); } }, "Add a row"),
      el("button", { type: "button", onclick: () => { if (c.names.length >= 6) { say2.textContent = "A chart here has six sets of values at most."; return; } c.names.push(""); draw(); grid.querySelector(`[data-at='0,${c.names.length}']`).focus(); } }, "Add values"),
      el("button", { type: "button", onclick: () => { if (c.names.length < 2) { say2.textContent = "A chart keeps one set of values."; return; } c.names.pop(); for (const r of c.rows) r.length = c.names.length + 1; draw(); preview(); } }, "Remove the last values")), say2), shown)],
    [["Use this chart", async note => {
      const good = clean();
      if (!good.rows.length) { say2.textContent = "Give at least one row a name and a number."; grid.querySelector("[data-at='1,0']").focus(); return false; }
      note.textContent = "Saving…";
      const out = chartJson(good), name = await putJson("chart_details", out);
      (st.charts = st.charts || new Map()).set(name, out);
      setTimeout(() => then(out, name));
      return true;
    }]], { wide: true });
    draw(); preview();
  }

  // ------------------------------------------------------------------------------------------------------- the panel

  const POSITIONS = [["start", "At the start"], ["center", "In the middle"], ["end", "At the end"]];
  const button = (name, fn, cls = "", attrs = {}) => el(`button${cls ? "." + cls : ""}`, { type: "button", onclick: fn, ...attrs }, name);
  const group = (title, ...kids) => el("section.sbGroup", {}, el("h3", {}, title), kids.flat(Infinity));

  /** A panel's field written straight into the document: its value lives at `where[key]`. */
  function bound(type, label, where, key, o = {}) {
    const get = () => { const x = where(); const v = x[key]; return o.read ? o.read(v) : type === "text" ? S.plain(v) : v; };
    const f = field(type, label, get(), { ...o, on: v => {
      if (o.check) { const why = o.check(v); if (why) { f.refuse(why); return; } }
      change(() => { const x = where(), out = o.write ? o.write(v) : type === "text" ? S.esc(v) : v; if (out === undefined) delete x[key]; else x[key] = out; if (o.then) o.then(v); }, { key: type === "checkbox" || o.options ? null : `f:${sel}:${key}`, redrawPanel: !!o.again });
    } });
    f.input.dataset.keep = key;
    return f.e;
  }
  const conf = id => { const n = node(id); if (!n.config || typeof n.config !== "object") n.config = {}; return n.config; };

  /** The panel drawn for what is chosen. What had the focus in it keeps the focus. */
  function drawPanel() {
    const had = panel.contains(document.activeElement) ? document.activeElement : null;
    const keep = had && (had.dataset.keep || had.dataset.act || (had.matches("h2") ? "h2" : "")), y = panel.scrollTop;
    const body = mode === "check" ? checkPanel() : mode === "slides" ? slidesPanel() : mode === "entries" ? entriesPanel() : String(sel || "").startsWith("entry:") ? entryPanel(Number(sel.slice(6))) : sel && node(sel) && mode === "block" ? blockPanel(sel) : designPanel();
    panel.querySelector(".sbPanelIn").replaceChildren(...body.flat(Infinity).filter(Boolean));
    for (const b of bar.querySelectorAll("[data-mode]")) b.setAttribute("aria-pressed", String(b.dataset.mode === mode));
    panel.scrollTop = y;
    if (keep) (keep === "h2" ? panel.querySelector("h2") : panel.querySelector(`[data-keep="${CSS.escape(keep)}"], [data-act="${CSS.escape(keep)}"]:not([hidden])`) || panel.querySelector("h2"))?.focus();
    // What had the focus is gone and nothing took its place: the panel's own heading, never the top of the page.
    if (had && !had.isConnected && !panel.contains(document.activeElement)) panel.querySelector("h2")?.focus();
  }
  const title = (words, own = false) => el("h2", { tabindex: "-1" }, own ? theirs(el("span"), S.esc(words)) : words);
  /** Whether the panel lies over the page: a sheet on a narrow window, the whole window on a low one, where what is under it cannot be used. */
  const NARROW = window.matchMedia("(max-width: 1000px)"), LOW = window.matchMedia("(max-width: 1000px) and (max-height: 480px)");
  function openPanel(on) {
    panel.classList.toggle("shut", !on);
    document.getElementById("sbPanelShow").setAttribute("aria-expanded", String(on));
    for (const e of [main(), bar]) e.inert = on && LOW.matches;
  }
  function closePanel() {
    openPanel(false);
    if (sel && elOf(sel)) { focusBlock(sel); return; }
    const b = [document.getElementById("sbPanelShow"), document.getElementById("sbMore")].find(x => x.getClientRects().length);
    if (b) b.focus();
  }
  const menuItems = () => [...bar.querySelectorAll("#sbRest button")].filter(b => b.getClientRects().length && b.getAttribute("aria-disabled") !== "true");
  const menu = on => { bar.classList.toggle("more", on); document.getElementById("sbMore").setAttribute("aria-expanded", String(on)); if (on) menuItems()[0]?.focus(); };

  /** What a block is in, each a step up to it. */
  function trail(id) {
    const up = [];
    for (let h = S.homeOf(st.doc, id), i = 0; h && i < 8; h = S.homeOf(st.doc, h.owner), i++) { if (h.owner === st.doc.root || /-ui$|^navigation$/.test(typeOf(h.owner) || "")) break; if (typeOf(h.owner) !== "immersive-narrative-panel") up.unshift(h.owner); }
    return up.length ? el("nav.sbTrail", { "aria-label": t("Inside") }, up.map(o => [button(nameOf(o), () => { choose(o); panel.querySelector("h2").focus(); }, "sbLink"), el("span", { "aria-hidden": "true" }, "›")])) : null;
  }

  function actions(id) {
    if (!movable(id)) return null;
    const slot = slotAfter(id), one = !S.homeOf(st.doc, id).items;
    return el("div.sbActs", { role: "group", "aria-label": t("What to do with this block") }, [["add", "Add after"], ["up", "Move up"], ["down", "Move down"], ["copy", "Copy"], ["remove", "Delete"]]
      .filter(([a]) => (a !== "add" || slot) && (!one || a === "add" || a === "remove")).map(([a, name]) => button(name, () => { sel = id; ACTS[a](); }, "", { "data-act": a })));
  }

  function blockPanel(id) {
    const n = node(id), d = n.data || (n.data = {}), at = () => data(id);
    const head = [trail(id), title(nameOf(id)), actions(id)];
    const words = [bound("text", "Caption", at, "caption"), bound("text", "Credit", at, "attribution", { write: v => (v ? S.esc(v) : undefined) })];
    const alt = bound("text", "Alternative text", at, "alt", { rows: 3, hint: "Read aloud to people who cannot see it.", read: v => S.plain(v), write: v => S.esc(v) });
    const size = () => bound("", "Width", () => conf(id), "size", { read: v => v || "wide", options: [["standard", "As wide as the words"], ["wide", "Wide"], ["full", "As wide as the screen"], ["float", "Beside the words"]], again: true });
    const flows = S.homeOf(st.doc, id)?.owner === st.doc.root;
    const sized = flows ? [size(), S.configOf(n).size === "float" ? bound("", "Side", () => conf(id), "floatAlignment", { read: v => (/right|end/.test(v || "") ? "end" : "start"), options: [["start", "At the start"], ["end", "At the end"]] }) : null] : [];
    const more = {
      text: () => [textTools(id), flows || S.homeOf(st.doc, id)?.items ? actionTools(id) : null, d.type === "quote" ? group("Quote", bound("text", "Who said it", at, "attribution")) : null],
      button: () => [group("Button", bound("text", "Words on it", at, "text", { read: S.plain, write: S.esc }), linkField(at, "link"))],
      "action-button": () => [group("Button", bound("text", "Words on it", at, "text", { read: S.plain, write: S.esc }), button("Change what it shows on the map", () => { const a = (st.doc.actions || []).find(x => x.origin === id); if (a && typeOf(a.target) === "webmap") viewDialog(a.target, { ...a.data, layers: a.data.mapLayers }, v => change(() => { a.data = v; })); else P.heard(t("Its map is no longer in the story.")); }))],
      code: () => [group("Code", bound("text", "Code", at, "content", { rows: 10, read: v => v || "", write: v => v, attrs: { dir: "ltr", spellcheck: "false", class: "sbCode" } }), bound("checkbox", "Number the lines", at, "lineNumbers"))],
      table: () => [group("Table", bound("number", "Rows", at, "numRows", { read: v => v || 1, write: v => Math.max(1, Math.min(200, Math.round(Number(v)) || 1)), attrs: { min: "1", max: "200" } }), bound("number", "Columns", at, "numColumns", { read: v => v || 1, write: v => Math.max(1, Math.min(20, Math.round(Number(v)) || 1)), attrs: { min: "1", max: "20" } }),
        bound("checkbox", "The first row names the columns", at, "shouldShowHeaderRow", { read: v => v !== false }), bound("checkbox", "The first column names the rows", at, "shouldShowHeaderColumn"), bound("text", "Caption", at, "caption")), el("p.sbHint", {}, "Type in the cells on the page.")],
      image: () => [group("Picture", button("Choose another picture", () => mediaDialog("image", r => change(() => { at().image = S.addResource(st.doc, r[0]); delete at().expressImage; }))), alt, words, linkField(at, "link", "Link", true), !S.safeHref(d.link) ? bound("checkbox", "Readers can open it larger", at, "isExpandable", { read: v => v !== false }) : null, cropField(id)), sized],
      video: () => [group("Video", button("Choose another video", () => mediaDialog("video", r => change(() => { at().video = S.addResource(st.doc, r[0]); }))), alt, words, bound("checkbox", "Show the player's buttons", at, "hasControls", { read: v => v !== false }), bound("checkbox", "Play by itself, without sound", at, "autoplay"), bound("checkbox", "Play over and over", at, "loop")), sized],
      audio: () => [group("Sound", button("Choose another sound", () => mediaDialog("audio", r => change(() => { at().audio = S.addResource(st.doc, r[0]); }))), alt, words)],
      image360: () => [group("360° picture", alt, words, bound("checkbox", "Turn slowly by itself", at, "autorotate")), sized],
      gallery: () => [group("Gallery", bound("", "Arrangement", at, "galleryLayout", { read: v => v || "square-dynamic", options: [["square-dynamic", "Squares"], ["jigsaw", "Whole pictures, fitted together"], ["filmstrip", "A strip to scroll"]] }), bound("text", "Caption", at, "caption"),
        button("Add pictures", () => mediaDialog("image", r => change(() => { n.children = [...(n.children || []), ...r.map(x => S.addNode(st.doc, { type: "image", data: { image: S.addResource(st.doc, x), caption: "", alt: "", isExpandable: true } }))]; }), { many: true }))), picturesOf(id), sized],
      carousel: () => [group("Media", button("Add a picture", () => mediaDialog("image", r => change(() => { n.children = [...(n.children || []), ...r.map(x => S.addNode(st.doc, { type: "image", data: { image: S.addResource(st.doc, x), caption: "", alt: "" } }))]; }), { many: true }))), picturesOf(id)],
      embed: () => { const app = S.resourceOf(st.doc, d.url); return [group(app ? "App from Studio" : "Page", app ? null : button("Change the address", () => embedDialog(d, v => change(() => Object.assign(at(), v)))), bound("text", "Title", at, "title"), app ? null : bound("text", "Description", at, "description", { rows: 3 }), alt, words[0],
        bound("", "Show it as", at, "display", { read: v => (v === "card" ? "card" : "inline"), options: [["inline", "The page itself"], ["card", "A card that links to it"]] }), !app && d.display !== "card" && !P.mayShow(S.embedOf(d).frame) ? el("p.sbHint", {}, "This site is not among those allowed in stories, so readers get a card that links to it. Your administrator allows sites under System, General.") : null), sized]; },
      webmap: () => [mapTools(id), sized],
      expressmap: () => [group("Drawn map", button("Change the drawing", async () => { const r = S.dataOf(S.resourceOf(st.doc, d.map)), json = (st.express && st.express.get(r.itemId)) || await Dash.api(P.fileUrl(r.itemId)).catch(() => ({})); drawDialog(json, (j, name) => change(() => { at().map = S.addResource(st.doc, { type: "expressmap", data: { itemId: name } }); })); }), alt, words), sized],
      swipe: () => { const c = d.contents || (d.contents = {}); return [group("Swipe", [0, 1].map(i => { const was = c[i], what = was && node(was); return el("div.sbSideOf", {}, el("h4", {}, i ? "Second side" : "First side"), el("p.sbHint", {}, what ? nameOf(was) : "Nothing chosen yet."), el("div.sbRow", {},
          button(what ? "Another map" : "Choose a map", () => itemDialog("map", x => change(() => { at().contents[i] = S.make(st.doc, "webmap", { itemId: x.id }); }))), button(what ? "Another picture" : "Choose a picture", () => mediaDialog("image", r => change(() => { at().contents[i] = S.make(st.doc, "image", { resource: S.addResource(st.doc, r[0]) }); }))),
          what && what.type === "webmap" ? button("Place and layers", () => viewDialog(was)) : null)); }), bound("text", "Caption", at, "caption")), sized]; },
      immersive: () => [group("Sidecar", bound("", "Kind", at, "subtype", { read: v => v || "docked-panel", options: [["docked-panel", "Words beside the media"], ["floating-panel", "Words over the media"], ["slideshow", "Slides turned one at a time"]], again: true }),
        d.subtype !== "slideshow" && d.subtype !== "floating-panel" ? bound("", "Words", at, "narrativePanelPosition", { read: v => v || "start", options: [["start", "At the start"], ["end", "At the end"]] }) : null, bound("", "Width of the words", at, "narrativePanelSize", { read: v => v || "small", options: [["small", "Narrow"], ["medium", "Medium"], ["large", "Wide"]] })), slideList(id)],
      "immersive-slide": () => sidecarSlide(id),
      timeline: () => [group("Timeline", bound("", "Arrangement", at, "type", { read: v => v || "single-side", options: [["single-side", "On one side"], ["waterfall", "On both sides in turn"], ["condensed", "Close together"]] }), button("Add an event", () => change(() => { n.children.push(S.addNode(st.doc, { type: "timeline-event", children: [S.addNode(st.doc, S.textNode("h3")), S.addNode(st.doc, S.textNode("paragraph"))] })); })), childList(id, (c, i) => S.plain(data((node(c).children || [])[0]).text) || tl("Event {0}", i + 1)))],
      tour: () => tourPanel(id),
      grid: () => [group("Columns", bound("", "Side by side", at, "cols", { read: v => String(v || 2), options: [["1", "1"], ["2", "2"], ["3", "3"], ["4", "4"]], write: v => Number(v), then: v => regrid(n, Number(v)) }), button("Add a cell", () => openAdd({ owner: id, key: null, place: null, at: (n.children || []).length }))), sized],
      "large-number": () => [group("Large number", bound("text", "Number", at, "title"), bound("text", "What it is", at, "description"), bound("", "Placed", at, "alignment", { read: v => v || "center", options: POSITIONS }))],
      chart: () => [group("Chart", button("Change the values", async () => { const m = S.mediaOf(st.doc, d.chart), json = m && ((st.charts && st.charts.get(m.resource)) || await Dash.api(P.fileUrl(m.resource)).catch(() => null)); if (json && json.dataType && json.dataType !== "inline") { P.heard(t("This chart reads a layer. Its values are changed in that layer.")); return; } chartDialog(json, (j, name) => change(() => { at().chart = S.addResource(st.doc, { type: "json", data: { resourceId: name, provider: "item-resource" } }); })); }), alt, words), sized],
      quiz: () => quizPanel(id),
      storycover: () => coverPanel(id), "collection-cover": () => coverPanel(id),
      attribution: () => [group("Credit line", bound("text", "What", at, "content"), bound("text", "Whose", at, "attribution"))],
      credits: () => [el("p.sbHint", {}, "Say whose pictures and words these are. Credits are at the end of the story."), button("Add a credit line", () => change(() => { n.children.push(S.addNode(st.doc, { type: "attribution", data: { content: "", attribution: "" } })); sel = n.children[n.children.length - 1]; }))],
      "briefing-slide": () => slidePanel(id),
      "timeline-event": () => [],
      separator: () => [], pictograph: () => [group("Pictograph", bound("text", "Title", at, "title"), bound("number", "Marked", at, "numActiveIcons", { write: Number }), bound("number", "Not marked", at, "numInactiveIcons", { write: Number }))],
    }[n.type];
    return [...head, ...(more ? more().flat() : [el("p.sbHint", {}, "This block is kept as it is: Studio shows it but does not change it.")])];
  }

  const linkField = (at, key, label = "Link", optional = false) => bound("text", label, at, key, { read: v => v || "", write: v => (v.trim() ? S.safeHref(v) || v : optional ? undefined : ""), check: () => null, attrs: { dir: "ltr", inputmode: "url", placeholder: "https://…" }, hint: "" });
  function cropField(id) {
    const h = S.homeOf(st.doc, id), staged = h && ["immersive-slide", "storycover", "collection-cover", "briefing-slide"].includes(typeOf(h.owner));
    if (!staged) return null;
    return bound("", "In its place", () => data(id), "placement", { read: v => (v && v.type) || "fill", options: [["fill", "Fill it, cutting the edges"], ["fit", "Show the whole picture"]], write: v => ({ ...(data(id).placement || {}), type: v, fill: (data(id).placement || {}).fill || { x: 0.5, y: 0.5 } }) });
  }

  function textTools(id) {
    const d = data(id), fixed = !S.homeOf(st.doc, id)?.items || (S.homeOf(st.doc, id) || {}).owner === undefined;
    const hold = e => e.preventDefault();       // the words chosen on the page stay chosen
    const tool = (name, label, fn, style = "") => el("button", { type: "button", title: label, "aria-label": label, onmousedown: hold, onclick: fn, style }, name);
    const themed = [1, 2, 3].map(i => el("button.sbInk", { type: "button", "aria-label": t("Theme colour {0}", i), title: t("Theme colour {0}", i), onmousedown: hold, onclick: () => paintWords(`themeColor${i}`), style: `--ink-is: var(--st-c${i})` }));
    const own = field("color", "Own colour", "#0f6b5c", { on: v => paintWords(v) });
    const kind = fixed ? null : field("", "Kind", d.type || "paragraph", { options: Object.entries(TEXTS), on: v => change(() => {
      const x = data(id), was = /-list$/.test(x.type || ""), now = /-list$/.test(v);
      if (now && !was) x.text = `<li>${x.text || ""}</li>`; else if (was && !now) x.text = String(x.text || "").replace(/<\/li>\s*<li>/g, "<br>").replace(/<\/?li>/g, "");
      x.type = v;
    }) });
    if (kind) kind.input.dataset.keep = "kind";
    return [group("Text", kind && kind.e, el("div.sbTools3", { role: "toolbar", "aria-label": t("Chosen words") }, tool("B", t("Bold"), () => format("bold"), "font-weight:700"), tool("I", t("Italic"), () => format("italic"), "font-style:italic"), tool("U", t("Underline"), () => format("underline"), "text-decoration:underline"), tool("S", t("Struck through"), () => format("strikeThrough"), "text-decoration:line-through"),
      el("button", { type: "button", onmousedown: hold, onclick: () => linkDialog() }, "Link")), el("div.sbInks", { role: "group", "aria-label": t("Colour of the chosen words") }, themed, own.e, el("button", { type: "button", onmousedown: hold, onclick: () => paintWords(null) }, "No colour")),
      bound("", "Alignment", () => data(id), "textAlignment", { read: v => v || "", write: v => v || undefined, options: [["", "Default"], ...POSITIONS] }), bound("", "Size", () => data(id), "textSize", { read: v => v || "", write: v => v || undefined, options: [["", "Default"], ["small", "Small"], ["large", "Large"], ["xlarge", "Very large"]] })),
      el("p.sbHint", {}, "Choose words on the page, then a button here. Ctrl+B, Ctrl+I and Ctrl+K work too.")];
  }

  /** Words that do something: change the map, or open a picture. Kept with the story's actions, under an id the words carry. */
  function actionTools(id) {
    const maps = [...S.reach(st.doc, st.doc.root)].filter(k => typeOf(k) === "webmap");
    const list = S.actionsOf(st.doc, id).filter(a => a.inline);
    const markWords = make => {
      const kept = range;
      if (!kept || kept.collapsed || !elOf(id)?.contains(kept.startContainer)) { P.heard(t("Choose the words first.")); const p = panel.querySelector(".sbActSays"); if (p) p.textContent = "Choose the words on the page first."; return; }
      const act = `a-${S.uuid().slice(0, 6)}`;
      make(a => { change(() => {
        range = kept;
        const r = kept, b = document.createElement("button"); b.type = "button"; b.className = "stAct"; b.dataset.action = act; b.append(r.extractContents()); r.insertNode(b);
        data(id).text = wordsIn(elOf(id));
        st.doc.actions = [...(st.doc.actions || []), { origin: id, trigger: "InlineAction_Apply", ...a, data: { actionId: act, ...a.data } }];
      }); });
    };
    const near = maps.filter(k => shares(id, k)), use = near.length ? near : maps;
    const which = use.length > 1 ? field("", "Map", use[0], { options: use.map((k, i) => [k, S.mapOf(st.doc, k).alt || S.plain(S.mapOf(st.doc, k).caption) || t("Map {0}", i + 1)]) }) : null;
    return group("Words that show something", which && which.e, el("div.sbRow", {}, use.length ? button("Change the map", () => { const target = which ? which.value() : use[0]; markWords(done => viewDialog(target, null, v => done({ target, event: "WebMap_UpdateData", data: { mapData: v } }))); }, "", { onmousedown: e => e.preventDefault() }) : null,
      button("Open a picture", () => markWords(done => mediaDialog("image", r => { let pic; pic = S.addNode(st.doc, { type: "image", data: { image: S.addResource(st.doc, r[0]), caption: "", alt: "" } }); done({ target: st.doc.root, event: "Briefing_ShowAttachment", data: { attachment: pic, attachmentType: "image" } }); })), "", { onmousedown: e => e.preventDefault() })),
      list.length ? el("ul.sbList", {}, list.map(a => el("li", {}, theirs(el("span"), S.esc(actionWords(id, a.id))), button("Remove", () => change(() => { st.doc.actions = st.doc.actions.filter(x => !(x.data && x.data.actionId === a.id)); data(id).text = String(data(id).text).replace(new RegExp(`<span data-action-type="[^"]*" id="${a.id}"[^>]*>([\\s\\S]*?)</span>`), "$1"); }))))) : null, el("p.sbHint.sbActSays", { role: "status" }));
  }
  const actionWords = (id, act) => S.plain((new RegExp(`<span[^>]*id="${act}"[^>]*>([\\s\\S]*?)</span>`).exec(String(data(id).text || "")) || [])[1] || "") || act;
  const chainOf = id => { const out = []; for (let h = S.homeOf(st.doc, id), i = 0; h && i < 9; h = S.homeOf(st.doc, h.owner), i++) out.push(h.owner); return out; };
  const shares = (a, b) => { const x = chainOf(a).filter(k => ["immersive-slide", "briefing-slide"].includes(typeOf(k))); return chainOf(b).some(k => x.includes(k)); };

  function mapTools(id) {
    const at = () => data(id), scene = S.mapOf(st.doc, id)?.scene;
    return group(scene ? "Scene" : "Map", el("div.sbRow", {}, button("Place and layers", () => viewDialog(id)), button(scene ? "Another scene" : "Another map", () => itemDialog(scene ? "scene" : "map", x => { change(() => { const d = at(); d.map = S.addResource(st.doc, { type: "webmap", data: { itemId: x.id, itemType: scene ? "Web Scene" : "Web Map", type: "default" } }); for (const k of ["extent", "viewpoint", "mapLayers", "center", "zoom", "viewPlacement"]) delete d[k]; }); }))),
      bound("text", "Alternative text", at, "alt", { rows: 3, hint: "Read aloud to people who cannot see it." }), bound("text", "Caption", at, "caption"), scene ? null : [bound("checkbox", "Legend", at, "isShowingLegend", { again: true }), at().isShowingLegend ? bound("checkbox", "Legend always open", at, "legendPinned") : null, bound("checkbox", "Search", at, "search"), bound("checkbox", "Find my place", at, "locate"), bound("checkbox", "Time slider", at, "timeSlider"), bound("checkbox", "Zoom buttons", at, "navigation", { read: v => v !== false }), bound("checkbox", "Pop-ups", at, "popup", { read: v => v !== false })]);
  }

  /** A list of what a block holds, each with its own place in the order. */
  function childList(id, name) {
    const kids = S.childrenOf(st.doc, id);
    return el("ol.sbList", {}, kids.map((c, i) => el("li", {}, button(theirs(el("span"), S.esc(name(c, i))), () => { choose(c); elOf(c)?.scrollIntoView({ block: "center" }); panel.querySelector("h2").focus(); }, "sbLink", { "data-keep": `k${c}` }), small("↑", t("Move {0} up", name(c, i)), i === 0, () => change(() => S.move(st.doc, c, -1)), `u${c}`), small("↓", t("Move {0} down", name(c, i)), i === kids.length - 1, () => change(() => S.move(st.doc, c, 1)), `d${c}`))));
  }
  const small = (name, label, off, fn, keep) => el("button.sbSmall", { type: "button", "aria-label": label, "aria-disabled": off ? "true" : null, "data-keep": keep, onclick: () => { if (!off) fn(); } }, name);
  const picturesOf = id => group("Pictures", childList(id, (c, i) => S.plain(data(c).alt) || S.plain(data(c).caption) || `${nameOf(c)} ${i + 1}`));

  const nothingBeside = id => { const k = S.childrenOf(st.doc, id).filter(x => typeOf(x) !== "immersive-narrative-panel"); return !k.some(x => !S.bare(st.doc, x)); };
  const slideName = (c, i) => { const p = S.childrenOf(st.doc, c).find(k => typeOf(k) === "immersive-narrative-panel"), w = p && S.childrenOf(st.doc, p).map(k => S.plain(data(k).text)).find(Boolean); return (w && w.slice(0, 60)) || tl("Slide {0}", i + 1); };
  const slideList = id => group("Slides", childList(id, slideName), button("Add a slide", () => { let s; change(() => { s = S.addSidecarSlide(st.doc, id); }); goSlide(s); }));
  function goSlide(s) { const box = elOf(S.homeOf(st.doc, s).owner), p = box && box.querySelector(`[data-slide="${CSS.escape(s)}"]`); if (box && box.goSlide) box.goSlide(s); else p?.scrollIntoView({ block: "center" }); choose(s); decorate(); }

  function sidecarSlide(id) {
    const kids = S.childrenOf(st.doc, id), p = kids.find(k => typeOf(k) === "immersive-narrative-panel"), media = kids.find(k => k !== p) || null, over = ["floating-panel", "slideshow"].includes(data(S.homeOf(st.doc, id).owner).subtype);
    const set = x => { change(() => { node(id).children = [p, x].filter(Boolean); }); P.heard(x ? tl("{0} is shown beside the words.", nameOf(x)) : tr("Nothing is shown beside the words.")); };
    return [group("What is shown", el("p.sbHint", {}, media ? nameOf(media) : "Nothing chosen yet."), el("div.sbRow", {}, button(media ? "Another map" : "Choose a map", () => itemDialog("map", x => { set(S.make(st.doc, "webmap", { itemId: x.id })); viewDialog(S.childrenOf(st.doc, id).find(k => k !== p)); })), button(media ? "Another scene" : "Choose a scene", () => itemDialog("scene", x => set(S.make(st.doc, "webmap", { itemId: x.id, scene: true })))), button(media ? "Another picture" : "Choose a picture", () => mediaDialog("image", r => set(S.make(st.doc, "image", { resource: S.addResource(st.doc, r[0]) })))),
      button(media ? "Another video" : "Choose a video", () => mediaDialog("video", r => set(S.make(st.doc, "video", { resource: S.addResource(st.doc, r[0]) })))), button(media ? "Another page" : "Choose a page", () => embedDialog(null, v => set(S.make(st.doc, "embed", v)))), media ? button("Show nothing", () => set(null)) : null),
      media ? button("Its settings", () => { choose(media); panel.querySelector("h2").focus(); }) : null, media && typeOf(media) === "webmap" ? button("Copy this map to the next slide", () => { const home = S.homeOf(st.doc, id), next = home.items[home.at + 1]; change(() => { const s = next || S.addSidecarSlide(st.doc, home.owner), keep = S.childrenOf(st.doc, s).filter(k => typeOf(k) === "immersive-narrative-panel"); node(s).children = [...keep, S.addNode(st.doc, S.copy(node(media)))]; sel = s; }); goSlide(sel); }) : null),
      group("Words", over ? bound("", "Place", () => data(p), "position", { read: v => (["start", "center", "end"].includes(v) ? v : "start"), options: POSITIONS }) : null, bound("", "Width", () => data(p), "size", { read: v => v || "small", options: [["small", "Narrow"], ["medium", "Medium"], ["large", "Wide"]] }))];
  }

  function tourPanel(id) {
    const at = () => data(id), d = at(), geo = () => S.dataOf(node(d.map)).geometries || {};
    const placeName = (p, i) => S.plain(data(p.title).text) || tl("Place {0}", i + 1);
    const shift = (i, by) => change(() => { const l = at().places, [p] = l.splice(i, 1); l.splice(i + by, 0, p); });
    return [group("Map tour", bound("", "Kind", at, "type", { read: v => (v === "explorer" ? "explorer" : "guided-tour"), options: [["guided-tour", "Visited in order"], ["explorer", "Explored freely"]], then: v => { at().subtype = v === "explorer" ? "grid" : "map-focused"; }, again: true }),
      d.type === "explorer" ? bound("", "Cards", at, "subtype", { read: v => v || "grid", options: [["grid", "Side by side"], ["list", "One under another"]] }) : bound("", "Larger", at, "subtype", { read: v => v || "map-focused", options: [["map-focused", "The map"], ["media-focused", "The pictures"]] }), bound("color", "Colour of the places", at, "accentColor", { read: v => S.hex6(v) || S.themeOf(st.doc).vars["--st-accent"] })),
      group("Places", el("ol.sbList.tall", {}, (d.places || []).map((p, i) => { const g = geo()[p.featureId], q = g && g.nodes && g.nodes[0], here = q ? [q.long, q.lat] : null, name = placeName(p, i);
        return el("li", {}, el("strong", { translate: "no" }, name), el("div.sbRow", {}, button(here ? "Change its place" : "Put it on the map", () => pointDialog(here, v => change(() => { const x = at().places[i]; if (!x.featureId) x.featureId = S.uuid(); S.setPoint(st.doc, id, x.featureId, v); })), "", { "aria-label": here ? t("Change the place of {0}", name) : t("Put {0} on the map", name), "data-keep": `m${p.id}` }),
          button("Pictures", () => { choose(p.media); panel.querySelector("h2").focus(); }, "", { "aria-label": t("Pictures of {0}", name) }), small("↑", t("Move {0} up", name), i === 0, () => shift(i, -1), `u${p.id}`), small("↓", t("Move {0} down", name), i === d.places.length - 1, () => shift(i, 1), `d${p.id}`), small("Delete", t("Delete {0}", name), d.places.length < 2, () => change(() => { at().places.splice(i, 1); S.sweep(st.doc); }), `x${p.id}`))); })),
        button("Add a place", () => { let p; change(() => { p = S.addPlace(st.doc, id); }); pointDialog(null, v => change(() => { const x = at().places.find(y => y.id === p.id); if (!x) return; x.featureId = S.uuid(); S.setPoint(st.doc, id, x.featureId, v); })); }))];
  }

  function quizPanel(id) {
    const n = node(id);
    const q1 = (q, i) => {
      const kids = S.childrenOf(st.doc, q), prompt = kids.find(k => typeOf(k) === "quiz-question-prompt"), box = kids.find(k => typeOf(k) === "quiz-question-options"), options = S.childrenOf(st.doc, box), many = data(q).type === "multi-select";
      const right = () => (Array.isArray(data(q).correctOptions) ? data(q).correctOptions : (data(q).correctOptions = []));
      return group(t("Question {0}", i + 1), bound("text", "Question", () => data(prompt), "text"), bound("checkbox", "More than one answer is right", () => data(q), "type", { read: () => many, write: v => (v ? "multi-select" : "single-select"), then: v => { if (!v) data(q).correctOptions = right().slice(0, 1); }, again: true }),
        el("ul.sbList.tall", {}, options.map((o, k) => el("li", {}, bound("text", t("Answer {0}", k + 1), () => data(o), "text"), el("label.sbRight", {}, el("input", { type: many ? "checkbox" : "radio", name: `sb-${q}`, checked: right().includes(o), "data-keep": `r${o}`, onchange: e => change(() => { const on = e.target.checked; data(q).correctOptions = many ? (on ? [...right(), o] : right().filter(x => x !== o)) : [o]; }) }), " ", el("span", {}, "This is right")),
          small("Delete", t("Delete answer {0}", k + 1), options.length < 3, () => change(() => { node(box).children = node(box).children.filter(x => x !== o); data(q).correctOptions = right().filter(x => x !== o); if (!right().length) data(q).correctOptions = [node(box).children[0]]; S.sweep(st.doc); }), `x${o}`)))),
        el("div.sbRow", {}, button("Add an answer", () => change(() => { node(box).children.push(S.addNode(st.doc, { type: "quiz-question-option", data: { text: "" } })); })), n.children.length > 1 ? button("Delete the question", () => change(() => { S.remove(st.doc, q); })) : null));
    };
    return [...S.childrenOf(st.doc, id).map(q1), button("Add a question", () => change(() => { const other = S.make(st.doc, "quiz"); n.children.push(...node(other).children); delete st.doc.nodes[other]; }))];
  }

  function coverPanel(id) {
    const at = () => data(id), media = S.childrenOf(st.doc, id).find(k => S.isMedia(node(k))) || null, collection = typeOf(id) === "collection-cover";
    const set = x => change(() => { const n = node(id); n.children = x ? [x] : []; if (x && !collection && (n.data.type || "minimal") === "minimal") n.data.type = "full"; if (!x && !collection) n.data.type = "minimal"; });
    return [group("Words", bound("text", "Title", at, "title"), bound("text", "Summary", at, "summary", { rows: 3 }), bound("text", "By", at, "byline")),
      group("Picture", el("p.sbHint", {}, media ? nameOf(media) : "No picture."), el("div.sbRow", {}, button(media ? "Another picture" : "Choose a picture", () => mediaDialog("image", r => set(S.make(st.doc, "image", { resource: S.addResource(st.doc, r[0]) })))), button(media ? "Another video" : "Choose a video", () => mediaDialog("video", r => set(S.make(st.doc, "video", { resource: S.addResource(st.doc, r[0]) })))), media ? button("Its settings", () => { choose(media); panel.querySelector("h2").focus(); }) : null, media ? button("No picture", () => set(null)) : null)),
      group("Look", collection ? bound("", "Entries", at, "type", { read: v => (/^(grid|tiles|journal|magazine)$/.test(v) ? v : "tiles"), options: [["tiles", "Tiles"], ["magazine", "A large one first"], ["journal", "A list"]] })
        : [bound("", "Arrangement", at, "type", { read: v => v || "minimal", options: [["minimal", "Words only"], ["full", "Words over the picture"], ["sidebyside", "Words beside the picture"], ["top", "Picture above the words"], ["card", "Words on a card over the picture"]] }), bound("", "Words from the start to the end", at, "titlePanelHorizontalPosition", { read: v => v || "start", options: POSITIONS }), bound("", "Words from top to bottom", at, "titlePanelVerticalPosition", { read: v => v || "middle", options: [["top", "At the top"], ["middle", "In the middle"], ["bottom", "At the bottom"]] })])];
  }

  // ------------------------------------------------------------------------------------------------------- the whole: design, slides, entries, checks

  function designPanel() {
    const root = () => conf(st.doc.root), now = S.themeOf(st.doc), over = () => S.dataOf(S.resourceOf(st.doc, S.dataOf(node(st.doc.root)).storyTheme)).themeBaseVariableOverrides || {};
    const story = st.kind === "story", nav = story ? S.readStory(st.doc).navigation : null;
    const themes = el("fieldset.sbThemes", {}, el("legend", {}, "Theme"), Object.entries(S.THEMES).map(([k, v]) => el("label", { style: `--p:${v.paper};--i:${v.ink};--a:${v.accent}` }, el("input", { type: "radio", name: "sbTheme", value: k, checked: k === now.id, "data-keep": `t${k}`, onchange: () => change(() => S.setTheme(st.doc, { themeId: k })) }), el("i", { "aria-hidden": "true" }, "Aa"), el("span", { translate: "no" }, v.name))));
    const font = (label, key, kind) => { const f = field("", label, kind, { options: [["sans", "Sans serif"], ["serif", "Serif"]], on: v => change(() => S.setTheme(st.doc, { [key]: v === "serif" ? "noto-serif" : "noto-sans" })) }); f.input.dataset.keep = key; return f.e; };
    const accent = field("", "Accent colour", /^themeColor/.test(now.accentIs) ? now.accentIs : S.hex6(now.accentIs) ? "own" : "", { options: [["", "The theme's"], ["themeColor2", "The theme's second"], ["themeColor3", "The theme's third"], ["own", "Your own"]], on: v => change(() => S.setTheme(st.doc, { accentColor1: v === "own" ? now.vars["--st-accent"] : v })) });
    accent.input.dataset.keep = "accent";
    const own = S.hex6(over().accentColor1) ? field("color", "Your colour", S.hex6(over().accentColor1), { on: v => change(() => S.setTheme(st.doc, { accentColor1: v }), { key: "accent", redrawPanel: false }) }).e : null;
    const cover = story ? S.readStory(st.doc).cover : st.kind === "collection" ? S.readCollection(st.doc).cover : null;
    const heads = story ? S.headingsOf(st.doc) : [];
    return [title("Design"), group("Look", themes, font("Title font", "titleFontId", now.titleKind), font("Text font", "bodyFontId", now.bodyKind), accent.e, own),
      cover ? group("Cover", button("Title, summary and picture", () => { choose(cover); elOf(cover)?.scrollIntoView({ block: "nearest" }); panel.querySelector("h2").focus(); }), story ? bound("", "Date on the cover", root, "coverDate", { read: v => v || "none", options: [["none", "None"], ["first-published", "First published"], ["last-published", "Last published"]] }) : null) : null,
      nav ? group("Section links", bound("checkbox", "Show links to the headings at the top", () => conf(nav), "isHidden", { read: v => v !== true, write: v => !v, again: true }), S.configOf(node(nav)).isHidden !== true ? (heads.length ? el("ul.sbList", {}, heads.map(h => { const l = () => (data(nav).links || []).find(x => x.nodeId === h) || {}; const f = field("checkbox", S.plain(data(h).text), l().isHidden !== true, { on: v => change(() => { l().isHidden = !v; if (v) delete l().isHidden; }, { redrawPanel: false }) }); f.e.querySelector("label span").setAttribute("translate", "no"); return el("li", {}, f.e); })) : el("p.sbHint", {}, "The story has no headings yet.")) : null) : null,
      story ? group("Credits", button("Credits at the end", () => { const c = S.readStory(st.doc).credits; if (c) { choose(c); elOf(c)?.scrollIntoView({ block: "nearest" }); panel.querySelector("h2").focus(); } })) : null,
      st.kind === "collection" ? group("Entries", button("Entries", () => { mode = "entries"; sel = null; drawPanel(); panel.querySelector("h2").focus(); })) : null,
      group("Studio item", bound("checkbox", "Give the item this title and summary when published", root, "shouldPushMetaToAGOItemDetails", { read: v => v !== false }))];
  }

  const LAYOUTS = { single: "Title and one part", double: "Title and two parts", "titleless-single": "One part", "titleless-double": "Two parts", full: "One thing on the whole slide", "section-single": "A new section", "section-double": "A new section with a part", flexible: "Title and three parts", cover: "Cover" };
  function slidesPanel() {
    const ui = S.homeOf(st.doc, st.deck ? st.deck.slides[0].id : ""), slides = S.readSlides(st.doc);
    const goTo = i => { st.deck.go(i, false); };
    const kind = field("", "Layout", "single", { options: Object.entries(LAYOUTS).filter(([k]) => k !== "cover") });
    return [title("Slides"), el("ol.sbList", {}, slides.map((s, i) => { const name = s.name || tl("Slide {0}", i + 1); return el("li", { class: i === st.slide ? "now" : null }, button(theirs(el("span"), S.esc(name)), () => { goTo(i); drawPanel(); }, "sbLink", { "aria-current": i === st.slide ? "true" : null, "data-keep": `k${s.id}` }), s.hidden ? el("span.sbTag", {}, "Hidden") : null,
      small("↑", t("Move {0} up", name), i === 0, () => { change(() => { S.move(st.doc, s.id, -1); st.slide = i - 1; }); }, `u${s.id}`), small("↓", t("Move {0} down", name), i === slides.length - 1, () => { change(() => { S.move(st.doc, s.id, 1); st.slide = i + 1; }); }, `d${s.id}`)); })),
      ui ? group("Add a slide", kind.e, button("Add after this slide", () => { change(() => { S.addSlide(st.doc, kind.value(), st.slide + 1); st.slide += 1; }); choose(st.deck.slides[st.slide].id); })) : null];
  }
  function slidePanel(id) {
    const n = node(id), d = n.data || {}, layout = d.layout || "single";
    return [group("Slide", layout === "cover" ? button("Title, summary and picture", () => { choose(S.childrenOf(st.doc, id)[0]); panel.querySelector("h2").focus(); }) : (() => { const f = field("", "Layout", layout, { options: Object.entries(LAYOUTS).filter(([k]) => k !== "cover"), on: v => change(() => S.setLayout(st.doc, node(id), v)) }); f.input.dataset.keep = "layout"; return f.e; })(),
      /double$/.test(layout) && layout !== "section-double" ? bound("", "Widths", () => data(id), "sublayout", { read: v => (typeof v === "string" ? v : "5-5"), write: v => (v === "5-5" ? undefined : v), options: [["5-5", "Equal"], ["3-7", "Second part wider"], ["7-3", "First part wider"]] }) : null,
      bound("text", "Name in the list of slides", () => data(id), "displayTitle", { write: v => (v ? S.esc(v) : undefined) }), bound("checkbox", "Hide it from readers", () => conf(id), "isHidden")), button("All slides", () => { mode = "slides"; drawPanel(); panel.querySelector("h2").focus(); })];
  }

  const entries = () => { const c = S.readCollection(st.doc), n = node(c.ui); if (!Array.isArray(n.data.items)) n.data.items = []; return n.data.items; };
  function entriesPanel() {
    const read = S.readCollection(st.doc).items;
    return [title("Entries"), el("p.sbHint", {}, "What the collection leads to, in order."), el("ol.sbList", {}, read.map((e, i) => { const name = e.title || main().querySelector(`[data-entry="${i}"] strong`)?.textContent || t("Entry {0}", i + 1), words = theirs(el("span"), S.esc(name)); if (!e.title && e.itemId) Dash.itemOf(e.itemId).then(x => { if (x.title) words.textContent = x.title; }).catch(() => {}); return el("li", {}, button(words, () => { sel = `entry:${i}`; mode = "block"; mark(); drawPanel(); panel.querySelector("h2").focus(); }, "sbLink", { "data-keep": `k${i}` }), e.hidden ? el("span.sbTag", {}, "Hidden") : null,
      small("↑", t("Move {0} up", name), i === 0, () => change(() => { const l = entries(), [x] = l.splice(i, 1); l.splice(i - 1, 0, x); }), `u${i}`), small("↓", t("Move {0} down", name), i === read.length - 1, () => change(() => { const l = entries(), [x] = l.splice(i, 1); l.splice(i + 1, 0, x); }), `d${i}`)); })), addEntry()];
  }
  const addEntry = () => group("Add an entry", el("div.sbRow", {}, button("From Studio", () => itemDialog("app", x => change(() => { entries().push({ resourceId: S.addResource(st.doc, { type: "portal-item", data: { itemId: x.id, itemType: x.type } }) }); }), "Choose what the entry opens")),
    button("A web page", () => embedDialog(null, v => change(() => { entries().push({ nodeId: S.make(st.doc, "embed", v) }); }))), button("A picture", () => mediaDialog("image", r => change(() => { entries().push({ resourceId: S.addResource(st.doc, r[0]) }); }))), button("A PDF file", () => mediaDialog("file", r => change(() => { entries().push({ resourceId: S.addResource(st.doc, r[0]) }); })))));
  function entryPanel(i) {
    const all = entries(), e = all[i], read = S.readCollection(st.doc).items[i];
    if (!e) { mode = "entries"; sel = null; return entriesPanel(); }
    const go = by => { change(() => { const l = entries(), [x] = l.splice(i, 1); l.splice(i + by, 0, x); sel = `entry:${i + by}`; }); };
    return [el("nav.sbTrail", { "aria-label": t("Inside") }, button("Entries", () => { mode = "entries"; sel = null; mark(); drawPanel(); panel.querySelector("h2").focus(); }, "sbLink")), title("Entry"),
      el("div.sbActs", { role: "group", "aria-label": t("What to do with this entry") }, i > 0 ? button("Move up", () => go(-1), "", { "data-act": "up" }) : null, i < all.length - 1 ? button("Move down", () => go(1), "", { "data-act": "down" }) : null, button("Delete", () => { change(() => { entries().splice(i, 1); sel = null; mode = "entries"; S.sweep(st.doc); }); panel.querySelector("h2").focus(); }, "", { "data-act": "remove" })),
      group("Entry", bound("text", "Title", () => entries()[i], "customTitle", { write: v => (v ? S.esc(v) : undefined), hint: read.itemId ? "Empty, it is the item's own." : "" }), bound("text", "Summary", () => entries()[i], "customSummary", { rows: 3, write: v => (v ? S.esc(v) : undefined) }), bound("checkbox", "Hide it from readers", () => entries()[i], "isHidden"),
        el("div.sbRow", {}, button(e.customThumbnail ? "Another picture" : "Choose a picture", () => mediaDialog("image", r => change(() => { entries()[i].customThumbnail = S.addResource(st.doc, r[0]); }))), e.customThumbnail ? button("No picture of its own", () => change(() => { delete entries()[i].customThumbnail; S.sweep(st.doc); })) : null))];
  }

  const CHECKS = { "no-file": "It has no file.", "no-alt": "It has no alternative text.", "no-link": "It has no address.", "no-two": "It needs two sides.", "no-title": "It has no title.",
    "no-content": "It is empty, so readers do not see it.", "no-words": "It has no words, so readers do not see it.", "no-place": "A place has no name.", "no-point": "A place has no point on the map.",
    "no-question": "A question has no words.", "no-answer": "A question needs at least two answers, each with words.", "no-right": "No answer is marked as the right one.", "no-media": "It shows nothing beside its words." };
  function checkPanel() {
    const all = S.checks(st.doc);
    return [title("Check"), all.length ? el("p.sbHint", {}, "None of this stops you from publishing.") : el("p", {}, "Nothing to fix: no block is empty, every picture and map has alternative text, and every link has an address."),
      el("ul.sbList.tall", {}, all.map((c, i) => el("li", {}, el("strong", { id: `sbc${i}n` }, nameOf(c.id)), el("span", { id: `sbc${i}w` }, CHECKS[c.what]), button("Go to it", () => { if (st.deck) { const up = [c.id, ...chainOf(c.id)], k = st.deck.slides.findIndex(s => up.includes(s.id)); if (k >= 0) st.deck.go(k); } choose(c.id); elOf(c.id)?.scrollIntoView({ block: "center" }); panel.querySelector("h2").focus(); }, "", { id: `sbc${i}`, "aria-labelledby": `sbc${i} sbc${i}n sbc${i}w` }))))];
  }

  function buttons() {
    const off = (id, no) => { const b = document.getElementById(id); if (no) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled"); };
    off("sbUndo", !past.length); off("sbRedo", !ahead.length);
    const n = S.checks(st.doc).length, c = document.getElementById("sbChecks");
    c.textContent = n ? String(n) : ""; c.hidden = !n;
  }

  function publishDialog() {
    const n = S.checks(st.doc).length, access = st.item.access;
    const c = S.dataOf(Object.values(st.doc.nodes).find(x => /cover$/.test(x.type)));
    // What the story shows is opened by its readers' own right: what fewer people can open is said before it is published.
    const less = el("p", { hidden: true });
    Dash.lessShared(Object.values(st.doc.resources || {}).map(r => r && r.data && r.data.itemId), access).then(names => { if (names.length) { less.textContent = t("Some who can open the story cannot open what it shows. Share this as widely: {0}.", names.map(x => `\u2068${x}\u2069`).join(", ")); less.hidden = false; } }).catch(() => {});
    const d = ask("Publish", [el("p", {}, st.published ? "Readers get what you see here in place of what was published before." : "Readers get what you see here."), n ? el("p", {}, n === 1 ? t("The check found 1 thing to fix.") : t("The check found {0} things to fix.", n)) : null, S.plain(c.title) ? null : el("p", {}, "The story has no title yet: its item keeps the title it has."),
      el("p", {}, access === "public" ? "The story is shared with everyone." : access === "org" || access === "account" ? "The story is shared with your organization." : access === "shared" ? "The story is shared with groups." : "Only you can open the story. Share it from its item page once it is published."), less].filter(Boolean), [["Publish", async says => {
      if (!(await publish(says))) { says.textContent = stopped ? HALTED : status.textContent; return false; }
      d.box.querySelector(".sbBody").replaceChildren(el("p", {}, "Published. "), el("p", {}, el("a", { href: `/studio/story.html?id=${encodeURIComponent(P.itemId)}`, target: "_blank", rel: "noopener" }, "Open the story as a reader"), " · ", el("a", { href: `/studio/item/${encodeURIComponent(P.itemId)}` }, "Item details and sharing")));
      says.textContent = "";
      const foot = d.box.querySelector(".sbFoot"); foot.querySelector(".primary").remove(); foot.querySelector("button").textContent = "Close"; d.box.querySelector("a").focus();
      P.heard(tr("Published."));
      return false;
    }]]);
  }

  // ------------------------------------------------------------------------------------------------------- opening

  function open(page) {
    P = page; st = P.state; el = P.el; theirs = P.theirs;
    document.head.append(el("link", { rel: "stylesheet", href: "story-builder.css" }));
    document.title = `${st.item.title} · Graticula`;
    st.published = st.published || null;
    stamp = st.item.modified;
    if (st.draft) known = S.copy(st.doc);
    st.kind = S.kindOf(st.doc);
    noteFiles(st.doc); noteFiles(st.published);
    const host = document.getElementById("stBuild");
    host.hidden = false;
    status = el("p", { id: "sbSays" });
    const tool = (id, name, fn, attrs = {}) => el("button", { type: "button", id, onclick: ev => { if (ev.currentTarget.getAttribute("aria-disabled") !== "true") fn(ev); }, ...attrs }, name);
    const modeButton = (m, name) => el("button", { type: "button", "data-mode": m, "aria-pressed": "false", onclick: () => { if (m !== "design") mode = m; else { sel = null; mode = "design"; } if (m !== "block") { if (m !== "slides") sel = null; mark(); } drawPanel(); openPanel(true); panel.querySelector("h2").focus(); } }, name);
    bar = el("div", { id: "sbBar" },
      el("a", { id: "sbHome", href: `/studio/item/${encodeURIComponent(P.itemId)}`, "aria-label": t("Leave the builder") }, "←"), theirs(el("strong", { id: "sbTitle" }), S.esc(st.item.title || "")), status,
      el("div.sbBarEnd", { role: "toolbar", "aria-label": t("Builder") }, tool("sbUndo", "Undo", undo, { "aria-keyshortcuts": "Control+Z" }), el("div", { id: "sbRest" }, tool("sbRedo", "Redo", redo, { "aria-keyshortcuts": "Control+Y" }), modeButton("design", "Design"),
        st.kind === "briefing" ? modeButton("slides", "Slides") : st.kind === "collection" ? modeButton("entries", "Entries") : null, el("button", { type: "button", "data-mode": "check", "aria-pressed": "false", onclick: () => { mode = "check"; sel = null; mark(); drawPanel(); openPanel(true); panel.querySelector("h2").focus(); } }, el("span", {}, "Check"), " ", el("span.sbCount", { id: "sbChecks" })),
        tool("sbPreview", "Preview", async () => { if (await save()) window.open(`/studio/story.html?id=${encodeURIComponent(P.itemId)}&draft=true`, "_blank", "noopener"); }),
          el("button", { type: "button", id: "sbPanelShow", "aria-expanded": "true", "aria-controls": "sbPanel", onclick: () => { const on = panel.classList.contains("shut"); openPanel(on); if (on) panel.querySelector("h2")?.focus(); } }, "Settings")), tool("sbPublish", "Publish", async () => { publishDialog(); }, { class: "primary" }),
        el("button", { type: "button", id: "sbMore", "aria-expanded": "false", "aria-controls": "sbRest", "aria-label": t("More tools"), onclick: () => menu(!bar.classList.contains("more")) }, "⋯")));
    // On a phone the bar keeps one row; the tools that are not needed at every moment open from its last button.
    document.getElementById("stBuild").addEventListener("click", e => { if (e.target.closest("#sbRest button") && bar.classList.contains("more")) { menu(false); if (document.activeElement === e.target.closest("button") || document.activeElement === document.body) bar.querySelector("#sbMore").focus(); } });
    bar.addEventListener("keydown", e => { if (!bar.classList.contains("more")) return;
      const all = menuItems(), i = all.indexOf(document.activeElement), to = { ArrowDown: (i + 1) % all.length, ArrowUp: (i - 1 + all.length) % all.length, Home: 0, End: all.length - 1 }[e.key];
      if (to !== undefined) { e.preventDefault(); all[to].focus(); }
      if (e.key === "Escape") { e.preventDefault(); menu(false); bar.querySelector("#sbMore").focus(); } });
    document.addEventListener("pointerdown", e => { if (bar.classList.contains("more") && !e.target.closest("#sbRest, #sbMore")) menu(false); });
    bar.addEventListener("focusout", e => { if (e.relatedTarget && bar.classList.contains("more") && !e.relatedTarget.closest("#sbRest, #sbMore")) menu(false); });
    panel = el("aside", { id: "sbPanel", "aria-label": t("Settings") }, el("div.sbPanelBar", {}, el("button", { type: "button", onclick: () => closePanel() }, "Close")), el("div.sbPanelIn"));
    tools = el("div", { id: "sbTools", hidden: true, "aria-hidden": "true" }, [["add", "+", "Add after"], ["up", "↑", "Move up"], ["down", "↓", "Move down"], ["remove", "×", "Delete"]].map(([a, sign, name]) => el("button", { type: "button", tabindex: "-1", title: name, "data-act": a, onmousedown: e => e.preventDefault(), onclick: () => ACTS[a]() }, sign)));
    host.append(bar, panel);
    document.body.append(tools);
    if (NARROW.matches) openPanel(false);
    for (const m of [NARROW, LOW]) m.addEventListener("change", () => openPanel(!NARROW.matches || !panel.classList.contains("shut")));

    st.onDrawn = () => decorate();
    st.onSlide = s => { if (mode === "block" && sel && !chainOf(sel).includes(s.id) && sel !== s.id) { sel = s.id; } requestAnimationFrame(() => { decorate(); drawPanel(); }); };
    const m = main();
    // A link in the story is words here, not a way out of it.
    m.addEventListener("click", e => {
      const a = e.target.closest("a");
      if (a) e.preventDefault();
      const entry = e.target.closest("[data-entry]");
      if (entry) { e.preventDefault(); sel = `entry:${entry.dataset.entry}`; mode = "block"; mark(); drawPanel(); openPanel(true); return; }
      if (e.target.closest(".sbAdd, .stPager, .stDeckBar")) return;
      const b = e.target.closest("[data-node]"), slide = e.target.closest("[data-slide]"), stage = e.target.closest(".stStage");
      if (stage) { const on = stage.querySelector(".stLayer.on [data-node]"), box = stage.closest("section[data-node]"), s = box && (S.childrenOf(st.doc, box.dataset.node).find(k => on && (node(k).children || []).includes(on.dataset.node)) || (box.slideNow && box.slideNow())); choose(s || (box && box.dataset.node), { focusPanel: !!e.target.closest(".stNothing") }); }
      else if (b) choose(slide && b.matches("section") ? slide.dataset.slide : b.dataset.node);
      else if (e.target.closest(".stCover")) choose(e.target.closest(".stCover").dataset.node);
    });
    m.addEventListener("focusin", e => { const b = e.target.closest("[data-node]"); if (b && e.target.isContentEditable && b.dataset.node !== sel) choose(b.dataset.node); });
    m.addEventListener("input", e => { const c = e.target.closest("[data-cell]"); if (c) cellTyped(c); else if (e.target.matches("[data-node][contenteditable=true]")) typed(e.target); });
    m.addEventListener("paste", onPaste);
    m.addEventListener("drop", e => { if (e.target.closest("[contenteditable=true]")) e.preventDefault(); });
    document.addEventListener("keydown", onKey);
    document.addEventListener("selectionchange", keepRange);
    panel.addEventListener("keydown", e => { if (e.key === "Escape" && sel && elOf(sel)) { e.preventDefault(); if (NARROW.matches) openPanel(false); focusBlock(sel); }
      else if (e.key === "Escape" && NARROW.matches) { e.preventDefault(); closePanel(); } });
    window.addEventListener("resize", () => mark());
    window.addEventListener("scroll", () => { if (!tools.hidden && st.deck) mark(); }, { passive: true, capture: true });
    new ResizeObserver(() => mark()).observe(m);
    window.addEventListener("online", () => { if (dirty && !stopped) save(); });
    window.addEventListener("beforeunload", e => { if (dirty || saving) { e.preventDefault(); e.returnValue = ""; } });
    say(st.draft ? "Draft opened." : st.published ? "What is published is opened. Your changes are a draft until you publish." : "");
    mode = "design"; sel = null;
    drawPanel();
    buttons();
  }

  /** The page is drawn: a new story waits for its first words, any other for the reader's keyboard at its first block. */
  function ready() {
    const unwritten = st.kind === "story" && !st.published && S.readStory(st.doc).blocks.every(id => S.bare(st.doc, id));
    const e = (unwritten && main().querySelector("p[data-node][contenteditable=true]")) || main().querySelector("[data-node][tabindex], [data-node][contenteditable=true]");
    if (e) { e.focus({ preventScroll: true }); if (e.isContentEditable) caret(e, false); }
  }

  window.GraticulaStoryBuilder = { open, ready, undo, redo, save };
})();
