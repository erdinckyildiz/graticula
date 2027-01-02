/*
  What the pages of an item that runs by itself are made with, over page-kit.js: the layers of this server and choosing one of them,
  choosing an item, and when it runs. Data quality checks (ADR-403) and scheduled reports (ADR-404).
  `page.skip` says which services are not offered.
*/
window.GraticulaItemKit = function (kit, page) {
  "use strict";

  const day = ms => new Intl.DateTimeFormat(document.documentElement.lang || undefined, { dateStyle: "medium" }).format(new Date(ms));
  const { el, tl, reason, api, number, dialog, closes, wrong, field, select } = kit;
  const list = v => (Array.isArray(v) ? v : []);
  const AT_ONCE = 20;

  const layerUrl = ref => `/rest/services/${ref.service.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${ref.layer}`;
  const metas = new Map(), names = new Map();
  /** A layer as its service describes it, asked for once. */
  function meta(ref, again = false) {
    const url = layerUrl(ref);
    if (again) metas.delete(url);
    if (!metas.has(url)) metas.set(url, api(`${url}?f=json`).catch(e => { metas.delete(url); throw e; }));
    return metas.get(url);
  }
  /** A layer's name where it is known, and its address until then. */
  const nameOf = ref => (ref ? names.get(layerUrl(ref)) || ref.service.split("/").pop() : "");
  const same = (a, b) => !!a && !!b && a.service === b.service && Number(a.layer) === Number(b.layer);
  /** Reads a layer and keeps its name. */
  const load = async ref => { if (!ref) return null; const m = await meta(ref); names.set(layerUrl(ref), m.name); return m; };
  const fieldNamed = (m, name) => (m ? m.fields : []).find(f => f.name.toLowerCase() === String(name || "").toLowerCase());
  const usable = m => (m ? m.fields.filter(f => !["esriFieldTypeGeometry", "esriFieldTypeBlob", "esriFieldTypeRaster", "esriFieldTypeXML"].includes(f.type)) : []);
  const ownName = f => (f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name);

  // --------------------------------------------------------------------------------------------- a condition

  const plain = f => /^[\p{L}_][\p{L}\p{N}_]*$/u.test(f.name);
  const isDate = f => /^esriFieldType(Date|TimestampOffset)$/.test(f.type), isNumber = f => /^esriFieldType(OID|SmallInteger|Integer|BigInteger|Single|Double)$/.test(f.type);
  /** The values a field may have, where it or the layer's subtypes name them: `[code, name]`. */
  const codesOf = (m, f) => (f.domain && f.domain.codedValues ? f.domain.codedValues.map(c => [c.code, c.name]) : m.typeIdField && m.typeIdField.toLowerCase() === f.name.toLowerCase() ? list(m.types).map(t => [t.id, t.name]) : null);
  /** Whether a field's numbers are amounts, which can be added up, and not codes of something. */
  const amounts = (m, f) => isNumber(f) && f.type !== "esriFieldTypeOID" && !codesOf(m, f);
  const HOW = { "=": "is equal to", "<>": "is not", ">": "more than", "<": "less than", like: "contains", from: "on or after", before: "earlier than", null: "is empty", some: "is not empty" };
  const hows = (m, f) => (codesOf(m, f) ? ["=", "<>"] : isDate(f) ? ["from", "before"] : isNumber(f) ? ["=", "<>", ">", "<"] : ["=", "<>", "like"]).concat(["null", "some"]);
  const quoted = v => `'${String(v).replace(/'/g, "''")}'`;
  /** One comparison as a condition, or null while its value is not one. */
  function clause(m, f, how, value) {
    const v = String(value ?? "").trim();
    if (how === "null") return `${f.name} IS NULL`;
    if (how === "some") return `${f.name} IS NOT NULL`;
    if (!v) return null;
    if (isDate(f)) return /^\d{4}-\d\d-\d\d$/.test(v) ? `${f.name} ${how === "from" ? ">=" : "<"} DATE '${v}'` : null;
    if (isNumber(f)) { const n = v.replace(",", "."); return /^-?\d+(\.\d+)?$/.test(n) ? `${f.name} ${how} ${n}` : null; }
    return how === "like" ? `${f.name} LIKE ${quoted(`%${v}%`)}` : `${f.name} ${how} ${quoted(v)}`;
  }
  /** A condition as one comparison, where it is one that this would write: `{ f, how, value }`, or null. */
  function oneOf(m, text) {
    const t = String(text || "").trim(), x = /^(\S+)\s+(?:IS\s+(NOT\s+)?NULL|(<>|>=|=|>|<|LIKE)\s*(?:DATE\s*)?(?:'((?:[^']|'')*)'|(-?[\d.]+)))$/i.exec(t), f = x && fieldNamed(m, x[1]);
    if (!f) return null;
    const v = (x[4] ?? x[5] ?? "").replace(/''/g, "'"), how = !x[3] ? (x[2] ? "some" : "null") : isDate(f) ? { ">=": "from", "<": "before" }[x[3]] : x[3].toLowerCase(), value = how === "like" ? v.replace(/^%|%$/g, "") : v;
    return how && hows(m, f).includes(how) && clause(m, f, how, value)?.toLowerCase() === t.toLowerCase() ? { f, how, value } : null;
  }

  /**
   * A condition on a layer's records, chosen from its fields or written by hand; `set` is told the text of it. `words` are its `label`,
   * its `hint` and what the choice of no field says. `bad()` says what is missing and marks it, `refused(why)` what the layer said of it.
   */
  function condition(id, words, m, value, set) {
    const fields = usable(m).filter(plain), ownOne = { name: "", text: value || "" };
    const text = el("input", { type: "text", autocomplete: "off", spellcheck: "false", dir: "ltr", value: value || "", oninput: () => { ownOne.text = text.value.trim(); set(ownOne.text); read(); } });
    const which = el("select"), how = el("select"), put = el("div.wfField"), rest = el("div.ikRest", {}, field(id + "How", "How", how), put);
    let now = oneOf(m, value), input = null, example = null;
    const hint = el("p.wfHint", { id: `${id}Hint`, translate: "no" });
    const names = el("ul.ikNames", {}, fields.map(f => el("li", {}, el("button", { type: "button", translate: "no", onclick: () => {
      const at = text.selectionStart ?? text.value.length, end = text.selectionEnd ?? at, gap = at > 0 && !/[\s(]$/.test(text.value.slice(0, at)) ? " " : "";
      text.setRangeText(`${gap}${f.name} `, at, end, "end"); text.dispatchEvent(new Event("input", { bubbles: true })); text.focus();
    } }, el("bdi", {}, f.name), " ", f.alias && f.alias !== f.name ? el("span.wfHint", { dir: "auto" }, f.alias) : null))));
    const more = el("details.qcNames", { open: !!value && !now }, el("summary", {}, "Write it as a condition"), el("div.wfField", {}, el("label", { for: id }, "Condition"), hint, text), names.childElementCount ? el("p.wfHint", {}, "The fields by name. One that is pressed is put in the condition.") : null, names);
    text.id = id; text.setAttribute("aria-describedby", hint.id);
    const own = () => !!ownOne.text && !now;
    function fill() {
      which.replaceChildren(el("option", { value: "" }, words.none), ...(own() ? [el("option", { value: " " }, "As it is written below")] : []), ...fields.map(f => el("option", { value: f.name, translate: "no" }, ownName(f))));
      which.value = now ? now.f.name : own() ? " " : "";
      rest.hidden = !now;
      if (!now) return;
      how.replaceChildren(...hows(m, now.f).map(h => el("option", { value: h }, HOW[h])));
      how.value = now.how;
      const codes = codesOf(m, now.f), none = ["null", "some"].includes(now.how);
      input = none ? null : codes ? select([["", "Choose a value"], ...codes.map(([c, n]) => [String(c), n, true])], codes.some(([c]) => String(c) === String(now.value)) ? String(now.value) : "", v => { now.value = v; write(); })
        : el("input", { type: isDate(now.f) ? "date" : "text", inputmode: isNumber(now.f) ? "decimal" : null, autocomplete: "off", dir: "auto", value: now.value || "", oninput: () => { now.value = input.value; write(); } });
      put.replaceChildren(...(input ? [...field(id + "Value", "Value", input).childNodes] : []));
      put.hidden = !input;
    }
    function write() { ownOne.text = clause(m, now.f, now.how, now.value) || ""; text.value = ownOne.text; set(ownOne.text); }
    /** What is typed by hand, shown in the choices above it where it is one of them. */
    function read() { now = oneOf(m, ownOne.text); fill(); }
    which.addEventListener("change", () => {
      if (which.value === " ") return;
      const f = fieldNamed(m, which.value);
      now = f ? { f, how: hows(m, f)[0], value: "" } : null;
      ownOne.text = ""; text.value = ""; set(""); fill();
      if (f) write();
    });
    how.addEventListener("change", () => { now.how = how.value; fill(); write(); });
    fill();
    const says = e => { example = e; hint.textContent = e ? tl("For example, {0}.", `\u2066${e}\u2069`) : ""; };
    const sample = fields.find(f => codesOf(m, f)?.length) || fields.find(f => f.type === "esriFieldTypeString") || fields.find(f => isNumber(f));
    if (sample) {
      const codes = codesOf(m, sample);
      if (codes) says(clause(m, sample, "=", codes[0][0]));
      else { says(clause(m, sample, "=", isNumber(sample) ? 1 : "…")); if (words.ref) api(`${layerUrl(words.ref)}/query?${new URLSearchParams({ f: "json", where: `${sample.name} IS NOT NULL`, outFields: sample.name, returnGeometry: "false", resultRecordCount: "1" })}`).then(got => { const v = Object.values(list(got.features)[0]?.attributes || {})[0], c = v === undefined || String(v).length > 40 ? null : clause(m, sample, "=", v); if (c) says(c); }, () => null); }
    }
    return {
      box: el("fieldset.ikWhere", {}, el("legend", {}, words.label), words.hint ? el("p.wfHint", {}, words.hint) : null, el("div.ikPick", {}, field(id + "Field", "Field", which), rest), more),
      bad() { if (!now || ["null", "some"].includes(now.how) || clause(m, now.f, now.how, now.value)) return false; wrong(input, isNumber(now.f) && String(now.value).trim() ? "This is not a number." : codesOf(m, now.f) ? "Choose a value." : "Write a value."); return true; },
      missing(why) { wrong(which, why); },
      refused(why) {
        more.open = true;
        const gone = /'([^']+)' is not a field of this layer|has no field named '([^']+)'/.exec(why);
        wrong(text, gone ? tl("The layer has no field called '{0}'. See the fields by name below.", gone[1] || gone[2]) : example ? tl("The condition is not understood. Write it like {0}.", `\u2066${example}\u2069`) : "The condition is not understood.");
      },
    };
  }
  /** Whether it is the condition that a layer does not understand, and not something else that went wrong. */
  const misread = async (ref, where) => { if (!where) return null; try { await api(`${layerUrl(ref)}/query`, { form: { where, returnCountOnly: "true" } }); return null; } catch (e) { return e.status === 400 ? reasonRaw(e) : null; } };
  const reasonRaw = e => String(e.message);

  /** The items of a kind the reader may see: a name is then found from its middle too, which the server's search does not do. */
  async function allItems(type) {
    const all = [];
    for (let start = 1; start > 0 && start <= 1000;) {
      const got = await api(`/sharing/rest/search?${new URLSearchParams({ f: "json", q: `type:"${type}"`, num: "100", start: String(start), sortField: "modified", sortOrder: "desc" })}`);
      all.push(...got.results); start = got.nextStart > start ? got.nextStart : -1;
    }
    return all;
  }
  const kept = new Map();
  const items = type => { if (!kept.has(type)) kept.set(type, allItems(type).catch(e => { kept.delete(type); throw e; })); return kept.get(type); };
  const services = async () => (await items("Feature Service")).map(r => ({ title: r.title, owner: r.owner, changed: r.modified, path: /\/rest\/services\/(.+?)\/FeatureServer/i.exec(r.url || "")?.[1] })).filter(s => s.path).map(s => ({ ...s, path: decodeURIComponent(s.path) })).filter(s => !(page.skip && page.skip(s.path)));

  /** A dialog that finds: `look(words)` answers `{ says, rows: [[answer, ...what is in its button]] }`. */
  const finder = (title, hint, waits, look) => new Promise(done => {
    let answer = null, wait = 0, asked = 0;
    const q = el("input", { type: "search", autocomplete: "off", dir: "auto", placeholder: tl(hint), oninput: () => { clearTimeout(wait); wait = setTimeout(go, 250); } });
    const found = el("ul.wfFound"), says = el("p.wfHint", { role: "status" }, waits);
    const box = dialog(title, [field("ikFind", "Search", q), says, found], [closes()], { wide: true });
    box.addEventListener("close", () => done(answer));
    async function go() {
      const mine = ++asked;
      try {
        const got = await look(q.value.toLowerCase().split(/\s+/).filter(Boolean));
        if (mine !== asked || !box.open) return;
        says.textContent = got.says;
        found.replaceChildren(...got.rows.map(([what, ...inside]) => el("li", {}, el("button", { type: "button", onclick: () => { answer = what; box.close(); } }, inside))));
      } catch (e) { if (mine === asked) says.textContent = reason(e); }
    }
    go();
  });

  /** The layers this server has that the reader may see: one of them, or null. */
  async function pickLayer(title) {
    const l = await finder(title, "Name of a layer", "Looking for layers…", async words => {
      const fits = (await services()).filter(s => words.every(w => `${s.title} ${s.path}`.toLowerCase().includes(w))), some = fits.slice(0, AT_ONCE);
      const docs = await Promise.all(some.map(s => api(`/rest/services/${s.path.split("/").map(encodeURIComponent).join("/")}/FeatureServer?f=json`).catch(() => null)));
      const layers = some.flatMap((s, i) => (docs[i] ? [...list(docs[i].layers).map(x => [x, docs[i].layers.length > 1 || x.name !== s.title]), ...list(docs[i].tables).map(x => [x, true])].filter(([x]) => x.type !== "Group Layer").map(([x, both]) => ({ service: s.path, layer: x.id, name: x.name, in: both ? s.title : null, geometryType: x.geometryType, owner: s.owner, changed: s.changed })) : []));
      const n = layers.length;
      return {
        says: !n ? tl(words.length ? "No layer matches." : "There is no feature layer here that you may see.") : fits.length > AT_ONCE ? tl("More layers than are shown here. Write part of a name.") : tl(n === 1 ? "1 layer" : "{0} layers", number(n)),
        rows: layers.map(x => [x, el("b", { translate: "no", dir: "auto" }, x.name), " ", el("span.wfHint", {}, { esriGeometryPoint: "Points", esriGeometryMultipoint: "Points", esriGeometryPolyline: "Lines", esriGeometryPolygon: "Areas" }[x.geometryType] || "Table"), x.in && x.in !== x.name ? [" ", el("span.wfHint", { translate: "no" }, tl("in {0}", x.in))] : null, el("span.wfHint.ikWhose", { translate: "no" }, [tl("by {0}", x.owner), x.changed ? tl("Changed {0}", day(x.changed)) : null].filter(Boolean).join(" · "))]),
      };
    });
    if (!l) return null;
    const ref = { service: l.service, layer: l.layer };
    names.set(layerUrl(ref), l.name);
    return ref;
  }

  /** An item of a kind, as the search describes it, or null. `none` is said when there is none of them. */
  const pickItem = (title, type, none) => finder(title, "Title", "Looking…", async words => {
    const fits = (await items(type)).filter(i => words.every(w => `${i.title} ${i.owner}`.toLowerCase().includes(w))), some = fits.slice(0, 50), n = some.length;
    return {
      says: !n ? tl(words.length ? "Nothing matches." : none) : fits.length > n ? tl("The first {0}. Write more of the title to find another.", number(n)) : tl(n === 1 ? "1 item" : "{0} items", number(n)),
      rows: some.map(i => [i, el("b", { translate: "no", dir: "auto" }, i.title), " ", el("span.wfHint", { translate: "no" }, tl("by {0}", i.owner))]),
    };
  });

  // --------------------------------------------------------------------------------------------- when it runs

  const DAYS = () => Array.from({ length: 7 }, (_, i) => [String(i + 1), new Intl.DateTimeFormat(document.documentElement.lang || undefined, { weekday: "long", timeZone: "UTC" }).format(new Date(Date.UTC(2024, 0, 1 + i)))]);
  function whenSaid(s) { const day = s.every === "week" ? DAYS()[s.on - 1][1] : s.on; return s.every === "day" ? tl("Every day at {0}", s.at) : s.every === "week" ? tl("Every week on {0} at {1}", day, s.at) : tl("Every month on day {0} at {1}", day, s.at); }

  /** Asks when: `save(schedule or null)` keeps it. `words` are the dialog's title, its question and the choice of no schedule. */
  function schedule(now, words, save, back) {
    const s = { every: "", at: "02:00", on: 1, ...(now || {}) }, zone = Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
    const at = el("input", { type: "time", value: s.at || "02:00", required: true }), on = el("div"), rest = el("div", {}, on, field("ikAt", "At", at, tl("In the time of {0}.", s.zone || zone)));
    const which = select([["", words.never], ["day", "Every day"], ["week", "Every week"], ["month", "Every month"]], s.every, v => { s.every = v; s.on = 1; days(); });
    function days() {
      rest.hidden = !s.every;
      on.replaceChildren(...(s.every === "week" ? [field("ikOn", "Day of the week", select(DAYS().map(([v, w]) => [v, w, true]), String(s.on), v => { s.on = Number(v); }))] : s.every === "month" ? [field("ikOn", "Day of the month", select(Array.from({ length: 28 }, (_, i) => [String(i + 1), number(i + 1), true]), String(s.on), v => { s.on = Number(v); }))] : []));
    }
    days();
    const box = dialog(words.title, [field("ikEvery", words.ask, which), rest], [closes(), saves(async () => {
      if (s.every && !/^\d\d:\d\d$/.test(at.value)) { wrong(at, "Write a time."); return false; }
      await save(s.every ? { every: s.every, at: at.value, on: Number(s.on) || 1, zone: s.zone || zone } : null);
      return true;
    }, () => box, back)], { written: () => JSON.stringify([s.every, s.every && at.value, s.every && Number(s.on)]) !== was });
    const was = JSON.stringify([s.every, s.every && at.value, s.every && Number(s.on)]);
  }

  /** A dialog's own Save: what is refused is said in it and nothing is lost. `page.saved` draws what was changed. */
  function saves(go, box, back, words = "Save") {
    const b = el("button.primary", { type: "button", onclick: async () => {
      if (b.getAttribute("aria-disabled") === "true") return;
      b.setAttribute("aria-disabled", "true"); box().says("Saving…");
      try { if (await go()) { box().close(); page.saved(); kit.$(back)?.focus(); kit.heard(tl("It is saved.")); return; } if (!box().querySelector(".wfDialogSays.bad")) box().says(""); } catch (e) { box().says(reason(e), true); }
      b.removeAttribute("aria-disabled");
    } }, words);
    return b;
  }

  return { layerUrl, metas, meta, names, nameOf, same, load, fieldNamed, usable, ownName, condition, misread, codesOf, amounts, pickLayer, pickItem, whenSaid, schedule, saves };
};
