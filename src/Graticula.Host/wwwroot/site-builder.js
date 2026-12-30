/*
  Studio's site builder — ADR-386 §5.6. It works over the page site.js draws, in place: words are typed where they are
  read, every other card and each section is chosen there and set in the panel beside it. The document is changed only
  through site-core.js. It saves by itself into the item's draft, and Publish writes what readers get.

  The saver, the fields and the dialogs are those of story-builder.js over another document; the debt is D-658.
*/
(function () {
  "use strict";

  const S = window.GraticulaSite, Dash = window.GraticulaDashboardPage;
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  /** A sentence in the page's language, for where the page's own translation does not look. */
  const tl = (s, ...a) => (window.GraticulaI18n && typeof window.GraticulaI18n.t === "function" ? window.GraticulaI18n.t(s, ...a) : t(s, ...a));
  let P = null, st = null, el = null, theirs = null;
  let sel = null, mode = "design";           // sel: "c:section,row,card" | "s:section" | "head" | "foot"
  let past = [], ahead = [], lastKey = null, lastAt = 0;
  let changing = false;                      // inside a change: an older card may be rewritten as a newer one
  let dirty = false, saving = null, timer = 0, stamp = null, stopped = false;
  let bar = null, panel = null, tools = null, status = null, range = null, groups = [];
  const touched = new Set();                 // files this session's documents named: the ones publishing may delete

  const main = () => document.getElementById("stMain");
  const isSite = () => st.kind === "site";
  const numbers = key => String(key || "").slice(2).split(",").map(Number);
  const isCard = key => /^c:/.test(key || ""), isSection = key => /^s:/.test(key || "");
  const sections = () => S.layoutOf(st.data).sections || [];
  const cardOf = (key = sel) => S.cardAt(st.data, numbers(key));
  const setOf = (key = sel) => S.settingsOf(cardOf(key));
  const kindOf = key => S.kindOf(cardOf(key));
  const keyOf = at => `c:${at.join(",")}`;
  const elOf = key => (key === "head" ? document.getElementById("shHead") : key === "foot" ? document.getElementById("shFoot") : isCard(key) ? main().querySelector(`[data-card="${numbers(key).join(",")}"]`) : isSection(key) ? main().querySelector(`[data-section="${numbers(key)[0]}"]`) : null);
  const stands = key => key === "head" || key === "foot" ? isSite() : isSection(key) ? !!sections()[numbers(key)[0]] : !!cardOf(key).component;

  // ------------------------------------------------------------------------------------------------------- names

  const NAMES = { text: "Text", image: "Picture", space: "Space", banner: "Banner", search: "Search box", category: "Topic", gallery: "Gallery", stat: "Figure", chart: "Chart", map: "Map", app: "App", survey: "Form", frame: "Web page", embed: "Video",
    contact: "Contact form", signin: "Sign-in", featured: "Featured item", social: "Social media", follow: "Follow", events: "Events", unknown: "Card" };
  const nameOf = key => tl(key === "head" ? "Header" : key === "foot" ? "Footer" : isSection(key) ? "Section {0}" : key && NAMES[kindOf(key)] || "Card", isSection(key) ? numbers(key)[0] + 1 : "");

  /** The cards that can be added, by group: kind, name, what it is. */
  const PALETTE = [
    ["Words and pictures", [["text", "Text", "Headings, paragraphs, lists, links and buttons."], ["image", "Picture", "From this computer or by its address."], ["banner", "Banner", "A large title over a colour or a picture."], ["space", "Space", "Room between two cards."]]],
    ["The site's data", [["search", "Search box", "Searches everything the site holds."], ["gallery", "Gallery", "Items of the site as cards: the newest, of one kind, or those you choose."], ["category", "Topic", "A picture and a word that lead to a search."], ["stat", "Figure", "One number, typed or counted from a layer."], ["chart", "Chart", "Columns, bars, lines or a pie from a layer."]]],
    ["Maps and apps", [["map", "Map", "A web map or a scene from Studio."], ["app", "App", "A dashboard, an experience, a story or another app."], ["survey", "Form", "A form readers fill in here."]]],
    ["From elsewhere", [["frame", "Web page", "Another page, shown inside this one."], ["embed", "Video", "A video of YouTube or Vimeo."]]],
    ["Readers", [["contact", "Contact form", "Writes an e-mail to you in the reader's own mail program."], ["signin", "Sign-in", "A button for members of your organization."]]],
  ];
  /** Sections as they are most often made. */
  const PLANS = [
    ["empty", "Empty", "A section to put cards in.", () => S.sectionBlank()],
    ["words", "Words", "A heading and a paragraph.", () => S.sectionBlank([S.make("text", { html: `<h2>${S.esc(tl("Section heading"))}</h2><p></p>` })])],
    ["pair", "Picture and words", "One beside the other.", () => S.sectionBlank([wide(S.make("image"), 6), wide(S.make("text", { html: `<h2>${S.esc(tl("Section heading"))}</h2><p></p>` }), 6)])],
    ["banner", "Banner with a search", "A title on a coloured ground, with the site's search.", () => { const s = S.sectionBlank([S.make("banner", { title: st.item.title })]); S.settingsOf(s.rows[0].cards[0]).showSearch = true; s.containment = "fluid"; s.style.background.color = "#0b3d63"; s.style.color = "#ffffff"; return s; }],
    ["gallery", "Gallery", "A heading over items of the site.", () => { const s = S.sectionBlank([S.make("text", { html: `<h2>${S.esc(tl("Explore the data"))}</h2>` })]); s.rows.push({ cards: [S.make("gallery")] }); return s; }],
    ["topics", "Four topics", "Four pictures with a word, each a search.", () => S.sectionBlank([["Environment", "environment"], ["Transport", "transport"], ["Housing", "house"], ["Safety", "shield"]].map(([n, icon]) => { const c = S.make("category", { title: tl(n) }); S.settingsOf(c).iconName = icon; return wide(c, 3); }))],
    ["figures", "Three figures", "Three numbers side by side.", () => S.sectionBlank([1, 2, 3].map(() => S.make("stat")))],
  ];
  const wide = (c, w) => { c.width = w; return c; };

  // ------------------------------------------------------------------------------------------------------- undo and saving

  /** Every change passes here: remembered for Undo, drawn, and saved a moment later. `key` joins changes of one field. */
  function change(fn, { key = null, draw = true, redrawPanel = true } = {}) {
    if (stopped) { P.heard(tl(HALTED)); return; }
    const now = Date.now();
    if (!key || key !== lastKey || now - lastAt > 4000) { past.push({ doc: JSON.stringify(st.data), sel }); if (past.length > 80) past.shift(); }
    lastKey = key; lastAt = now; ahead = [];
    changing = true;
    try { fn(); } finally { changing = false; }
    after(draw, redrawPanel);
  }
  const HALTED = "This site was changed in another tab or by someone else, so saving stopped here. Reload the page to go on from that version.";
  function halt() {
    if (document.getElementById("sbHalt")) return;
    if (document.activeElement && document.activeElement.isContentEditable) document.activeElement.blur();
    const note = el("span", { role: "status" });
    bar.after(el("div", { id: "sbHalt", tabindex: "-1" }, el("p", { role: "alert" }, HALTED), el("div.sbRow", {}, el("button.primary", { type: "button", onclick: () => { dirty = false; location.reload(); } }, "Reload the page"),
      el("button", { type: "button", onclick: async () => { try { await navigator.clipboard.writeText(P.wordsOf()); note.textContent = "The words of this page are copied."; } catch { note.textContent = "The browser did not allow copying."; } } }, "Copy the words of this page"), note)));
    say("Not saved.", true);
    document.body.classList.add("halted");
    tools.hidden = true;
    sel = null;
    P.render();
    drawPanel();
    if (document.activeElement === document.body) document.getElementById("sbHalt").focus();
  }
  function after(draw, redrawPanel) {
    noteFiles(st.data);
    dirty = true;
    if (sel && !stands(sel)) sel = null;
    if (draw) P.render();
    if (redrawPanel) drawPanel();
    buttons();
    if (!tries) say("Changes not saved yet.");
    clearTimeout(timer);
    timer = setTimeout(save, 1500);
  }
  function back(from, to, words) {
    if (stopped) { P.heard(tl(HALTED)); return; }
    const was = from.pop();
    if (!was) return;
    to.push({ doc: JSON.stringify(st.data), sel });
    st.data = JSON.parse(was.doc);
    sel = was.sel && stands(was.sel) ? was.sel : null;
    lastKey = null;
    after(true, true);
    // What had the focus was drawn anew: it goes to what is chosen now, or to the panel.
    if (document.activeElement === document.body) { if (sel && elOf(sel)) focusOn(sel); if (document.activeElement === document.body) panel.querySelector("h2")?.focus({ preventScroll: true }); }
    P.heard(words);
  }
  const undo = () => back(past, ahead, t("Undone."));
  const redo = () => back(ahead, past, t("Done again."));

  let said = "";
  /** The state of the draft. It saves by itself every few seconds, so only what went wrong is read out. */
  const say = (words, bad = false) => { const same = said === words; said = words; if (!same) { status.textContent = words; status.classList.toggle("bad", !!bad); if (bad) P.heard(tl(words)); } };
  const owner = () => encodeURIComponent(st.item.owner || (st.me && st.me.name) || "");
  const path = (op, id = P.itemId) => `/sharing/rest/content/users/${owner()}/items/${encodeURIComponent(id)}/${op}`;
  const post = (address, form) => Dash.api(address, { f: "json", ...form }, { method: "POST" });

  /** A text file among the item's resources, replaced or added. */
  async function put(name, text) {
    try { await post(path("updateResources"), { fileName: name, text }); }
    catch (e) { if ([400, 404, 409].includes(e.status)) await post(path("addResources"), { fileName: name, text }); else throw e; }
  }
  const itemNow = () => Dash.api(`/sharing/rest/content/items/${encodeURIComponent(P.itemId)}`, { f: "json" });

  /** Whether the draft is not as this page last read or wrote it: a resource's writing leaves the item's own date where it was. */
  let known = null, sent = null;
  async function movedOn() {
    if (!st.draftName) return false;
    let now;
    try { now = await Dash.api(P.fileUrl(st.draftName)); }
    catch (e) { if (e.status === 404 || e.status === 400) return false; throw e; }
    return S.readable(now) && !(known && Dash.same(now, known)) && !(sent && Dash.same(now, sent));
  }
  const elsewhere = () => { stopped = true; return Object.assign(new Error("this site was changed elsewhere"), { elsewhere: true }); };

  /** What this page writes to the item, one thing after another. A change since the last one that is not this page's stops it. */
  let chain = Promise.resolve();
  function write(fn) {
    const run = chain.then(async () => {
      if (stopped) throw Object.assign(new Error(HALTED), { elsewhere: true });
      const item = await itemNow();
      if (stamp !== null && item.modified !== stamp) throw elsewhere();
      try { return await fn(item); } finally { try { const next = await itemNow(); stamp = next.modified; Object.assign(st.item, next); } catch { /* the next writing asks again */ } }
    });
    chain = run.catch(() => {});
    return run;
  }

  let again = 0, tries = 0;
  /** The draft, written beside what is published. What fails is tried again after 5, 15 and then every 30 seconds, and once the connection is back. */
  async function save() {
    clearTimeout(timer);
    clearTimeout(again);
    if (stopped || !dirty) return !dirty;
    if (saving) { await saving.catch(() => {}); return save(); }
    const text = JSON.stringify(st.data);
    dirty = false;
    if (!tries) say("Saving…");
    saving = write(async item => {
      if (await movedOn()) throw elsewhere();
      if (!st.draftName) st.draftName = `draft-${Date.now()}.json`;
      sent = JSON.parse(text);
      await put(st.draftName, text);
      // Two pages that looked at the same moment both found nothing new and both wrote: the one whose words are not there a moment later is told.
      await new Promise(r => setTimeout(r, 400));
      const there = await Dash.api(P.fileUrl(st.draftName)).catch(() => null);
      if (there && S.readable(there) && !Dash.same(there, sent)) throw elsewhere();
      known = sent;
      if (!S.hasDraft(item.typeKeywords)) await post(path("update"), { typeKeywords: S.keywords(item.typeKeywords, { site: isSite(), draft: true }).join(",") });
    });
    try {
      await saving;
      tries = 0;
      say(dirty ? "Changes not saved yet." : "Draft saved.");
      return true;
    } catch (e) {
      dirty = true;
      if (e.elsewhere) halt();
      else { say(e.status ? t("Not saved: {0}. Trying again.", String(e.message || "").replace(/\.+$/, "")) : "Not saved: no connection. Trying again.", true); again = setTimeout(save, [5000, 15000, 30000][Math.min(tries++, 2)]); }
      return false;
    } finally { saving = null; }
  }
  const noteFiles = doc => { if (doc) for (const f of S.filesOf(doc)) touched.add(f); };

  /** Publish: the document becomes the item's data, its title and address the item's; the draft and files nothing names are deleted. */
  async function publish(says) {
    dirty = true;
    if (!(await save())) return false;
    const doc = S.copy(st.data), v = doc.values, name = isSite() ? S.nameOf(doc) : null;
    if (name && (await taken(name))) { status.textContent = ""; says.textContent = t("Another site has the address {0} already. Choose another under Design.", name); return false; }
    noteFiles(st.published);
    v.updatedAt = new Date().toISOString();
    says.textContent = "Publishing…";
    const of = P.siteItem(), at = P.siteData() && S.nameOf(P.siteData());
    const words = { text: JSON.stringify(doc), typeKeywords: S.keywords(st.item.typeKeywords, { site: isSite(), name, slug: isSite() ? null : S.slug(v.slug || v.title), draft: false }).join(",") };
    if (S.plain(v.title)) words.title = S.plain(v.title);
    if (isSite() && name) words.url = `${location.origin}/sites/${encodeURIComponent(name)}`;
    if (!isSite() && of && at) words.url = `${location.origin}/sites/${encodeURIComponent(at)}/pages/${encodeURIComponent(S.slug(v.slug || v.title))}`;
    await write(() => post(path("update"), words));
    const kept = new Set(S.filesOf(doc)), draft = st.draftName, gone = [...touched].filter(f => !kept.has(f));
    if (draft) gone.push(draft);
    st.draftName = null; known = sent = null;
    if (gone.length) await write(async () => { for (const f of gone) { try { await post(path("removeResources"), { resource: f }); touched.delete(f); } catch { /* it is deleted at a later publication */ } } });
    // What was deleted cannot be undone back into the site.
    past = []; ahead = []; buttons();
    // The pages take the names this site gives them now, and not while Undo could still take a name back.
    const was = new Map(((st.published && st.published.values.pages) || []).map(p => [p.id, p.title])), keptNames = [];
    for (const p of isSite() ? v.pages || [] : []) if (p.id && p.title && was.get(p.id) !== p.title && !(await retitle(p.id, p.title))) keptNames.push(p.title);
    const keptSays = keptNames.length ? t("Published. These pages keep the names of their items, because only their owners change them: {0}", keptNames.join(", ")) : null;
    st.published = doc;
    theirs(document.getElementById("sbTitle"), st.item.title || "");
    say(keptSays || "Published.", !!keptSays);
    return true;
  }
  /** Whether another site answers at an address. */
  const taken = async name => { try { const o = await Dash.api(`/studio/sites/${encodeURIComponent(name)}.json`); return o.id !== P.itemId; } catch (e) { if (e.status === 404) return false; throw e; } };

  // ------------------------------------------------------------------------------------------------------- choosing on the page

  /** The drawn page made ready to be worked on; every step may run again over a card the last drawing left. */
  function decorate() {
    if (stopped) return;
    const m = main(), all = sections();
    for (const e of m.querySelectorAll("[data-section]")) {
      const i = Number(e.dataset.section), key = `s:${i}`, name = tl("Section {0}", i + 1);
      e.prepend(el("button.sbHandle", { type: "button", "aria-label": tl("Settings of section {0}", i + 1), onclick: () => choose(key, { focusPanel: true }) }, theirs(el("span"), name)));
      e.querySelector(".shInner").append(el("button.sbAdd.card", { type: "button", "aria-label": tl("Add a card to section {0}", i + 1), onclick: () => openAdd({ s: i, r: (all[i].rows || []).length }) }, el("span", { "aria-hidden": "true" }, "+"), " ", el("span", {}, "Add a card")));
      e.after(adder(i + 1));
    }
    if (m.querySelector(".shPlace")) { if (!all.length) m.querySelector(".shPlace").append(adder(0)); else m.querySelector("[data-section]").before(adder(0)); }
    for (const e of m.querySelectorAll("[data-card]")) {
      const key = `c:${e.dataset.card}`, name = nameOf(key);
      if (kindOf(key) === "text") {
        e.contentEditable = "true"; e.spellcheck = true; e.setAttribute("role", "textbox"); e.setAttribute("aria-multiline", "true"); e.setAttribute("aria-label", name);
        e.dataset.empty = tl("Type here"); e.classList.toggle("sbEmpty", bare(e));
      } else { e.tabIndex = 0; e.setAttribute("role", "group"); e.setAttribute("aria-label", tl("{0} card", name)); quiet(e); }
    }
    if (isSite()) for (const [key, id, what] of [["head", "shHead", "Header"], ["foot", "shFoot", "Footer"]]) {
      const e = document.getElementById(id);
      e.hidden = false;
      for (const k of e.children) k.inert = true;
      e.append(el("button.sbHandle", { type: "button", onclick: () => choose(key, { focusPanel: true }) }, what));
    }
    mark();
  }
  const adder = at => el("div.sbBetween", {}, el("button.sbAdd", { type: "button", onclick: () => planDialog(at) }, el("span", { "aria-hidden": "true" }, "+"), " ", el("span", {}, "Add a section")));
  const bare = e => !e.textContent.trim() && !e.querySelector("img,hr,table");

  function choose(key, { focusPanel = false } = {}) {
    if (key !== sel || mode !== "card") { sel = key; mode = key ? "card" : "design"; drawPanel(); }
    mark();
    if (focusPanel) { openPanel(true); panel.querySelector("h2")?.focus(); }
  }
  function mark() {
    for (const e of document.querySelectorAll(".sbChosen")) e.classList.remove("sbChosen");
    const e = elOf(sel);
    if (e) e.classList.add("sbChosen");
    if (!e || !isCard(sel)) { tools.hidden = true; return; }
    // The card's own buttons, over its upper corner; the panel has the same with their names, for the keyboard.
    tools.hidden = false;
    const r = e.getBoundingClientRect(), rtl = document.documentElement.dir === "rtl", w = tools.offsetWidth, room = document.documentElement.clientWidth - (NARROW.matches ? 0 : 340);
    tools.style.left = `${Math.max(8, Math.min((rtl ? document.documentElement.clientWidth : room) - w - 8, rtl ? r.left - 4 : r.right - w + 4)) + scrollX}px`;
    tools.style.top = `${Math.max(56, r.top + scrollY - tools.offsetHeight - 2)}px`;
  }
  /** What a card shows is looked at here and not used: what is in it now, and what comes into it later. */
  const quieted = new WeakSet();
  function quiet(e) {
    for (const k of e.children) k.inert = true;
    if (quieted.has(e)) return;
    quieted.add(e);
    new MutationObserver(() => { for (const k of e.children) if (!k.inert) k.inert = true; }).observe(e, { childList: true });
  }
  const focusOn = (key, atEnd = false) => {
    const e = isSection(key) ? elOf(key)?.querySelector(".sbHandle") : elOf(key);
    if (!e) return;
    e.focus({ preventScroll: true });
    if (e.isContentEditable) caret(e, atEnd);
    e.scrollIntoView({ block: "nearest" });
  };
  function caret(e, atEnd) { const r = document.createRange(), s = getSelection(); r.selectNodeContents(e.firstElementChild && !atEnd ? e.firstElementChild : e); r.collapse(!atEnd); s.removeAllRanges(); s.addRange(r); }

  const ACTS = {
    add: () => { const [s, r] = numbers(sel); openAdd({ s, r: r + 1 }); },
    beside: () => openAdd({ beside: numbers(sel) }),
    up: () => move(-1), down: () => move(1),
    wider: () => size(1), narrower: () => size(-1),
    copy: () => {
      if (isSection(sel)) { const i = numbers(sel)[0]; change(() => { S.addSection(st.data, i + 1, fresh(S.copy(sections()[i]))); sel = `s:${i + 1}`; }); }
      else { const [s, r] = numbers(sel); change(() => { const c = S.copy(cardOf()); S.settingsOf(c).cardId = undefined; sel = keyOf(S.addRow(st.data, s, r + 1, c)); }); }
      focusOn(sel); P.heard(t("Copied."));
    },
    remove: () => {
      const name = nameOf(sel), was = sel;
      change(() => {
        if (isSection(was)) { const i = numbers(was)[0]; sections().splice(i, 1); sel = sections()[i] ? was : i ? `s:${i - 1}` : null; }
        else { const at = numbers(was); S.removeCard(st.data, at); const near = [at, [at[0], at[1], at[2] - 1], [at[0], at[1] - 1, 0]].find(a => a.every(n => n >= 0) && S.cardAt(st.data, a).component); sel = near ? keyOf(near) : `s:${at[0]}`; }
        if (!sel) mode = "design";
      });
      if (sel) focusOn(sel); else panel.querySelector("h2")?.focus();
      P.heard(t("{0} deleted. Undo brings it back.", name));
    },
  };
  /** A copied section's cards are cards of their own. */
  const fresh = section => { for (const r of section.rows || []) for (const c of r.cards || []) delete S.settingsOf(c).cardId; return section; };
  function move(by) {
    const at = numbers(sel), section = isSection(sel);
    if (section ? !sections()[at[0] + by] : !S.moveCard(S.copy(st.data), at, by)) { P.heard(by < 0 ? t("It is the first already.") : t("It is the last already.")); return; }
    change(() => { if (section) { S.moveSection(st.data, at[0], by); sel = `s:${at[0] + by}`; } else sel = keyOf(S.moveCard(st.data, at, by)); });
    elOf(sel)?.scrollIntoView({ block: "nearest" });
    P.heard(by < 0 ? t("Moved earlier.") : t("Moved later."));
  }
  function size(by) {
    if (!S.resize(S.copy(st.data), numbers(sel), by)) { P.heard(by > 0 ? t("It cannot be wider here.") : t("It cannot be narrower here.")); return; }
    change(() => S.resize(st.data, numbers(sel), by));
    P.heard(t("{0} of 12 columns wide.", cardOf().width));
  }

  // ------------------------------------------------------------------------------------------------------- words

  /** A text card's words as the document keeps them: without what this page put in to show them. */
  function wordsIn(e) {
    const c = e.cloneNode(true);
    for (const x of c.querySelectorAll("[data-was]")) { if (x.dataset.was) x.setAttribute("style", x.dataset.was); else x.removeAttribute("style"); }
    return S.unhtml(c.innerHTML);
  }
  function typed(e) {
    const key = `c:${e.dataset.card}`, words = wordsIn(e);
    if (words === setOf(key).markdown) return;
    change(() => { setOf(key).markdown = words; }, { key: `text:${key}`, draw: false, redrawPanel: false });
    e.classList.toggle("sbEmpty", bare(e));
  }
  const keepRange = () => { const s = getSelection(); if (s.rangeCount && main().contains(s.anchorNode)) range = s.getRangeAt(0).cloneRange(); };
  const elementAt = r => (r.startContainer.nodeType === 1 ? r.startContainer : r.startContainer.parentElement);
  function withRange(fn) {
    let e = range && range.startContainer.isConnected ? elementAt(range).closest("[data-card][contenteditable=true]") : null;
    // Nothing chosen on the page yet: the end of the card the panel is for.
    if (!e || `c:${e.dataset.card}` !== sel) { e = elOf(sel); if (!e || !e.isContentEditable) return; e.focus(); caret(e, true); keepRange(); }
    e.focus({ preventScroll: true });
    const s = getSelection(); s.removeAllRanges(); s.addRange(range);
    fn(e, s);
    keepRange();
    typed(e);
  }
  const format = (cmd, value = null) => withRange(() => document.execCommand(cmd, false, value));
  const okUrl = v => (/^(https?:\/\/[^\s]+|mailto:[^\s@]+@[^\s@]+|tel:[\d+ ()-]+|\/[^\s/][^\s]*|\/|#[^\s]+)$/i.test(v) ? v : "");

  /** Where a link goes: a place of the site chosen from a list, or an address typed. */
  function linkFields(url) {
    const d = P.siteData(), places = [["", "An address"], ["/", "Home page"], ["/search", "Search"], ...(d ? S.pagesOf(d).map(p => [`/pages/${p.slug}`, p.title || p.slug]) : [])];
    const own = places.some(([v]) => v && v === url), to = field("", "Goes to", own ? url : "", { options: places, on: () => { address.e.hidden = !!to.value(); } });
    const address = field("text", "Address", own ? "" : url || "", { attrs: { dir: "ltr" }, hint: "https://… of a page, mailto: and an e-mail address, or a place in this site, such as /search?q=water." });
    for (const o of [...to.input.options].slice(3)) o.setAttribute("translate", "no");
    address.e.hidden = own;
    return { e: [to.e, address.e], read: () => { if (to.value()) return to.value(); const u = okUrl(address.value()); return u || (address.refuse("Give an address, such as https://example.com or /search."), null); } };
  }
  function linkDialog() {
    const now = range && range.startContainer.isConnected ? elementAt(range).closest("a") : null, kept = range;
    const to = linkFields(now ? now.getAttribute("href") : ""), looks = field("", "Looks like", now && now.classList.contains("hbBtn") ? (now.classList.contains("hbStrong") ? "strong" : "plain") : "link", { options: [["link", "A link in the words"], ["strong", "A filled button"], ["plain", "An outlined button"]] });
    const words = field("text", "Words", now ? now.textContent : kept ? kept.toString() : "", { hint: "What the reader sees." });
    ask("Link", [words, ...to.e, looks], [["Use the link", async () => {
      const href = to.read();
      if (!href) return false;
      if (!words.value()) return words.refuse("Give the words of the link.");
      const kind = { link: "", strong: ' class="hbBtn hbStrong"', plain: ' class="hbBtn"' }[looks.value()], html = `<a href="${S.esc(href)}"${kind}>${S.esc(words.value())}</a>`;
      setTimeout(() => { range = kept; withRange((e, s) => { if (now) { const r = document.createRange(); r.selectNode(now); s.removeAllRanges(); s.addRange(r); } document.execCommand("insertHTML", false, html); }); });
      return true;
    }], ...(now ? [["Remove the link", async () => { setTimeout(() => { range = kept; withRange((e, s) => { const r = document.createRange(); r.selectNodeContents(now); s.removeAllRanges(); s.addRange(r); document.execCommand("unlink"); }); }); return true; }]] : [])]);
  }
  /** What is pasted comes in with its headings, lists, links and tables, and without its colours and sizes. */
  function onPaste(ev) {
    if (!ev.target.closest("[data-card][contenteditable=true]")) return;
    ev.preventDefault();
    const html = ev.clipboardData.getData("text/html"), plain = ev.clipboardData.getData("text/plain");
    if (!html) { document.execCommand("insertText", false, plain); return; }
    const doc = new DOMParser().parseFromString(html, "text/html");
    for (const x of doc.querySelectorAll("style, script, meta, title")) x.remove();
    for (const x of doc.body.querySelectorAll("*")) for (const a of [...x.attributes]) if (!["href", "src", "alt", "colspan", "rowspan"].includes(a.name)) x.removeAttribute(a.name);
    document.execCommand("insertHTML", false, S.html(doc.body.innerHTML));
  }
  function onKey(ev) {
    const mod = (ev.ctrlKey || ev.metaKey) && !ev.altKey, k = ev.key.toLowerCase(), inField = ev.target.closest("#sbPanel input, #sbPanel textarea, dialog");
    if (mod && !inField && (k === "z" || k === "y")) { ev.preventDefault(); if (k === "y" || ev.shiftKey) redo(); else undo(); return; }
    if (mod && k === "s") { ev.preventDefault(); save(); return; }
    const e = ev.target.closest && ev.target.closest("[data-card]");
    if (!e || !main().contains(e)) return;
    const key = `c:${e.dataset.card}`;
    if (ev.altKey && ev.key === "F10") { ev.preventDefault(); choose(key, { focusPanel: true }); return; }
    if (e.isContentEditable) { if (mod && k === "k") { ev.preventDefault(); keepRange(); linkDialog(); } return; }
    if (ev.target !== e) return;
    if (ev.key === "Enter" || ev.key === " ") { ev.preventDefault(); choose(key, { focusPanel: true }); }
    else if (ev.key === "Delete" || ev.key === "Backspace") { ev.preventDefault(); sel = key; ACTS.remove(); }
  }

  // ------------------------------------------------------------------------------------------------------- fields and dialogs

  let fields = 0;
  /** A labelled field: `e` to place, `value()`, and `refuse(why)` which says why beside it and answers false. */
  function field(type, label, value, { hint = "", rows = 0, options = null, attrs = {}, on = null } = {}) {
    const id = `sbf${++fields}`;
    const input = options ? el("select", { id, ...attrs }, options.map(([v, name]) => el("option", { value: v, selected: String(v) === String(value) }, name)))
      : rows ? el("textarea", { id, rows: String(rows), dir: "auto", ...attrs }) : el("input", { id, type, dir: type === "text" ? "auto" : null, ...attrs });
    if (!options && type !== "file") { if (type === "checkbox") input.checked = !!value; else input.value = value ?? ""; }
    const says = el("p.sbWhy", { id: `${id}w`, role: "alert" }), note = hint ? el("p.sbHint", { id: `${id}h` }, hint) : null;
    input.setAttribute("aria-describedby", `${note ? `${id}h ` : ""}${id}w`);
    input.addEventListener(options || type === "checkbox" || type === "file" ? "change" : "input", () => { says.textContent = ""; input.removeAttribute("aria-invalid"); if (on) on(type === "checkbox" ? input.checked : input.value, input); });
    const e = type === "checkbox" ? el("div.sbField.check", {}, el("label", { for: id }, input, " ", el("span", {}, label)), note, says) : el("div.sbField", {}, el("label", { for: id }, label), input, note, says);
    return { e, input, value: () => (type === "checkbox" ? input.checked : input.value.trim()), refuse: (why, focus = true) => { says.textContent = why; input.setAttribute("aria-invalid", "true"); if (focus) input.focus(); return false; } };
  }
  /** A field of the panel over one value of the document; `where` finds its object anew, as Undo puts another in its place. */
  function bound(type, label, where, key, o = {}) {
    const v = where()[key], f = field(type, label, o.read ? o.read(v) : type === "text" ? S.plain(v) : v, { ...o, on: x => {
      if (o.check) { const why = o.check(x); if (why) { f.refuse(why, false); return; } }
      change(() => { const at = where(), out = o.write ? o.write(x) : x; if (out === undefined) delete at[key]; else at[key] = out; if (o.then) o.then(x); }, { key: type === "checkbox" || o.options ? null : `f:${sel}:${key}`, redrawPanel: !!o.again });
    } });
    f.input.dataset.keep = o.keep || key;
    return f.e;
  }
  const button = (name, fn, cls = "", attrs = {}) => el(`button${cls ? "." + cls : ""}`, { type: "button", onclick: ev => { if (ev.currentTarget.getAttribute("aria-disabled") !== "true") fn(ev); }, ...attrs }, name);
  const small = (sign, label, off, fn, keep) => button(sign, fn, "sbSmall", { "aria-label": label, "aria-disabled": off ? "true" : null, "data-keep": keep });
  const group = (name, ...kids) => el("section.sbGroup", {}, el("h3", {}, name), kids);
  const title = (words, own = false) => el("h2", { tabindex: "-1" }, own ? theirs(el("span"), words) : words);
  const hint = words => el("p.sbHint", {}, words);

  /** A dialog. An action answers true to close it; its last button is Cancel. */
  function ask(name, body, actions, { big = false, cancel = "Cancel" } = {}) {
    const from = document.activeElement, head = `sbd${++fields}`, says = el("p.sbSays", { role: "status" });
    const box = el(big ? "dialog.sbDialog.wide" : "dialog.sbDialog", { "aria-labelledby": head });
    const foot = el("div.sbFoot", {}, says, ...actions.map(([label, fn], i) => el(i === 0 ? "button.primary" : "button", { type: "button", onclick: async ev => {
      const b = ev.currentTarget;
      if (b.getAttribute("aria-disabled") === "true") return;
      b.setAttribute("aria-disabled", "true");
      for (const w of box.querySelectorAll(".sbWhy")) w.textContent = "";
      for (const f of box.querySelectorAll("[aria-invalid]")) f.removeAttribute("aria-invalid");
      says.textContent = "";
      try { if (await fn(says)) box.close(); }
      catch (e) { says.textContent = t("That did not work: {0}", e.message || ""); }
      finally { b.removeAttribute("aria-disabled"); }
    } }, label)), el("button", { type: "button", onclick: () => box.close() }, cancel));
    box.append(el("h2", { id: head }, name), el("div.sbBody", {}, body.flat().filter(Boolean).map(b => b.e || b)), foot);
    box.addEventListener("close", () => { box.remove(); if (!document.activeElement || document.activeElement === document.body) { if (from && from.isConnected) from.focus(); else (elOf(sel) || panel.querySelector("h2"))?.focus(); } });
    box.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing && e.target.matches("input:not([type=checkbox], [type=file], [type=search])") && actions.length) { e.preventDefault(); foot.querySelector("button.primary").click(); } });
    document.body.append(box);
    box.showModal();
    box.querySelector(".sbBody :is(input, select, textarea, button):not([disabled])")?.focus();
    return { box, says, close: () => box.close() };
  }

  /** Kinds to choose from: found by name, grouped, each a button. */
  function palette(name, groupsOfKinds, then) {
    const find = field("search", "Find by name", ""), list = el("div.sbPalette"), none = el("p.sbHint", { role: "status" });
    const draw = () => {
      const q = find.value().toLocaleLowerCase();
      list.replaceChildren(...groupsOfKinds.map(([heading, kinds]) => {
        const some = kinds.filter(([, a, b]) => !q || `${tl(a)} ${tl(b)}`.toLocaleLowerCase().includes(q));
        return some.length ? el("section", {}, heading ? el("h3", {}, heading) : null, el("ul", {}, some.map(k => el("li", {}, el("button.sbKind", { type: "button", "data-kind": k[0], onclick: () => { d.close(); then(k); } }, el("strong", {}, k[1]), el("span", {}, k[2])))))) : null;
      }).filter(Boolean));
      none.textContent = list.children.length ? "" : "Nothing has that name.";
    };
    find.input.addEventListener("input", draw);
    find.input.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); list.querySelector("button")?.click(); } });
    const d = ask(name, [find, none, list], [], { big: true });
    draw();
  }
  const planDialog = at => (stopped ? P.heard(tl(HALTED)) : palette("Add a section", [["", PLANS]], ([, name, , make]) => {
    change(() => { S.addSection(st.data, at, make()); sel = `s:${at}`; mode = "card"; });
    const words = elOf(sel)?.querySelector("[contenteditable=true]");
    if (words) { words.focus(); caret(words, false); choose(`c:${words.dataset.card}`); } else focusOn(sel);
    elOf(`s:${at}`)?.scrollIntoView({ block: "nearest" });
    P.heard(t("{0} added.", tl(name)));
  }));
  function openAdd(slot) {
    if (stopped) { P.heard(tl(HALTED)); return; }
    if (slot.beside && S.sectionsOf(st.data)[slot.beside[0]].rows[slot.beside[1]].cards.length >= 4) { P.heard(t("Four cards in a row is the most.")); return; }
    palette("Add a card", PALETTE, ([kind]) => begin(kind, slot));
  }
  /** A card of a kind put in its place, once what it is made of is chosen. */
  function begin(kind, slot) {
    const place = given => {
      change(() => { const c = S.make(kind, given); if (given && given.set) Object.assign(S.settingsOf(c), given.set); sel = keyOf(slot.beside ? S.addBeside(st.data, slot.beside, c) : S.addRow(st.data, slot.s, slot.r, c)); mode = "card"; });
      focusOn(sel);
      P.heard(t("{0} added.", nameOf(sel)));
    };
    if (kind === "image") return pictureDialog(p => place({ set: fileSet(p) }));
    if (kind === "map") return itemDialog("map", i => place({ itemId: i.id, scene: i.type === "Web Scene", title: i.title }));
    if (kind === "app" || kind === "survey") return itemDialog(kind, i => place({ itemId: i.id, title: i.title }));
    if (kind === "frame" || kind === "embed") return addressDialog(kind, "", "", (url, name) => place({ url, title: name }));
    return place({});
  }

  // ------------------------------------------------------------------------------------------------------- files and items

  const LIMIT = 50 * 1024 * 1024;
  /** How a card keeps a picture: a file of the item, or an address. */
  const fileSet = p => (p.file ? { src: "", fileSrc: p.file, cropSrc: "", isFile: true, isUrl: false } : { src: p.url, fileSrc: "", cropSrc: "", isFile: false, isUrl: true });
  function pictureDialog(then) {
    const file = field("file", "File on this computer", "", { attrs: { accept: ".jpg,.jpeg,.png,.gif,.webp,.svg" }, hint: "A picture (JPG, PNG, GIF, WebP or SVG), up to 50 MB." });
    const url = field("url", "Or its address on the web", "", { hint: "On a site your administrator allows, starting with https://." });
    ask("Picture", [file, url], [["Use it", async says => {
      const f = file.input.files[0], u = url.value();
      if (!f) {
        if (!u) return file.refuse("Choose a file, or give an address.");
        if (!/^https:\/\/[^\s]+$/i.test(u)) return url.refuse("Give an address that begins with https://.");
        if (!P.mayShow(u)) return url.refuse(t("{0} is not among the sites your administrator allows. Upload the file, or ask for the site to be allowed.", new URL(u).host));
        setTimeout(() => then({ url: u }));
        return true;
      }
      if (f.type && !f.type.startsWith("image/")) return file.refuse(t("{0} is not a picture.", f.name));
      if (f.size > LIMIT) return file.refuse(t("{0} is larger than 50 MB.", f.name));
      says.textContent = t("Uploading {0}…", f.name);
      const name = `${crypto.randomUUID ? crypto.randomUUID() : Date.now().toString(36)}${(/\.[a-z0-9]{1,5}$/i.exec(f.name) || [".png"])[0].toLowerCase()}`, body = new FormData();
      body.append("f", "json"); body.append("fileName", name); body.append("file", f, name);
      await write(() => Dash.api(path("addResources"), body));
      touched.add(name);
      setTimeout(() => then({ file: name }));
      return true;
    }]]);
  }
  function addressDialog(kind, url, name, then) {
    const u = field("url", "Address", url, { hint: kind === "embed" ? "The address of a video on YouTube or Vimeo." : "A web page, starting with https://." }), n = field("text", "Title", name, { hint: "What the reader finds there; read out by a screen reader." });
    ask(NAMES[kind], [u, n], [["Use it", async () => {
      if (!/^https?:\/\/[^\s]+$/i.test(u.value())) return u.refuse("Give a web address, such as https://example.com.");
      if (kind === "embed" && !/^https:\/\/(www\.youtube-nocookie\.com\/embed|player\.vimeo\.com\/video)\//.test(window.GraticulaStory.framedUrl(u.value()))) return u.refuse("Give the address of a video on YouTube or Vimeo.");
      setTimeout(() => then(u.value(), n.value() || new URL(u.value()).host));
      return true;
    }]]);
  }

  const APPS = ["Dashboard", "Web Experience", "StoryMap", "Form", "Web Mapping Application", "Web Map", "Web Scene"];
  const FIND = { map: [["Web Map", "Web Scene"], "Choose a map or a scene"], app: [APPS, "Choose an app"], survey: [["Form"], "Choose a form"], layer: [["Feature Service", "Map Service"], "Choose the data"], page: [S.PAGE_TYPES, "Choose a page"], any: [null, "Choose an item"] };
  function itemDialog(kind, then) {
    const [types, name] = FIND[kind], q = field("search", "Search by name", ""), mine = field("checkbox", "Only mine", kind !== "any"), list = el("ul.sbItems"), says = el("p.sbHint", { role: "status" });
    let turn = 0, wait = 0;
    const look = async () => {
      const me = ++turn, words = q.value().replace(/["()]/g, " ").trim();
      says.textContent = "Searching…";
      try {
        const got = await Dash.api("/sharing/rest/search", { f: "json", num: 60, sortField: "modified", sortOrder: "desc", q: [types ? `(${types.map(x => `type:"${x}"`).join(" OR ")})` : "", words, mine.value() && st.me && st.me.name ? `owner:"${st.me.name}"` : ""].filter(Boolean).join(" ") || "*" });
        if (me !== turn) return;
        const all = (got.results || []).filter(i => (!types || types.includes(i.type)) && i.id !== P.itemId);
        list.replaceChildren(...all.map(i => { const pic = P.thumb(i); pic.className = "sbThumb"; return el("li", {}, el("button", { type: "button", onclick: () => { d.close(); then(i); } }, pic, theirs(el("strong"), i.title || i.id), el("span", {}, el("span", {}, P.kindWords(i.type)), " · ", el("bdi", { translate: "no" }, i.owner || "")))); }));
        says.textContent = all.length ? (all.length === 1 ? t("1 item.") : t("{0} items.", all.length)) : mine.value() ? "None of yours match. Clear Only mine to search everything shared with you." : "Nothing matches.";
      } catch (e) { if (me === turn) says.textContent = t("The search did not work: {0}", e.message || ""); }
    };
    q.input.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    q.input.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); clearTimeout(wait); look(); } });
    mine.input.addEventListener("change", look);
    const d = ask(name, [q, mine, says, list], [], { big: true });
    look();
  }

  // ------------------------------------------------------------------------------------------------------- the panel

  const NARROW = window.matchMedia("(max-width: 1000px)"), LOW = window.matchMedia("(max-width: 1000px) and (max-height: 480px)");
  function openPanel(on) {
    panel.classList.toggle("shut", !on);
    document.getElementById("sbPanelShow").setAttribute("aria-expanded", String(on));
    for (const e of [main(), bar, document.getElementById("shHead"), document.getElementById("shFoot")]) e.inert = on && LOW.matches;
  }
  function closePanel() {
    openPanel(false);
    if (sel && elOf(sel)) { focusOn(sel); return; }
    [document.getElementById("sbPanelShow"), document.getElementById("sbMore")].find(x => x.getClientRects().length)?.focus();
  }
  /** The panel drawn for what is chosen. What had the focus in it keeps the focus. */
  function drawPanel() {
    const had = panel.contains(document.activeElement) ? document.activeElement : null;
    const keep = had && (had.dataset.keep || had.dataset.act || (had.matches("h2") ? "h2" : "")), y = panel.scrollTop;
    const body = mode === "check" ? checkPanel() : mode === "pages" ? pagesPanel() : mode === "card" && sel ? (sel === "head" ? headPanel() : sel === "foot" ? footPanel() : isSection(sel) ? sectionPanel() : cardPanel()) : designPanel();
    panel.querySelector(".sbPanelIn").replaceChildren(...body.flat(Infinity).filter(Boolean));
    for (const b of bar.querySelectorAll("[data-mode]")) b.setAttribute("aria-pressed", String(b.dataset.mode === mode));
    panel.scrollTop = y;
    if (keep) (keep === "h2" ? panel.querySelector("h2") : panel.querySelector(`[data-keep="${CSS.escape(keep)}"], [data-act="${CSS.escape(keep)}"]`) || panel.querySelector("h2"))?.focus();
    if (had && !had.isConnected && !panel.contains(document.activeElement)) panel.querySelector("h2")?.focus();
  }
  const actions = list => el("div.sbActs", { role: "group", "aria-label": t("What to do with it") }, list.map(([act, name]) => button(name, () => ACTS[act](), "", { "data-act": act })));

  // ---- a card

  /** What a layer says of itself, read once; the panel is drawn again when it is known. */
  const layers = new Map();
  function layerOf(url) {
    const p = P.layerPath(url);
    if (!p) return null;
    if (!layers.has(p)) { layers.set(p, null); Dash.api(p, { f: "json" }).then(j => { layers.set(p, j); drawPanel(); }).catch(() => layers.set(p, { fields: [], failed: true })); }
    return layers.get(p);
  }
  function chooseLayer(then) {
    itemDialog("layer", async i => {
      const base = String(i.url || "").replace(/\/+$/, "");
      try {
        const own = P.ownPath(base);
        if (!own) throw new Error(tl("it is on another server, which a site does not read"));
        const s = await Dash.api(own.replace(/\/\d+$/, ""), { f: "json" }), all = [...(s.layers || []), ...(s.tables || [])], one = /\/(\d+)$/.exec(own);
        if (one || all.length === 1) { then(`${own.replace(/\/\d+$/, "")}/${one ? one[1] : all[0].id}`); return; }
        if (!all.length) throw new Error(tl("it has no layers"));
        const which = field("", "Layer", all[0].id, { options: all.map(l => [l.id, l.name]), attrs: { translate: "no" } });
        ask("Choose a layer", [which], [["Use it", async () => { setTimeout(() => then(`${own}/${which.value()}`)); return true; }]]);
      } catch (e) { ask("The data could not be read", [el("p", {}, t("It could not be read: {0}.", String(e.message || "").replace(/\.+$/, "")))], [], { cancel: "Close" }); }
    });
  }
  const NUMBER = /Integer|Single|Double/;
  function dataGroup(url, use, rest) {
    const l = url ? layerOf(url) : null, fieldsOf = (l && l.fields) || [];
    return group("Data", el("p", {}, url ? theirs(el("span"), (l && l.name) || url.replace(/^.*\/services\//, "")) : "No layer chosen yet."), l && l.failed ? el("p.sbWhy", {}, "Its data could not be read.") : null,
      el("div.sbRow", {}, button(url ? "Choose another layer" : "Choose a layer", () => chooseLayer(use), "", { "data-keep": "layer" })), url ? rest(fieldsOf) : null);
  }
  const names = (fieldsOf, now, test = () => true) => { const all = fieldsOf.filter(f => test(f) && !/Geometry|Blob|Raster/.test(f.type)).map(f => [f.name, f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name]); return now && !all.some(([v]) => v === now) ? [[now, now], ...all] : all; };
  const STATS = [["count", "Number of records"], ["sum", "Sum"], ["avg", "Average"], ["min", "Smallest"], ["max", "Largest"], ["stddev", "Standard deviation"], ["var", "Variance"]];

  /** A figure card of either kind as the newer one, which is what this panel writes. */
  function modern() {
    const s = setOf();
    if (S.cardAt(st.data, numbers(sel)).component.name === "arcgis-stat-card") return s;
    const f = S.statOf(s), m = /^(.*)\/(\d+)$/.exec(f.url) || [null, f.url, ""], c = S.make("stat");
    Object.assign(S.settingsOf(c), { type: "dynamic", cardTitle: f.title, trailingText: f.after, unit: f.before, unitPosition: "before", textAlign: f.at, dynamicMetric: { serviceUrl: m[1], layerId: m[2], field: f.field, statistic: f.stat, where: f.where }, decimalPlaces: f.decimals });
    cardOf().component = c.component;
    return setOf();
  }
  const metric = () => { const s = modern(); if (!s.dynamicMetric || typeof s.dynamicMetric !== "object") s.dynamicMetric = {}; return s.dynamicMetric; };

  const HEIGHT = { attrs: { min: "120", max: "2000", step: "10" }, read: v => Number.parseInt(v, 10) || 500, write: v => String(Math.max(120, Math.min(2000, Number(v) || 500))) };
  const phone = () => bound("checkbox", "Hide it on phones", setOf, "hideOnMobile");
  const pictureRow = (has, use, none) => el("div.sbRow", {}, button(has ? "Another picture" : "Choose a picture", () => pictureDialog(p => change(() => use(p))), "", { "data-keep": "picture" }), has ? button("No picture", () => change(none), "", { "data-keep": "nopicture" }) : null);
  const itemRow = (kind, id, use) => {
    const name = theirs(el("span"), id ? "…" : "");
    if (id) Dash.itemOf(id).then(i => { name.textContent = i.title || id; }).catch(() => { name.textContent = id; });
    return [id ? el("p", {}, name) : null, el("div.sbRow", {}, button(id ? "Choose another" : FIND[kind][1], () => itemDialog(kind, i => change(() => use(i))), "", { "data-keep": "item" }))];
  };
  /** Boxes to tick for the groups a member can name; one that is named and not theirs stays, by its id. */
  function groupBoxes(chosen, use, legend) {
    const all = [...groups, ...chosen.filter(id => !groups.some(g => g.id === id)).map(id => ({ id, title: id }))];
    if (!all.length) return hint("You are not in a group yet. Make one in Studio under Groups.");
    return el("fieldset.sbGroups", {}, el("legend", {}, legend), all.map(g => { const f = field("checkbox", g.title, chosen.includes(g.id), { on: v => change(() => use(v ? [...chosen, g.id] : chosen.filter(x => x !== g.id))) }); f.input.dataset.keep = `g${g.id}`; theirs(f.e.querySelector("label > span")); return f.e; }));
  }

  const ICON_NAMES = [["data", "Data"], ["water", "Water"], ["house", "House"], ["people", "People"], ["transport", "Transport"], ["health", "Health"], ["shield", "Safety"], ["environment", "Environment"], ["economy", "Economy"], ["education", "Education"], ["map", "Map"], ["app", "App"], ["document", "Document"]];
  const FAMILY = [["", "Everything"], ["dataset", "Data"], ["document", "Documents"], ["appAndMap", "Apps and maps"]];
  const familyOf = types => (!types.length ? "" : ["dataset", "document", "appAndMap"].find(k => types.length === S.FAMILIES[k].length && types.every(x => S.FAMILIES[k].includes(x))) || "own");

  const PANELS = {
    text: () => {
      const hold = e => e.preventDefault();      // the words chosen on the page stay chosen
      const tool = (name, label, fn, style = "") => el("button", { type: "button", title: label, "aria-label": label, onmousedown: hold, onclick: fn, style }, name);
      const kind = field("", "Kind of paragraph", "", { options: [["", "Choose…"], ["p", "Paragraph"], ["h1", "Page title"], ["h2", "Section heading"], ["h3", "Subheading"], ["h4", "Small heading"]], on: (v, input) => { if (v) format("formatBlock", v); input.value = ""; } });
      kind.input.dataset.keep = "block";
      return [group("Words", kind.e, el("div.sbTools3", { role: "toolbar", "aria-label": t("Chosen words") }, tool("B", t("Bold"), () => format("bold"), "font-weight:700"), tool("I", t("Italic"), () => format("italic"), "font-style:italic"), tool("U", t("Underline"), () => format("underline"), "text-decoration:underline"),
        el("button", { type: "button", onmousedown: hold, onclick: linkDialog }, "Link or button"), el("button", { type: "button", onmousedown: hold, onclick: () => format("insertUnorderedList") }, "Bulleted list"), el("button", { type: "button", onmousedown: hold, onclick: () => format("insertOrderedList") }, "Numbered list")),
        el("div.sbTools3", { role: "group", "aria-label": t("Alignment") }, [["start", "Align to start", P.isRtl() ? "justifyRight" : "justifyLeft"], ["center", "Center", "justifyCenter"], ["end", "Align to end", P.isRtl() ? "justifyLeft" : "justifyRight"]].map(([, name, cmd]) => el("button", { type: "button", onmousedown: hold, onclick: () => format(cmd) }, name)), el("button", { type: "button", onmousedown: hold, onclick: () => { format("removeFormat"); format("formatBlock", "p"); } }, "Clear formatting")),
        hint("Choose words on the page, then a button here. Ctrl+B, Ctrl+I and Ctrl+K work too.")), group("HTML", button("Edit as HTML", () => htmlDialog(() => setOf(), "markdown"), "", { "data-keep": "html" }))];
    },
    image: () => { const x = setOf(); return [group("Picture", pictureRow(x.src || x.fileSrc, p => Object.assign(setOf(), fileSet(p)), () => Object.assign(setOf(), { src: "", fileSrc: "", cropSrc: "", isFile: false, isUrl: true })), bound("text", "Alternative text", setOf, "alt", { hint: "What the picture shows, for whoever cannot see it. Leave it empty for a picture that says nothing." }), bound("text", "Caption", setOf, "caption"),
      bound("", "Caption's place", setOf, "captionAlign", { read: v => v || "center", options: [["left", "Align to start"], ["center", "Center"], ["right", "Align to end"]] })), group("Link", linkBound(setOf, "hyperlink"), bound("checkbox", "Open it in a new tab", setOf, "hyperlinkTabOption", { read: v => v === "new", write: v => (v ? "new" : "same") }))]; },
    space: () => [group("Space", bound("number", "Height, in pixels", setOf, "height", { attrs: { min: "0", max: "600", step: "10" }, read: v => Number.parseInt(v, 10) || 0, write: v => String(Math.max(0, Math.min(600, Number(v) || 0))) }))],
    banner: () => { const x = setOf(); return [group("Banner", bound("text", "Title", setOf, "header"), bound("text", "Under the title", setOf, "subheader"), bound("number", "Least height, in pixels", setOf, "minHeight", { attrs: { min: "0", max: "900", step: "10" }, read: v => Number.parseInt(v, 10) || 0, write: v => String(Math.max(0, Math.min(900, Number(v) || 0))) })),
      group("Picture behind it", pictureRow(x.imageUrl || x.fileSrc, p => { const y = fileSet(p); Object.assign(setOf(), { imageUrl: y.src, fileSrc: y.fileSrc, cropSrc: "", isFile: y.isFile, isUrl: y.isUrl }); }, () => Object.assign(setOf(), { imageUrl: "", fileSrc: "", cropSrc: "", isFile: false, isUrl: true }))),
      group("Search", bound("checkbox", "Show the site's search", setOf, "showSearch", { again: true }), x.showSearch ? bound("text", "Words in the empty box", setOf, "searchPlaceholder") : null)]; },
    search: () => [group("Search box", bound("text", "Words in the empty box", setOf, "searchPlaceholder"), bound("checkbox", "Show a button that lists everything", setOf, "showBrowseButton", { again: true }), setOf().showBrowseButton ? bound("text", "Words of the button", setOf, "browseButtonText") : null)],
    category: () => { const x = setOf(), type = x.type === "group" ? "group" : "keyword"; return [group("Topic", bound("text", "Name", setOf, "category"), bound("", "Picture", setOf, "iconName", { read: v => (ICON_NAMES.some(([n]) => n === v) ? v : ""), options: [...(ICON_NAMES.some(([n]) => n === x.iconName) ? [] : [["", "By its name"]]), ...ICON_NAMES], then: () => { setOf().iconType = "library"; } }), bound("color", "Colour of the picture", setOf, "iconColor", { read: v => window.GraticulaStory.hex6(v) || "#0b63b4" })),
      group("Leads to", bound("", "Items", setOf, "type", { read: () => type, options: [["keyword", "That match some words"], ["group", "Of one group"]], again: true }), type === "group" ? bound("", "Group", setOf, "groupId", { read: v => v || "", options: [["", "Choose…"], ...groups.map(g => [g.id, g.title])] }) : bound("text", "Words to search for", setOf, "keyword", { read: v => (Array.isArray(v) ? v[0] || "" : v || ""), hint: "Empty, it is the topic's name." }))]; },
    gallery: () => {
      const a = S.askOf(setOf()), save1 = fn => change(() => { const x = S.askOf(setOf()); fn(x); S.writeAsk(setOf(), x); }), fam = familyOf(a.types), of = S.groupsOf(P.siteData() || {});
      const by = field("", "Items", a.chosen ? "own" : "rule", { options: [["rule", "By what they are"], ["own", "Chosen one by one"]], on: v => save1(x => { x.chosen = v === "own"; x.sort = x.chosen ? "manual" : "modified"; x.down = !x.chosen; }) });
      const head = () => { const s = setOf(); if (!s.appearance || typeof s.appearance !== "object") s.appearance = {}; return s.appearance; };
      by.input.dataset.keep = "by";
      const one = (key, f) => { f.input.dataset.keep = key; return f.e; };
      const rule = () => [one("fam", field("", "Kind", fam, { options: fam === "own" ? [...FAMILY, ["own", a.types.join(", ")]] : FAMILY, on: v => { if (v !== "own") save1(x => { x.types = v ? [...S.FAMILIES[v]] : []; }); } })),
        one("tags", field("text", "With one of these tags", a.tags.join(", "), { hint: "Separate them with commas.", on: v => change(() => { const x = S.askOf(setOf()); x.tags = v.split(",").map(y => y.trim()).filter(Boolean); S.writeAsk(setOf(), x); }, { key: `tags:${sel}`, redrawPanel: false }) })),
        one("sort", field("", "Order", a.sort === "manual" ? "modified" : a.sort, { options: [["modified", "Newest change first"], ["created", "Newest first"], ["title", "By name"], ["numViews", "Most viewed first"]], on: v => save1(x => { x.sort = v; x.down = v !== "title"; }) })),
        one("limit", field("number", "Most to show", a.limit, { attrs: { min: "1", max: "100" }, on: v => change(() => { const x = S.askOf(setOf()); x.limit = Math.max(1, Math.min(100, Number(v) || 1)); S.writeAsk(setOf(), x); }, { key: `limit:${sel}`, redrawPanel: false }) })),
        groupBoxes(a.groups, ids => { const x = S.askOf(setOf()); x.groups = ids; S.writeAsk(setOf(), x); }, "Only of these groups"), of.length || a.groups.length ? hint("With none ticked it shows the items of all the site's groups.") : hint("The site has no groups yet: choose them under Design.")];
      const list = () => [el("ol.sbList", {}, a.ids.map((id, i) => { const name = theirs(el("span"), id); Dash.itemOf(id).then(x => { name.textContent = x.title || id; for (const b of name.parentElement?.querySelectorAll("button") || []) b.setAttribute("aria-label", tl({ u: "Move {0} up", d: "Move {0} down", x: "Take {0} out" }[b.dataset.keep[0]], x.title || id)); }).catch(() => {}); return el("li", {}, name, small("↑", t("Move {0} up", id), i === 0, () => save1(x => { x.ids.splice(i - 1, 0, x.ids.splice(i, 1)[0]); }), `u${id}`), small("↓", t("Move {0} down", id), i === a.ids.length - 1, () => save1(x => { x.ids.splice(i + 1, 0, x.ids.splice(i, 1)[0]); }), `d${id}`), small("×", t("Take {0} out", id), false, () => save1(x => { x.ids.splice(i, 1); }), `x${id}`)); })),
        button("Add an item", () => itemDialog("any", i => save1(x => { if (!x.ids.includes(i.id)) x.ids.push(i.id); })), "", { "data-keep": "additem" })];
      return [group("Gallery", by.e, a.chosen ? list() : rule()), group("Appearance", bound("", "Names are", head, "cardTitleTag", { read: v => (/^h[2-6]$/.test(v || "") ? v : "h3"), options: [["h2", "Headings of the page"], ["h3", "Headings under a heading"], ["h4", "Small headings"]] }))];
    },
    stat: () => {
      const f = S.statOf(setOf()), typedIn = f.typed;
      return [group("Figure", field1("", "The number", typedIn ? "static" : "dynamic", { options: [["static", "Typed here"], ["dynamic", "Counted from a layer"]], on: v => change(() => { modern().type = v; }) }, "type"), typedIn ? bound("text", "Number", setOf, "value") : null, bound("text", "Above it", modernLook("cardTitle"), "cardTitle"), bound("text", "Under it", modernLook("trailingText"), "trailingText"), bound("text", "Before the number", modernLook("unit"), "unit", { hint: "Such as €.", then: () => { modern().unitPosition = "before"; } }),
        bound("", "Alignment", modernLook("textAlign"), "textAlign", { read: v => v || "center", options: [["start", "Align to start"], ["center", "Center"], ["end", "Align to end"]] })),
      typedIn ? null : dataGroup(f.url, url => change(() => { const m = /^(.*)\/(\d+)$/.exec(url); Object.assign(metric(), { serviceUrl: m[1], layerId: m[2], field: "", statistic: "count", where: "" }); }), all => [field1("", "What is counted", f.stat, { options: STATS, on: v => change(() => { metric().statistic = v; }) }, "stat"),
        f.stat === "count" ? null : field1("", "Field", f.field, { options: [["", "Choose…"], ...names(all, f.field, x => NUMBER.test(x.type))], attrs: { translate: "no" }, on: v => change(() => { metric().field = v; }) }, "field"),
        whereField(f.where, v => { metric().where = v; }), f.stat === "count" ? null : bound("number", "Decimal places", modernLook("decimalPlaces"), "decimalPlaces", { attrs: { min: "0", max: "10" }, read: v => v ?? 2, write: v => Math.max(0, Math.min(10, Number(v) || 0)) })])];
    },
    chart: () => {
      const c = S.chartOf(setOf()), value = c.values[0] || "";
      return [group("Chart", bound("", "Drawn as", setOf, "chartType", { read: () => ({ column: "bar", bar: "horizontalBar", line: "line", pie: "pie" }[c.kind]), options: [["bar", "Columns"], ["horizontalBar", "Bars"], ["line", "Line"], ["pie", "Pie"]] }), bound("text", "Title", setOf, "title"), bound("number", "Height, in pixels", setOf, "height", { ...HEIGHT, read: v => Number.parseInt(v, 10) || 360 })),
        dataGroup(c.url, url => change(() => { const x = setOf(); x.url = url; delete x.layerId; delete x.definition; x.categoryField = ""; x.valueFields = []; x.statType = "count"; if (x.chartType === "custom" || !x.chartType) x.chartType = "bar"; }), all => [bound("", "One for each", setOf, "categoryField", { read: v => v || "", options: [["", "Choose a field…"], ...names(all, c.category)], attrs: { translate: "no" } }),
          bound("", "What is counted", setOf, "statType", { read: () => c.stat, options: STATS.slice(0, 5), again: true, then: v => { if (v === "count") setOf().valueFields = []; } }), c.stat === "count" ? null : bound("", "Field", setOf, "valueFields", { read: () => value, write: v => (v ? [v] : []), options: [["", "Choose…"], ...names(all, value, x => NUMBER.test(x.type))], attrs: { translate: "no" } }), whereField(c.where, v => { setOf().where = v; })])];
    },
    map: () => { const x = setOf(); return [group("Map", itemRow("map", x.webmap || x.webscene, i => { const y = setOf(); y.webmap = i.type === "Web Scene" ? null : i.id; y.webscene = i.type === "Web Scene" ? i.id : null; if (!y.title) y.title = i.title; }), bound("text", "Title", setOf, "title"), bound("checkbox", "Show the title", setOf, "showTitle"), bound("checkbox", "Show the legend", setOf, "enableMapLegend"), bound("number", "Height, in pixels", setOf, "height", { ...HEIGHT, write: v => Number(HEIGHT.write(v)) }), phone())]; },
    app: () => [group("App", itemRow("app", setOf().itemId, i => Object.assign(setOf(), { itemId: i.id, itemUrl: "", itemTitle: i.title, title: i.title })), bound("text", "Title", setOf, "title", { hint: "Read out by a screen reader." }), bound("number", "Height, in pixels", setOf, "height", HEIGHT), phone())],
    survey: () => { const o = () => { const s = setOf(); if (!s.options || typeof s.options !== "object") s.options = {}; return s.options; }; return [group("Form", itemRow("survey", setOf().surveyId, i => { setOf().surveyId = i.id; }), bound("checkbox", "Show it on this page", setOf, "embed", { read: v => v !== false, again: true }), setOf().embed === false ? bound("text", "Words of its button", o, "buttonText") : bound("number", "Height, in pixels", o, "height", { ...HEIGHT, read: v => Number.parseInt(v, 10) || 600 }))]; },
    frame: () => [group("Web page", el("p", {}, theirs(el("span"), setOf().src || "")), button("Change the address", () => addressDialog("frame", setOf().src, S.plain(setOf().title), (u, n) => change(() => Object.assign(setOf(), { src: u, title: n }))), "", { "data-keep": "address" }), bound("text", "Title", setOf, "title", { hint: "Read out by a screen reader." }), bound("number", "Height, in pixels", setOf, "height", HEIGHT), phone())],
    embed: () => [group("Video", el("p", {}, theirs(el("span"), setOf().src || "")), button("Change the address", () => addressDialog("embed", setOf().src, S.plain(setOf().iframeTitle), (u, n) => change(() => Object.assign(setOf(), { src: u, fullIframeSrc: "", iframeTitle: n }))), "", { "data-keep": "address" }), bound("text", "Title", setOf, "iframeTitle", { hint: "Read out by a screen reader." }))],
    contact: () => [group("Contact form", bound("email", "Your e-mail address", setOf, "email", { read: v => v || "", hint: "Everyone who can open the site can read it.", check: v => (v && !/^[^\s@]+@[^\s@]+$/.test(v) ? "This is not an e-mail address yet." : "") }), bound("text", "Subject", setOf, "subject"))],
    signin: () => { const o = () => { const s = setOf(); if (!s.appearance || typeof s.appearance !== "object") s.appearance = {}; return s.appearance; }; return [group("Sign-in", bound("text", "Title", o, "title"), bound("text", "Under the title", o, "subtitle"), bound("text", "Words of its button", o, "signInBtnText"))]; },
  };
  const field1 = (type, label, value, o, keep) => { const f = field(type, label, value, o); f.input.dataset.keep = keep; return f.e; };
  /** A figure's settings by their newer names: read without changing the card, written into it once it is changed. */
  const modernLook = key => () => { const s = setOf(); if (cardOf().component.name === "arcgis-stat-card" || changing) return changing ? modern() : s; const f = S.statOf(s); return { [key]: { cardTitle: f.title, trailingText: f.after, unit: f.before, textAlign: f.at, decimalPlaces: f.decimals }[key] }; };
  const whereField = (now, use) => field1("text", "Only records where", /^1\s*=\s*1$/.test(now) ? "" : now, { attrs: { dir: "ltr", spellcheck: "false" }, hint: "A condition such as TYPE = 'Park'. Empty, all of them.", on: v => change(() => use(v.trim()), { key: `where:${sel}`, redrawPanel: false }) }, "where");
  const linkBound = (where, key) => { const now = S.plain(where()[key]); return [now ? el("p", {}, theirs(el("span"), now)) : null, el("div.sbRow", {}, button(now ? "Change the link" : "Add a link", () => { const to = linkFields(now); ask("Link", to.e, [["Use the link", async () => { const u = to.read(); if (!u) return false; setTimeout(() => change(() => { where()[key] = u; })); return true; }]]); }, "", { "data-keep": `l${key}` }), now ? button("Remove the link", () => change(() => { where()[key] = ""; }), "", { "data-keep": `r${key}` }) : null)]; };
  function htmlDialog(where, key) {
    const f = field("", "HTML", where()[key], { rows: 16, attrs: { dir: "ltr", spellcheck: "false", class: "sbCode", translate: "no" }, hint: "Headings, paragraphs, lists, links, pictures and tables are shown, with the classes of Bootstrap 3 for buttons and columns. Scripts, frames and form fields are left out." });
    ask("Edit as HTML", [f], [["Use it", async () => { setTimeout(() => change(() => { where()[key] = f.input.value; })); return true; }]], { big: true });
  }

  function cardPanel() {
    const kind = kindOf(sel), at = numbers(sel), [section, , k] = at, row = S.sectionsOf(st.data)[section].rows[at[1]].cards.length;
    return [el("nav.sbTrail", { "aria-label": t("Inside") }, button(theirs(el("span"), tl("Section {0}", section + 1)), () => choose(`s:${section}`, { focusPanel: true }), "sbLink")), title(NAMES[kind]),
      actions([["add", "Add after"], row < 4 ? ["beside", "Add beside"] : null, ["up", "Move earlier"], ["down", "Move later"], ["copy", "Copy"], ["remove", "Delete"]].filter(Boolean)),
      PANELS[kind] ? PANELS[kind]() : hint(kind === "follow" || kind === "events" ? "This card is ArcGIS Hub's own. It is kept as it came, and readers here do not see it." : "This card has no settings here. It is kept as it came."),
      row > 1 || k > 0 ? group("Width", el("p", { role: "status" }, t("{0} of 12 columns.", cardOf().width || 12)), el("div.sbRow", {}, button("Narrower", ACTS.narrower, "", { "data-keep": "narrower" }), button("Wider", ACTS.wider, "", { "data-keep": "wider" }))) : null];
  }

  // ---- a section

  function sectionPanel() {
    const i = numbers(sel)[0], now = () => sections()[i], look = S.styleOf(now()), only = S.onlyOf(now()), hex = window.GraticulaStory.hex6;
    const style = () => { const s = now(); if (!s.style || typeof s.style !== "object") s.style = {}; return s.style; }, ground = () => { const s = style(); if (!s.background || typeof s.background !== "object") s.background = {}; return s.background; };
    const body = S.themeOf(P.siteData() || st.data).body;
    return [title(theirs(el("span"), tl("Section {0}", i + 1))), actions([["up", "Move earlier"], ["down", "Move later"], ["copy", "Copy"], ["remove", "Delete"]]),
      group("Ground", field1("checkbox", "A colour of its own", !!hex(look.ground), { on: v => change(() => { ground().color = v ? "#eef2f7" : "transparent"; if (!v) style().color = null; }) }, "ground"),
        hex(look.ground) ? bound("color", "Colour of the ground", ground, "color", { read: hex }) : null, bound("color", "Colour of the words", style, "color", { read: v => hex(v) || body.text }), hint("Words that could not be read on the ground are shown lighter or darker.")),
      group("Picture behind it", pictureRow(look.file || look.image, p => { const x = fileSet(p); Object.assign(ground(), { image: x.src, fileSrc: x.fileSrc, cropSrc: "", isFile: x.isFile, isUrl: x.isUrl }); }, () => Object.assign(ground(), { image: "", fileSrc: "", cropSrc: "", isFile: false, isUrl: true })),
        look.file || look.image ? bound("number", "How faint it is, from 0 to 100", ground, "transparency", { attrs: { min: "0", max: "100", step: "5" }, read: v => Number(v) || 0, write: v => Math.max(0, Math.min(100, Number(v) || 0)) }) : null),
      group("Width", bound("checkbox", "Cards reach the edges of the window", now, "containment", { read: v => v === "fluid", write: v => (v ? "fluid" : "fixed") })),
      group("Shown to", field1("", "Readers", only === null ? "all" : "some", { options: [["all", "Everyone who can open it"], ["some", "Members of some groups"]], on: v => change(() => { if (v === "all") delete now().visibility; else now().visibility = { access: "group", groups: [] }; }) }, "only"),
        only === null ? null : [groupBoxes(only, ids => { now().visibility = { access: "group", groups: ids }; }, "Groups"), hint("This keeps the section out of others' sight, not out of their reach: its words are in the site's document. Share what must stay private with the group itself.")])];
  }

  // ---- the header and the footer

  const part = name => { const l = S.layoutOf(st.data); if (!l[name] || typeof l[name] !== "object") l[name] = {}; const c = l[name].component || (l[name].component = { name: `site-${name}`, settings: {} }); return c.settings || (c.settings = {}); };
  function headPanel() {
    const x = S.headerOf(st.data), s = () => part("header"), links = () => { const p = s(); return Array.isArray(p.menuLinks) ? p.menuLinks : (p.menuLinks = []); };
    const logo = p => { const y = fileSet(p); s().logo = { ...(s().logo || {}), isFile: y.isFile, isUrl: y.isUrl, fileSrc: y.isFile ? y.fileSrc : y.src, cropSrc: "" }; s().logoUrl = y.src; s().showLogo = true; };
    const list = links(), social = () => { const p = s(); return p.socialLinks && typeof p.socialLinks === "object" ? p.socialLinks : (p.socialLinks = {}); };
    return [title("Header"), group("Header", bound("", "Kind", s, "headerType", { read: () => x.kind, options: [["default", "Name and menu"], ["prominent", "Large name and menu"], ["custom", "Your own HTML"], ["none", "None"]], again: true }), x.kind === "custom" ? button("Edit as HTML", () => htmlDialog(s, "markdown"), "", { "data-keep": "html" }) : null, x.kind === "custom" || x.kind === "none" ? null : bound("checkbox", "Reach the edges of the window", s, "fullWidth")),
      x.kind === "custom" || x.kind === "none" ? null : [group("Name", bound("text", "Name of the site", s, "title", { hint: "Empty, it is the item's title." }), bound("checkbox", "Show the name", s, "showTitle", { read: v => v !== false })),
        group("Logo", pictureRow(x.logoFile || x.logo, logo, () => { s().logo = {}; s().logoUrl = ""; }), x.logoFile || x.logo ? bound("text", "Alternative text", () => { const p = s(); return p.logo && typeof p.logo === "object" ? p.logo : (p.logo = {}); }, "alt", { hint: "Read out when the name is not shown." }) : null),
        group("Menu", el("ol.sbList", {}, list.map((l, i) => el("li", {}, button(theirs(el("span"), S.plain(l.name) || l.url), () => menuDialog(i), "sbLink", { "data-keep": `m${i}` }), small("↑", t("Move {0} up", l.name), i === 0, () => change(() => { const a = links(); a.splice(i - 1, 0, a.splice(i, 1)[0]); }), `u${i}`), small("↓", t("Move {0} down", l.name), i === list.length - 1, () => change(() => { const a = links(); a.splice(i + 1, 0, a.splice(i, 1)[0]); }), `d${i}`), small("×", t("Take {0} out", l.name), false, () => change(() => { links().splice(i, 1); }), `x${i}`)))), button("Add a link", () => menuDialog(null), "", { "data-keep": "addlink" })),
        group("Social media", Object.entries(S.SOCIAL).map(([k, name]) => { const f = field("url", name, (social()[k] && social()[k].visible !== false && social()[k].url) || "", { attrs: { placeholder: "https://…" }, on: v => { if (v && !/^https?:\/\/\S+$/i.test(v)) { f.refuse("Give an address that begins with https://.", false); return; } change(() => { social()[k] = { ...(social()[k] || {}), url: v, visible: !!v }; }, { key: `s:${k}`, redrawPanel: false }); } }); f.input.dataset.keep = `s${k}`; f.e.querySelector("label").setAttribute("translate", "no"); return f.e; }))]];
  }
  function menuDialog(i) {
    const links = () => part("header").menuLinks, now = i === null ? {} : links()[i], name = field("text", "Words", S.plain(now.name)), to = linkFields(S.plain(now.url)), tab = field("checkbox", "Open it in a new tab", now.newTab === true);
    ask(i === null ? "Add a link to the menu" : "Link of the menu", [name, ...to.e, tab], [[i === null ? "Add" : "Use it", async () => {
      if (!name.value()) return name.refuse("Give the words of the link.");
      const url = to.read();
      if (!url) return false;
      const l = { ...now, name: name.value(), url, external: /^https?:/i.test(url), newTab: tab.value() };
      setTimeout(() => change(() => { if (i === null) links().push(l); else links()[i] = l; }));
      return true;
    }]]);
  }
  function footPanel() {
    const s = () => part("footer"), f = S.footerOf(st.data);
    return [title("Footer"), group("Footer", bound("", "Kind", s, "footerType", { read: () => f.kind, options: [["none", "Data feeds only"], ["custom", "Your own words"]], again: true, then: v => { if (v === "custom" && !S.plain(s().markdown)) s().markdown = `<p>${S.esc(st.item.title || "")}</p>`; } }), f.kind === "custom" ? button("Edit as HTML", () => htmlDialog(s, "markdown"), "", { "data-keep": "html" }) : null, hint("Under it the page gives the addresses of the site's data feeds, for data portals that harvest them."))];
  }

  // ---- the design, the pages, the check

  function designPanel() {
    const v = () => st.data.values || (st.data.values = {});
    if (!isSite()) {
      const of = P.siteItem();
      return [title("Page"), group("Page", bound("text", "Title", v, "title", { check: x => (x.trim() ? "" : "Give the page a title.") })),
        group("Site", el("p", {}, of ? theirs(el("span"), of.title || "") : "This page is in no site yet. Add it from a site's Pages."), of ? hint("Its header, colours and footer are the site's.") : null, of ? el("p", {}, el("a", { href: `/studio/site.html?id=${encodeURIComponent(of.id)}#mode=edit` }, "Open the site's builder")) : null)];
    }
    const th = S.themeOf(st.data), theme = p => () => { const x = v().theme || (v().theme = {}); return x[p] && typeof x[p] === "object" ? x[p] : (x[p] = {}); };
    const ink = (p, k, label) => bound("color", label, theme(p), k, { keep: `${p}.${k}`, read: () => th[p][k] });
    const face = (k, label) => field1("", label, th.fonts[k], { options: [["sans", "Without serifs"], ["serif", "With serifs"]], on: x => change(() => { const f = theme("fonts")(); f[k] = { family: x === "serif" ? "Noto Serif" : "Avenir Next" }; }) }, `f${k}`);
    const name = bound("text", "Web address", v, "subdomain", { read: () => S.nameOf(st.data), attrs: { dir: "ltr", spellcheck: "false", autocapitalize: "off", maxlength: "60" }, hint: "Small letters, digits and hyphens.", check: x => (x && S.nameWhy(x) ? "Use small letters, digits and hyphens, and begin and end with a letter or a digit." : ""), then: x => { shown.textContent = whole(x); clearTimeout(look); look = setTimeout(async () => { const input = name.querySelector("input"); if (x && input.value === x && await taken(x).catch(() => false) && input.isConnected) { input.setAttribute("aria-invalid", "true"); name.querySelector(".sbWhy").textContent = "Another site has this address."; } }, 500); } });
    let look = 0;
    const whole = x => `${location.origin}/sites/${x || P.itemId}`, shown = theirs(el("p.sbHint"), whole(S.nameOf(st.data)));
    shown.dir = "ltr";
    return [title("Design"), group("Site", bound("text", "Title", v, "title", { check: x => (x.trim() ? "" : "Give the site a title."), then: x => { part("header").title = x; } }), name, shown),
      group("What the site holds", groupBoxes(S.groupsOf(st.data), ids => S.setGroups(st.data, ids), "Groups"), hint("Every item shared with these groups is found on the site, by those it is shared with.")),
      group("Colours", ink("header", "background", "Header"), ink("header", "text", "Words of the header"), ink("body", "background", "Page"), ink("body", "text", "Words"), ink("body", "link", "Links"), ink("button", "background", "Buttons"), ink("button", "text", "Words of the buttons"), ink("footer", "background", "Footer"), ink("footer", "text", "Words of the footer")),
      group("Typefaces", face("base", "Words"), face("heading", "Headings")), group("Parts of every page", el("div.sbRow", {}, button("Header", () => choose("head", { focusPanel: true })), button("Footer", () => choose("foot", { focusPanel: true }))))];
  }

  const pagesNow = () => { const v = st.data.values; return Array.isArray(v.pages) ? v.pages : (v.pages = []); };
  const pageSlug = (name, not = null) => { const base = S.slug(name) || "page", had = pagesNow().filter(p => p.id !== not).map(p => p.slug); let s = base; for (let i = 2; had.includes(s); i++) s = `${base}-${i}`; return s; };
  function pagesPanel() {
    const all = S.pagesOf(st.data);
    return [title("Pages"), hint("Pages have the site's header and footer. Each is an item of its own, shared on its own."),
      el("ul.sbList.tall", {}, all.map(p => el("li", {}, theirs(el("strong"), p.title || p.slug), theirs(el("span.sbHint"), `/pages/${p.slug}`), el("div.sbRow", {},
        button("Edit", async () => { if (await save()) location.assign(`/studio/site.html?id=${encodeURIComponent(p.id)}#mode=edit`); }, "", { "aria-label": tl("Edit {0}", p.title), "data-keep": `e${p.id}` }), button("Rename", () => renameDialog(p), "", { "aria-label": tl("Rename {0}", p.title), "data-keep": `n${p.id}` }),
        button("Take off the site", () => { change(() => { const l = pagesNow(); l.splice(l.findIndex(x => x.id === p.id), 1); const h = part("header"); if (Array.isArray(h.menuLinks)) h.menuLinks = h.menuLinks.filter(x => x.url !== `/pages/${p.slug}`); }); P.heard(t("{0} is off the site. Undo puts it back.", p.title)); }, "", { "aria-label": tl("Take {0} off the site", p.title), "data-keep": `t${p.id}` }))))),
      el("div.sbRow", {}, button("New page", newPage, "", { "data-keep": "newpage" }), button("Add a page there is", () => itemDialog("page", addPage), "", { "data-keep": "addpage" }))];
  }
  const inMenu = (name, slug) => { const h = part("header"), l = Array.isArray(h.menuLinks) ? h.menuLinks : (h.menuLinks = []); l.push({ name, url: `/pages/${slug}`, external: false, newTab: false }); };
  function newPage() {
    const name = field("text", "Title", ""), menu = field("checkbox", "Put it in the site's menu", true);
    ask("New page", [name, menu], [["Add the page", async () => {
      if (!name.value()) return name.refuse("Give the page a title.");
      const slug = pageSlug(name.value()), doc = S.blank("page", name.value(), { site: { id: P.itemId, title: st.item.title } });
      doc.values.slug = slug;
      const made = await post(`/sharing/rest/content/users/${owner()}/addItem`, { type: "Site Page", title: name.value(), typeKeywords: S.keywords([], { slug }).join(","), text: JSON.stringify(doc) });
      setTimeout(() => { change(() => { pagesNow().push({ id: made.id, title: name.value(), slug }); if (menu.value()) inMenu(name.value(), slug); }); P.heard(t("The page is added. Until you share it, only you see it.")); });
      return true;
    }]]);
  }
  /** A page made earlier put on this site too, and told so, that it opens in this site's frame. */
  async function addPage(i) {
    if (pagesNow().some(p => p.id === i.id)) { P.heard(t("It is on the site already.")); return; }
    change(() => { pagesNow().push({ id: i.id, title: i.title, slug: pageSlug(i.title) }); });
    try {
      const data = await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(i.id)}/data`, { f: "json" });
      if (S.readable(data) && !(data.values.sites || []).some(s => (s.id || s) === P.itemId)) { data.values.sites = [...(data.values.sites || []), { id: P.itemId, title: st.item.title }]; await post(`/sharing/rest/content/users/${encodeURIComponent(i.owner)}/items/${encodeURIComponent(i.id)}/update`, { text: JSON.stringify(data) }); }
    } catch { /* somebody else's page is shown here all the same */ }
  }
  /** A page's own name, on its item, in its document and in its draft: what a list and the browser's title say. False when it could not be given. */
  async function retitle(id, name) {
    try {
      const item = await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(id)}`, { f: "json" }), data = await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(id)}/data`, { f: "json" }).catch(() => null), form = { title: name };
      if (item.title === name) return true;
      if (S.readable(data) && data.values.title !== undefined) { data.values.title = name; form.text = JSON.stringify(data); }
      await post(`/sharing/rest/content/users/${encodeURIComponent(item.owner)}/items/${encodeURIComponent(id)}/update`, form);
      // Its draft is what its builder opens, and publishing that gave the page its old name back (ux review 2, 2026-12-29).
      const files = await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(id)}/resources`, { f: "json" }).catch(() => null), draft = (S.hasDraft(item.typeKeywords) || !S.readable(data)) && files ? S.draftOf((files.resources || []).map(r => r.resource)) : null;
      const words = draft ? await Dash.api(`/sharing/rest/content/items/${encodeURIComponent(id)}/resources/${draft}`).catch(() => null) : null;
      if (S.readable(words)) { words.values.title = name; await post(`/sharing/rest/content/users/${encodeURIComponent(item.owner)}/items/${encodeURIComponent(id)}/updateResources`, { fileName: draft, text: JSON.stringify(words) }); }
      return true;
    } catch { return false; }
  }
  function renameDialog(p) {
    const name = field("text", "Title", p.title), at = field("text", "Web address", p.slug, { attrs: { dir: "ltr" }, hint: "What stands after /pages/. Links to the old address stop working." });
    ask("Rename the page", [name, at], [["Use it", async () => {
      if (!name.value()) return name.refuse("Give the page a title.");
      if (S.nameWhy(at.value())) return at.refuse("Use small letters, digits and hyphens, and begin and end with a letter or a digit.");
      if (pagesNow().some(x => x.id !== p.id && x.slug === at.value())) return at.refuse("Another page has this address.");
      const said = name.value(), to = at.value();
      setTimeout(() => {
        change(() => { const x = pagesNow().find(y => y.id === p.id); x.title = said; x.slug = to; for (const l of part("header").menuLinks || []) if (l.url === `/pages/${p.slug}`) { l.url = `/pages/${to}`; if (l.name === p.title) l.name = said; } });
        P.heard(t("The page is renamed. Its own title changes when you publish the site."));
      });
      return true;
    }]]);
  }

  const CHECKS = { "no-file": "It has no picture, so readers do not see it.", "no-alt": "It has no alternative text.", "no-words": "It has no words.", "no-item": "Nothing is chosen for it, so readers do not see it.", "no-link": "It has no address, so readers do not see it.", "no-value": "It has no data yet.", "no-groups": "The site has no groups, so its search finds nothing. Choose them under Design." };
  const checks = () => S.checks(st.data, st.kind);
  function checkPanel() {
    const all = checks();
    return [title("Check"), all.length ? hint("None of this stops you from publishing.") : el("p", {}, "Nothing to fix: no card is empty, and every picture has alternative text."),
      el("ul.sbList.tall", {}, all.map((c, i) => { const key = c.at ? keyOf(c.at) : null; return el("li", {}, theirs(el("strong", { id: `sbc${i}n` }), key ? `${nameOf(key)} · ${tl("Section {0}", c.at[0] + 1)}` : tl("Site")), el("span", { id: `sbc${i}w` }, CHECKS[c.why]),
        button("Go to it", () => { if (key) { choose(key); elOf(key)?.scrollIntoView({ block: "center" }); } else { mode = "design"; sel = null; mark(); drawPanel(); } panel.querySelector("h2").focus(); }, "", { id: `sbc${i}`, "aria-labelledby": `sbc${i} sbc${i}n sbc${i}w`, "data-keep": `c${i}` })); }))];
  }
  function buttons() {
    const off = (id, no) => { const b = document.getElementById(id); if (no) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled"); };
    off("sbUndo", !past.length); off("sbRedo", !ahead.length);
    const n = checks().length, c = document.getElementById("sbChecks");
    c.textContent = n ? String(n) : ""; c.hidden = !n;
  }

  function publishDialog() {
    const n = checks().length, access = st.item.access, site = isSite(), ids = [];
    for (const s of S.sectionsOf(st.data)) for (const r of s.rows) for (const c of r.cards) { const x = c.set; ids.push(x.webmap, x.webscene, x.surveyId, c.kind === "app" ? x.itemId : null, ...(c.kind === "gallery" ? S.askOf(x).ids : [])); }
    if (site) ids.push(...S.pagesOf(st.data).map(p => p.id));
    const less = el("p", { hidden: true });
    Dash.lessShared(ids.filter(Boolean), access).then(all => { if (all.length) { less.textContent = t(site ? "Some who can open the site cannot open what it shows. Share this as widely: {0}." : "Some who can open the page cannot open what it shows. Share this as widely: {0}.", all.map(x => `\u2068${x}\u2069`).join(", ")); less.hidden = false; } }).catch(() => {});
    const who = { public: site ? "The site is shared with everyone." : "The page is shared with everyone.", org: site ? "The site is shared with your organization." : "The page is shared with your organization.", shared: site ? "The site is shared with groups." : "The page is shared with groups." };
    const d = ask("Publish", [el("p", {}, st.published ? "Readers get what you see here in place of what was published before." : "Readers get what you see here."), n ? el("p", {}, n === 1 ? t("The check found 1 thing to fix.") : t("The check found {0} things to fix.", n)) : null,
      el("p", {}, who[access === "account" ? "org" : access] || (site ? "Only you can open the site. Share it from its item page once it is published." : "Only you can open the page. Share it from its item page once it is published.")), less], [["Publish", async says => {
      if (!(await publish(says))) { if (stopped) says.textContent = HALTED; else if (!says.textContent || /^Publishing/.test(says.textContent)) says.textContent = status.textContent; return false; }
      const at = P.siteData() && S.nameOf(P.siteData()), slug = !site && S.slug(st.data.values.slug || st.data.values.title);
      const open1 = at && !S.nameWhy(at) ? `/sites/${encodeURIComponent(at)}${slug ? `/pages/${encodeURIComponent(slug)}` : ""}` : `/studio/site.html?id=${encodeURIComponent(P.itemId)}`;
      d.box.querySelector(".sbBody").replaceChildren(el("p", {}, "Published."), el("p", {}, el("a", { href: open1, target: "_blank", rel: "noopener" }, site ? "Open the site as a reader" : "Open the page as a reader"), " · ", el("a", { href: `/studio/item/${encodeURIComponent(P.itemId)}` }, "Item details and sharing")));
      says.textContent = "";
      const foot = d.box.querySelector(".sbFoot"); foot.querySelector(".primary").remove(); foot.querySelector("button").textContent = "Close"; d.box.querySelector("a").focus();
      P.heard(tl("Published."));
      return false;
    }]]);
  }

  // ------------------------------------------------------------------------------------------------------- opening

  const menuItems = () => [...bar.querySelectorAll("#sbRest button")].filter(b => b.getClientRects().length && b.getAttribute("aria-disabled") !== "true");
  const menu = on => { bar.classList.toggle("more", on); document.getElementById("sbMore").setAttribute("aria-expanded", String(on)); if (on) menuItems()[0]?.focus(); };

  function open(page) {
    P = page; st = P.state; el = P.el; theirs = P.theirs;
    document.head.append(el("link", { rel: "stylesheet", href: "story-builder.css" }), el("link", { rel: "stylesheet", href: "site-builder.css" }));
    stamp = st.item.modified;
    if (st.draft) known = S.copy(st.data);
    // A document read as published is worked on as a copy of its own.
    st.data = S.copy(st.data);
    noteFiles(st.data); noteFiles(st.published);
    try { document.execCommand("defaultParagraphSeparator", false, "p"); } catch { /* the browser's own */ }
    const host = document.getElementById("stBuild"), tool = (id, name, fn, attrs = {}) => button(name, fn, "", { id, ...attrs });
    host.hidden = false;
    status = el("p", { id: "sbSays" });
    const go = m => { mode = m; sel = null; mark(); drawPanel(); openPanel(true); panel.querySelector("h2").focus(); };
    const modeButton = (m, ...name) => el("button", { type: "button", "data-mode": m, "aria-pressed": "false", onclick: () => go(m) }, ...name);
    bar = el("div", { id: "sbBar" }, el("a", { id: "sbHome", href: `/studio/item/${encodeURIComponent(P.itemId)}`, "aria-label": t("Leave the builder") }, "←"), theirs(el("strong", { id: "sbTitle" }), st.item.title || ""), status,
      el("div.sbBarEnd", { role: "toolbar", "aria-label": t("Builder") }, tool("sbUndo", "Undo", undo, { "aria-keyshortcuts": "Control+Z" }), el("div", { id: "sbRest" }, tool("sbRedo", "Redo", redo, { "aria-keyshortcuts": "Control+Y" }), modeButton("design", "Design"), isSite() ? modeButton("pages", "Pages") : null, modeButton("check", el("span", {}, "Check"), " ", el("span.sbCount", { id: "sbChecks" })),
        tool("sbPreview", "Preview", async () => { if (await save()) window.open(`/studio/site.html?id=${encodeURIComponent(P.itemId)}&draft=true`, "_blank", "noopener"); }), el("button", { type: "button", id: "sbPanelShow", "aria-expanded": "true", "aria-controls": "sbPanel", onclick: () => { const on = panel.classList.contains("shut"); openPanel(on); if (on) panel.querySelector("h2")?.focus(); } }, "Settings")),
        tool("sbPublish", "Publish", publishDialog, { class: "primary" }), el("button", { type: "button", id: "sbMore", "aria-expanded": "false", "aria-controls": "sbRest", "aria-label": t("More tools"), onclick: () => menu(!bar.classList.contains("more")) }, "⋯")));
    host.addEventListener("click", e => { if (e.target.closest("#sbRest button") && bar.classList.contains("more")) { menu(false); if (document.activeElement === e.target.closest("button") || document.activeElement === document.body) bar.querySelector("#sbMore").focus(); } });
    bar.addEventListener("keydown", e => { if (!bar.classList.contains("more")) return;
      const all = menuItems(), i = all.indexOf(document.activeElement), to = { ArrowDown: (i + 1) % all.length, ArrowUp: (i - 1 + all.length) % all.length, Home: 0, End: all.length - 1 }[e.key];
      if (to !== undefined) { e.preventDefault(); all[to].focus(); }
      if (e.key === "Escape") { e.preventDefault(); menu(false); bar.querySelector("#sbMore").focus(); } });
    document.addEventListener("pointerdown", e => { if (bar.classList.contains("more") && !e.target.closest("#sbRest, #sbMore")) menu(false); });
    bar.addEventListener("focusout", e => { if (e.relatedTarget && bar.classList.contains("more") && !e.relatedTarget.closest("#sbRest, #sbMore")) menu(false); });
    panel = el("aside", { id: "sbPanel", "aria-label": t("Settings") }, el("div.sbPanelBar", {}, el("button", { type: "button", onclick: closePanel }, "Close")), el("div.sbPanelIn"));
    tools = el("div", { id: "sbTools", hidden: true, "aria-hidden": "true" }, [["add", "+", "Add after"], ["up", "↑", "Move earlier"], ["down", "↓", "Move later"], ["remove", "×", "Delete"]].map(([a, sign, name]) => el("button", { type: "button", tabindex: "-1", title: name, onmousedown: e => e.preventDefault(), onclick: () => ACTS[a]() }, sign)));
    host.append(bar, panel);
    document.body.append(tools);
    if (NARROW.matches) openPanel(false);
    for (const m of [NARROW, LOW]) m.addEventListener("change", () => openPanel(!NARROW.matches || !panel.classList.contains("shut")));

    st.onDrawn = decorate;
    const m = main();
    document.addEventListener("click", e => {
      const on = e.target.closest("#stMain, #shHead, #shFoot");
      if (!on) return;
      // A link of the site is words here, not a way out of the builder.
      if (e.target.closest("a")) e.preventDefault();
      if (e.target.closest(".sbAdd, .sbHandle") || stopped) return;
      if (on !== m) { if (isSite()) choose(on.id === "shHead" ? "head" : "foot"); return; }
      const card = e.target.closest("[data-card]"), section = e.target.closest("[data-section]");
      if (card) choose(`c:${card.dataset.card}`); else if (section) choose(`s:${section.dataset.section}`);
    });
    m.addEventListener("focusin", e => { const c = e.target.closest("[data-card]"); if (c && e.target.isContentEditable && `c:${c.dataset.card}` !== sel) choose(`c:${c.dataset.card}`); });
    m.addEventListener("input", e => { const c = e.target.closest("[data-card][contenteditable=true]"); if (c) { typed(c); mark(); } });
    m.addEventListener("paste", onPaste);
    m.addEventListener("drop", e => { if (e.target.closest("[contenteditable=true]")) e.preventDefault(); });
    document.addEventListener("keydown", onKey);
    document.addEventListener("selectionchange", keepRange);
    panel.addEventListener("keydown", e => { if (e.key !== "Escape") return; if (sel && elOf(sel)) { e.preventDefault(); if (NARROW.matches) openPanel(false); focusOn(sel); } else if (NARROW.matches) { e.preventDefault(); closePanel(); } });
    window.addEventListener("resize", mark);
    new ResizeObserver(() => mark()).observe(m);
    window.addEventListener("online", () => { if (dirty && !stopped) save(); });
    window.addEventListener("beforeunload", e => { if (dirty || saving) { e.preventDefault(); e.returnValue = ""; } });
    say(st.draft ? "Draft opened." : st.published ? "What is published is opened. Your changes are a draft until you publish." : "");
    drawPanel();
    buttons();
    // The groups a member can name: those they are in.
    Dash.api("/sharing/rest/community/self", { f: "json" }).then(s => { groups = (s.groups || []).map(g => ({ id: g.id, title: g.title })).sort((a, b) => a.title.localeCompare(b.title));
      const its = S.groupsOf(P.siteData() || {}); groups = [...groups.filter(g => its.includes(g.id)), ...groups.filter(g => !its.includes(g.id))]; drawPanel(); }).catch(() => {});
  }

  /** The page is drawn: the reader's keyboard starts at its first card. */
  function ready() {
    const e = main().querySelector("[data-card]") || main().querySelector(".sbAdd");
    if (e) { e.focus({ preventScroll: true }); if (e.isContentEditable) caret(e, false); }
  }

  window.GraticulaSiteBuilder = { open, ready, undo, redo, save };
})();
