/*
  Studio's data quality page — ADR-403 §5.7: what a check found, one finding with its feature on a map, and the runs. The rules, and
  when and for whom it runs, are quality-rules.js, over the same helpers.

  The findings are features of a layer like any other, read and changed through the layer: who may see and change them is the layer's
  own sharing, and the same rows are tasks of a map in Graticula Field.
*/
(function () {
  "use strict";

  const Q = window.GraticulaQuality;
  const ITEM_ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const HERE = `/content/quality/${encodeURIComponent(ITEM_ID)}`;
  const PAGE = 100, MOST = 1000;

  const state = { me: null, about: null, out: false, rows: [], total: 0, shown: PAGE, show: "open", rule: "", severity: "", whose: "", text: "", map: innerWidth >= 1000, place: 0, view: null, picked: new Set(), finding: null, layer: null, asked: 0, running: null };
  const kit = window.GraticulaPageKit(state, { signIn: "/studio/quality" });
  const { $, hasToken, el, add, apart, theirs, tl, said, say, went, reason, heard, exchangeSession, api, clock, number, keep, dialog, closes, wrong, field, select, check, mapIn, sweep, ink, look, fit, ask } = kit;

  const STANDS = { open: "Given to nobody", given: "Given", working: "In progress", done: "Corrected, not checked again yet", fixed: "Corrected", accepted: "Right as it is", withdrawn: "Its rule was removed" };
  const severity = n => Q.SEVERITY[n] || Q.SEVERITY[2];
  const chip = (words, kind) => el("span.wfChip", { "data-is": kind }, words);
  const SEVERE = { 3: "high", 4: "critical" };

  // --------------------------------------------------------------------------------------------- layers

  const layerUrl = ref => `/rest/services/${ref.service.split("/").map(encodeURIComponent).join("/")}/FeatureServer/${ref.layer}`;
  const metas = new Map();
  /** A layer as its service describes it, asked for once. */
  function meta(ref, again = false) {
    const url = layerUrl(ref);
    if (again) metas.delete(url);
    if (!metas.has(url)) metas.set(url, api(`${url}?f=json`).catch(e => { metas.delete(url); throw e; }));
    return metas.get(url);
  }
  const query = (ref, form) => api(`${layerUrl(ref)}/query`, { form });
  /** `folder/service/3`, as a finding says which layer its feature is in. */
  const refOf = text => { const at = String(text || "").lastIndexOf("/"); return at < 1 ? null : { service: text.slice(0, at), layer: Number(text.slice(at + 1)) || 0 }; };
  const names = new Map();
  /** A layer's name where it is known, and its address until then. */
  const nameOf = ref => (ref ? names.get(layerUrl(ref)) || ref.service.split("/").pop() : "");
  async function learn() {
    const refs = Q.list(state.about.check.rules).flatMap(r => [r.layer, r.against]).filter(Boolean);
    await Promise.all(refs.map(r => meta(r).then(m => names.set(layerUrl(r), m.name), () => null)));
  }

  /** What a finding's value is a date or a number of is the rule's matter; here it is text. */
  const mine = () => state.about.me;
  const quoted = text => `'${String(text).replace(/'/g, "''")}'`;
  function where() {
    const parts = [{ open: "esritask_status <> 3", fixed: "esritask_status = 3 AND (outcome IS NULL OR outcome <> 'accepted')", accepted: "outcome = 'accepted'", all: "1=1" }[state.show]];
    if (state.rule) parts.push(`rule_id = ${quoted(state.rule)}`);
    if (state.severity) parts.push(`esritask_priority = ${Number(state.severity)}`);
    if (state.whose === "me") parts.push(`esritask_assignee = ${quoted(mine())}`);
    if (state.whose === "nobody") parts.push("esritask_assignee IS NULL");
    if (state.text) { const like = quoted(`%${state.text.toUpperCase()}%`); parts.push(`(feature_id = ${quoted(state.text)} OR UPPER(found_value) LIKE ${like} OR UPPER(rule_name) LIKE ${like})`); }
    return parts.join(" AND ");
  }

  async function list() {
    const asked = ++state.asked, at = state.about.check.findings;
    if (!at) { drawRows(); return; }
    try {
      state.layer = await meta(at);
      const form = { where: where(), outFields: "*", outSR: "3857", orderByFields: `esritask_priority DESC, ${state.layer.objectIdField}`, resultRecordCount: String(MOST) };
      const [got, count] = await Promise.all([query(at, form), query(at, { where: form.where, returnCountOnly: "true" })]);
      if (asked !== state.asked) return;
      state.rows = got.features;
      state.total = count.count;
      const here = new Set(state.rows.map(idOf));
      for (const id of [...state.picked]) if (!here.has(id)) state.picked.delete(id);
      keep(drawRows, "qcShow");
    } catch (e) { if (asked === state.asked) { state.layer = state.layer || null; went("The findings could not be read: {0}", e); } }
  }
  const idOf = f => f.attributes[state.layer.objectIdField];
  const editable = () => !!state.layer && /Update|Editing/i.test(state.layer.capabilities || "");

  // --------------------------------------------------------------------------------------------- the list

  const chosen = () => { const m = /^#finding=(\d+)$/.exec(location.hash); return m ? Number(m[1]) : null; };
  const people = () => (state.layer && state.layer.fields.find(f => f.name === "esritask_assignee")?.domain?.codedValues) || [];
  const person = name => people().find(p => p.code === name)?.name || name;
  const filtered = () => !!(state.rule || state.severity || state.whose || state.text);

  function standing(a) {
    const s = Q.stands(a);
    return s === "given" ? tl("Given to {0}", person(a.esritask_assignee)) : s === "working" ? tl("{0} is on it", person(a.esritask_assignee)) : tl(STANDS[s]);
  }
  const late = a => a.esritask_status !== 3 && a.esritask_duedate && a.esritask_duedate < Date.now() - 86400000;
  const ruleOf = a => Q.list(state.about.check.rules).find(r => r.id === a.rule_id) || null;
  /** What is wrong, in words: the rule's own name says what ought to be. */
  const broken = a => Q.broken(ruleOf(a), { value: a.found_value, other: a.other_id }, tl, { layer: l => apart(nameOf(l)), field: n => apart(fieldName(ruleOf(a), n)) });
  const fieldName = (rule, n) => (names.get(`f:${layerUrl(rule.layer)}`) || {})[n.toLowerCase()] || n;
  function row(f) {
    const a = f.attributes, id = idOf(f);
    const box = el("input", { type: "checkbox", id: `qcTick${id}`, onchange: () => { if (box.checked) state.picked.add(id); else state.picked.delete(id); drawMany(); } });
    box.checked = state.picked.has(id);
    return el("li.qcPick", {}, el("label", {}, el("span.vh", { translate: "no" }, tl("Choose {0}, feature {1}", a.rule_name, a.feature_id)), box),
      el("a.wfRowLink", { href: `#finding=${id}`, id: `qcRow${id}`, "aria-current": chosen() === id ? "true" : null },
        el("span.wfRowName", {}, el("bdi.wfRowTitle", { translate: "no" }, a.rule_name)),
        el("span.wfRowChips", {}, SEVERE[a.esritask_priority] ? chip(severity(a.esritask_priority), SEVERE[a.esritask_priority]) : null, a.reopened ? chip("Came back", "held") : null, late(a) ? chip("Overdue", "overdue") : null, a.esritask_status === 3 ? chip(STANDS[Q.stands(a)], "done") : null),
        el("span.wfRowSays", { translate: "no" }, [broken(a), a.other_id && Q.pairs(ruleOf(a)?.kind) ? tl("{0}, features {1} and {2}", nameOf(refOf(a.source_layer)), a.feature_id, a.other_id) : tl("{0}, feature {1}", nameOf(refOf(a.source_layer)), a.feature_id), a.esritask_status === 3 ? null : standing(a)].filter(Boolean).map(apart).join(" — "))));
  }

  /** Before anything was found: what to do first. */
  function emptyState() {
    const { check: c, edits, last } = state.about, rules = Q.list(c.rules).length;
    return el("div.wfNoneAtAll", {}, el("h2", {}, !rules ? "No rules yet" : "Not run yet"),
      el("p", {}, !rules ? "A rule says what has to be true of a layer: that a field is filled in, that areas do not overlap, that a pipe lies inside its zone. Whatever breaks a rule is found, shown on the map and given to somebody to correct." : "Run the check to see which features break its rules."),
      !edits ? el("p.wfHint", {}, !rules ? "Whoever may change the check writes its rules." : "Whoever may change the check runs it.")
        : !rules ? el("p", {}, el("button.primary", { type: "button", id: "qcFirst", onclick: () => { location.hash = "#rules"; window.GraticulaQualityRules.write(null); } }, "Write the first rule"))
          : !last ? el("p", {}, el("button.primary", { type: "button", id: "qcFirst", onclick: run }, "Run the check")) : null);
  }
  /** The last run in a line. */
  function sum() {
    const { last, next } = state.about;
    if (!last) return null;
    const say1 = going(last) ? tl("The check is running.") : last.state === "failed" ? tl("The last run failed, {0}: {1}", clock(last.ended || last.created), said1(last.why)) : tl("Last run {0}.", clock(last.ended));
    const r = totals(last), news = last.state === "done" ? [tl(r.found === 1 ? "1 finding." : "{0} findings.", number(r.found)), r.fresh ? tl(r.fresh === 1 ? "1 is new." : "{0} are new.", number(r.fresh)) : null, r.gone ? tl(r.gone === 1 ? "1 was corrected." : "{0} were corrected.", number(r.gone)) : null, r.failed ? tl(r.failed === 1 ? "1 rule could not be checked." : "{0} rules could not be checked.", number(r.failed)) : null] : [];
    return el("div.qcSum", {}, el("p", { translate: "no", class: last.state === "failed" ? "bad" : null }, [say1, ...news].filter(Boolean).join(" ")), r.failed ? el("a", { href: "#rules" }, "See which") : null, next ? el("p.wfHint", { translate: "no" }, tl("Next run {0}.", clock(next))) : null);
  }
  const said1 = why => (window.GraticulaI18n && window.GraticulaI18n.say ? window.GraticulaI18n.say(why || "") : why || "");
  const totals = run => Q.list(run.rules).reduce((s, r) => ({ found: s.found + (r.found || 0) - (r.accepted || 0), fresh: s.fresh + (r.new || 0) + (r.back || 0), gone: s.gone + (r.gone || 0), failed: s.failed + (r.state === "failed" ? 1 : 0) }), { found: 0, fresh: 0, gone: 0, failed: 0 });
  const going = run => !!run && ["waiting", "running"].includes(run.state);

  let wait = 0;
  function drawList() {
    const side = $("wfSide");
    if (!side) return;
    const { check: c } = state.about;
    if (!c.findings) { side.replaceChildren(el("h2.vh", {}, "Findings"), el("div", { id: "qcSum" }, sum()), el("div", { id: "qcRows" }, emptyState())); return; }
    const text = el("input", { type: "search", id: "qcText", autocomplete: "off", dir: "auto", placeholder: tl("Feature or value"), "aria-label": "Search the findings", value: state.text, oninput: () => { state.text = text.value.trim(); drawFiltered(); clearTimeout(wait); wait = setTimeout(again, 250); } });
    const set = k => v => { state[k] = v; drawFiltered(); again(); };
    const more = el("details.wfFilters", { id: "qcFilters" }, el("summary", { id: "qcFiltersHead" }),
      field("qcRule", "Rule", select([["", "Every rule"], ...Q.list(c.rules).map(r => [r.id, r.name, true])], state.rule, set("rule"))),
      field("qcSeverity", "Severity", select([["", "Every severity"], ...[4, 3, 2, 1].map(n => [String(n), Q.SEVERITY[n]])], state.severity, set("severity"))),
      field("qcWhose", "Given to", select([["", "Anybody or nobody"], ["me", "Me"], ["nobody", "Nobody"]], state.whose, set("whose"))));
    more.open = !!$("qcFilters")?.open;
    side.replaceChildren(el("h2.vh", {}, "Findings"), el("div", { id: "qcSum" }, sum()),
      el("div.wfListTools", {}, el("label.vh", { for: "qcShow" }, "Which findings"), Object.assign(select([["open", "To be corrected"], ["fixed", "Corrected"], ["accepted", "Right as they are"], ["all", "All findings"]], state.show, set("show")), { id: "qcShow" }), text,
        el("button", { type: "button", id: "qcMapOn", "aria-pressed": String(state.map), onclick: e => { state.map = !state.map; e.currentTarget.setAttribute("aria-pressed", String(state.map)); drawListMap(true); } }, "Map")),
      more, el("div.wfMap", { id: "qcMap", hidden: true, role: "group", "aria-label": "Map of the findings in the list" }),
      el("div.qcCounted", {}, el("p.wfCount", { id: "qcCount", role: "status" }), el("button", { type: "button", id: "qcClear", hidden: true, onclick: clear }, "Clear the filter")), el("div", { id: "qcMany" }), el("div", { id: "qcRows" }));
    drawFiltered();
  }
  /** A closed filter says that it is on. */
  function drawFiltered() {
    const n = [state.rule, state.severity, state.whose].filter(Boolean).length;
    $("qcFiltersHead").textContent = n ? tl("Filter ({0})", number(n)) : tl("Filter");
    $("qcClear").hidden = !filtered();
  }
  function clear() { Object.assign(state, { rule: "", severity: "", whose: "", text: "" }); drawList(); again(); $("qcShow").focus(); }
  const again = () => { state.shown = PAGE; list().then(() => listMap && fitList()); };

  /** What can be done with several at once. */
  function drawMany() {
    const box = $("qcMany");
    if (!box) return;
    const n = state.picked.size, shown = state.rows.slice(0, state.shown);
    if (!shown.length || !editable()) { box.replaceChildren(); return; }
    const all = check("qcAll", n ? tl(n === 1 ? "1 chosen" : "{0} chosen", number(n)) : "Choose all", n > 0 && shown.every(f => state.picked.has(idOf(f))), on => { for (const f of on ? state.rows : []) state.picked.add(idOf(f)); if (!on) state.picked.clear(); keep(drawRows, "qcAll"); });
    const tick = all.querySelector("input");
    tick.indeterminate = n > 0 && !tick.checked;
    const ids = () => [...state.picked];
    keep(() => box.replaceChildren(el("div.qcMany", { role: "group", "aria-label": "With the chosen findings" }, all,
      n ? [el("button", { type: "button", id: "qcManyGive", onclick: () => give(ids()) }, "Give to…"), el("button", { type: "button", id: "qcManyRight", onclick: () => accept(ids()) }, "Right as they are…")] : null)), "qcAll");
  }

  function drawRows() {
    const box = $("qcRows");
    if (!box) return;
    if ($("qcSum")) $("qcSum").replaceChildren(...[sum()].filter(Boolean));
    if (!state.about.check.findings) { box.replaceChildren(emptyState()); return; }
    const n = state.rows.length, shown = Math.min(n, state.shown);
    const count = !n ? tl(filtered() ? "No finding matches." : state.show === "open" ? "Nothing is waiting to be corrected." : "There are none.") : n < state.total ? tl("The first {0} of {1} findings", number(n), number(state.total)) : n === 1 ? tl("1 finding") : tl("{0} findings", number(n));
    if ($("qcCount").textContent !== count) $("qcCount").textContent = count;
    drawMany();
    box.replaceChildren(...(n ? [el("ul.wfList", {}, state.rows.slice(0, shown).map(row))] : []));
    if (shown < n) box.append(el("p", {}, el("button", { type: "button", id: "qcMore", onclick: () => { state.shown += PAGE; keep(drawRows, "qcMore"); } }, "Show more")));
    drawListMap();
  }

  let listMap = null;
  const esri = () => new ol.format.EsriJSON();
  const shapeOf = (f, sr = 3857) => (f.geometry && f.geometry.x !== "NaN" ? esri().readGeometry({ ...f.geometry, spatialReference: { wkid: sr } }) : null);
  const INKS = { 1: "--c8", 2: "--c1", 3: "--c4", 4: "--c2" };
  function drawListMap(fresh = false) {
    const target = $("qcMap");
    if (!target) { listMap = null; return; }
    const placed = state.rows.filter(f => f.geometry);
    target.hidden = !state.map || !placed.length;
    if (target.hidden) return;
    const first = !listMap || listMap.target !== target;
    if (first) {
      const source = new ol.source.Vector(), looks = new Map(Object.entries(INKS).map(([k, v]) => [Number(k), look(ink(v))]));
      const on = [new ol.style.Style({ zIndex: 9, image: new ol.style.Circle({ radius: 11, stroke: new ol.style.Stroke({ color: ink("--ink"), width: 3 }) }) })];
      const map = mapIn(target, [new ol.layer.Vector({ source, style: f => { const s = looks.get(f.get("severity")) || looks.get(2); return f.getId() === chosen() ? [...s, ...on] : s; } })]);
      map.on("singleclick", e => { const f = map.forEachFeatureAtPixel(e.pixel, x => x, { hitTolerance: 6 }); if (f) location.hash = `#finding=${f.getId()}`; });
      map.on("pointermove", e => { target.style.cursor = !e.dragging && map.hasFeatureAtPixel(e.pixel, { hitTolerance: 6 }) ? "pointer" : ""; });
      listMap = { target, source, map };
    }
    listMap.source.clear();
    listMap.source.addFeatures(placed.map(f => { const one = new ol.Feature({ geometry: shapeOf(f), severity: f.attributes.esritask_priority }); one.setId(idOf(f)); return one; }));
    if (first || fresh) fitList();
  }
  const fitList = () => listMap && fit(listMap.map, listMap.source, 17);

  /** The list's map as it was before a finding was opened; fitted anew when nothing found is on it. */
  function showList() {
    const view = listMap.map.getView(), v = state.view;
    if (v) { view.setCenter(v.center); view.setZoom(v.zoom); }
    const seen = v && view.calculateExtent(listMap.map.getSize());
    if (!seen || !listMap.source.getFeatures().some(f => f.getGeometry().intersectsExtent(seen))) fitList();
  }

  // --------------------------------------------------------------------------------------------- one finding

  const facts = pairs => el("dl.wfFacts", {}, pairs.filter(p => p && p[1]).map(([k, v]) => [el("dt", {}, k), v instanceof Node ? v : el("dd", { translate: "no", dir: "auto" }, v)]));
  const plain = (f, v) => (v === null || v === undefined || v === "" ? "—" : f.type === "esriFieldTypeDate" ? clock(v) : (f.domain?.codedValues || []).find(c => String(c.code) === String(v))?.name || String(v));

  /** The finding after this one in the list, also when this one has left it. */
  function next(id) { const at = state.rows.findIndex(f => idOf(f) === id), f = at < 0 ? state.rows[Math.min(state.place, state.rows.length - 1)] : state.rows[at + 1]; return f && idOf(f) !== id ? idOf(f) : null; }
  const back = id => el("p.wfBack", {}, el("a", { href: "#", id: "qcBack" }, "All findings"), id && next(id) ? el("a", { href: `#finding=${next(id)}`, id: "qcNext" }, "Next finding") : null);
  function drawFinding(f) {
    const box = $("wfJob");
    if (!box) return;
    if (!f) { box.replaceChildren(); return; }
    const a = f.attributes, id = idOf(f), may = editable(), open = a.esritask_status !== 3, ref = refOf(a.source_layer), rule = ruleOf(a), plainly = s => String(s).replace(/[\u2068\u2069]/g, "");
    const help = String(a.esritask_description || "").split("\n").slice(1).join("\n");
    box.replaceChildren(); add(box, back(id), el("p.wfHint.qcOver", {}, "Broken rule"),
      el("h2", { id: "wfJobName", tabindex: -1, translate: "no", dir: "auto" }, a.rule_name),
      el("p.wfChips", {}, chip(severity(a.esritask_priority), SEVERE[a.esritask_priority] || "low"), chip(STANDS[Q.stands(a)], open ? "open" : "done"), a.reopened ? chip(tl(a.reopened === 1 ? "Came back once" : "Came back {0} times", number(a.reopened)), "held") : null, late(a) ? chip("Overdue", "overdue") : null),
      help ? el("p.wfWords", { translate: "no", dir: "auto" }, help) : null,
      facts([["What was found", broken(a)], ["What is asked", rule && plainly(sentence(rule)) !== a.rule_name ? sentence(rule) : null], ["Layer", nameOf(ref)], ["Feature", a.feature_id], ["Other feature", a.other_id], ["Given to", a.esritask_assignee ? person(a.esritask_assignee) : null], ["Due", a.esritask_duedate ? kit.day(new Date(a.esritask_duedate).toISOString().slice(0, 10)) : null],
        ["Found", a.found_at ? clock(a.found_at) : null], ["Closed", a.closed_at ? clock(a.closed_at) : null], ["Notes", a.esritask_notes]]),
      may ? el("div.wfActs", {}, open ? [el("button.primary", { type: "button", id: "qcGive", onclick: () => give([id]) }, a.esritask_assignee ? "Give to somebody else…" : "Give to…"), el("button", { type: "button", id: "qcDone", onclick: () => done(id) }, "It is corrected"), el("button", { type: "button", id: "qcRight", onclick: () => accept([id]) }, "Right as it is…")]
        : [next(id) ? el("button.primary", { type: "button", id: "qcOn", onclick: () => { location.hash = `#finding=${next(id)}`; } }, "Next finding") : null, el("button", { type: "button", id: "qcAgain", onclick: () => reopen(id) }, "Open it again")]) : null,
      el("section.wfPart", { "aria-labelledby": "qcHereHead" }, el("h3", { id: "qcHereHead" }, "Where it is"), el("div.wfMap", { id: "qcHere", role: "group", "aria-label": "Map of the feature" }), el("p.wfHint", { id: "qcHereSays", role: "status" }), el("p", { id: "qcHereOpen" })),
      el("section.wfPart", { id: "qcValues", hidden: true, "aria-labelledby": "qcValuesHead" }, el("h3", { id: "qcValuesHead" }, "What the feature says")));
    drawHere(f, ref, rule);
  }
  /** The features themselves, as they are now. */
  async function drawHere(f, ref, rule) {
    const a = f.attributes, id = idOf(f), target = $("qcHere"), source = new ol.source.Vector(), styles = { mine: look(ink("--c2")), other: look(ink("--c1")), spot: [new ol.style.Style({ image: new ol.style.Circle({ radius: 13, stroke: new ol.style.Stroke({ color: ink("--c2"), width: 3 }) }) })] };
    const at = shapeOf(f), one = (g, is) => { if (g) source.addFeature(new ol.Feature({ geometry: g, is })); };
    const other = rule && rule.against ? rule.against : ref;
    const read = async (from, oid) => { if (!from || !oid) return null; const m = await meta(from), got = await query(from, { objectIds: String(oid), outFields: "*", outSR: "3857" }); return { meta: m, row: got.features[0] || null }; };
    const [its, his] = await Promise.all([read(ref, a.feature_id).catch(() => undefined), read(other, a.other_id).catch(() => undefined)]);
    if (chosen() !== id || !target.isConnected) return;
    const shape = its && its.row && shapeOf(its.row);
    if (his && his.row) one(shapeOf(his.row), "other");
    one(shape, "mine"); one(at, "spot");
    target.hidden = source.isEmpty();
    $("qcHereSays").textContent = its === undefined ? "The feature's layer cannot be read by you." : its && !its.row ? "The feature is no longer in its layer." : source.isEmpty() ? "The feature has no place." : his && his.row ? "The feature is red, the other one is blue, and the ring is where they meet." : "";
    if (!source.isEmpty()) { const map = mapIn(target, [new ol.layer.Vector({ source, style: x => styles[x.get("is")] })], { read: true }); fit(map, source, 18); }
    const c = (at || shape) && ol.extent.getCenter((at || shape).getExtent()), map = state.about.check.map;
    if (c && map) { const [lon, lat] = ol.proj.toLonLat(c); $("qcHereOpen").replaceChildren(el("a", { href: `/studio/webmap.html?id=${encodeURIComponent(map)}&center=${lon.toFixed(6)},${lat.toFixed(6)}&level=18`, target: "_blank" }, "Open it in Map Viewer to correct it")); }
    if (its && its.row) {
      const about = new Set([rule && rule.field, rule && rule.other, ...Q.list(rule && rule.fields)].filter(Boolean).map(x => x.toLowerCase()));
      const fields = its.meta.fields.filter(x => !["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry"].includes(x.type)).sort((x, y) => about.has(y.name.toLowerCase()) - about.has(x.name.toLowerCase()));
      $("qcValues").append(el("dl.wfFacts", {}, fields.map(x => [el("dt", { translate: "no", dir: "auto" }, x.alias || x.name), el("dd", { translate: "no", dir: "auto" }, about.has(x.name.toLowerCase()) ? el("b", {}, plain(x, its.row.attributes[x.name])) : plain(x, its.row.attributes[x.name]))])));
      $("qcValues").hidden = !fields.length;
    }
  }
  const sentence = rule => { const m = names.get(`f:${layerUrl(rule.layer)}`) || {}; return Q.sentence(rule, tl, { layer: l => apart(nameOf(l)), field: f => apart(m[f.toLowerCase()] || f) }); };
  /** The fields' own names, for the sentences. */
  async function learnFields() { await Promise.all(Q.list(state.about.check.rules).map(r => meta(r.layer).then(m => names.set(`f:${layerUrl(r.layer)}`, Object.fromEntries(m.fields.map(f => [f.name.toLowerCase(), f.alias || f.name]))), () => null))); }

  // --------------------------------------------------------------------------------------------- what is done with them

  async function edit(ids, attributes) {
    const at = state.about.check.findings, id = state.layer.objectIdField;
    for (let i = 0; i < ids.length; i += 200) {
      const got = await api(`${layerUrl(at)}/applyEdits`, { form: { updates: JSON.stringify(ids.slice(i, i + 200).map(n => ({ attributes: { [id]: n, ...attributes } }))) } });
      const bad = got.updateResults.find(r => !r.success);
      if (bad) throw new Error(bad.error?.description || bad.error?.message || "The finding could not be changed");
    }
  }
  /** After a change: read again, and say what was done. */
  async function changed(words) {
    await list();
    const id = chosen();
    if (id) { const f = await one(id).catch(() => null); if (f && chosen() === id) { state.finding = f; keep(() => drawFinding(f), "wfJobName"); } }
    heard(words);
  }
  async function act(words, ids, attributes) { try { await edit(ids, attributes); await changed(words); } catch (e) { went("It was not changed: {0}", e); } }
  const done = id => act(tl("It is marked as corrected. The next run checks it."), [id], { esritask_status: 3, outcome: null, closed_at: Date.now() });
  const reopen = id => act(tl("It is open again."), [id], { esritask_status: state.finding.attributes.esritask_assignee ? 1 : 0, outcome: null, closed_at: null });
  const accept = ids => ask(ids.length === 1 ? "Is it right as it is?" : "Are they right as they are?", [ids.length === 1 ? "The feature breaks the rule and is right all the same. Later runs do not bring it back." : tl("{0} features break their rule and are right all the same. Later runs do not bring them back.", number(ids.length))], "Right as it is", false, "Why, for whoever looks later", async ({ why }) => {
    await edit(ids, { esritask_status: 3, outcome: "accepted", closed_at: Date.now(), ...(why ? { esritask_notes: why } : {}) });
    state.picked.clear();
  }).then(a => a && changed(tl("It is kept as right.")));

  function give(ids) {
    const first = ids.length === 1 ? state.rows.concat(state.finding || []).find(f => idOf(f) === ids[0])?.attributes : null;
    const all = people(), to = select([...all.map(p => [p.code, p.name, true]), ["", "Nobody"]], first ? first.esritask_assignee || (all[0] || {}).code || "" : (all[0] || {}).code || "");
    const due = el("input", { type: "date", value: first && first.esritask_duedate ? new Date(first.esritask_duedate).toISOString().slice(0, 10) : "" });
    const how = select([...(first ? [] : [["", "As each one is"]]), ...[4, 3, 2, 1].map(n => [String(n), Q.SEVERITY[n]])], first ? String(first.esritask_priority || 2) : "");
    const box = dialog(ids.length === 1 ? "Give the finding to somebody" : tl("Give {0} findings to somebody", number(ids.length)), [field("qcTo", "Given to", to), field("qcDue", "Due", due), field("qcHow", "Severity", how),
      state.about.edits ? el("p.wfHint", {}, "Is somebody missing? ", el("button.wfLink", { type: "button", onclick: () => { box.close(); window.GraticulaQualityRules.people(); } }, "Choose who can be given findings")) : null], [closes(),
      el("button.primary", { type: "button", onclick: async e => {
        const b = e.currentTarget; b.setAttribute("aria-disabled", "true");
        try {
          await edit(ids, { esritask_assignee: to.value || null, esritask_status: to.value ? 1 : 0, ...(due.value || first ? { esritask_duedate: due.value ? Date.parse(`${due.value}T00:00:00Z`) : null } : {}), ...(how.value ? { esritask_priority: Number(how.value) } : {}) });
          state.picked.clear(); box.close(); await changed(to.value ? tl("It is given to {0}.", person(to.value)) : tl("It is given to nobody."));
        } catch (x) { b.removeAttribute("aria-disabled"); box.says(reason(x), true); }
      } }, first ? "Give it" : "Give them")]);
    return box;
  }

  // --------------------------------------------------------------------------------------------- runs

  /** Runs the check; before the first time, makes the layer its findings are kept in. */
  async function run() {
    const b = $("qcRun");
    if (b.getAttribute("aria-disabled") === "true") return;
    if (!Q.list(state.about.check.rules).length) { location.hash = "#rules"; say("The check has no rules yet.", true); return; }
    b.setAttribute("aria-disabled", "true");
    try {
      if (!state.about.check.findings) { say("Making the layer and the map the findings are kept in…"); await window.GraticulaQualityRules.setUp(); drawList(); }
      await api(`${HERE}/run`, { json: {} });
      say("");
      heard(tl("The check is running."));
      await follow(true);
    } catch (e) { went("The check was not run: {0}", e); b.removeAttribute("aria-disabled"); }
  }
  /** The last run as it is now; the page's parts that show it are drawn again. */
  async function follow(now = false) {
    const was = state.about.last;
    const got = await api(HERE);
    if (now || JSON.stringify(got.last) !== JSON.stringify(was) || got.next !== state.about.next) {
      state.about = got;
      drawRun();
      if ($("qcSum")) $("qcSum").replaceChildren(...[sum()].filter(Boolean));
      if (going(was) && !going(got.last)) { heard(got.last.state === "done" ? tl("The check is done.") : tl("The check failed.")); if ($("qcRows")) await list(); }
      if ($("qcRunList")) await drawRuns();
      window.GraticulaQualityRules.results();
    }
  }
  function drawRun() {
    const b = $("qcRun"), last = state.about.last, at = going(last) ? Q.list(last.rules).filter(r => ["done", "failed"].includes(r.state)).length : 0;
    b.hidden = !state.about.edits || !Q.list(state.about.check.rules).length;
    if (going(last)) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled");
    b.textContent = !going(last) ? tl("Run the check") : last.state === "waiting" || !Q.list(last.rules).length ? tl("Waiting to run…") : tl("Running: rule {0} of {1}", number(Math.min(at + 1, last.rules.length)), number(last.rules.length));
  }

  const RUN = { waiting: "Waiting", running: "Running", done: "Done", failed: "Failed" };
  const wholly = ms => (ms < 1000 ? tl("less than a second") : ms < 60000 ? tl("{0} s", number(Math.round(ms / 1000))) : tl("{0} min", number(Math.round(ms / 60000))));
  async function drawRuns() {
    let runs;
    try { runs = (await api(`${HERE}/runs`)).runs; } catch (e) { went("The runs could not be read: {0}", e); return; }
    const box = $("qcRunList");
    if (!box) return;
    const open = new Set([...box.querySelectorAll("details[open]")].map(d => d.id));
    const n = v => el("td.n", { translate: "no" }, v === null || v === undefined ? "—" : number(v));
    keep(() => box.replaceChildren(!runs.length ? el("p.wfNone", {}, "The check has not been run yet.") : el("ul.qcRuns", {}, runs.map((r, i) => {
      const t = totals(r), d = el("details", { id: `qcRun${r.id}` }, el("summary", { id: `qcRunHead${r.id}` }, el("span", { translate: "no" }, clock(r.started || r.created)), chip(RUN[r.state], r.state === "failed" ? "failed" : r.state === "done" ? "done" : "open"),
        r.state === "done" ? el("span", { translate: "no" }, [tl(t.found === 1 ? "1 finding" : "{0} findings", number(t.found)), tl("{0} new", number(t.fresh)), tl("{0} corrected", number(t.gone))].join(" · ")) : null, t.failed ? chip(tl(t.failed === 1 ? "1 rule failed" : "{0} rules failed", number(t.failed)), "failed") : null,
        el("span.wfHint", { translate: "no" }, r.by ? tl("Asked for by {0}", r.by) : tl("By the schedule"))),
      r.why ? el("p.bad.qcWhy", { translate: "no" }, said1(r.why)) : null,
      Q.list(r.rules).length ? el("div.qcScroll", { tabindex: 0, role: "group", "aria-label": "What each rule came to" }, el("table", {}, el("thead", {}, el("tr", {}, el("th", { scope: "col" }, "Rule"), ["Looked at", "Findings", "New", "Came back", "Corrected", "Right as it is"].map(h => el("th.n", { scope: "col" }, h)), el("th", { scope: "col" }, "Took"))),
        el("tbody", {}, r.rules.map(x => el("tr", {}, el("td", { translate: "no", dir: "auto" }, x.name, x.why ? el("p.bad", {}, said1(x.why)) : null), n(x.checked), el("td.n", { translate: "no" }, x.found === undefined ? "—" : x.more ? tl("more than {0}", number(x.found - (x.accepted || 0))) : number(x.found - (x.accepted || 0))), n(x.new), n(x.back), n(x.gone), n(x.accepted), el("td.qcTook", { translate: "no" }, x.ms === undefined ? "—" : wholly(x.ms))))))) : null);
      d.open = open.size ? open.has(d.id) : i === 0;
      return el("li", {}, d);
    }))), "wfMain");
  }

  // --------------------------------------------------------------------------------------------- the page

  const one = async id => { const f = (await query(state.about.check.findings, { objectIds: String(id), outFields: "*", outSR: "3857" })).features[0]; if (!f) throw new Error(tl("There is no such finding. It may have been removed.")); return f; };
  function bar() {
    const at = location.hash.startsWith("#rules") ? "qcToRules" : location.hash.startsWith("#runs") ? "qcToRuns" : "qcToFindings";
    for (const id of ["qcToFindings", "qcToRules", "qcToRuns"]) if (id === at) $(id).setAttribute("aria-current", "page"); else $(id).removeAttribute("aria-current");
    drawRun();
  }
  let before = null;
  async function route() {
    if (!state.about) return;
    bar();
    const id = chosen(), part = location.hash.startsWith("#rules") ? "rules" : location.hash.startsWith("#runs") ? "runs" : "findings";
    document.title = `${state.about.title} · Graticula`;
    if (part !== "findings") {
      document.body.classList.remove("wfOne");
      before = null; listMap = null; state.finding = null;
      if ($("qcWide")?.dataset.part !== part) {
        const box = el("div", { id: "qcWide", "data-part": part });
        $("wfMain").replaceChildren(box);
        if (part === "rules") window.GraticulaQualityRules.open(box); else { box.append(el("div.qcHead", {}, el("h2", {}, "History")), el("div", { id: "qcRunList" })); await drawRuns(); }
      }
      sweep();
      return;
    }
    if (!$("wfSide")) { $("wfMain").replaceChildren(el("section", { id: "wfSide", "aria-label": "Findings" }), el("section", { id: "wfJob", "aria-label": "Finding" })); drawList(); await list(); }
    document.body.classList.toggle("wfOne", id !== null);
    for (const a of document.querySelectorAll(".wfRowLink")) if (a.getAttribute("href") === `#finding=${id}`) a.setAttribute("aria-current", "true"); else a.removeAttribute("aria-current");
    sweep();
    const was = before;
    if (id !== null) { const at = state.rows.findIndex(x => idOf(x) === id); if (at >= 0) state.place = at; if (was === null && listMap) { const v = listMap.map.getView(); state.view = v.getCenter() ? { center: v.getCenter(), zoom: v.getZoom() } : null; } }
    requestAnimationFrame(() => {
      if (!listMap) return;
      listMap.map.updateSize(); listMap.source.changed();
      const at = id !== null && listMap.source.getFeatureById(id);
      if (at) listMap.map.getView().setCenter(at.getGeometry().getCoordinates()); else if (id === null && was) showList();
    });
    if (id === null) {
      before = null; state.finding = null; drawFinding(null);
      // The row that was opened, or the one that took its place.
      if (was) { const f = state.rows[Math.min(state.place, state.rows.length - 1)]; ($(`qcRow${was}`) || (f && $(`qcRow${idOf(f)}`)) || $("qcShow"))?.focus({ preventScroll: false }); }
      return;
    }
    before = id;
    if (!state.about.check.findings) { location.hash = ""; return; }
    $("wfJob").replaceChildren(el("p.wfHint", {}, "Loading…"));
    try {
      state.layer = state.layer || await meta(state.about.check.findings);
      const f = state.rows.find(x => idOf(x) === id) || await one(id);
      if (chosen() !== id) return;
      state.finding = f;
      drawFinding(f);
    } catch (e) { if (chosen() === id) $("wfJob").replaceChildren(back(null), el("p.bad", { id: "wfJobName", tabindex: -1 }, reason(e))); }
    scrollTo(0, 0);
    $("wfJobName")?.focus({ preventScroll: true });
  }

  let read = 0;
  setInterval(() => {
    if (!state.about || document.hidden || document.querySelector("dialog[open]") || Date.now() - read < (going(state.about.last) ? 1500 : 30000)) return;
    read = Date.now();
    follow().catch(() => { /* said when something is done */ });
  }, 500);

  async function open() {
    if (!hasToken()) await exchangeSession();
    const none = (title, text) => { say(""); $("wfTitle").textContent = ""; $("wfTitle").hidden = true; $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h1", {}, title), el("p", {}, text), el("p", {}, el("a", { href: "/studio/quality" }, "Go to your data quality checks")))); heard(text); };
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = !!(state.me && state.me.authenticated);
    $("wfSignIn").hidden = known;
    $("wfSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    if (!known) { none("Sign in first", "What a check found names people and features, so it is shown to signed-in members only."); return; }
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { none("No data quality check is open", "This address names no data quality check."); return; }
    $("wfItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    try { state.about = await api(HERE); }
    catch (e) { none("No data quality check is open", e.status === 404 ? "There is no data quality check here that you may open. Ask its owner to share it." : reason(e)); return; }
    $("wfTitle").textContent = state.about.title;
    $("wfTitle").translate = false;
    $("wfItem").hidden = $("wfTabs").hidden = false;
    await Promise.all([learn(), learnFields()]);
    say("");
    await route();
  }

  $("qcRun").addEventListener("click", run);
  window.addEventListener("hashchange", route);
  matchMedia("(min-width: 1000px)").addEventListener("change", () => listMap && listMap.map.updateSize());

  window.GraticulaQualityPage = { ...kit, Q, ITEM_ID, HERE, state, meta, metas, layerUrl, names, nameOf, sentence, chip, severity, SEVERE, said1, run, list, drawList, people, bar,
    reload: async () => { state.about = await api(HERE); drawRun(); await Promise.all([learn(), learnFields()]); } };
  document.addEventListener("DOMContentLoaded", open);
})();
