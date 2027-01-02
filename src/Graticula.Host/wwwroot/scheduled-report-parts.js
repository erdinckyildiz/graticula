/*
  What a scheduled report is made of — ADR-404 §5.2 and §5.6: its parts, added, changed and put in order one by one, each kept as soon as
  it is saved, with the pages as they would be today beside them; and the start from a dashboard. Over scheduled-report.js's helpers.
*/
(function () {
  "use strict";

  const P = window.GraticulaReportPage;
  const { $, R, HERE, state, report, zoned, change, said1, el, apart, tl, went, reason, heard, api, number, keep, dialog, closes, wrong, field, check, select, ask, layerUrl, nameOf, same, load, meta, names, fieldNamed, usable, ownName, condition, misread, codesOf, amounts, pickLayer, pickItem, saves } = P;
  const parts = () => R.list(report().parts);
  const titles = new Map();
  const fields = ref => (names.get(`m:${layerUrl(ref)}`) || null);
  const learnt = async ref => { const m = await load(ref); if (ref) names.set(`m:${layerUrl(ref)}`, m); return m; };
  const say1 = { layer: nameOf, field: (ref, n) => fieldNamed(fields(ref), n)?.alias || n, item: id => titles.get(id) || tl("An item you may not see") };

  /** The names the list shows, asked for once. */
  let learning = null;
  const learn = () => (learning = Promise.all(parts().flatMap(p => [p.layer && !fields(p.layer) ? learnt(p.layer).catch(() => null) : null, p.item && !titles.has(p.item) ? api(`/sharing/rest/content/items/${encodeURIComponent(p.item)}?f=json`).then(i => titles.set(p.item, i.title), () => null) : null])));

  // --------------------------------------------------------------------------------------------- the list

  const arrow = down => { const s = document.createElementNS("http://www.w3.org/2000/svg", "svg"); for (const [k, v] of Object.entries({ viewBox: "0 0 16 16", width: 16, height: 16, "aria-hidden": "true", focusable: "false" })) s.setAttribute(k, v); const p = document.createElementNS("http://www.w3.org/2000/svg", "path"); for (const [k, v] of Object.entries({ d: down ? "M3 6l5 5 5-5" : "M3 10l5-5 5 5", fill: "none", stroke: "currentColor", "stroke-width": 2 })) p.setAttribute(k, v); s.append(p); return s; };
  const nameOfPart = p => p.title || (p.layer && !(p.kind === "numbers" && p.numbers.length === 1 && p.numbers[0].label) ? `${tl(R.of(p.kind).name)} – ${nameOf(p.layer)}` : p.kind === "map" || p.kind === "quality" ? titles.get(p.item) : p.kind === "numbers" ? p.numbers[0].label : null) || tl(R.of(p.kind).name);
  function item(p, i, all) {
    const k = R.of(p.kind), name = nameOfPart(p), words = R.sentence(p, tl, say1), plain = s => String(s).replace(/[\u2068\u2069]/g, ""), got = R.list(state.tried && state.tried.parts).find(x => x.id === p.id);
    return el("li", { id: `srPart-${p.id}` }, el("div", {}, el("h3", { translate: "no" }, el("bdi", {}, name)),
      el("p", { translate: "no" }, [name === tl(k.name) || name.startsWith(`${tl(k.name)} –`) ? null : tl(k.name), plain(words) === plain(name) ? null : words, p.during ? tl(R.SPANS[p.during]) : null, p.where ? tl("where {0}", p.where) : null].filter(Boolean).map(apart).join(" — "))),
    el("div.wfRow", {}, el("button.srMove", { type: "button", id: `srUp-${p.id}`, disabled: i === 0, "aria-label": tl("Move {0} up", name), onclick: () => move(p, -1) }, arrow(false)), el("button.srMove", { type: "button", id: `srDn-${p.id}`, disabled: i === all.length - 1, "aria-label": tl("Move {0} down", name), onclick: () => move(p, 1) }, arrow(true)),
      p.kind === "break" ? null : el("button", { type: "button", id: `srEdit-${p.id}`, "aria-label": tl("Change {0}", name), onclick: () => write(p) }, "Change…"), el("button", { type: "button", id: `srDrop-${p.id}`, "aria-label": tl("Remove {0}", name), onclick: () => drop(p) }, "Remove…")),
    got && got.why ? el(got.state === "failed" ? "p.bad" : "p.wfHint", { translate: "no" }, said1(got.why)) : null);
  }
  function draw() {
    const box = $("srWide");
    if (!box || box.dataset.part !== "contents") return;
    const all = parts(), list1 = el("ul.qcRules.srParts", { id: "srPartList" }, all.map(item));
    const page = report().page || {}, paper = tl({ a3: "A3", letter: "Letter" }[page.size] || "A4"), way = tl(page.orientation === "landscape" ? "Landscape" : "Portrait");
    box.replaceChildren(el("div.srBoth", { class: all.length ? "srBoth seen" : "srBoth" }, el("section", { "aria-labelledby": "srPartsHead" },
      el("div.qcHead", {}, el("h2", { id: "srPartsHead", tabindex: -1 }, "Contents"), all.length ? el("div.srWays", {}, el("button", { type: "button", id: "srAdd", onclick: () => write(null) }, "Add a part"), el("button", { type: "button", id: "srFrom", onclick: fromDashboard }, "From a dashboard…")) : null),
      all.length ? list1 : el("div.wfNoneAtAll", {}, el("h2", {}, "Nothing in it yet"), el("p", {}, "A report is made of parts, one under the other: numbers, charts, tables and maps of your layers, and words of your own."), el("p.srWays", { style: "justify-content:center" }, el("button.primary", { type: "button", id: "srAdd", onclick: () => write(null) }, "Add the first part"), el("button", { type: "button", id: "srFrom", onclick: fromDashboard }, "Start from a dashboard…"))),
      all.length ? el("section.wfPanel", { "aria-labelledby": "srPaperHead" }, el("h3", { id: "srPaperHead" }, "The pages"), el("p", { translate: "no" }, [paper, way].join(", ")), report().under ? el("p", { translate: "no", dir: "auto" }, report().under) : null, el("button", { type: "button", id: "srPaper", onclick: paperOf }, "Change…")) : null),
    all.length ? el("section", { "aria-labelledby": "srSeenHead" }, el("div.qcHead", {}, el("h2", { id: "srSeenHead" }, "Preview"), el("button", { type: "button", id: "srLook", onclick: () => look(true) }, "Refresh")), el("p.wfHint", { id: "srSeenSays", role: "status" }), el("div.srPages", { id: "srPages", tabindex: 0, role: "group", "aria-label": "Pages of the report", hidden: true })) : null));
    shown();
    if (all.length) { if (state.triedFor !== JSON.stringify(report())) look(); learn().then(() => redraw()); }
  }
  /** The list again, in place: the names and the reasons have come. */
  const redraw = () => { const box = $("srPartList"); if (box) { const all = parts(); keep(() => box.replaceChildren(...all.map(item)), "srPartsHead"); } };

  // --------------------------------------------------------------------------------------------- the pages as they would be

  let asked = 0, stop = null;
  function shown() {
    const box = $("srPages"), t = state.tried;
    if (!box || !t) return;
    box.hidden = !t.shown.length;
    box.replaceChildren(...t.shown.map((src, i) => el("button.srPage", { type: "button", id: `srPage${i}`, title: tl("Open page {0} larger", number(i + 1)), onclick: () => large(i) }, el("img", { src, alt: tl("Page {0} of {1}. Open it larger.", number(i + 1), number(t.pages)) }))));
    const says = t.pages > t.shown.length ? tl("The first {0} of {1} pages.", number(t.shown.length), number(t.pages)) : tl(t.pages === 1 ? "1 page" : "{0} pages", number(t.pages)), bad = R.list(t.parts).filter(p => p.state === "failed").length;
    $("srSeenSays").textContent = bad ? `${says} · ${tl(bad === 1 ? "1 part could not be made; the reason is under it." : "{0} parts could not be made; the reasons are under them.", number(bad))}` : says;
  }
  /** A page at the size it is read in. */
  function large(at) {
    const t = state.tried, shows = el("img", { alt: "" }), scroll = el("div.srLarge", { tabindex: 0, role: "group", dir: t.rightToLeft ? "rtl" : "ltr" }, shows), all = t.shown.length;
    const turn = by => { at = Math.min(Math.max(at + by, 0), all - 1); shows.src = t.shown[at]; shows.alt = tl("Page {0} of {1}", number(at + 1), number(t.pages)); scroll.setAttribute("aria-label", shows.alt); says.textContent = shows.alt; scroll.scrollTop = 0; for (const [b, off] of [[before, at === 0], [after, at === all - 1]]) if (off) b.setAttribute("aria-disabled", "true"); else b.removeAttribute("aria-disabled"); };
    const says = el("span.srWhich", { role: "status", translate: "no" }), before = el("button", { type: "button", onclick: () => turn(-1) }, "Page before"), after = el("button", { type: "button", onclick: () => turn(1) }, "Next page");
    const box = dialog("Preview", scroll, [all > 1 ? [before, after] : null, says, closes("Close")].flat().filter(Boolean), { wide: true });
    box.classList.add("srLargeBox");
    turn(0); scroll.focus();
  }
  async function look(again = false) {
    const mine = ++asked, now = JSON.stringify(report());
    if (!$("srPages")) return;
    if (stop) stop.abort();
    stop = new AbortController();
    $("srPages").setAttribute("aria-busy", "true");
    $("srSeenSays").textContent = tl("Making the pages…");
    try {
      const got = await api(`${HERE}/try`, { json: zoned(report()), signal: stop.signal });
      if (mine !== asked) return;
      state.tried = got; state.triedFor = now;
      shown(); redraw();
      if (again) heard(tl("The pages are as they would be now."));
    } catch (e) { if (mine === asked && e.name !== "AbortError" && $("srSeenSays")) $("srSeenSays").textContent = reason(e); }
    if (mine === asked) $("srPages")?.removeAttribute("aria-busy");
  }

  // --------------------------------------------------------------------------------------------- order, and out

  async function move(p, by) {
    const id = `${by < 0 ? "srUp" : "srDn"}-${p.id}`;
    try {
      await change(r => { const at = r.parts.findIndex(x => x.id === p.id), to = at + by; if (at < 0 || to < 0 || to >= r.parts.length) return; const [one] = r.parts.splice(at, 1); r.parts.splice(to, 0, one); });
      draw();
      const at = parts().findIndex(x => x.id === p.id);
      ($(id) && !$(id).disabled ? $(id) : $(`${by < 0 ? "srDn" : "srUp"}-${p.id}`))?.focus();
      heard(tl("{0} is now number {1} of {2}.", nameOfPart(p), number(at + 1), number(parts().length)));
    } catch (e) { went("It was not moved: {0}", e); }
  }
  async function drop(p) {
    const yes = await ask("Remove the part?", [nameOfPart(p), "It is taken out of the report. Reports made already stay as they are."], "Remove the part", true, null, () => change(r => { r.parts = r.parts.filter(x => x.id !== p.id); }));
    if (!yes) return;
    draw(); ($("srAdd") || $("srPartsHead"))?.focus(); heard(tl("The part is removed."));
  }

  // --------------------------------------------------------------------------------------------- writing a part

  /** The layers the report speaks of already, to be chosen without looking for them. */
  const known = () => parts().map(p => p.layer).filter(Boolean).filter((l, i, all) => all.findIndex(o => same(o, l)) === i);
  const LEAST = { chart: 10, table: 25 }, MOST = { chart: 60, table: 500 };

  async function write(part) {
    const p = part ? R.copy(part) : { id: R.idOf(), kind: "" };
    let touched = false, its = null, gone = false, where = null, whereOf = null;
    if (part && p.layer) try { its = await learnt(p.layer); } catch { gone = true; }
    const body = el("div", { id: "srPartBody" }), go = el("button.primary", { type: "button", id: "srSavePart", onclick: save }, part ? "Save" : "Add it"), test = el("button", { type: "button", id: "srTry", onclick: tryOut }, "Preview");
    const box = dialog(part ? "Change the part" : "Add a part", body, [closes(), test, go], { wide: true, written: () => touched });
    body.addEventListener("input", () => { touched = true; seen(null); });
    const set = (k, v) => { p[k] = v; touched = true; seen(null); };
    const all = () => usable(its), plainly = () => all().filter(f => !["esriFieldTypeGlobalID"].includes(f.type)), dates = () => all().filter(R.dated), numeric = () => all().filter(f => amounts(its, f));
    const fieldPick = (id, label, k, some, otherwise, hint) => field(id, label, select([["", otherwise], ...some.map(f => [f.name, ownName(f), true])], fieldNamed(its, p[k])?.name || "", v => { set(k, v || undefined); }), hint);

    /** Another layer has other fields: what names none of its own is asked for anew. */
    function fits() {
      for (const k of ["by", "order", "dateField"]) if (p[k] && p[k] !== "name" && !fieldNamed(its, p[k])) delete p[k];
      p.fields = R.list(p.fields).filter(n => fieldNamed(its, n));
      p.numbers = R.list(p.numbers).map(n => (n.field && !fieldNamed(its, n.field) ? { ...n, field: "" } : n));
      if (!p.fields.length && p.kind === "table") p.fields = all().filter(f => !["esriFieldTypeOID", "esriFieldTypeGlobalID"].includes(f.type)).slice(0, 5).map(f => f.name);
    }
    function layerField() {
      const some = known(); if (p.layer && !some.some(l => same(l, p.layer))) some.push(p.layer);
      const at = () => (p.layer ? String(some.findIndex(l => same(l, p.layer))) : "");
      const s = select([...(p.layer ? [] : [["", "Choose a layer"]]), ...some.map((l, i) => [String(i), nameOf(l), true]), ["more", some.length ? "Another layer…" : "Choose one…"]], at());
      s.addEventListener("change", async () => {
        const l = s.value === "more" ? await pickLayer("Which layer does it show?") : s.value === "" ? null : some[Number(s.value)];
        if (!l) { s.value = at(); return; }
        try { its = await learnt(l); gone = false; set("layer", l); fits(); drawPart("srLayer"); } catch (e) { box.says(reason(e), true); s.value = at(); }
      });
      return field("srLayer", "Layer", s);
    }
    const text = (id, label, k, hint, attrs = {}) => { const i = el("input", { type: "text", autocomplete: "off", dir: "auto", value: p[k] ?? "", ...attrs, oninput: () => set(k, i.value) }); return field(id, label, i, hint); };
    function which() {
      // Kept as it is while its layer is: a field chosen and a value not yet written are not lost to a choice below them.
      if (!its || whereOf !== its) where = its ? condition("srWhere", { label: "Filter", none: "Every record", ref: p.layer }, its, p.where, v => set("where", v || undefined)) : null;
      whereOf = its;
      const time = !dates().length && !p.during ? null : [field("srDuring", "From which time", select(Object.entries(R.SPANS), p.during || "", v => { set("during", v || undefined); if (v && !p.dateField && dates().length === 1) p.dateField = dates()[0].name; drawPart("srDuring"); }), "Counted back from the day the report is made."),
        p.during ? fieldPick("srDateField", "The date it goes by", "dateField", dates(), "Choose a date field") : null];
      return [time, where && where.box];
    }
    function numbersOf() {
      p.numbers = R.list(p.numbers).length ? p.numbers : [{ statistic: "count" }];
      const many = p.kind === "numbers", row = (n, i) => {
        const some = ["min", "max"].includes(n.statistic) ? [...numeric(), ...(many ? dates() : [])] : numeric();
        const s = select(Object.entries(R.STATISTICS), n.statistic, v => { n.statistic = v; if (v === "count") delete n.field; else if (!n.field && numeric().length === 1) n.field = numeric()[0].name; touched = true; drawPart(`srStat${i}`); });
        const f = n.statistic === "count" ? null : field(`srOf${i}`, "Of the field", select([["", "Choose a field"], ...some.map(x => [x.name, ownName(x), true])], fieldNamed(its, n.field)?.name || "", v => { n.field = v; touched = true; seen(null); }), some.length ? null : "The layer has no field with numbers.");
        const label = el("input", { type: "text", maxlength: 200, autocomplete: "off", dir: "auto", value: n.label || "", oninput: () => { n.label = label.value; } });
        return [field(`srStat${i}`, "Statistic", s), f, many || n.statistic !== "count" ? field(`srLabel${i}`, "Label", label, many ? null : "Empty: in the report's own words.") : null];
      };
      if (!many) { p.numbers = p.numbers.slice(0, 1); return [el("div.wfPair", {}, row(p.numbers[0], 0))]; }
      return [el("fieldset", {}, el("legend", {}, "Numbers"), el("ul.srNumbers", {}, p.numbers.map((n, i) => { const r = row(n, i); return el("li", {}, r[0], r[1] || el("span"), r[2], el("button.wfPlain.wfRemove", { type: "button", id: `srOut${i}`, disabled: p.numbers.length === 1, "aria-label": tl("Take number {0} out", number(i + 1)), onclick: () => { p.numbers.splice(i, 1); touched = true; drawPart(`srStat${Math.max(0, i - 1)}`); } }, "×")); })),
        p.numbers.length < 12 ? el("button", { type: "button", id: "srMore", onclick: () => { p.numbers.push({ statistic: "count" }); touched = true; drawPart(`srStat${p.numbers.length - 1}`); } }, "Add a number") : null)];
    }
    const mostOf = (label, hint) => { const i = el("input", { type: "text", inputmode: "numeric", autocomplete: "off", dir: "ltr", value: p.most ?? LEAST[p.kind], oninput: () => set("most", i.value.trim()) }); return field("srMost", label, i, hint); };

    function chartOf() {
      const by = fieldNamed(its, p.by), date = by && R.dated(by);
      const x = fieldPick("srBy", "Group by", "by", plainly().filter(f => f.type !== "esriFieldTypeOID"), "Choose a field"), s = x.querySelector("select");
      s.addEventListener("change", () => { const f = fieldNamed(its, p.by); if (f && R.dated(f)) { p.period = p.period || "month"; if (!p.chartChosen && !part) p.chart = "line"; } else { delete p.period; if (p.chart === "line" && !part) p.chart = "bar"; } drawPart("srBy"); });
      return [el("div.wfPair", {}, x, date ? field("srPeriod", "Over time", select(Object.entries(R.PERIODS), p.period || "month", v => set("period", v))) : null, field("srChart", "Drawn as", select(Object.entries(R.CHARTS), p.chart || "bar", v => { p.chartChosen = true; set("chart", v); drawPart("srChart"); }))), ...numbersOf(),
        date && p.period ? null : el("div.wfPair", {}, mostOf("How many at most", "The others are added up as one, where that can be done."), p.chart === "pie" ? null : field("srOrder", "In which order", select([["", "The largest first"], ["name", "By name"]], p.order || "", v => set("order", v || undefined))))];
    }
    function tableOf() {
      const chosen = () => R.list(p.fields), on = n => chosen().some(x => x.toLowerCase() === n.toLowerCase());
      const order = fieldPick("srOrder", "Ordered by", "order", plainly(), "As the layer has them");
      order.querySelector("select").addEventListener("change", () => { if (!p.order) delete p.descending; drawPart("srOrder"); });
      return [el("fieldset", {}, el("legend", {}, "Fields"), el("p.wfHint", {}, "At most 15. Five or six are read easily on one page."), el("div.qcFields", { id: "srFields", tabindex: -1 }, all().map((f, i) => { const c = check(`srField${i}`, ownName(f), on(f.name), yes => { const now = yes ? [...chosen(), f.name] : chosen().filter(n => n.toLowerCase() !== f.name.toLowerCase()); set("fields", now); }); c.querySelector("label").translate = false; return c; }))),
        el("div.wfPair", {}, order, !p.order ? null : field("srWay", "Which way", select([["", "The smallest first"], ["1", "The largest first"]], p.descending ? "1" : "", v => set("descending", !!v))), mostOf("How many records at most", "Up to 500."))];
    }
    function itemOf(type, title, none, hint, more) {
      const b = el("button", { type: "button", id: "srItem", onclick: async () => { const i = await pickItem(title, type, none); if (!i) return; titles.set(i.id, i.title); set("item", i.id); drawPart("srItem"); } }, p.item ? "Choose another…" : "Choose…");
      return [el("div.wfField", {}, el("p.wfChosen", {}, p.item ? el("b", { translate: "no", dir: "auto" }, say1.item(p.item)) : null, b), el("p.wfHint", {}, hint)), ...(more || [])];
    }
    function drawPart(focus) {
      const k = R.of(p.kind);
      go.hidden = !k; test.hidden = !k || p.kind === "break";
      if (!k) {
        body.replaceChildren(el("div.qcKinds", {}, R.KINDS.map(x => el("button", { type: "button", "data-kind": x.kind, onclick: async () => {
          if (x.kind === "break") { p.kind = "break"; await save(); return; }
          if (x.layer && !p.layer) { const l = known().length === 1 ? known()[0] : await pickLayer("Which layer does it show?"); if (!l) return; try { its = await learnt(l); p.layer = l; } catch (e) { box.says(reason(e), true); return; } }
          p.kind = x.kind; fits(); touched = x.kind !== "text";
          drawPart(); (body.querySelector("#srText, #srItem, #srBy, #srStat0, #srFields input") || body.querySelector("input, select"))?.focus();
        } }, el("b", {}, x.name), el("span.wfHint", {}, x.about)))));
        return;
      }
      const kids = [el("div.wfField", {}, el("p.wfChosen", { id: "srKind" }, el("b", {}, k.name), part ? null : el("button.wfLink", { type: "button", onclick: () => { p.kind = ""; drawPart(); body.querySelector(".qcKinds button").focus(); } }, "Choose something else")), el("p.wfHint", {}, k.about))];
      const heading = hint => text("srTitle", "Title", "title", hint, { maxlength: 200 });
      if (p.kind === "text") { const t = el("textarea", { rows: 8, maxlength: 20000, dir: "auto", oninput: () => set("text", t.value) }, p.text || ""); kids.push(field("srText", "Text", t, "An empty line begins a new paragraph."), heading("It may be left empty.")); }
      else if (p.kind === "map") kids.push(...itemOf("Web Map", "Which web map?", "There is no web map here that you may see.", "It is drawn as the map opens: its place, its layers and its basemap.", [field("srHeight", "How high", select([["low", "A quarter of a page"], ["middle", "Nearly half a page"], ["high", "Most of a page"]], p.height || "middle", v => set("height", v))), check("srLegend", "Show the legend", !p.noLegend, yes => set("noLegend", !yes)), heading("Empty: the title of the map.")]));
      else if (p.kind === "quality") kids.push(...itemOf("Data Quality Check", "Which data quality check?", "There is no data quality check here that you may see.", "Its last run is shown, rule by rule. The report does not run it.", [heading("Empty: the title of the check.")]));
      else kids.push(layerField(), ...(p.kind === "numbers" ? numbersOf() : p.kind === "chart" ? chartOf() : tableOf()), ...which(), heading("It may be left empty."));
      kids.push(el("div", { id: "srLookedBox", role: "status" }));
      body.replaceChildren(...kids.flat(Infinity).filter(Boolean));
      if (focus && $(focus)) $(focus).focus();
      if (gone) noLayer();
    }

    /** The layer is gone: what was chosen stays, and another layer is asked for. */
    const noLayer = () => wrong($("srLayer"), "This layer can no longer be read. Choose another.");
    const PLACE = { text: "srText", item: "srItem", layer: "srLayer", by: "srBy", fields: "srFields", numbers: "srStat0", dateField: "srDateField" };
    /** The part as it is to be kept, or null with what is missing said beside its field. */
    function whole() {
      if (gone) { noLayer(); return null; }
      const bad = R.problem(p);
      if (bad) { wrong($(bad.at === "number" ? `srOf${bad.index}` : PLACE[bad.at]) || go, bad.why); return null; }
      if (where && where.bad()) return null;
      if (p.kind === "table" && p.fields.length > 15) { wrong($("srFields"), "Choose at most 15 fields."); return null; }
      const out = R.written(p), most = $("srMost");
      if (most && MOST[p.kind]) {
        const n = most.value.trim();
        if (!/^\d+$/.test(n) || Number(n) < 1 || Number(n) > MOST[p.kind]) { wrong(most, tl("This is a whole number up to {0}.", number(MOST[p.kind]))); return null; }
        out.most = Number(n);
      }
      return out;
    }
    function seen(node) { const b = $("srLookedBox"); if (b) b.replaceChildren(...(node ? [node] : [])); }
    const tried = out => api(`${HERE}/try`, { json: zoned({ ...report(), parts: [out] }) });
    /** Why the layer refused it, beside the condition it most often is about. */
    const refused = async why => { const at = p.layer && where && await misread(p.layer, p.where); if (at) { box.says(""); where.refused(at); } else box.says(said1(why), true); };
    /** The page as far down as something is drawn on it: under a small part it is empty. */
    async function drawn(src) {
      const i = el("img", { src }); await i.decode();
      const c = el("canvas"), w = c.width = i.naturalWidth, h = c.height = i.naturalHeight, d = c.getContext("2d", { willReadFrequently: true }), size = (report().page || {}).size, tall = { a3: [841.9, 1190.6], letter: [612, 792] }[size] || [595.3, 841.9], one = h / tall[(report().page || {}).orientation === "landscape" ? 0 : 1];
      d.drawImage(i, 0, 0);
      let foot = Math.floor(h - 62 * one);
      for (const px = d.getImageData(0, 0, w, foot).data; foot > 0; foot--) { let any = false; for (let k = (foot - 1) * w * 4, end = k + w * 4; k < end; k += 16) if (px[k] + px[k + 1] + px[k + 2] < 740) { any = true; break; } if (any) break; }
      const keep1 = Math.min(h, foot + Math.round(24 * w / Math.max(body.clientWidth, 1))), out = el("canvas"); out.width = w; out.height = keep1; out.getContext("2d").drawImage(c, 0, 0);
      return out.toDataURL("image/png");
    }
    async function tryOut() {
      const out = whole();
      if (!out || test.getAttribute("aria-disabled") === "true") return;
      test.setAttribute("aria-disabled", "true"); box.says("Making the page…");
      try {
        const got = await tried(out), one = R.list(got.parts)[0];
        box.says("");
        if (one && one.state === "failed") await refused(one.why);
        else { seen(el("div.srLooked", {}, one && one.why ? el("p.wfHint", { translate: "no" }, said1(one.why)) : null, el("img", { src: await drawn(got.shown[0]).catch(() => got.shown[0]), alt: "The part as it would be now" }))); const i = body.querySelector(".srLooked img"); await i.decode().catch(() => null); i.scrollIntoView({ block: "start" }); }
      } catch (e) { box.says(reason(e), true); }
      test.removeAttribute("aria-disabled");
    }
    async function save() {
      const out = whole();
      if (!out || go.getAttribute("aria-disabled") === "true") return;
      go.setAttribute("aria-disabled", "true"); box.says("Saving…");
      try {
        // A condition the layer does not understand would be found out on the morning the report is sent.
        if (out.where) { const one = R.list((await tried(out)).parts)[0]; if (one && one.state === "failed") { await refused(one.why); go.removeAttribute("aria-disabled"); return; } }
        if (!part && parts().length >= R.MOST_PARTS) throw new Error(tl("A report has at most {0} parts.", number(R.MOST_PARTS)));
        await change(r => { const at = r.parts.findIndex(x => x.id === out.id); if (at >= 0) r.parts[at] = out; else r.parts.push(out); });
        touched = false; box.close();
        draw(); ($(`srEdit-${out.id}`) || $(`srUp-${out.id}`))?.focus(); heard(tl(part ? "The part is saved." : "The part is added."));
        if (!part && parts().length === 1 && !report().schedule) P.say(tl("The first part is in the report."), false, el("a", { href: "#sending" }, "Choose when it is sent and to whom"));
      } catch (e) { go.removeAttribute("aria-disabled"); box.says(reason(e), true); }
    }
    drawPart();
    if (!gone) (part ? body.querySelector("#srText, #srItem, #srLayer") : body.querySelector(".qcKinds button"))?.focus();
  }

  // --------------------------------------------------------------------------------------------- the pages, and a dashboard

  function paperOf() {
    const r = report(), page = { size: "a4", orientation: "portrait", ...(r.page || {}) }, was = { ...page }, under = el("input", { type: "text", maxlength: 500, autocomplete: "off", dir: "auto", value: r.under || "" });
    const box = dialog("The pages", [el("div.wfPair", {}, field("srSize", "Paper", select([["a4", "A4"], ["a3", "A3"], ["letter", "Letter"]], page.size, v => { page.size = v; })), field("srTurn", "Orientation", select([["portrait", "Portrait"], ["landscape", "Landscape"]], page.orientation, v => { page.orientation = v; }))), field("srUnder", "A line under the title", under, "For example, the district or the team. It may be left empty.")],
      [closes(), saves(async () => { await change(x => { x.page = page; if (under.value.trim()) x.under = under.value.trim(); else delete x.under; }); return true; }, () => box, "srPaper")], { written: () => under.value !== (r.under || "") || page.size !== was.size || page.orientation !== was.orientation });
  }

  /** A dashboard's source as a layer of this server, or null. */
  const docs = new Map();
  const data = id => { if (!docs.has(id)) docs.set(id, api(`/sharing/rest/content/items/${encodeURIComponent(id)}/data?f=json`)); return docs.get(id); };
  async function layerOf(source) {
    let url = null, where = "", sub = source.layerId;
    const info = source.itemId ? await api(`/sharing/rest/content/items/${encodeURIComponent(source.itemId)}?f=json`) : null;
    if (info && info.type === "Web Map") {
      const map = await data(source.itemId), flat = l => [l, ...R.list(l.layers).flatMap(flat)], op = [...R.list(map.operationalLayers).flatMap(flat), ...R.list(map.tables)].find(l => l && l.id === source.layerId);
      if (!op || !op.url) return null;
      url = op.url; where = (op.layerDefinition || {}).definitionExpression || ""; sub = source.sublayerId ?? op.layerId;
    } else url = info && info.url;
    const at = url && /\/rest\/services\/(.+?)\/(?:FeatureServer|MapServer)(?:\/(\d+))?\/?$/i.exec(new URL(url, location.origin).pathname);
    if (!at || new URL(url, location.origin).origin !== location.origin) return null;
    const ref = { service: decodeURIComponent(at[1]), layer: Number(at[2] ?? sub ?? 0) || 0 }, m = await learnt(ref);
    return { ref, where, fields: m.fields };
  }
  async function fromDashboard() {
    const i = await pickItem("Which dashboard?", "Dashboard", "There is no dashboard here that you may see.");
    if (!i) return;
    P.say("Reading the dashboard…");
    let got;
    try { const D = window.GraticulaDashboard, model = D.read(await data(i.id)), maps = [...model.widgets.values()].find(w => w.type === "mapWidget" && w.raw.itemId); got = await R.fromDashboard(D, model, s => layerOf(s.itemId ? s : { ...s, itemId: (model.widgets.get(s.ownerId) || maps || { raw: {} }).raw.itemId })); P.say(""); }
    catch (e) { went("The dashboard could not be read: {0}", e); return; }
    await Promise.all(got.parts.filter(p => p.item && !titles.has(p.item)).map(p => api(`/sharing/rest/content/items/${encodeURIComponent(p.item)}?f=json`).then(x => titles.set(p.item, x.title), () => null)));
    const room = R.MOST_PARTS - parts().length, take = got.parts.slice(0, Math.max(0, room)), lines = take.map(p => [apart(nameOfPart(p)), R.sentence(p, tl, say1)]);
    const box = dialog(tl("From {0}", i.title), [el("p", {}, take.length ? "These are added. Each can be changed or removed afterwards, and the dashboard stays as it is." : "Nothing of this dashboard can be put in the report."),
      take.length ? el("ol.srFromList", {}, lines.map(([a, b]) => el("li", { translate: "no" }, a.replace(/[\u2068\u2069]/g, "") === String(b).replace(/[\u2068\u2069]/g, "") ? a : `${a} — ${b}`))) : null,
      got.left.length ? [el("h3", {}, "Left out"), el("ul.srFromList", {}, got.left.map(l => el("li", { translate: "no" }, `${apart(l.name)}: ${tl(l.why)}`)))] : null], [closes(take.length ? "Cancel" : "Close"), take.length ? saves(async () => { await change(r => { r.parts.push(...take); }); return true; }, () => box, "srAdd", tl(take.length === 1 ? "Add 1 part" : "Add {0} parts", number(take.length))) : null].filter(Boolean), { wide: true });
  }

  window.GraticulaReportParts = { draw };
})();
