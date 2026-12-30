/*
  The types of a knowledge graph, and loading data into it — ADR-388 §5.1 and §5.7. Over the helpers and the state of knowledge.js.

  The name a type or a property has in questions is made from its label while it is new, and stays as it is from the moment it is
  saved: questions and data hold on to it, and a label can still be changed.
*/
(function () {
  "use strict";

  const K = window.GraticulaKnowledge, P = window.GraticulaKnowledgePage;
  const { $, state, el, add, tl, say, went, reason, heard, api, dialog, closes, wrong, well, field, select, ask, keep, number, dot, doing } = P;

  const TYPE = { text: "Text", long: "Long text", integer: "Whole number", number: "Number", date: "Day", datetime: "Day and time", yesno: "Yes or no", choice: "One of a list", link: "Address of a page", place: "Map location" };
  const WHY = { "no-label": "Give the type a name.", "name-twice": "Another type is called that already.", "no-property": "Give the property a name.", "property-twice": "Another property is called that already.", "no-options": "Write what can be chosen, one on each line." };

  const d = { box: null, g: null, saved: "", at: null, saving: false };
  /** What is marked as new here is no part of the graph. */
  const plain = g => { const c = K.copy(g); for (const t of [...c.entityTypes, ...c.relationshipTypes]) { delete t.fresh; for (const p of t.properties) delete p.fresh; } return K.written(c); };
  const types = g => { const w = plain(g); return JSON.stringify([w.entityTypes, w.relationshipTypes]); };
  const dirty = () => !!d.g && types(d.g) !== d.saved;

  function take(g) { d.g = K.copy(g); d.saved = types(d.g); if (d.at && !d.g[d.at.list][d.at.i]) d.at = null; if (!d.at && d.g.entityTypes.length) d.at = { list: "entityTypes", i: 0 }; }
  const names = () => [...d.g.entityTypes, ...d.g.relationshipTypes].map(t => t.name);
  const count = (list, name) => (list === "entityTypes" ? state.about.entities : state.about.relationships)[name] || 0;
  const now = () => d.at && d.g[d.at.list][d.at.i];

  function open(box) {
    d.box = box;
    if (!d.g || !dirty()) take(state.g);
    draw();
  }
  const redraw = otherwise => keep(draw, otherwise || "kgLabel");
  function status() { if ($("kgTypesState")) { const t = d.saving ? tl("Saving…") : dirty() ? tl("Not saved") : ""; if ($("kgTypesState").textContent !== t) $("kgTypesState").textContent = t; } const b = $("kgSaveTypes"); if (b) { if (dirty() && !d.saving) b.removeAttribute("aria-disabled"); else b.setAttribute("aria-disabled", "true"); } if ($("kgTypesNext")) $("kgTypesNext").hidden = dirty() || d.saving; }

  function draw() {
    const edits = state.about.edits;
    const rows = list => el("ol.wfSteps", {}, d.g[list].map((t, i) => el("li", {}, el("button", { type: "button", id: `kgT_${list === "entityTypes" ? "e" : "r"}${i}`, "aria-current": d.at && d.at.list === list && d.at.i === i ? "true" : null, onclick: () => { d.at = { list, i }; draw(); $("kgTypeHead").focus({ preventScroll: true }); $("kgTypeHead").scrollIntoView({ block: "nearest" }); } },
      list === "entityTypes" ? el("span.kgDot", { style: `--kg: var(--c${i % 8 + 1})`, "aria-hidden": "true", translate: "no" }, [...(t.label || "?")][0].toLocaleUpperCase()) : el("span.kgArrow", { "aria-hidden": "true" }, "→"), el("span.kgName", { translate: "no", dir: "auto" }, t.label || tl("No name yet")), el("span.kgCount", { translate: "no" }, number(count(list, t.name)))))));
    d.box.replaceChildren();
    if (edits) add(d.box, el("div.wfDesignBar", {}, el("button.primary", { type: "button", id: "kgSaveTypes", onclick: save }, "Save the types"), el("span.wfHint", { id: "kgTypesState", role: "status" })));
    // Types with nothing of them in the graph yet: what comes next is somewhere else on the page.
    if (edits && d.g.entityTypes.length && !P.total(state.about.entities)) add(d.box, el("p.kgNext", { id: "kgTypesNext" }, el("span", {}, "The types are ready. Load data, or add the first entity."), " ", el("button", { type: "button", id: "kgNextLoad", onclick: load }, "Load data…"), " ", el("button", { type: "button", id: "kgNextNew", onclick: () => P.creating() }, "New entity…")));
    add(d.box, el("div.kgTypes", {}, el("div", {},
      el("h2", {}, "Entities"), d.g.entityTypes.length ? rows("entityTypes") : el("p.wfHint", {}, "What the graph is about: people, pipes, reports."), edits ? el("p", {}, el("button", { type: "button", id: "kgAddEntity", onclick: () => adds("entityTypes") }, "Add a type of entity")) : null,
      el("h2", {}, "Relationships"), d.g.relationshipTypes.length ? rows("relationshipTypes") : el("p.wfHint", {}, "How they are tied: a person wrote a report."), edits ? el("p", {}, el("button", { type: "button", id: "kgAddRelation", onclick: () => adds("relationshipTypes"), disabled: !d.g.entityTypes.length }, "Add a type of relationship")) : null),
    panel()));
    status();
  }
  function adds(list) {
    const label = tl(list === "entityTypes" ? "New type" : "New relationship");
    const t = { name: K.nameOf(label, names()), label, properties: [], fresh: true };
    if (list === "entityTypes") { t.properties.push({ name: K.nameOf(tl("Name"), []), label: tl("Name"), type: "text", required: true, options: [], fresh: true }); t.title = t.key = t.properties[0].name; }
    else { const one = d.at && d.at.list === "entityTypes" ? now().name : d.g.entityTypes[0].name; t.from = [one]; t.to = [one]; }
    d.g[list].push(t);
    d.at = { list, i: d.g[list].length - 1 };
    draw();
    $("kgLabel").focus(); $("kgLabel").select();
    $("kgLabel").scrollIntoView({ block: "center" });
  }

  function panel() {
    const t = now(), entity = d.at && d.at.list === "entityTypes", edits = state.about.edits;
    if (!t) return el("div.wfPanel", {}, el("p.wfHint", {}, edits ? "Add a type to begin with. What is loaded from a layer or a table can make one by itself." : "Nothing is chosen."), edits ? el("p", {}, el("button", { type: "button", id: "kgLoadFirst", onclick: load }, "Load data…")) : null);
    if (!edits) return el("div.wfPanel", {}, el("h2", { id: "kgTypeHead", tabindex: -1, translate: "no", dir: "auto" }, t.label), el("p.wfHint", { translate: "no" }, tl("In questions: {0}", K.quoted(t.name))), entity ? null : el("p", { translate: "no", dir: "auto" }, `${ends(t.from)} → ${ends(t.to)}`), t.properties.length ? el("dl.kgValues", {}, t.properties.map(p => [el("dt", { translate: "no", dir: "auto" }, p.label), el("dd", {}, TYPE[p.type])])) : el("p.wfHint", {}, "It has no properties."));
    const label = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: t.label, oninput: () => { called(t, label.value); $("kgInAsk").textContent = tl("In questions: {0}", K.quoted(t.name)); const row = document.querySelector(".kgTypes [aria-current] .kgName"); if (row) row.textContent = t.label || tl("No name yet"); status(); } });
    const box = el("div.wfPanel", {}, el("h2", { id: "kgTypeHead", tabindex: -1 }, entity ? "Type of entity" : "Type of relationship"), field("kgLabel", "Name", label), el("p.wfHint", { id: "kgInAsk", translate: "no", dir: "auto", style: "margin-block: -8px 14px" }, tl("In questions: {0}", K.quoted(t.name))));
    if (!entity) add(box, el("div.kgEnds", {}, end(t, "from", "It begins at"), end(t, "to", "It ends at")), el("p.wfHint", {}, "With none ticked it can be any type."));
    add(box, el("h3", { style: "margin-block-start: 20px" }, "Properties"), t.properties.map((p, i) => property(t, p, i)), el("p", {}, el("button", { type: "button", id: "kgAddProperty", onclick: () => { t.properties.push({ name: K.nameOf(tl("Property"), t.properties.map(p => p.name), "value"), label: "", type: "text", required: false, options: [], fresh: true }); draw(); $(`kgP${t.properties.length - 1}`).focus(); } }, "Add a property")));
    if (entity && t.properties.length) {
      const some = f => [["", "—", true], ...t.properties.filter(f).map(p => [p.name, p.label || p.name, true])];
      add(box, el("div.wfPair", { style: "margin-block-start: 20px" },
        field("kgTitle", "Called by", select(some(p => !["place", "long"].includes(p.type)), t.title || "", v => { t.title = v || null; status(); }), "What an entity is shown as on a chart."),
        field("kgKey", "Told apart by", select(some(p => !["place", "long", "yesno"].includes(p.type)), t.key || "", v => { t.key = v || null; status(); }), "No two entities have the same of it. Data that is loaded again then changes them instead of adding them again.")));
    }
    return add(box, el("div.wfRow", { style: "margin-block-start: 20px" }, el("button.wfRemove", { type: "button", id: "kgRemoveType", onclick: () => removes(t, entity) }, "Remove the type…")));
  }
  const ends = list => (list.length ? list.map(n => K.typeOf(d.g, n)?.label || n).join(", ") : tl("Any type"));
  /** A new label: what is new takes its name from it, and whoever named it keeps up. */
  function called(t, label) {
    t.label = label.trim();
    if (!t.fresh) return;
    const was = t.name;
    t.name = K.nameOf(t.label, names().filter(n => n !== was));
    if (d.at.list === "entityTypes") for (const r of d.g.relationshipTypes) for (const e of ["from", "to"]) r[e] = r[e].map(n => (n === was ? t.name : n));
  }
  function end(t, key, words) {
    return el("fieldset", {}, el("legend", {}, words), d.g.entityTypes.map((e, i) => { const box = el("input", { type: "checkbox", id: `kg_${key}${i}`, onchange: () => { t[key] = box.checked ? [...t[key], e.name] : t[key].filter(n => n !== e.name); status(); } }); box.checked = t[key].includes(e.name); return el("div.wfCheck", {}, box, el("label", { for: box.id, translate: "no", dir: "auto" }, e.label)); }));
  }
  function property(t, p, i) {
    const label = el("input", { type: "text", id: `kgP${i}`, maxlength: 200, autocomplete: "off", dir: "auto", "aria-label": "Name of the property", placeholder: tl("Name"), value: p.label, oninput: () => {
      p.label = label.value.trim();
      if (p.fresh) { const was = p.name; p.name = K.nameOf(p.label, t.properties.filter(x => x !== p).map(x => x.name), "value"); for (const k of ["title", "key"]) if (t[k] === was) t[k] = p.name; for (const s of ["kgTitle", "kgKey"]) for (const o of $(s)?.options || []) if (o.value === was) { o.value = p.name; o.textContent = p.label || p.name; } }
      status();
    } });
    const kind = select(K.PROPERTY_TYPES.map(k => [k, TYPE[k]]), p.type, v => { p.type = v; if (["place", "long"].includes(v)) for (const k of ["title", "key"]) if (t[k] === p.name) t[k] = null; if (v === "yesno" && t.key === p.name) t.key = null; redraw(); });
    kind.id = `kgPT${i}`; kind.setAttribute("aria-label", "Type of the property");
    const must = el("input", { type: "checkbox", id: `kgPR${i}`, onchange: () => { p.required = must.checked; status(); } });
    must.checked = p.required;
    return el("div.kgProperty", { role: "group", "aria-label": p.label || tl("New property") }, label, kind, el("div.wfCheck", {}, must, el("label", { for: must.id }, "Required")),
      el("button", { type: "button", id: `kgPX${i}`, "aria-label": tl("Remove the property {0}", p.label), onclick: async () => {
        if (!p.fresh && count(d.at.list, t.name) && !(await ask("Remove the property?", [p.label, "What is written in it is deleted when the types are saved."], "Remove", true))) return;
        t.properties.splice(t.properties.indexOf(p), 1);
        for (const k of ["title", "key"]) if (t[k] === p.name) t[k] = null;
        draw(); ($(`kgP${Math.min(i, t.properties.length - 1)}`) || $("kgAddProperty")).focus();
      } }, "Remove"),
      p.type === "choice" ? (() => { const o = el("textarea", { rows: 3, id: `kgPO${i}`, dir: "auto", "aria-label": tl("What can be chosen for {0}, one on each line", p.label), placeholder: tl("One on each line"), value: p.options.join("\n"), oninput: () => { p.options = [...new Set(o.value.split("\n").map(x => x.trim()).filter(Boolean))]; status(); } }); return o; })() : null);
  }

  async function removes(t, entity) {
    const n = count(d.at.list, t.name);
    // A relationship that is left with one end would be one of any type, which nobody asked for: it goes too.
    const alone = r => ["from", "to"].some(e => r[e].length === 1 && r[e][0] === t.name), with_ = entity ? d.g.relationshipTypes.filter(alone) : [];
    /** A graph without the type, whoever's draft it is. */
    const without = g => {
      g[d.at.list] = g[d.at.list].filter(x => x.name !== t.name);
      if (entity) { g.relationshipTypes = g.relationshipTypes.filter(r => !alone(r)); for (const r of g.relationshipTypes) for (const e of ["from", "to"]) r[e] = r[e].filter(x => x !== t.name); }
    };
    const words = [t.label, ...(with_.length ? [tl("These relationships go with it: {0}.", with_.map(r => r.label).join(", "))] : []), n ? tl(entity ? "Its entities are deleted at once with everything that ties them, and cannot be brought back: {0}." : "Its relationships are deleted at once and cannot be brought back: {0}.", number(n)) : "It has nothing in the graph yet."];
    const yes = await ask("Remove the type?", words, "Remove", true, null, async () => {
      if (n) await api(`${P.HERE}/types/${encodeURIComponent(t.name)}${entity ? "" : "?of=relationships"}`, { method: "DELETE" });
      for (const r of with_) if (count("relationshipTypes", r.name)) await api(`${P.HERE}/types/${encodeURIComponent(r.name)}?of=relationships`, { method: "DELETE" });
      // What was in it is gone, so the type goes now as well, and only it: whatever else is being changed waits for its own button.
      if (n) { P.clear(); await P.saveGraph(without); await P.recount(); }
    });
    if (!yes) return;
    without(d.g);
    if (n) { d.saved = types(state.g); P.drawBar(); heard(tl("The type “{0}” is removed.", t.label)); }
    d.at = d.g.entityTypes.length ? { list: "entityTypes", i: 0 } : null;
    draw();
    setTimeout(() => ($("kgT_e0") || $("kgAddEntity"))?.focus());
  }

  async function save() {
    if (d.saving || !dirty()) return;
    const bad = K.problem(d.g);
    if (bad) {
      d.at = { list: bad.list, i: bad.at }; draw();
      wrong($(bad.property === null ? "kgLabel" : bad.why === "no-options" ? `kgPO${bad.property}` : `kgP${bad.property}`), WHY[bad.why]);
      return;
    }
    d.saving = true; status();
    try {
      const theirs = K.read((await api(P.HERE)).graph);
      if (types(theirs) !== d.saved && types(theirs) !== types(d.g) && !(await ask("Somebody else saved the types", ["They were saved after you opened them. Yours would replace theirs."], "Save mine", true))) { d.saving = false; status(); return; }
      const mine = plain(d.g);
      await P.saveGraph(g => { g.entityTypes = K.read(mine).entityTypes; g.relationshipTypes = K.read(mine).relationshipTypes; });
      await P.recount();
      take(state.g);
      d.saving = false;
      if (d.box.isConnected) keep(draw, "kgLabel");
      P.drawBar();
      say(""); heard(tl("The types are saved."));
    } catch (e) { d.saving = false; status(); went("It was not saved: {0}", e); }
  }

  // ------------------------------------------------------------------------------------------------- loading data

  const FIELD = { esriFieldTypeSmallInteger: "integer", esriFieldTypeInteger: "integer", esriFieldTypeOID: "integer", esriFieldTypeBigInteger: "integer", esriFieldTypeSingle: "number", esriFieldTypeDouble: "number", esriFieldTypeDate: "datetime", esriFieldTypeDateOnly: "date" };
  const PAGE = 2000, FAULTS = 50, GEOMETRY = "\u0000place";

  /** A layer of this server as a table; `rows` gives the rest of it page by page. */
  async function layerTable(url) {
    const about = await api(`${url}?f=json`), columns = [], labels = {}, types = {}, options = {}, coded = {};
    for (const f of about.fields || []) {
      if (/^(shape|st_)|_?(shape)_*(length|area)/i.test(f.name) || f.type === "esriFieldTypeGeometry" || f.type === "esriFieldTypeBlob") continue;
      columns.push(f.name); labels[f.name] = f.alias || f.name;
      if (f.domain && f.domain.type === "codedValue") { coded[f.name] = new Map(f.domain.codedValues.map(c => [String(c.code), c.name])); types[f.name] = "choice"; options[f.name] = f.domain.codedValues.map(c => c.name); }
      else if (FIELD[f.type]) types[f.name] = FIELD[f.type];
    }
    if (about.geometryType) { columns.push(GEOMETRY); labels[GEOMETRY] = tl("Map location"); types[GEOMETRY] = "place"; }
    const page = async skip => {
      const got = await api(`${url}/query?${new URLSearchParams({ where: "1=1", outFields: "*", outSR: "4326", f: "geojson", returnGeometry: about.geometryType ? "true" : "false", resultOffset: skip, resultRecordCount: PAGE, orderByFields: about.objectIdField || "" })}`);
      return got.features.map(f => { const r = { ...f.properties }; for (const [c, m] of Object.entries(coded)) if (r[c] !== null && r[c] !== undefined) r[c] = m.get(String(r[c])) ?? String(r[c]); r[GEOMETRY] = f.geometry; return r; });
    };
    const first = await page(0);
    return { title: about.name, columns, labels, types, options, rows: first, async *all() { let rows = first, skip = 0; while (rows.length) { yield rows; skip += rows.length; if (rows.length < Math.min(PAGE, about.maxRecordCount || PAGE)) return; rows = await page(skip); } } };
  }
  const WRITTEN = { "utf-8": "Unicode (UTF-8)", "windows-1252": "Western European (Windows-1252)", "windows-1254": "Turkish (Windows-1254)", "windows-1250": "Central European (Windows-1250)", "windows-1251": "Cyrillic (Windows-1251)", "windows-1253": "Greek (Windows-1253)", "windows-1256": "Arabic (Windows-1256)" };
  function csvTable(name, bytes, encoding = null) {
    const read = K.decode(bytes, encoding, document.documentElement.lang);
    if (!read) throw new Error(tl("This is no text file. Save the table as CSV first."));
    const t = K.csv(read.text);
    if (!t.columns.length || !t.rows.length) throw new Error(tl("The file has no rows. Its first line names the columns."));
    return { file: name, bytes, encoding: read.encoding, title: name.replace(/\.[^.]+$/, ""), labels: {}, types: {}, options: {}, ...t, async *all() { for (let i = 0; i < t.rows.length; i += PAGE) yield t.rows.slice(i, i + PAGE); } };
  }

  function load() {
    if (dirty()) { ask("Save the types first?", ["The types have changes that are not saved, and data is loaded into the saved ones."], "Save them", false).then(async yes => { if (yes) { await save(); if (!dirty()) load(); } }); return; }
    let table = null, plan = null, busy = false, stop = false, finished = false;
    const from = el("div"), into = el("div"), told = el("div");
    const layers = el("div"), found = el("ul.kgList", { id: "kgLayers" });
    const file = el("input", { type: "file", id: "kgFile", accept: ".csv,.txt,.tsv,text/csv", onchange: async () => { const f = file.files[0]; if (f) await reads(async () => csvTable(f.name, new Uint8Array(await f.arrayBuffer()))); } });
    const find = el("input", { type: "search", autocomplete: "off", dir: "auto" });
    let wait = 0, asked = 0;
    const look = async () => {
      const mine = ++asked;
      try {
        const words = find.value.trim().replace(/["\\]/g, " "), got = await api(`/sharing/rest/search?${new URLSearchParams({ q: `${words ? `"${words}" ` : ""}type:"Feature Service"`, num: 20, sortField: "modified", sortOrder: "desc", f: "json" })}`);
        if (mine !== asked) return;
        found.replaceChildren(...got.results.filter(i => i.url).map(i => el("li", {}, el("button", { type: "button", id: `kgL_${i.id}`, onclick: () => layersOf(i) }, el("span.kgName", { translate: "no", dir: "auto" }, i.title), el("span.wfHint", { translate: "no" }, i.owner)))));
        if (!found.children.length) found.append(el("li.wfHint", {}, "No layer is found."));
      } catch (e) { box.says(reason(e), true); }
    };
    find.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    find.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); look(); } });
    const path = url => { const u = new URL(url, location.href); return u.pathname.replace(/^.*?(\/rest\/services\/)/, "$1").replace(/\/+$/, ""); };
    async function layersOf(item) {
      try {
        const url = path(item.url);
        if (/\/\d+$/.test(url)) { await reads(() => layerTable(url)); return; }
        const about = await api(`${url}?f=json`), all = [...(about.layers || []), ...(about.tables || [])];
        if (all.length === 1) { await reads(() => layerTable(`${url}/${all[0].id}`)); return; }
        const which = select([["", tl("Choose a layer"), true], ...all.map(l => [String(l.id), l.name, true])], "", v => v !== "" && reads(() => layerTable(`${url}/${v}`)));
        layers.replaceChildren(field("kgLayer", "Layer", which));
        which.focus();
      } catch (e) { box.says(reason(e), true); }
    }
    async function reads(get) {
      box.says(tl("Reading it…"));
      try { table = await get(); box.says(""); chooses(); } catch (e) { table = null; box.says(reason(e), true); }
    }

    function begins() {
      table = plan = null;
      into.replaceChildren(); told.replaceChildren(); layers.replaceChildren();
      from.replaceChildren(field("kgFindLayer", "From a layer", find, "Layers you may open, the newest first."), found, layers, field("kgFile", "Or from a table in a CSV file", file, "Its first line names the columns."));
      go.hidden = true;
      look();
    }
    const column = (value, changed, none = "—") => select([["", tl(none), true], ...table.columns.map(c => [c, table.labels[c] || c, true])], value || "", changed);
    /** The column a property is likely in: of its own name or label. */
    const likely = p => table.columns.find(c => [p.name, p.label].some(n => K.nameOf(c, []).toLowerCase() === K.nameOf(n, []).toLowerCase() || String(table.labels[c] || "").toLowerCase() === n.toLowerCase())) || (p.type === "place" && table.columns.includes(GEOMETRY) ? GEOMETRY : "");

    /** The first rows as they were read: a wrong encoding shows here, before anything is loaded. */
    function first() {
      const own = !!table.encoding && WRITTEN[table.encoding], columns = table.columns.filter(c => c !== GEOMETRY).slice(0, 12);
      const how = own ? field("kgEncoding", "Its letters are written in", select(K.ENCODINGS.map(k => [k, WRITTEN[k]]), table.encoding, v => { table = csvTable(table.file, table.bytes, v); chooses(true); $("kgEncoding").focus(); }), "Choose another one if letters come out wrong below.") : null;
      return el("div.kgFirst", {}, how, el("div.kgTable", { tabindex: 0, role: "group", "aria-label": tl("The first rows"), id: "kgFirstRows" }, el("table", { translate: "no" }, el("thead", {}, el("tr", {}, columns.map(c => el("th", { scope: "col" }, el("bdi", {}, table.labels[c] || c))))),
        el("tbody", {}, table.rows.slice(0, 3).map(r => el("tr", {}, columns.map(c => el("td", { dir: "auto" }, String(r[c] ?? "").slice(0, 80)))))))));
    }
    function chooses(stay = false) {
      from.replaceChildren(el("div.kgPicked", {}, el("span.kgName", { translate: "no", dir: "auto" }, table.title), el("button", { type: "button", id: "kgOther", onclick: begins }, "Another one")), first());
      const made = K.typeFrom(table.title || tl("New type"), table, [...state.g.entityTypes, ...state.g.relationshipTypes].map(t => t.name));
      for (const p of made.type.properties) if (table.options[made.columns[p.name]]) p.options = table.options[made.columns[p.name]];
      const which = select([["new", tl("Entities of a new type"), true], ...state.g.entityTypes.map(t => [`e${t.name}`, tl("Entities: {0}", t.label), true]), ...state.g.relationshipTypes.map(t => [`r${t.name}`, tl("Relationships: {0}", t.label), true])],
        state.g.entityTypes.find(t => t.label.toLowerCase() === String(table.title).toLowerCase()) ? `e${state.g.entityTypes.find(t => t.label.toLowerCase() === String(table.title).toLowerCase()).name}` : "new", maps);
      const rest = el("div");
      into.replaceChildren(el("div", { style: "margin-block-start: 14px" }, field("kgInto", "Load it as", which)), rest);
      go.hidden = false; go.textContent = "Load it";
      if (!stay) which.focus();
      function mapping(type) {
        const columns = Object.fromEntries(type.properties.map(p => [p.name, likely(p)]));
        return { columns, box: type.properties.length ? el("fieldset", {}, el("legend", {}, "Which column each property is taken from"), el("div.kgMap", {}, type.properties.map((p, i) => { const s = column(columns[p.name], v => { columns[p.name] = v; }); s.id = `kgC${i}`; return [el("label", { for: s.id, translate: "no", dir: "auto" }, p.label), s]; }))) : null };
      }
      function maps() {
        const v = which.value;
        if (v === "new") {
          const label = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: made.type.label, oninput: () => { made.type.label = label.value.trim(); made.type.name = K.nameOf(made.type.label, [...state.g.entityTypes, ...state.g.relationshipTypes].map(t => t.name)); } });
          const key = select([["", tl("Nothing: every row is a new entity"), true], ...made.type.properties.filter(p => !["place", "long", "yesno"].includes(p.type)).map(p => [p.name, p.label, true])], made.type.key || "", x => { made.type.key = x || null; });
          const title = select(made.type.properties.filter(p => !["place", "long"].includes(p.type)).map(p => [p.name, p.label, true]), made.type.title || "", x => { made.type.title = x; });
          rest.replaceChildren(field("kgNewLabel", "Name of the type", label), el("div.wfPair", {}, field("kgNewTitle", "Called by", title), field("kgNewKey", "Told apart by", key, "Rows with the same of it are one entity.")),
            el("p.wfHint", { translate: "no", dir: "auto" }, tl("Its properties: {0}", made.type.properties.map(p => p.label).join(", "))));
          plan = { name: label, type: made.type, columns: made.columns, fresh: true };
        } else if (v[0] === "e") {
          const type = K.typeOf(state.g, v.slice(1)), m = mapping(type);
          rest.replaceChildren(m.box, el("p.wfHint", { translate: "no", dir: "auto" }, type.key ? tl("A row whose “{0}” is in the graph already changes that entity.", type.properties.find(p => p.name === type.key).label) : tl("“{0}” has nothing its entities are told apart by, so that each row becomes a new entity, also when it is loaded again.", type.label)));
          plan = { type, columns: m.columns };
        } else {
          const type = K.relationOf(state.g, v.slice(1)), m = mapping(type), ends = {};
          const side = (key, words) => {
            const able = (type[key].length ? type[key] : state.g.entityTypes.map(t => t.name)).map(n => K.typeOf(state.g, n)).filter(t => t && t.key), one = ends[key] = { type: able[0]?.name || null, column: "" };
            if (!able.length) return el("p.bad", {}, tl("The entities it begins or ends at are told apart by nothing. Say in Types what tells them apart."));
            const c = column("", x => { one.column = x; well(c); }, "Choose a column"), k = able.length > 1 ? select(able.map(t => [t.name, t.label, true]), one.type, x => { one.type = x; }) : null;
            return el("div", {}, field(`kgEnd${key}`, words, c, tl("The column with the “{0}” of the entity.", able.map(t => `${t.label}: ${t.properties.find(p => p.name === t.key).label}`).join(", "))), k ? field(`kgEndType${key}`, "Type of the entity", k) : null);
          };
          rest.replaceChildren(el("div.wfPair", {}, side("from", "It begins at"), side("to", "It ends at")), m.box || "");
          rest.querySelectorAll(".wfHint").forEach(h => { h.translate = false; });
          plan = { type, columns: m.columns, ends };
        }
      }
      maps();
    }

    async function loads(box) {
      if (finished) { box.close(); return; }
      if (busy || !plan) return;
      if (plan.fresh && !plan.type.label) { wrong(plan.name, "Give the type a name."); return; }
      if (plan.ends) for (const key of ["from", "to"]) { const one = plan.ends[key]; if (!one.type) return; if (!one.column) { wrong($(`kgEnd${key}`), "Choose the column."); return; } }
      busy = true;
      const bar = el("progress"), says = el("p", { role: "status" }), sum = { added: 0, changed: 0, read: 0, left: 0, faults: new Map() };
      const tells = () => { says.textContent = tl("Rows read: {0}. Added: {1}. Changed: {2}.", number(sum.read), number(sum.added), number(sum.changed)); };
      from.hidden = into.hidden = true;
      go.textContent = "Loading…";
      told.replaceChildren(bar, says);
      // What one row lacks does not keep the others out: a part that is refused is halved until the row is found.
      const left = (why, n, first = "") => { const f = sum.faults.get(why) || { n: 0, first }; f.n += n; sum.faults.set(why, f); };
      /** A row that was refused, by the words somebody finds it in the table with. */
      const nameOf = x => (plan.ends ? [x.from, x.to].map(e => String((e && e.key) ?? "")).join(" → ") : String(x.properties[plan.type.title || plan.type.key] ?? Object.values(x.properties).find(v => typeof v === "string") ?? ""));
      const sends = async things => {
        if (!things.length || stop) return;
        try { const got = await P.edit({ match: true, adds: plan.ends ? { relationships: things } : { entities: things } }); sum.added += got.added; sum.changed += got.changed; tells(); }
        catch (e) {
          if (e.status !== 400) throw e;
          if (things.length > 1) { const half = things.length >> 1; await sends(things.slice(0, half)); await sends(things.slice(half)); return; }
          sum.left++; left(reason(e), 1, nameOf(things[0]));
          if (sum.left >= FAULTS) { stop = true; throw new Error(tl("{0} rows were refused, so it was stopped there", number(sum.left))); }
        }
      };
      let bad = null;
      try {
        if (plan.fresh) { await P.saveGraph(g => { g.entityTypes.push(plan.type); }); plan.fresh = false; take(state.g); }
        for await (const rows of table.all()) {
          if (stop) break;
          sum.read += rows.length;
          let things;
          if (plan.ends) { const r = K.relationsFrom(plan.type, plan.columns, rows, { from: plan.ends.from.type, to: plan.ends.to.type, fromColumn: plan.ends.from.column, toColumn: plan.ends.to.column }); things = r.relations; if (r.left) left(tl("A row says only one of the two."), r.left); }
          else things = K.entitiesFrom(plan.type, plan.columns, rows);
          await sends(things);
          tells();
        }
      } catch (e) { bad = e; }
      busy = false; finished = true;
      bar.remove(); tells();
      if (sum.faults.size) add(told, el("p", {}, "Left out:"), el("ul", { translate: "no" }, [...sum.faults].slice(0, 8).map(([why, f]) => [why, f, f.n]).map(([why, f, n]) => el("li", { dir: "auto" }, tl(why), ` (${number(n)}${f.first ? ": " : ""}`, f.first ? el("bdi", {}, f.first.slice(0, 80)) : null, n > 1 && f.first ? "…)" : ")"))));
      if (bad) box.says(reason(bad), true); else box.says(tl(sum.added + sum.changed ? "It is loaded." : "Nothing was loaded."));
      box.querySelector("footer button:not(.primary)").hidden = true;
      go.textContent = "Close"; go.focus();
      await P.refresh().catch(() => {});
      if ($("kgTypes")) { if (!dirty()) take(state.g); draw(); }
    }
    const go = doing("Load it", loads);
    const box = dialog("Load data", [from, into, told], [closes(), go], { wide: true, written: () => busy });
    const leave = box.leave;
    box.leave = async () => { if (busy) { if (await ask("Stop loading?", ["What is loaded already stays."], "Stop", true)) stop = true; return; } if (finished) { box.close(); return; } leave(); };
    begins();
    find.focus();
  }

  window.GraticulaKnowledgeTypes = { open, load, dirty };
})();
