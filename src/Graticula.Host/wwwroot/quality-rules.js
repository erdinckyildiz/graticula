/*
  The rules of a data quality check — ADR-403 §5.7: written and tried out one by one, each kept as soon as it is saved; when the check
  runs by itself, whom new findings are given to, and the layer and the map the findings are kept in. Over quality.js's helpers.
*/
(function () {
  "use strict";

  const P = window.GraticulaQualityPage;
  const { $, Q, ITEM_ID, HERE, state, el, tl, went, reason, heard, api, clock, number, keep, dialog, closes, wrong, field, check, select, ask, meta, metas, layerUrl, names, nameOf, sentence, chip, severity, SEVERE, said1 } = P;
  const rules = () => Q.list(state.about.check.rules);

  /** Changes the check as it is kept now, not as it was when the page was opened: what somebody else wrote meanwhile stays. */
  async function change(how) {
    const now = await api(HERE), check1 = Q.copy(now.check);
    check1.rules = Q.list(check1.rules);
    how(check1);
    await api(`/sharing/rest/content/users/${encodeURIComponent(now.owner)}/items/${ITEM_ID}/update`, { form: { text: JSON.stringify(check1) } });
    await P.reload();
  }

  // --------------------------------------------------------------------------------------------- the list of rules

  const result = r => Q.list(state.about.last && state.about.last.rules).find(x => x.id === r.id);
  function came(r) {
    const x = result(r);
    if (!x) return state.about.last ? tl("Not run yet.") : null;
    if (x.state === "failed") return null;
    if (x.state !== "done") return tl(x.state === "running" ? "Running…" : "Waiting to run…");
    const n = (x.found || 0) - (x.accepted || 0);
    return x.more ? tl("More than {0} findings.", number(n)) : n === 0 ? tl("Nothing breaks it.") : tl(n === 1 ? "1 finding." : "{0} findings.", number(n));
  }
  function item(r) {
    const x = result(r), may = state.about.edits, one = sentence(r), failed = x && x.state === "failed";
    const acts = may ? el("div.wfRow", {}, el("button", { type: "button", id: `qcEdit-${r.id}`, onclick: () => write(r), "aria-label": tl("Change {0}", r.name) }, "Change…"), el("button", { type: "button", id: `qcDrop-${r.id}`, onclick: () => drop(r), "aria-label": tl("Remove {0}", r.name) }, "Remove…")) : null;
    return el("li", { id: `qcRule-${r.id}` }, el("div", {}, el("h3", { translate: "no" }, el("bdi", {}, r.name), " ", SEVERE[r.severity] ? chip(tl(severity(r.severity)), SEVERE[r.severity]) : null),
      el("p", { translate: "no" }, [nameOf(r.layer), one.replace(/[\u2068\u2069]/g, "") === r.name ? null : one, r.where ? tl("where {0}", r.where) : null].filter(Boolean).map(P.apart).join(" — ")),
      el("p.wfHint", { translate: "no", "data-came": r.id }, came(r))), acts, failed ? el("p.bad", { translate: "no" }, tl("It could not be checked: {0}", said1(x.why))) : null);
  }
  
  function draw() {
    const box = $("qcWide");
    if (!box || box.dataset.part !== "rules") return;
    const may = state.about.edits, all = rules();
    box.replaceChildren(el("div.qcHead", {}, el("h2", { id: "qcRulesHead", tabindex: -1 }, "Rules"), may && all.length ? el("button", { type: "button", id: "qcAdd", onclick: () => write(null) }, "Add a rule") : null),
      all.length ? el("ul.qcRules", { id: "qcRuleList" }, all.map(item)) : el("div.wfNoneAtAll", {}, el("h2", {}, "No rules yet"), el("p", {}, "A rule says what has to be true of a layer. Whatever breaks it becomes a finding, which somebody corrects."), may ? el("p", {}, el("button.primary", { type: "button", id: "qcAdd", onclick: () => write(null) }, "Write the first rule")) : null),
      ...(all.length ? [sets()] : []));
    shared();
  }
  /** The results beside the rules, as the run goes on. */
  function results() {
    const box = $("qcRuleList");
    if (box) keep(() => box.replaceChildren(...rules().map(item)), "qcRulesHead");
  }

  async function drop(r) {
    const yes = await ask("Remove the rule?", [r.name, state.about.check.findings ? "What it found is closed at the next run, and stays in the layer." : "It is taken out of the check."], "Remove the rule", true, null, () => change(c => { c.rules = c.rules.filter(x => x.id !== r.id); }));
    if (!yes) return;
    draw(); ($("qcAdd") || $("qcRulesHead"))?.focus(); heard(tl("The rule is removed."));
  }

  // --------------------------------------------------------------------------------------------- choosing a layer

  /** The feature services the reader may see, once for the page: a name is then found from its middle too, which the server's search does not do. */
  let services = null;
  async function allServices() {
    const all = [];
    for (let start = 1; start > 0 && start <= 1000;) {
      const got = await api(`/sharing/rest/search?${new URLSearchParams({ f: "json", q: 'type:"Feature Service"', num: "100", start: String(start), sortField: "modified", sortOrder: "desc" })}`);
      all.push(...got.results); start = got.nextStart > start ? got.nextStart : -1;
    }
    // A layer that findings are kept in, of whichever check, is not one to be checked. Its name ends as quality-core's serviceName ends one.
    return all.map(r => ({ title: r.title, path: /\/rest\/services\/(.+?)\/FeatureServer/i.exec(r.url || "")?.[1] })).filter(s => s.path).map(s => ({ ...s, path: decodeURIComponent(s.path) })).filter(s => !/_findings_[a-hjkmnp-z2-9]{5}$/.test(s.path) && s.path !== state.about.check.findings?.service);
  }
  const AT_ONCE = 20;

  /** The layers this server has that the reader may see: one of them, or null. */
  function pickLayer(title) {
    return new Promise(done => {
      let answer = null, wait = 0, asked = 0;
      const q = el("input", { type: "search", autocomplete: "off", dir: "auto", placeholder: tl("Name of a layer"), oninput: () => { clearTimeout(wait); wait = setTimeout(look, 250); } });
      const found = el("ul.wfFound"), says = el("p.wfHint", { role: "status" }, "Looking for layers…");
      const box = dialog(title, [field("qcFind", "Search", q), says, found], [closes()], { wide: true });
      box.addEventListener("close", () => done(answer));
      async function look() {
        const mine = ++asked;
        try {
          services = services || allServices().catch(e => { services = null; throw e; });
          const words = q.value.toLowerCase().split(/\s+/).filter(Boolean), fits = (await services).filter(s => words.every(w => `${s.title} ${s.path}`.toLowerCase().includes(w))), some = fits.slice(0, AT_ONCE);
          const docs = await Promise.all(some.map(s => api(`/rest/services/${s.path.split("/").map(encodeURIComponent).join("/")}/FeatureServer?f=json`).catch(() => null)));
          if (mine !== asked || !box.open) return;
          const layers = some.flatMap((s, i) => (docs[i] ? [...Q.list(docs[i].layers).map(l => [l, docs[i].layers.length > 1 || l.name !== s.title]), ...Q.list(docs[i].tables).map(l => [l, true])].filter(([l]) => l.type !== "Group Layer").map(([l, both]) => ({ service: s.path, layer: l.id, name: l.name, in: both ? s.title : null, geometryType: l.geometryType })) : []));
          const n = layers.length;
          says.textContent = !n ? tl(words.length ? "No layer matches." : "There is no feature layer here that you may see.") : fits.length > AT_ONCE ? tl("The first {0} layers. Write more of the name to find another.", number(n)) : tl(n === 1 ? "1 layer" : "{0} layers", number(n));
          found.replaceChildren(...layers.map(l => el("li", {}, el("button", { type: "button", onclick: () => { answer = { service: l.service, layer: l.layer }; names.set(layerUrl(answer), l.name); box.close(); } },
            el("b", { translate: "no", dir: "auto" }, l.name), " ", el("span.wfHint", {}, { esriGeometryPoint: "Points", esriGeometryMultipoint: "Points", esriGeometryPolyline: "Lines", esriGeometryPolygon: "Areas" }[l.geometryType] || "Table"), l.in && l.in !== l.name ? [" ", el("span.wfHint", { translate: "no" }, tl("in {0}", l.in))] : null))));
        } catch (e) { if (mine === asked) { says.textContent = reason(e); } }
      }
      look();
    });
  }

  // --------------------------------------------------------------------------------------------- writing a rule

  const same = (a, b) => !!a && !!b && a.service === b.service && Number(a.layer) === Number(b.layer);
  /** The layers the check speaks of already, to be chosen without looking for them. */
  const known = () => rules().flatMap(r => [r.layer, r.against]).filter(Boolean).filter((l, i, all) => all.findIndex(o => same(o, l)) === i);
  const numbers = new Set(["esriFieldTypeSmallInteger", "esriFieldTypeInteger", "esriFieldTypeBigInteger", "esriFieldTypeSingle", "esriFieldTypeDouble"]);

  async function write(rule) {
    const r = rule ? Q.copy(rule) : { id: Q.idOf(), name: "", kind: "", severity: 2, layer: rules().length ? Q.copy(rules()[rules().length - 1].layer) : null };
    let named = !!rule, touched = false, its = null, theirs1 = null;
    const load = async ref => { if (!ref) return null; const m = await meta(ref); names.set(layerUrl(ref), m.name); return m; };
    if (!r.layer) { r.layer = await pickLayer("Which layer is the rule about?"); if (!r.layer) return; }
    try { [its, theirs1] = await Promise.all([load(r.layer), load(r.against)]); } catch (e) { went("The layer could not be read: {0}", e); return; }

    const body = el("div", { id: "qcRuleBody" }), go = el("button.primary", { type: "button", id: "qcSaveRule", onclick: save }, "Save the rule"), test = el("button", { type: "button", id: "qcTry", onclick: tryOut }, "Try it");
    const box = dialog(rule ? "Change the rule" : "New rule", body, [closes(), test, go], { wide: true, written: () => touched });
    body.addEventListener("input", () => { touched = true; });

    const own = f => (f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name);
    const usable = m => (m ? m.fields.filter(f => !["esriFieldTypeGeometry", "esriFieldTypeBlob", "esriFieldTypeRaster", "esriFieldTypeXML"].includes(f.type)) : []);
    // The ids a server gives are never empty and never twice, so nothing is to be asked of them; another layer's may be looked for.
    const ids = ["esriFieldTypeOID", "esriFieldTypeGlobalID"];
    const fieldFor = (m, kind, all) => usable(m).filter(f => (all || !ids.includes(f.type)) && (kind === "range" ? numbers.has(f.type) || f.type === "esriFieldTypeDate" : ["pattern", "length"].includes(kind) ? f.type === "esriFieldTypeString" : true));
    const fieldNamed = (m, name) => usable(m).find(f => f.name.toLowerCase() === String(name || "").toLowerCase());
    const words = () => Q.sentence(r, tl, { layer: nameOf, field: f => fieldNamed(its, f)?.alias || f });
    function rename() { if (!named && !Q.problem(r) && $("qcName")) { r.name = words().slice(0, 200); $("qcName").value = r.name; } }
    const set = (k, v) => { r[k] = v; touched = true; rename(); tried(null); };

    /** Which layer: one the check knows, or another one. */
    function layerField(id, label, now, chose) {
      const all = known(); if (now && !all.some(l => same(l, now))) all.push(now);
      const s = select([...(now ? [] : [["", "Choose a layer"]]), ...all.map((l, i) => [String(i), nameOf(l), true]), ["more", "Another layer…"]], now ? String(all.findIndex(l => same(l, now))) : "");
      s.addEventListener("change", async () => {
        const was = now ? String(all.findIndex(l => same(l, now))) : "", l = s.value === "more" ? await pickLayer("Choose a layer") : s.value === "" ? null : all[Number(s.value)];
        if (!l) { s.value = was; return; }
        try { await chose(l, await load(l)); touched = true; drawRule(id); } catch (e) { box.says(reason(e), true); s.value = was; }
      });
      return field(id, label, s);
    }
    const textOf = (id, label, k, hint, attrs = {}) => { const i = el("input", { type: "text", autocomplete: "off", spellcheck: "false", dir: "auto", value: r[k] ?? "", ...attrs, oninput: () => set(k, i.value.trim()) }); return field(id, label, i, hint); };
    /** A condition, with the names it may use at hand. */
    const conditionOf = (id, label, k, hint, m) => { const box = textOf(id, label, k, hint, { dir: "ltr" }); box.append(el("details.qcNames", {}, el("summary", {}, "The fields by name"), el("p", { translate: "no", dir: "ltr" }, usable(m).map(f => f.name).join(", ")))); return box; };
    const numberOf = (id, label, k, hint) => { const i = el("input", { type: "text", inputmode: "decimal", autocomplete: "off", dir: "ltr", value: r[k] ?? "", oninput: () => set(k, i.value.trim().replace(",", ".")) }); return field(id, label, i, hint); };
    const fieldOf = (id, label, k, m, kind) => { const some = fieldFor(m, kind, k === "againstField" || (r.kind === "related" && k === "field")); return field(id, label, select([["", "Choose a field"], ...some.map(f => [f.name, own(f), true])], fieldNamed(m, r[k])?.name || "", v => set(k, v)), some.length ? null : "The layer has no field of the kind this rule needs."); };

    const DISTANCE = { overlap: ["How much is let pass", "Square metres for areas, metres for lines. Empty: nothing."], loose: ["How far apart still counts as meeting, in metres", "Empty: they have to touch."], within: ["How far outside is let pass, in metres", "Empty: nothing."], near: ["How near, in metres", null], apart: ["How far away at least, in metres", "Empty: they only must not touch."] };
    function asks() {
      const k = Q.of(r.kind), out = [], f = fieldNamed(its, r.field), dates = f && f.type === "esriFieldTypeDate", units = r.kind === "size" ? (/Polygon$/.test(its.geometryType) ? "in square metres" : "in metres") : null;
      for (const name of k.asks.map(a => a.replace("?", ""))) {
        if (name === "field") { const x = fieldOf("qcField", "Field", "field", its, r.kind); x.querySelector("select").addEventListener("change", () => { if (["range", "list"].includes(r.kind)) drawRule("qcField"); }); out.push(x); }
        else if (name === "fields") out.push(el("fieldset", {}, el("legend", {}, "Fields"), el("p.wfHint", {}, "With several, only features that are alike in all of them are found."), el("div.qcFields", { id: "qcFields", tabindex: -1 }, usable(its).filter(x => !ids.includes(x.type)).map((x, i) => { const c = check(`qcFields${i}`, own(x), Q.list(r.fields).some(n => n.toLowerCase() === x.name.toLowerCase()), on => set("fields", on ? [...Q.list(r.fields), x.name] : Q.list(r.fields).filter(n => n.toLowerCase() !== x.name.toLowerCase()))); c.querySelector("label").translate = false; return c; }))));
        else if (name === "min" || name === "max") {
          const label = name === "min" ? (units === "in square metres" ? "At least, in square metres" : units ? "At least, in metres" : dates ? "Not before" : "At least") : units === "in square metres" ? "At most, in square metres" : units ? "At most, in metres" : dates ? "Not after" : "At most";
          out.push(dates ? field(`qc-${name}`, label, (i => i)(el("input", { type: "date", value: r[name] ?? "", onchange: e => set(name, e.currentTarget.value) }))) : numberOf(`qc-${name}`, label, name));
        } else if (name === "values") {
          const coded = f && f.domain && f.domain.codedValues, t = el("textarea", { rows: 5, dir: "auto", spellcheck: "false", oninput: () => set("values", t.value.split("\n").map(v => v.trim()).filter(Boolean)) }, Q.list(r.values).join("\n"));
          out.push(field("qcValuesIn", "Allowed values, one on each line", t, coded ? "Empty: the values of the field's own list." : "As they are kept: for a field with a list, its codes."));
        } else if (name === "pattern") {
          const own1 = r.pattern && !Q.PATTERNS[r.pattern], s = select([["", "Choose a form"], ...Object.entries(Q.PATTERNS), ["own", "A pattern of my own"]], own1 || r.ownPattern ? "own" : r.pattern || "", v => { r.ownPattern = v === "own"; set("pattern", v === "own" ? "" : v); drawRule("qcForm"); });
          out.push(field("qcForm", "It looks like", s));
          if (own1 || r.ownPattern) out.push(textOf("qc-pattern", "The pattern, a regular expression", "pattern", "The whole value has to match. For example, [A-Z]+-[0-9]+ for TR-0012.", { dir: "ltr" }));
        } else if (name === "compare") out.push(field("qcCompare", "The first field", select([["", "Choose"], ...Object.entries(Q.COMPARISONS)], r.compare || "", v => set("compare", v))));
        else if (name === "other") out.push(fieldOf("qcOther", "The other field", "other", its));
        else if (name === "against") out.push(layerField("qcAgainst", "The other layer", r.against, (l, m) => { r.against = l; theirs1 = m; delete r.againstField; rename(); }));
        else if (name === "againstField") { if (r.against) out.push(fieldOf("qcAgainstField", "Field of the other layer", "againstField", theirs1)); }
        else if (name === "againstWhere") { if (r.against) out.push(conditionOf("qcAgainstWhere", "Only these features of the other layer", "againstWhere", "A condition, for example STATUS = 'open'. Empty: all of them.", theirs1)); }
        else if (name === "expression") out.push(conditionOf("qcExpression", "What is wrong", "expression", "A condition on the layer's fields, for example SPEED > 50 AND KIND = 'street'.", its));
        else if (name === "distance") out.push(numberOf("qcDistance", DISTANCE[r.kind][0], "distance", DISTANCE[r.kind][1]));
      }
      return out;
    }

    function drawRule(focus) {
      const k = Q.of(r.kind);
      go.hidden = test.hidden = !k;
      const layer = layerField("qcLayer", "Layer", r.layer, (l, m) => { r.layer = l; its = m; for (const a of ["field", "other"]) if (!fieldNamed(m, r[a])) delete r[a]; r.fields = Q.list(r.fields).filter(n => fieldNamed(m, n)); if (r.kind && !Q.fits(r.kind, m.geometryType)) r.kind = ""; rename(); });
      if (!k) {
        body.replaceChildren(layer, ...Object.entries(Q.GROUPS).map(([g, title]) => { const some = Q.KINDS.filter(x => x.group === g && Q.fits(x.kind, its.geometryType)); return some.length ? el("fieldset.qcKinds", {}, el("legend", {}, title), some.map(x => el("button", { type: "button", "data-kind": x.kind, onclick: () => { r.kind = x.kind; touched = true; drawRule(); rename(); (body.querySelector("#qcField, #qcFields input, #qcAgainst, #qcExpression, #qc-min, #qcDistance") || $("qcName")).focus(); } }, el("b", {}, x.name), el("span.wfHint", {}, x.about)))) : ""; }));
      } else {
        const name = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: r.name, oninput: () => { r.name = name.value; named = !!name.value.trim(); } });
        const help = el("textarea", { rows: 2, maxlength: 1000, dir: "auto", oninput: () => { r.help = help.value; } }, r.help || "");
        body.replaceChildren(layer,
          el("div.wfField", {}, el("p.wfChosen", { id: "qcKind" }, el("b", {}, k.name), el("button.wfLink", { type: "button", id: "qcOtherKind", onclick: () => { r.kind = ""; drawRule(); body.querySelector(".qcKinds button")?.focus(); } }, "Choose something else")), el("p.wfHint", {}, k.about)),
          ...asks(), conditionOf("qcWhere", "Only these features", "where", "A condition, for example STATUS = 'open'. Empty: every feature.", its),
          field("qcName", "Name of the rule", name), field("qcHelp", "What to do about it", help, "For whoever corrects it. It may be left empty."),
          field("qcSevere", "Severity", select([4, 3, 2, 1].map(n => [String(n), Q.SEVERITY[n]]), String(r.severity || 2), v => { r.severity = Number(v); touched = true; })), el("div", { id: "qcTriedBox", role: "status" }));
        rename();
      }
      if (focus && $(focus)) $(focus).focus();
    }
    /** What is missing is said beside its field. */
    const PLACE = { layer: "qcLayer", field: "qcField", fields: "qcFields", min: "qc-min", max: "qc-max", pattern: "qcForm", compare: "qcCompare", other: "qcOther", against: "qcAgainst", againstField: "qcAgainstField", expression: "qcExpression", where: "qcWhere", againstWhere: "qcAgainstWhere", distance: "qcDistance" };
    function whole() {
      const p = Q.problem(r);
      if (p) { wrong((p.at === "pattern" && $("qc-pattern")) || $(PLACE[p.at]) || $("qcLayer"), p.why); return null; }
      const out = Q.written({ ...r, name: r.name.trim() || words().slice(0, 200) });
      return out;
    }
    function tried(...parts) { const t = $("qcTriedBox"); if (t) t.replaceChildren(...(parts[0] ? [el("div.qcTried", {}, parts)] : [])); }
    async function look(out, only = "") { return api(`${HERE}/try${only}`, { json: out }); }
    /** What the server refuses is said beside the field it is about, where it says which that is. */
    function refused(e) { const at = $(PLACE[e.at]); if (at) { box.says(""); wrong(at, reason(e)); } else box.says(reason(e), true); }
    async function tryOut() {
      const out = whole();
      if (!out || test.getAttribute("aria-disabled") === "true") return;
      test.setAttribute("aria-disabled", "true"); box.says("Looking at the layer…");
      try {
        const got = await look(out), n = got.faults.length;
        box.says("");
        const two = Q.pairs(r.kind), all = number(got.checked), many = got.more ? tl(two ? "More than {0} pairs." : "More than {0} findings.", number(n)) : two ? (n === 1 ? tl("1 pair in {0} features looked at.", all) : tl("{0} pairs in {1} features looked at.", number(n), all))
          : r.kind === "expression" ? tl(n === 1 ? "1 finding." : "{0} findings.", number(n)) : n === 1 ? tl("1 finding in {0} features looked at.", all) : tl("{0} findings in {1} features looked at.", number(n), all);
        const named1 = { layer: nameOf, field: f => fieldNamed(its, f)?.alias || f };
        tried(el("p", { translate: "no" }, n === 0 ? (r.kind === "expression" ? tl("Nothing breaks it.") : tl("Nothing breaks it: {0} features were looked at.", all)) : many),
          n ? el("ul", {}, got.faults.slice(0, 5).map(f => el("li", { translate: "no", dir: "auto" }, tl("Feature {0}: {1}", f.feature, Q.broken(out, f, tl, named1))))) : null);
        $("qcTriedBox").scrollIntoView({ block: "nearest" });
      } catch (e) { refused(e); }
      test.removeAttribute("aria-disabled");
    }
    async function save() {
      const out = whole();
      if (!out || go.getAttribute("aria-disabled") === "true") return;
      go.setAttribute("aria-disabled", "true"); box.says("Saving…");
      try {
        if (out.where || out.expression || out.againstWhere) await look(out, "?only=conditions");
        await change(c => { const at = c.rules.findIndex(x => x.id === out.id); if (at >= 0) c.rules[at] = out; else c.rules.push(out); });
        touched = false; box.close();
        draw(); ($(`qcEdit-${out.id}`) || $("qcAdd"))?.focus(); heard(tl("The rule is saved."));
        if (state.about.check.map) onMap([out.layer, out.against]).catch(() => { /* the findings are on the map all the same */ });
      } catch (e) { go.removeAttribute("aria-disabled"); refused(e); }
    }
    drawRule();
    (rule ? $("qcName") : body.querySelector(".qcKinds button"))?.focus();
  }

  // --------------------------------------------------------------------------------------------- when, for whom, and where

  const DAYS = () => Array.from({ length: 7 }, (_, i) => [String(i + 1), new Intl.DateTimeFormat(document.documentElement.lang || undefined, { weekday: "long", timeZone: "UTC" }).format(new Date(Date.UTC(2024, 0, 1 + i)))]);
  function whenSaid(s) { const day = s.every === "week" ? DAYS()[s.on - 1][1] : s.on; return s.every === "day" ? tl("Every day at {0}", s.at) : s.every === "week" ? tl("Every week on {0} at {1}", day, s.at) : tl("Every month on day {0} at {1}", day, s.at); }

  function sets() {
    const c = state.about.check, may = state.about.edits, runsAs = state.about.runsAs;
    const panel = (id, title, ...kids) => el("section.wfPanel", { "aria-labelledby": id }, el("h3", { id }, title), kids);
    const given = c.assign ? tl("New findings are given to {0}.", person(c.assign)) : tl("New findings are given to nobody at first.");
    return el("div.qcSets", {},
      panel("qcWhenHead", "When it runs", el("p", { translate: "no" }, c.schedule ? whenSaid(c.schedule) : tl("Only when somebody runs it.")), state.about.next ? el("p.wfHint", { translate: "no" }, tl("Next run {0}.", clock(state.about.next))) : null,
        el("p.wfHint", { translate: "no" }, runsAs ? tl("It reads the layers with the rights of {0}, who saved it last.", runsAs) : tl("It is not known with whose rights it runs. Save it again.")), may ? el("button", { type: "button", id: "qcWhen", onclick: schedule }, "Change…") : null),
      panel("qcWhomHead", "Who corrects them", el("p", { translate: "no" }, given), c.assign && c.dueDays ? el("p.wfHint", { translate: "no" }, tl(c.dueDays === 1 ? "They are due a day after they are found." : "They are due {0} days after they are found.", number(c.dueDays))) : null, may ? el("button", { type: "button", id: "qcWhom", onclick: people }, "Change…") : null),
      panel("qcKeptHead", "Where they are kept", c.findings ? [el("p", {}, "The findings are features of a layer, and tasks of a map that opens in Graticula Field."), el("p.wfRow", {}, c.map ? el("a", { href: `/studio/webmap.html?id=${encodeURIComponent(c.map)}` }, "Open the map") : null, c.map ? el("a", { href: `/studio/item/${encodeURIComponent(c.map)}` }, "Details of the map") : null), el("div", { id: "qcShare" })] : el("p", {}, "The first run makes a layer and a map for them.")));
  }
  const person = name => P.people().find(p => p.code === name)?.name || Q.list(state.about.check.people).find(p => p.username === name)?.label || name;

  function schedule() {
    const s = Q.copy(state.about.check.schedule || { every: "", at: "02:00", on: 1 }), zone = Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
    const at = el("input", { type: "time", value: s.at || "02:00", required: true }), on = el("div"), rest = el("div", {}, on, field("qcAt", "At", at, tl("In the time of {0}.", s.zone || zone)));
    const which = select([["", "Only when somebody runs it"], ["day", "Every day"], ["week", "Every week"], ["month", "Every month"]], s.every, v => { s.every = v; s.on = 1; days(); });
    function days() {
      rest.hidden = !s.every;
      on.replaceChildren(...(s.every === "week" ? [field("qcOn", "Day of the week", select(DAYS().map(([v, w]) => [v, w, true]), String(s.on), v => { s.on = Number(v); }))] : s.every === "month" ? [field("qcOn", "Day of the month", select(Array.from({ length: 28 }, (_, i) => [String(i + 1), number(i + 1), true]), String(s.on), v => { s.on = Number(v); }))] : []));
    }
    days();
    const box = dialog("When it runs", [field("qcEvery", "It runs", which), rest], [closes(), saves(async () => {
      if (s.every && !/^\d\d:\d\d$/.test(at.value)) { wrong(at, "Write a time."); return false; }
      await change(c => { if (s.every) c.schedule = { every: s.every, at: at.value, on: Number(s.on) || 1, zone: s.zone || zone }; else delete c.schedule; });
      return true;
    }, () => box, "qcWhen")]);
  }
  /** A dialog's own Save: what is refused is said in it and nothing is lost. */
  function saves(go, box, back) {
    const b = el("button.primary", { type: "button", onclick: async () => {
      if (b.getAttribute("aria-disabled") === "true") return;
      b.setAttribute("aria-disabled", "true"); box().says("Saving…");
      try { if (await go()) { box().close(); draw(); $(back)?.focus(); heard(tl("It is saved.")); return; } box().says(""); } catch (e) { box().says(reason(e), true); }
      b.removeAttribute("aria-disabled");
    } }, "Save");
    return b;
  }

  /** Who can be given findings, and whom a new one is given to. */
  async function people() {
    const c = state.about.check;
    if (c.findings) { try { state.layer = await meta(c.findings, true); } catch (e) { went("The findings could not be read: {0}", e); return; } }
    let some = c.findings ? P.people().map(p => ({ username: p.code, label: p.name })) : Q.list(c.people).length ? Q.copy(c.people) : [{ username: state.about.me, label: state.about.me }];
    let assign = c.assign || "", dirty = false;
    const listed = el("ul.wfFiles", { id: "qcPeople" }), to = el("select", { onchange: () => { assign = to.value; dirty = true; } });
    const days = el("input", { type: "text", inputmode: "numeric", dir: "ltr", autocomplete: "off", value: c.dueDays ?? "", oninput: () => { dirty = true; } });
    const names1 = el("datalist", { id: "qcNames" }), found = new Map(), who = el("input", { type: "text", list: "qcNames", autocomplete: "off", spellcheck: "false", dir: "auto", placeholder: tl("Member's user name") });
    let wait = 0;
    const look = async () => { try { const got = await api(`${HERE}/people?q=${encodeURIComponent(who.value.trim())}`); for (const m of got.members) found.set(m.name.toLowerCase(), m); names1.replaceChildren(...got.members.map(m => el("option", { value: m.name }, m.title && m.title !== m.name ? m.title : ""))); } catch { /* typed whole, it is asked for again */ } };
    who.addEventListener("focus", look, { once: true });
    who.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    who.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); put(); } });
    async function put() {
      const name = who.value.trim().toLowerCase();
      if (!name) { wrong(who, "Write the member's user name."); return; }
      if (!found.has(name)) await look();
      const m = found.get(name);
      if (!m) { wrong(who, "There is no member with this user name."); return; }
      if (!some.some(p => p.username === m.name)) { some.push({ username: m.name, label: m.title || m.name }); dirty = true; }
      who.value = ""; drawPeople(); who.focus(); box.says(tl("{0} can be given findings.", m.title || m.name));
    }
    function drawPeople() {
      listed.replaceChildren(...some.map(p => el("li", {}, el("span", { translate: "no", dir: "auto" }, p.label === p.username ? p.label : `${p.label} (${p.username})`), some.length > 1 ? el("button.wfPlain.wfRemove", { type: "button", "aria-label": tl("Take {0} out", p.label), onclick: () => { some = some.filter(x => x !== p); if (assign === p.username) assign = ""; dirty = true; drawPeople(); who.focus(); } }, "×") : null)));
      to.replaceChildren(...[["", tl("Nobody")], ...some.map(p => [p.username, p.label])].map(([v, w]) => el("option", { value: v, translate: "no" }, w)));
      to.value = assign;
    }
    const box = dialog("Who corrects them", [el("fieldset", {}, el("legend", {}, "They can be given to"), listed, el("div.wfRow", {}, el("label.vh", { for: "qcWho" }, "Member's user name"), Object.assign(who, { id: "qcWho" }), names1, el("button", { type: "button", onclick: put }, "Add"))),
      field("qcAssign", "A new finding is given to", to), field("qcDays", "Days until it is due", days, "Empty: it has no due day.")],
    [closes(), saves(async () => {
      if (who.value.trim()) await put();
      if (who.value.trim()) return false;
      const n = days.value.trim();
      if (n && !(/^\d+$/.test(n) && Number(n) <= 3650)) { wrong(days, "This is a whole number up to 3650."); return false; }
      if (c.findings && c.map) await lists(c.map, some);
      await change(x => { if (assign) x.assign = assign; else delete x.assign; if (n) x.dueDays = Number(n); else delete x.dueDays; if (!x.findings) x.people = some; });
      if (c.findings) state.layer = await meta(c.findings, true);
      dirty = false;
      return true;
    }, () => box, "qcWhom")], { written: () => dirty });
    drawPeople();
  }
  const TYPES = () => [tl("What is written"), tl("Where it is"), tl("Against another layer")];
  async function lists(map, some) {
    const now = state.layer && state.layer.fields.find(f => f.name === "esritask_type")?.domain?.codedValues;
    await api(`/content/webmaps/${encodeURIComponent(map)}/tasks`, { method: "PUT", json: { layer: "findings", types: now && now.length ? now.slice().sort((a, b) => a.code - b.code).map(t => t.name) : TYPES(), assignees: some } });
  }

  // --------------------------------------------------------------------------------------------- the layer and the map

  const operational = (ref, id, title) => ({ id, layerType: "ArcGISFeatureLayer", url: `${location.origin}${layerUrl(ref)}`, title, visibility: true, opacity: 1 });
  /** Puts the layers of a rule on the findings' map, under the findings, where they are not there yet. */
  async function onMap(refs) {
    const map = state.about.check.map, data = await api(`/sharing/rest/content/items/${map}/data?f=json`), info = await api(`/sharing/rest/content/items/${map}?f=json`);
    const there = Q.list(data.operationalLayers).map(l => String(l.url || "").toLowerCase()), more = refs.filter(Boolean).filter((r, i, all) => all.findIndex(o => same(o, r)) === i && !there.some(u => u.endsWith(layerUrl(r).toLowerCase())));
    if (!more.length) return;
    const fresh = [];
    for (const r of more) { const m = await meta(r).catch(() => null); if (m && m.geometryType) fresh.push(operational(r, `checked_${Q.idOf()}`, m.name)); }
    if (!fresh.length) return;
    data.operationalLayers = [...fresh, ...Q.list(data.operationalLayers)];
    await api(`/sharing/rest/content/users/${encodeURIComponent(info.owner)}/items/${map}/update`, { form: { text: JSON.stringify(data) } });
  }

  /** Makes the layer and the map the findings are kept in, and says so in the check. Begun and not finished, it is gone on with. */
  let begun = null;
  async function setUp() {
    const c = state.about.check, title = state.about.title;
    const work = begun || (begun = {});
    if (!work.ref) {
      const made = await api("/admin/hosted/define", { json: { name: Q.serviceName(title), geometryType: "Point", sharing: "private", srid: 4326, fields: Q.COLUMNS.map(([name, type, alias]) => ({ name, type, alias: tl(alias), nullable: true })) } });
      const path = /\/rest\/services\/(.+)\/FeatureServer\/(\d+)/.exec(made.services.feature);
      work.ref = { service: decodeURIComponent(path[1]), layer: Number(path[2]) };
    }
    if (!work.map) {
      const refs = rules().flatMap(r => [r.layer, r.against]).filter(Boolean).filter((l, i, all) => all.findIndex(o => same(o, l)) === i), layers = [];
      for (const r of refs) { const m = await meta(r).catch(() => null); if (m && m.geometryType) layers.push(operational(r, `checked_${layers.length + 1}`, m.name)); }
      const self = await api("/sharing/rest/portals/self?f=json");
      const doc = { operationalLayers: [...layers, operational(work.ref, "findings", tl("Findings"))], baseMap: { baseMapLayers: Q.list(self.defaultBasemap?.baseMapLayers), title: self.defaultBasemap?.title || "" }, spatialReference: { wkid: 102100, latestWkid: 3857 }, version: "2.29", authoringApp: "Graticula", authoringAppVersion: "1" };
      const made = await api(`/sharing/rest/content/users/${encodeURIComponent(state.about.me)}/addItem`, { form: { type: "Web Map", title: tl("{0}: findings", title), snippet: tl("What the data quality check “{0}” found.", title), tags: "data quality", text: JSON.stringify(doc) } });
      work.map = made.id;
    }
    const some = Q.list(c.people).length ? c.people : [{ username: state.about.me, label: state.me.displayName || state.about.me }];
    await lists(work.map, c.assign && !some.some(p => p.username === c.assign) ? [...some, { username: c.assign, label: c.assign }] : some);
    await share(work.ref, work.map).catch(() => { /* the page offers it again */ });
    await change(x => { x.findings = work.ref; x.map = work.map; delete x.people; });
    begun = null;
    metas.delete(layerUrl(work.ref));
  }

  // ------------------------------------------------ who sees the findings

  const wide = { private: 0, shared: 1, org: 2, public: 2 };
  /** How an item is shared: its reach, and its groups. Public findings would name people to everybody: they stay in the organisation. */
  async function reach(id) {
    const info = await api(`/sharing/rest/content/items/${id}?f=json`), groups = await api(`/sharing/rest/content/items/${id}/groups?f=json`).catch(() => ({}));
    return { owner: info.owner, access: info.access, groups: [...Q.list(groups.admin), ...Q.list(groups.member), ...Q.list(groups.other)].map(g => g.id) };
  }
  const serviceItem = async ref => (await api(`/rest/services/${ref.service.split("/").map(encodeURIComponent).join("/")}/FeatureServer?f=json`)).serviceItemId;
  async function share(ref, map) {
    const own = await reach(ITEM_ID);
    for (const id of [await serviceItem(ref), map]) {
      if (!id) continue;
      const its = await reach(id);
      if (wide[own.access] === 2 || own.groups.length) await api(`/sharing/rest/content/users/${encodeURIComponent(its.owner)}/items/${id}/share`, { form: { everyone: "false", org: String(wide[own.access] === 2 || wide[its.access] === 2), groups: [...new Set([...own.groups, ...its.groups])].join(",") } });
    }
  }
  /** Says when whoever may open the check does not see its findings. */
  async function shared() {
    const c = state.about.check, box = $("qcShare");
    if (!box || !c.findings || !c.map || !state.about.edits) return;
    try {
      const own = await reach(ITEM_ID), all = await Promise.all([await serviceItem(c.findings), c.map].filter(Boolean).map(reach));
      const less = all.some(x => wide[x.access] < wide[own.access] && wide[own.access] === 2 || (wide[x.access] !== 2 && own.groups.some(g => !x.groups.includes(g))));
      if (!box.isConnected || !less) return;
      const b = el("button", { type: "button", id: "qcShareNow", onclick: async () => { b.setAttribute("aria-disabled", "true"); try { await share(c.findings, c.map); draw(); $("qcKeptHead").setAttribute("tabindex", -1); $("qcKeptHead").focus(); heard(tl("The findings are shared as the check is.")); } catch (e) { b.removeAttribute("aria-disabled"); went("They were not shared: {0}", e); } } }, "Share them the same way");
      box.replaceChildren(el("p.bad", {}, "The check is shared with people who do not see its findings."), b);
    } catch { /* not theirs to know */ }
  }

  window.GraticulaQualityRules = { open: draw, results, write, people, setUp };
})();
