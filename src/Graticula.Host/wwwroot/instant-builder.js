/*
  Instant Apps' settings — ADR-384 §5.7: what instant-core.js says a template asks, as a form beside the app itself. The
  app is drawn by its own page in a frame, given the answers as they change; the answers are kept as the item's draft
  and become the app when they are published, as ArcGIS keeps them (`values.draft`, storymap-format.md §7).

  One global, GraticulaInstantBuilder.
*/
(function () {
  "use strict";

  const I = window.GraticulaInstant, D = window.GraticulaDashboard, Dash = window.GraticulaDashboardPage;
  let P = null, template = "", values = {}, data = null, stamp = null, dirty = false, saving = null, timer = 0, stopped = false;
  let layers = [], layersRead = false, frame = null, ready = false, ids = 0, publishedText = "";
  let host, form, status, shownAs;
  const t = (s, ...a) => String(s).replace(/\{(\d+)\}/g, (m, i) => (a[i] ?? m));
  const tn = (s, ...a) => P.tn(s, ...a);

  function el(name, attrs = {}, ...kids) {
    const [tag, ...classes] = name.split(".");
    const e = document.createElement(tag || "div");
    if (classes.length) e.className = classes.join(" ");
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v === true ? "" : v);
    }
    e.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
    return e;
  }
  /** Children put in a box, those that are nothing left out: `append` itself writes "null". */
  const add = (box, ...kids) => box.append(...kids.flat(Infinity).filter(k => k !== null && k !== undefined && k !== false));
  const theirs = (name, words, attrs = {}) => { const e = el(name, { translate: "no", dir: "auto", ...attrs }); e.textContent = words; return e; };

  // -------------------------------------------------------------------------------------------------- the answers

  const answer = key => I.valueOf(template, values, key);
  const text = v => (typeof v === "string" ? v : "");
  const list = v => (Array.isArray(v) ? v : []);

  /** An answer changed: kept, drawn in the preview a moment later, and saved after that. */
  function set(key, value, { redraw = false } = {}) {
    if (value === undefined || value === "") { if (value === "" && key in values) values[key] = ""; else delete values[key]; } else values[key] = value;
    dirty = true;
    showRefusal();
    sayState();
    clearTimeout(timer);
    timer = setTimeout(save, 1500);
    preview(/^splash/.test(key) ? "welcome" : /^cover/.test(key) ? "cover" : "keep");
    if (redraw) draw(key);
  }
  let shows = 0;
  function preview(open) {
    clearTimeout(shows);
    shows = setTimeout(() => {
      if (!ready || !frame.contentWindow || !frame.contentWindow.GraticulaInstantFrame) return;
      frame.contentWindow.GraticulaInstantFrame.apply(JSON.parse(JSON.stringify(values)), open);
    }, 350);
  }

  const owner = () => encodeURIComponent((P.state.item && P.state.item.owner) || (P.state.me && P.state.me.name) || "");
  const update = fields => Dash.api(`/sharing/rest/content/users/${owner()}/items/${encodeURIComponent(P.itemId)}/update`, { f: "json", ...fields }, { method: "POST" });
  const itemNow = () => Dash.api(`/sharing/rest/content/items/${encodeURIComponent(P.itemId)}`, { f: "json" });
  /** The bar's line. Spoken where it matters — a refusal, a failure, what is saved in the end — and not at each step on the way. */
  const say = (words, bad = false, speak = bad) => { status.textContent = words; status.classList.toggle("bad", bad); if (speak) P.heard(window.GraticulaI18n ? window.GraticulaI18n.t(words) : words); };
  const said = (which, answers) => JSON.stringify([which, Object.entries({ ...answers, datePublished: undefined }).sort(([a], [b]) => (a < b ? -1 : 1))]);
  const live = which => said(which, I.read(data).values);
  let spoken = false;     // the state is said once a saving has ended, not as the page opens or as somebody types
  /** Why the app was not published, beside the setting it is about until that is mended: neither a saving nor its end writes over it. */
  let refused = "";
  function refuse(lack) { refused = lack; say(I.LACKS[lack][0], true); toSetting(I.LACKS[lack][1], I.LACKS[lack][2]); showRefusal(); }
  function showRefusal() {
    const why = document.getElementById("gbWhy");
    if (refused && I.missing(template, values, layersRead ? layers : null) !== refused) { refused = ""; if (!stopped && !tries) status.classList.remove("bad"); }
    const to = refused && settingOf(I.LACKS[refused][1], I.LACKS[refused][2]);
    if (why && why.dataset.lack === refused && why.previousElementSibling === to) return;
    if (why) { const was = form.querySelector('[aria-describedby~="gbWhy"]'); if (was) { was.removeAttribute("aria-invalid"); if (was.dataset.said) was.setAttribute("aria-describedby", was.dataset.said); else was.removeAttribute("aria-describedby"); } why.remove(); }
    if (!to) return;
    to.dataset.said = to.getAttribute("aria-describedby") || "";
    to.setAttribute("aria-describedby", `gbWhy ${to.dataset.said}`.trim());
    if (to.matches("select, input")) to.setAttribute("aria-invalid", "true");
    to.after(el("p.gbWhy", { id: "gbWhy", "data-lack": refused }, I.LACKS[refused][0]));
  }
  function sayState() {
    if (stopped || tries || refused) return;       // while the connection is away the bar goes on saying so
    const same = publishedText && publishedText === said(template, values);
    say(dirty ? "Not saved yet." : same ? "What is shown here is published." : publishedText ? "The draft is saved. Readers see the app as you last published it." : "The draft is saved. Nobody else sees the app until you publish it.", false, !dirty && spoken);
  }

  /** Writes the item, once nobody else did since this page last read it. */
  async function write(publish) {
    const now = await itemNow();
    if (stamp !== null && now.modified !== stamp) {
      stopped = true;
      say("This app was changed in another tab or by someone else, so saving stopped here. Reload the page to go on from that version.", true);
      throw Object.assign(new Error("changed elsewhere"), { said: true });
    }
    const next = I.write(data, { template, values, publish });
    const keys = [...new Set([...(now.typeKeywords || []).filter(k => !/^(sourceId#instant_app_|graticulaInstant:)/i.test(k)), ...I.keywordsFor(template)])];
    await update({ text: JSON.stringify(next), ...(publish ? { url: location.origin + I.addressFor(template, P.itemId), typeKeywords: keys.join(",") } : {}) });
    data = next;
    if (publish) publishedText = live(template);
    const after = await itemNow();
    stamp = after.modified; P.state.item = after;
  }
  let again = 0, tries = 0;     // a failed saving is tried again after 5, 15 and then every 30 seconds, and once the connection is back
  async function save() {
    clearTimeout(timer);
    clearTimeout(again);
    if (stopped || !dirty) return !stopped;
    if (saving) { await saving.catch(() => {}); return save(); }
    dirty = false;
    if (!tries && !refused) say("Saving…");
    saving = write(false);
    try { await saving; tries = 0; spoken = true; sayState(); spoken = false; return true; }
    catch (e) { dirty = true; if (!e.said) { say(e.status ? t("Not saved: {0}. Trying again.", String(e.message || "").replace(/\.+$/, "")) : "Not saved: no connection. Trying again.", true); again = setTimeout(save, [5000, 15000, 30000][Math.min(tries++, 2)]); } return false; }
    finally { saving = null; }
  }
  async function publish(b) {
    if (b.getAttribute("aria-disabled") === "true" || stopped) return;
    const lack = I.missing(template, values, layersRead ? layers : null);
    if (lack) { refuse(lack); return; }
    b.setAttribute("aria-disabled", "true");
    try {
      clearTimeout(timer);
      if (saving) await saving.catch(() => {});
      say("Publishing…");
      saving = write(true);
      await saving;
      dirty = false;
      say("Published. Whoever the app is shared with sees it now.", false, true);
      const def = I.templateDef(template), shown = def.of.includes("map") || def.of.includes("scene") ? [I.sourceOf(template, values).id] : I.itemsNamed(values).map(i => i.id);
      // The layers of its map as well: a map everyone may open can stand on a layer only its owner may read.
      const less = [...new Set([...await Dash.lessShared([...shown, ...layers.map(l => l.op && l.op.itemId)], P.state.item.access).catch(() => []), ...await unread()])];
      if (less.length) say(t("Published, but some who can open the app cannot open what it shows. Share this as widely: {0}.", less.map(x => `\u2068${x}\u2069`).join(", ")), true);
    } catch (e) { if (!e.said) say(t("The app was not published: {0}", e.message || ""), true); }
    finally { saving = null; b.removeAttribute("aria-disabled"); }
  }

  /** The map's layers that somebody who is not signed in cannot read, for an app everyone may open: asked as they would ask. */
  async function unread() {
    if (P.state.item.access !== "public") return [];
    const asked = await Promise.all(layers.filter(l => l.url && new URL(l.url, location.href).origin === location.origin).map(async l => {
      try { const r = await fetch(`${l.url}?f=json`, { credentials: "omit" }), a = await r.json(); return r.ok && !a.error ? null : l.title; } catch { return null; }
    }));
    return asked.filter(Boolean);
  }

  // ----------------------------------------------------------------------------------------------------- the form

  /** One labelled control; `on` gets its value as it changes. */
  function field(type, label, value, on, { hint = "", options = null, groups = [], attrs = {}, own = false, late = false } = {}) {
    const id = `gb${++ids}`;
    const option = ([v, name, theirsToo]) => { const o = el("option", { value: v }, name); if (theirsToo) o.setAttribute("translate", "no"); return o; };
    const input = options ? el("select", { id, ...attrs }, options.map(option), groups.map(([name, more]) => el("optgroup", { label: name }, more.map(option))))
      : el("input", { id, type, dir: type === "text" ? "auto" : null, ...attrs });
    if (type === "checkbox") input.checked = !!value; else input.value = value ?? "";
    const note = hint ? el("p.gbHint", { id: `${id}h` }, hint) : null;
    if (note) input.setAttribute("aria-describedby", `${id}h`);
    input.addEventListener(options || type === "checkbox" || late ? "change" : "input", () => on(type === "checkbox" ? input.checked : input.value, input));
    const name = own ? theirs("span", label) : el("span", {}, label);
    return type === "checkbox" ? el("div.gbField.check", {}, el("label", { for: id }, input, name), note) : el("div.gbField", {}, el("label", { for: id }, name), input, note);
  }
  /** What is wrong with a number, under its field; an empty text takes it away. */
  function wrong(input, words) {
    const id = `${input.id}w`, was = document.getElementById(id);
    if (was) was.remove();
    if (!words) { input.removeAttribute("aria-invalid"); if (input.getAttribute("aria-describedby") === id) input.removeAttribute("aria-describedby"); return; }
    input.after(el("p.gbWhy", { id, role: "alert" }, words));
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", id);
  }
  const button = (words, fn, cls = "button") => el(cls, { type: "button", onclick: e => fn(e.currentTarget) }, words);
  /** A list's row with what moves and removes it. */
  function rowTools(all, i, name, done, group = "row") {
    // The keyboard stays with the row that moved, or on the one that took a removed row's place.
    const after = (to, words) => {
      done(to);
      const at = form.querySelector(`[data-row="${CSS.escape(`${group}|${to}`)}"]`);
      const b = at && ([...at.children].find(x => x.dataset.does === words) || at.firstElementChild);
      if (b) b.focus();
    };
    const move = by => { const [x] = all.splice(i, 1); all.splice(i + by, 0, x); after(i + by, by < 0 ? "up" : "down"); };
    const said = (b, words, does) => { b.setAttribute("aria-label", t(words, name)); b.dataset.does = does; b.dataset.says = words; return b; };
    return el("span.gbRowTools", { "data-row": `${group}|${i}` }, i > 0 ? said(button("↑", () => move(-1)), "Move “{0}” up", "up") : null, i < all.length - 1 ? said(button("↓", () => move(1)), "Move “{0}” down", "down") : null,
      said(button("×", () => { all.splice(i, 1); after(Math.min(i, all.length - 1), "remove"); }), "Remove “{0}”", "remove"));
  }
  const fieldsOf = (l, numbers) => list(l && l.info && l.info.fields).filter(f => (numbers ? /Integer|Double|Single|SmallInteger/.test(f.type) : /Integer|Double|Single|String|Date|OID/.test(f.type)));
  const feature = () => layers.filter(l => l.info && l.info.geometryType);
  const layerName = id => (layers.find(l => l.id === String(id)) || {}).title || String(id);

  /** A small editor for words with a few looks: bold, italic, a list, a link. What it holds is cleaned as it is read. */
  function richField(label, html, on, hint) {
    const id = `gb${++ids}`;
    const area = el("div.gbRich", { id, contenteditable: "true", role: "textbox", "aria-multiline": "true", "aria-labelledby": `${id}l`, translate: "no", dir: "auto" });
    area.innerHTML = D.sanitizeHtml(/<\w/.test(html) ? html : html ? `<p>${D.escapeHtml(html)}</p>` : "");
    const tell = () => { const x = D.sanitizeHtml(area.innerHTML); on(area.textContent.trim() || /<img/i.test(x) ? x : ""); };
    area.addEventListener("input", tell);
    // What is pasted comes in as its words.
    area.addEventListener("paste", e => { e.preventDefault(); document.execCommand("insertText", false, (e.clipboardData || { getData: () => "" }).getData("text/plain")); });
    const run = (cmd, value) => { area.focus(); document.execCommand(cmd, false, value); tell(); };
    const tool = (name, face, fn) => { const b = button(face, fn); b.setAttribute("aria-label", tn(name)); b.title = tn(name); b.addEventListener("mousedown", e => e.preventDefault()); return b; };
    const link = field("url", "Address the words chosen open", "", () => {}, { attrs: { placeholder: "https://" } });
    link.hidden = true;
    let range = null;
    const go = button("Make the link", () => {
      const u = D.safeUrl(link.querySelector("input").value);
      if (!u || !/^https?:/i.test(u) || !range) { link.querySelector("input").setAttribute("aria-invalid", "true"); link.querySelector("input").focus(); return; }
      const s = getSelection(); s.removeAllRanges(); s.addRange(range);
      link.hidden = true; run("createLink", u);
    });
    add(link, go);
    const bar = el("div.gbTools", { role: "group", "aria-label": tn("Look of the words") }, tool("Bold", "B", () => run("bold")), tool("Italic", "I", () => run("italic")), tool("List", "•", () => run("insertUnorderedList")),
      tool("Link", "↗", () => { const s = getSelection(); if (!s.rangeCount || s.isCollapsed || !area.contains(s.anchorNode)) { P.heard(tn("Choose the words of the link first.")); return; } range = s.getRangeAt(0).cloneRange(); link.hidden = false; link.querySelector("input").focus(); }));
    return el("div.gbField", {}, el("span.gbLabel", { id: `${id}l` }, label), bar, area, link, hint ? el("p.gbHint", {}, hint) : null);
  }

  /** The control one setting is. */
  function control(s) {
    const v = answer(s.key);
    if (s.kind === "switch") return field("checkbox", s.label, v === undefined ? s.default === true : v === true, x => set(s.key, x, { redraw: true }), { hint: s.hint });
    if (s.kind === "line") return field(s.address ? "url" : "text", s.label, text(v), x => set(s.key, x), { attrs: { maxlength: "500", placeholder: s.item ? (P.state.item && P.state.item.title) || "" : s.hint ? tn(s.hint) : null } });
    if (s.kind === "rich") return richField(s.label, text(v), x => set(s.key, x), s.hint);
    if (s.kind === "number") return field("number", s.label, v ?? s.default ?? "", (x, input) => { const n = Number(x), good = x !== "" && n >= (s.min ?? -Infinity) && n <= (s.max ?? Infinity); wrong(input, good ? "" : t("A number from {0} to {1}. The app keeps the last one that fits.", s.min, s.max)); if (good) set(s.key, n); }, { attrs: { min: s.min, max: s.max } });
    if (s.kind === "choice") return field("", s.label, s.options.some(([o]) => o === v) ? v : s.default || s.options[0][0], x => set(s.key, x, { redraw: true }), { options: s.options, hint: s.hint });
    if (s.kind === "range") {
      const r = v && typeof v === "object" ? v : {}, one = (k, name) => field("number", name, r[k] ?? "", (x, input) => {
        const next = { ...(answer(s.key) || {}) };
        if (x === "") delete next[k]; else next[k] = Number(x);
        const { minimum: a, maximum: b, default: at } = next, has = Number.isFinite;
        for (const i of input.closest("fieldset").querySelectorAll("input")) wrong(i, "");
        wrong(input, has(a) && has(b) && a >= b ? "The least has to be less than the most." : has(at) && ((has(a) && at < a) || (has(b) && at > b)) ? "The start has to be between the least and the most." : "");
        set(s.key, next);
      }, { attrs: { step: "any" } });
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), el("div.gbThree", {}, one("minimum", "Least"), one("maximum", "Most"), one("default", "At the start")));
    }
    if (s.kind === "layers") {
      const named = new Set(I.layersNamed(v).map(l => l.id)), all = feature();
      const kept = I.layersNamed(v);
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), s.hint ? el("p.gbHint", {}, s.hint) : null, all.length ? null : el("p.gbHint", {}, "This map has no layers with features."),
        all.map(l => field("checkbox", l.title, named.has(l.id), on => {
          const next = s.single && on ? [{ id: l.id, fields: [] }] : [...kept.filter(x => x.id !== l.id), ...(on ? [{ id: l.id, fields: [] }] : [])];
          set(s.key, { layers: next }, { redraw: true });
        }, { own: true })));
    }
    if (s.kind === "layerfield") {
      const now = I.layersNamed(v)[0] || { id: "", fields: [] }, l = layers.find(x => x.id === now.id);
      const put = (id, f) => set(s.key, id ? { layers: [{ id, fields: f ? [f] : [] }] } : undefined, { redraw: true });
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), field("", "Layer", now.id, x => put(x, ""), { options: [["", "Choose one"], ...feature().map(x => [x.id, x.title, true])] }),
        l ? field("", "Field", now.fields[0] || "", x => put(now.id, x), { options: [["", "Choose one"], ...fieldsOf(l, s.numbers).map(f => [f.name, f.alias || f.name, true])] }) : null);
    }
    if (s.kind === "colours") {
      const look = I.lookOf(values), put = (k, x) => { const c = values.customTheme && typeof values.customTheme === "object" ? values.customTheme : {}; const colours = { ...(c.themeColors || {}), [k]: x }; if (!x) delete colours[k]; set(s.key, { ...c, themeColors: colours }); own.hidden = false; };
      const own = button("Studio's own colours", () => { const c = { ...(values.customTheme || {}) }; delete c.themeColors; delete c.themes; set(s.key, c, { redraw: true }); });
      own.hidden = !(look.background || look.text || look.accent);
      const one = (k, name, start) => { const f = field("color", name, look[k] && /^#[0-9a-f]{6}$/i.test(look[k]) ? look[k] : start, x => put(k, x)); return f; };
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), el("div.gbThree", {}, one("background", "Behind it", "#1565d8"), one("text", "Its words", "#ffffff"), one("accent", "Buttons", "#1565d8")),
        own);
    }
    if (s.kind === "cover") {
      const c = v && typeof v === "object" ? v : {}, put = (k, x) => set(s.key, { ...(answer(s.key) || {}), [k]: x });
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), field("text", "Title", text(c.title || c.titleText), x => put("title", x)), field("text", "Subtitle", text(c.subtitle || c.subtitleText), x => put("subtitle", x)),
        richField("Words", text(c.descriptionText), x => put("descriptionText", x)), field("text", "Button", text(c.buttonText || c.entryButtonText), x => put("buttonText", x), { attrs: { placeholder: tn("Enter the app") } }),
        field("", "Place of the words", text(c.textPosition) || "center", x => put("textPosition", x), { options: [["start", "Start"], ["center", "Middle"], ["end", "End"]] }),
        field("url", "Picture behind it: address", c.backgroundType === "image" ? text(c.backgroundImage && c.backgroundImage.url) : "", x => { const u = D.safeUrl(x); set(s.key, { ...(answer(s.key) || {}), backgroundType: u ? "image" : "color", backgroundImage: u ? { url: u } : null }); },
          { late: true, hint: "A picture on another site is shown only where the administrator allows that site." }),
        el("div.gbThree", {}, field("color", "Behind it", /^#[0-9a-f]{6}$/i.test(c.backgroundColor || "") ? c.backgroundColor : "#0b5a94", x => put("backgroundColor", x)), field("color", "Its words", /^#[0-9a-f]{6}$/i.test(c.titleColor || "") ? c.titleColor : "#ffffff", x => set(s.key, { ...(answer(s.key) || {}), titleColor: x, subtitleColor: x }))));
    }
    if (s.kind === "filters") return filtersField(s, v);
    if (s.kind === "languages") return languagesField(s, v);
    if (s.kind === "charts") {
      const all = feature().flatMap(l => list(l.op.charts).map(c => ({ key: `${l.id}|${c.id}`, name: (window.GraticulaCharts && window.GraticulaCharts.choiceOf(c).title) || l.title })));
      const named = list(v && v.charts ? v.charts : v).map(String);
      return el("fieldset.gbSet", {}, el("legend", {}, s.label), el("p.gbHint", {}, all.length ? s.hint : "This map has no charts. Make one in the map viewer: a layer's Charts."),
        all.map(c => field("checkbox", c.name, named.includes(c.key), on => set(s.key, { charts: on ? [...named.filter(k => k !== c.key), c.key] : named.filter(k => k !== c.key) }, { redraw: true }), { own: true })));
    }
    if (s.kind === "places" || s.kind === "slides") return placesField(s, v);
    if (s.kind === "items") return itemsField(s);
    if (s.kind === "group") {
      const box = field("", s.label, text(v), x => set(s.key, x || undefined, { redraw: true }), { options: [["", "No group"]], hint: s.hint });
      const select = box.querySelector("select");
      Dash.api(`/sharing/rest/community/users/${encodeURIComponent((P.state.me && P.state.me.name) || "")}`, { f: "json" }).then(u => {
        for (const g of list(u.groups)) add(select, theirs("option", g.title || g.id, { value: g.id }));
        if (text(v) && ![...select.options].some(o => o.value === v)) add(select, theirs("option", String(v), { value: v }));
        select.value = text(v);
      }).catch(() => {});
      return box;
    }
    return null;
  }

  // ---- languages

  const languageName = v => { try { return new Intl.DisplayNames([document.documentElement.lang || "en"], { type: "language" }).of(v) || v; } catch { return v; } };
  /** The app's own language, the others it is offered in, and each one's words: only for what the app says now. */
  function languagesField(s, v) {
    const c = v && typeof v === "object" ? v : {}, main = I.LOCALES.includes(c.defaultLocale) ? c.defaultLocale : (document.documentElement.lang || "en").slice(0, 2);
    const all = list(c.locales).filter(l => l && l.locale && l.locale !== main).map(l => ({ ...l }));
    const put = (redraw, first = main) => set(s.key, { ...c, defaultLocale: first, locales: [{ locale: first }, ...all.filter(l => l.locale !== first)] }, { redraw });
    const named = I.LOCALES.map(x => [x, languageName(x), true]).sort((a, b) => a[1].localeCompare(b[1], document.documentElement.lang || undefined));
    const box = el("fieldset.gbSet", {}, el("legend", {}, s.label), field("", "The app is written in", main, x => put(true, x), { options: named }));
    const says = I.settingsOf(template, I.sceneOf(template, values)).flatMap(p => p.items).filter(x => I.WORDS.includes(x.key) && (x.key === "title" || text(answer(x.key)).trim()) && (x.key === "title" || !x.when || (x.when === "header" ? answer("header") !== false : answer(x.when) === true)));
    const cover = answer("coverPage") === true && answer("coverPageConfig") || {};
    all.forEach((l, n) => {
      const name = languageName(l.locale), words = l.words = { ...(l.words || {}) }, held = words.cover = { ...(words.cover || {}) };
      const one = (x, now, at) => {
        const on = y => { if (y) at[x.key] = y; else delete at[x.key]; put(false); };
        return x.kind === "rich" ? richField(x.label, text(at[x.key]), on) : field("text", x.label, text(at[x.key]), on, { attrs: { maxlength: "500", placeholder: D.stripTags(now).slice(0, 120) } });
      };
      const open = el("details.gbWords", {}, el("summary", {}, "Its words"), el("p.gbHint", {}, "What you leave empty is shown in the app's own language."),
        says.map(x => one(x, text(answer(x.key)) || (P.state.item && P.state.item.title) || "", words)),
        [["title", "Cover page: title"], ["subtitle", "Cover page: subtitle"], ["descriptionText", "Cover page: words", "rich"], ["buttonText", "Cover page: button"]]
          .filter(([k]) => text(cover[k]).trim()).map(([key, label, kind]) => one({ key, label, kind }, text(cover[key]), held)));
      open.querySelector("summary").setAttribute("aria-label", t("Words in {0}", name));
      open.open = opened.has(`words|${l.locale}`);
      open.addEventListener("toggle", () => { if (open.open) opened.add(`words|${l.locale}`); else opened.delete(`words|${l.locale}`); });
      add(box, el("div.gbRow", {}, theirs("span.gbRowName", name), rowTools(all, n, name, () => put(true), "language")), open);
    });
    const taken = new Set([main, ...all.map(l => l.locale)]);
    add(box, field("", "Add a language", "", x => { if (!x) return; all.push({ locale: x, words: {} }); opened.add(`words|${x}`); put(true); }, { options: [["", "Choose one"], ...named.filter(([x]) => !taken.has(x))] }));
    return box;
  }

  // ---- filters

  function filtersField(s, v) {
    const all = list(v && v.layerExpressions).map(l => ({ ...l, expressions: list(l.expressions).slice() }));
    const put = focus => { set(s.key, { ...(v && typeof v === "object" && !Array.isArray(v) ? v : {}), layerExpressions: all.filter(l => l.expressions.length) }, { redraw: true }); if (focus) focusOn(focus); };
    const quiet = () => set(s.key, { ...(v && typeof v === "object" && !Array.isArray(v) ? v : {}), layerExpressions: all.filter(l => l.expressions.length) });
    const box = el("fieldset.gbSet", {}, el("legend", {}, s.label));
    for (const l of all) {
      const from = layers.find(x => x.id === String(l.id));
      add(box, theirs("h4", layerName(l.id)));
      if (l.expressions.length > 1) add(box, field("", "Features match", /or/i.test(text(l.operator)) ? "OR" : "AND", x => { l.operator = ` ${x} `; quiet(); }, { options: [["AND", "Every filter"], ["OR", "Any of the filters"]] }));
      l.expressions.forEach((e, i) => {
        const f = from && list(from.info && from.info.fields).find(x => x.name === e.field), name = text(e.name) || (f && (f.alias || f.name)) || e.field || text(e.definitionExpression);
        add(box, el("div.gbRow", {}, theirs("span.gbRowName", name), rowTools(l.expressions, i, name, () => put("gbAddFilter"), l.id)),
          field("text", "Its name", text(e.name), x => { e.name = x; quiet(); }),
          e.definitionExpression && !e.field ? field("text", "Condition", text(e.definitionExpression), x => { e.definitionExpression = x; quiet(); }, { late: true }) : null,
          e.definitionExpression && !e.field ? field("checkbox", "On at the start", e.active === true, x => { e.active = x; quiet(); }) : null);
      });
    }
    // What is added: a layer, then one of its fields, or a condition of the author's own.
    const pick = { layer: "", field: "" };
    const fieldBox = el("div");
    const drawFields = () => {
      const l = layers.find(x => x.id === pick.layer);
      fieldBox.replaceChildren(...(l ? [field("", "By", pick.field, x => { pick.field = x; }, { options: [["", "Choose one"], ["*", "A condition you write"], ...fieldsOf(l).map(f => [f.name, f.alias || f.name, true])] })] : []));
    };
    add(box, el("div.gbAdd", {}, field("", "Layer", "", x => { pick.layer = x; pick.field = ""; drawFields(); }, { options: [["", "Choose one"], ...feature().map(x => [x.id, x.title, true])] }), fieldBox,
      el("button", { type: "button", id: "gbAddFilter", onclick: () => {
        const l = layers.find(x => x.id === pick.layer);
        if (!l || !pick.field) { P.heard(tn("Choose the layer and what to filter by first.")); return; }
        let to = all.find(x => String(x.id) === l.id);
        if (!to) all.push(to = { id: l.id, title: l.title, operator: " AND ", expressions: [] });
        const f = list(l.info.fields).find(x => x.name === pick.field);
        const next = to.expressions.reduce((n, e) => Math.max(n, Number(e.id) || 0), 0) + 1;
        to.expressions.push(pick.field === "*" ? { id: next, name: tn("Only some"), definitionExpression: "1=1", active: false } : { id: next, name: f.alias || f.name, field: f.name, type: /Date/.test(f.type) ? "date" : f.domain && f.domain.type === "codedValue" ? "coded-value" : /String/.test(f.type) ? "string" : "number" });
        put("gbAddFilter");
      } }, "Add the filter")));
    drawFields();
    return box;
  }

  // ---- places and slides: what the preview's map shows now, kept with a name

  function viewNow() {
    const g = frame && frame.contentWindow && frame.contentWindow.GraticulaInstantFrame, ctx = g && g.view();
    if (!ctx) return null;
    const [xmin, ymin, xmax, ymax] = ctx.map.getView().calculateExtent(ctx.map.getSize());
    return { extent: { xmin, ymin, xmax, ymax, spatialReference: { wkid: 102100, latestWkid: 3857 } }, layers: [...ctx.layers].filter(([, l]) => l.layer).map(([id, l]) => ({ id: String(id), visible: l.layer.getVisible() })) };
  }
  function placesField(s, v) {
    const slides = s.kind === "slides", key = slides ? "slides" : "places";
    const all = list(v && !Array.isArray(v) ? v[key] : v).map(x => ({ ...x }));
    const put = focus => { set(s.key, { [key]: all }, { redraw: true }); focusOn(focus || "gbAddPlace"); };
    const box = el("fieldset.gbSet", {}, el("legend", {}, s.label), el("p.gbHint", {}, slides ? "Move the map in the preview to what a slide shows, then add it. With no slides, the map's bookmarks are shown." : "Move the map in the preview to a place, then add it as a smaller map."));
    all.forEach((p, i) => {
      const name = p.title || tn(slides ? "Slide {0}" : "Place {0}", i + 1);
      add(box, el("div.gbRow", {}, theirs("span.gbRowName", name), rowTools(all, i, name, () => put())),
        field("text", "Title", text(p.title), x => { p.title = x; set(s.key, { [key]: all }); }),
        slides ? richField("Words", text(p.text), x => { p.text = x; set(s.key, { [key]: all }); }) : null,
        button("Set it to what the map shows now", () => { const now = viewNow(); if (!now) { P.heard(tn("The map is not drawn yet.")); return; } p.extent = now.extent; if (slides) p.layers = now.layers; set(s.key, { [key]: all }); P.heard(tn("Its place is changed.")); }));
    });
    add(box, el("button", { type: "button", id: "gbAddPlace", onclick: () => {
      const now = viewNow();
      if (!now) { P.heard(tn("The map is not drawn yet.")); return; }
      all.push({ title: "", extent: now.extent, ...(slides ? { text: "", layers: now.layers } : {}) });
      put();
    } }, slides ? "Add a slide of what the map shows now" : "Add a smaller map of what the map shows now"));
    return box;
  }

  // ---- items

  /** A dialog that finds items of this server by name; `then` gets the one chosen. */
  function find(title, types, then) {
    const says = el("p.gbHint", { role: "status" }), out = el("ul.gbFound"), head = `gb${++ids}`;
    let turn = 0, wait = 0, words = "", mine = false;
    const look = async () => {
      const me = ++turn;
      says.textContent = "Searching…";
      try {
        const q = [types ? `(${types.map(x => `type:"${x}"`).join(" OR ")})` : "", words.replace(/["()]/g, " ").trim(), mine && P.state.me ? `owner:"${P.state.me.name}"` : ""].filter(Boolean).join(" ") || "*";
        const got = await Dash.api("/sharing/rest/search", { f: "json", num: 60, sortField: "modified", sortOrder: "desc", q });
        if (me !== turn) return;
        const items = list(got.results).filter(i => (!types || types.includes(i.type)) && i.id !== P.itemId);
        out.replaceChildren(...items.map(i => el("li", {}, el("button", { type: "button", onclick: () => { box.close(); then(i); } }, theirs("b", i.title || i.id), el("span", {}, i.type)))));
        says.textContent = items.length ? (items.length === 1 ? "1 item." : t("{0} items.", items.length)) : "Nothing matches.";
      } catch (e) { if (me === turn) says.textContent = t("The search did not work: {0}", e.message || ""); }
    };
    const from = document.activeElement;
    const box = el("dialog.gbDialog", { "aria-labelledby": head }, el("h2", { id: head }, title), field("search", "Search by name", "", x => { words = x; clearTimeout(wait); wait = setTimeout(look, 250); }), field("checkbox", "Only mine", false, x => { mine = x; look(); }), says, out,
      el("p.gbFoot", {}, button("Cancel", () => box.close())));
    box.addEventListener("close", () => { box.remove(); if (from && from.isConnected && (!document.activeElement || document.activeElement === document.body)) from.focus(); });
    document.body.append(box);
    box.showModal();
    look();
  }
  function itemsField(s) {
    const all = I.itemsNamed(values).map(i => ({ ...i }));
    const put = () => { values[s.key] = all.map(i => ({ id: i.id, title: i.title || "", description: i.description || "", visible: true })); for (const k of ["itemCollection", "mapItemCollection", "atlasMapIds"]) if (k !== s.key) delete values[k]; set(s.key, values[s.key]); };
    const box = el("fieldset.gbSet", {}, el("legend", {}, s.label));
    all.forEach((i, n) => {
      const name = theirs("span.gbRowName", i.title || i.id || i.url), said = field("text", "Its name here", i.title, x => { i.title = x; put(); });
      const tools = rowTools(all, n, i.title || "…", () => { put(); draw(s.key); focusOn("gbAddItem"); });
      // The row's buttons say the item as the row does: its own title, once it is read.
      if (!i.title && i.id) Dash.itemOf(i.id).then(x => { name.textContent = x.title || i.id; for (const b of tools.children) b.setAttribute("aria-label", t(b.dataset.says, name.textContent)); said.querySelector("input").placeholder = x.title || ""; }).catch(() => { name.textContent = tn("An item that cannot be opened"); for (const b of tools.children) b.setAttribute("aria-label", t(b.dataset.says, name.textContent)); });
      add(box, el("div.gbRow", {}, name, tools), said, s.types && s.types.length === 1 ? null : field("text", "A few words about it", i.description, x => { i.description = x; put(); }));
    });
    add(box, el("button", { type: "button", id: "gbAddItem", onclick: () => find(s.types && s.types.length === 1 ? "Add a map" : "Add an item", s.types, i => { all.push({ id: i.id, title: "", description: "" }); put(); draw(s.key); focusOn("gbAddItem"); }) }, s.types && s.types.length === 1 ? "Add a map" : "Add an item"));
    return box;
  }

  // ------------------------------------------------------------------------------------------------------ the page

  const opened = new Set();
  /** The section that has a setting opened, and the focus on its first control. */
  function settingOf(part, key = "") {
    if (part === "source") return form.querySelector(".gbSource button");
    const box = form.querySelector(`[data-part="${CSS.escape(part)}"]`), its = box && ((key && box.querySelector(`[data-setting="${CSS.escape(key)}"]`)) || box.querySelector(".gbPartIn"));
    // Of a pair of lists, the one still without a choice.
    return its ? [...its.querySelectorAll("select")].find(x => !x.value) || its.querySelector("select, input, button") : null;
  }
  function toSetting(part, key = "") {
    show("settings");
    const box = part === "source" ? null : form.querySelector(`[data-part="${CSS.escape(part)}"]`);
    if (box) { box.open = true; opened.add(part); }
    const to = settingOf(part, key);
    if (to) { to.focus(); to.scrollIntoView({ block: "center" }); }
  }
  /** On a narrow window the settings and the preview take turns; the bar's two buttons change them. */
  function show(which) {
    host.dataset.shows = which;
    for (const b of host.querySelectorAll("#gbTurns button")) b.setAttribute("aria-pressed", String(b.dataset.turn === which));
  }
  const focusOn = id => { const e = document.getElementById(id); if (e) e.focus(); };
  /** The form drawn again; the focus goes back to the control of the answer that changed. */
  function draw(key = "") {
    const had = document.activeElement && form.contains(document.activeElement) ? document.activeElement.closest("[data-setting]") : null;
    const again = had ? [had.dataset.setting, [...had.querySelectorAll("input, select, textarea, button, [contenteditable]")].indexOf(document.activeElement)] : null;
    const top = form.scrollTop, scene = I.sceneOf(template, values);
    const parts = [source()];
    for (const s of I.settingsOf(template, scene)) {
      const asked = s.items.filter(x => { if (!x.when) return true; const w = answer(x.when); return x.is ? w === x.is : w === true || (w === undefined && (s.items.find(y => y.key === x.when) || {}).default === true); });
      const box = el("details.gbPart", { "data-part": s.key }, el("summary", {}, s.title), el("div.gbPartIn", {}, asked.map(x => { const c = control(x); if (c) c.dataset.setting = x.key; return c; })));
      box.open = opened.has(s.key);
      box.addEventListener("toggle", () => { if (box.open) opened.add(s.key); else opened.delete(s.key); });
      parts.push(box);
    }
    form.replaceChildren(...parts);
    form.scrollTop = top;
    showRefusal();
    if (again) { const to = form.querySelector(`[data-setting="${CSS.escape(again[0])}"]`), all = to ? [...to.querySelectorAll("input, select, textarea, button, [contenteditable]")] : []; (all[again[1]] || all[0] || form.querySelector("summary"))?.focus({ preventScroll: true }); }
  }
  /** What the app shows: its map or its scene, and the template it is drawn with. */
  function source() {
    const def = I.templateDef(template), single = def.of.includes("map") || def.of.includes("scene"), src = I.sourceOf(template, values);
    const name = theirs("b", "");
    if (src.id) Dash.itemOf(src.id).then(i => { name.textContent = i.title || src.id; }).catch(() => { name.textContent = src.id; });
    const types = [def.of.includes("map") && "Web Map", def.of.includes("scene") && "Web Scene"].filter(Boolean);
    return el("div.gbSource", { "data-setting": "source" },
      field("", "Template", template, x => { template = x; values = { ...values }; P.heard(tn("The template is {0}. What you set for the others is kept.", I.templateDef(x).name)); restart(); }, { options: I.TEMPLATES[template] ? [] : [[template, def.name]], groups: I.GROUPS.map(([name, keys]) => [name, keys.map(k => [k, I.TEMPLATES[k].name])]), hint: def.says }),
      single ? el("div.gbField", {}, el("span.gbLabel", {}, types.length > 1 ? "Map or scene" : types[0] === "Web Scene" ? "Scene" : "Map"), src.id ? el("p", {}, name) : el("p.gbHint", {}, "None chosen yet."),
        button(src.id ? "Choose another" : "Choose one", () => find("What the app shows", types, i => { if (i.type === "Web Scene") { values.webscene = i.id; values.type = "webscene"; delete values.webmap; } else { values.webmap = i.id; delete values.webscene; delete values.type; } restart(); }))) : null);
  }
  /** Another template or another map: its layers read, the form and the preview made anew. */
  async function restart() {
    layers = [];
    layersRead = false;
    ready = false;
    dirty = true;
    clearTimeout(timer); timer = setTimeout(save, 1500);
    sayState();
    await load();
  }
  async function load() {
    try { if (!I.sceneOf(template, values) && I.sourceOf(template, values).id) { layers = await P.layersOf(values.webmap); layersRead = true; } } catch { layers = []; }
    draw();
    frame.src = `/studio/experience.html?instant=${encodeURIComponent(template)}&preview=true&n=${++ids}`;
  }

  async function open(given) {
    P = given; template = P.template; data = P.data;
    const said = I.read(data);
    values = JSON.parse(JSON.stringify(said.draft || said.values || {}));
    delete values.datePublished;
    publishedText = Object.keys(said.values).length ? live(P.live) : "";
    stamp = P.state.item.modified ?? null;
    document.title = `${P.state.item.title || ""} · Graticula`;
    document.body.classList.add("giBuilding");
    document.getElementById("xbApp").hidden = true;
    status = el("p", { id: "gbSays" });
    form = el("div", { id: "gbForm" });
    frame = el("iframe", { id: "gbFrame", title: tn("Preview of the app") });
    shownAs = field("", "Shown as on", "wide", x => { stage.dataset.as = x; }, { options: [["wide", "A computer"], ["phone", "A phone"]] });
    const stage = el("section", { id: "gbStage", "aria-label": tn("Preview") }, frame);
    const go = el("button.primary", { type: "button", onclick: e => publish(e.currentTarget) }, "Publish");
    const view = el("a", { href: `/studio/experience.html?id=${encodeURIComponent(P.itemId)}&draft=true`, onclick: async e => { if (dirty) { e.preventDefault(); if (await save()) location.assign(e.target.href); } } }, "Open it");
    const turns = el("div", { id: "gbTurns", role: "group", "aria-label": tn("What is shown") }, [["settings", "Settings"], ["preview", "Preview"]].map(([k, name]) => el("button", { type: "button", "data-turn": k, onclick: () => show(k) }, name)));
    host = el("div", { id: "giBuild" }, el("header", { id: "gbBar" }, el("a", { id: "gbHome", href: "/studio/instantapps", "aria-label": tn("Back to the instant apps") }, "‹"), theirs("h1", P.state.item.title || "", { tabindex: "-1" }), turns, status, el("div.gbBarEnd", {}, view, go)),
      el("section", { id: "gbPanel", "aria-label": tn("Settings") }, shownAs, form), stage);
    document.body.append(host);
    show("settings");
    host.querySelector("h1").focus({ preventScroll: true });
    window.addEventListener("online", () => { if (dirty && !stopped) save(); });
    window.addEventListener("beforeunload", e => { if (dirty) e.preventDefault(); });
    window.addEventListener("hashchange", () => location.reload());
    for (const s of I.settingsOf(template, I.sceneOf(template, values)).slice(0, 1)) opened.add(s.key);
    sayState();
    await load();
  }

  window.GraticulaInstantBuilder = {
    open,
    title: () => (P && P.state.item && P.state.item.title) || "",
    /** The preview's page is there: it is given the answers. */
    ready(win) { ready = true; win.GraticulaInstantFrame.apply(JSON.parse(JSON.stringify(values)), ""); },
  };
})();
