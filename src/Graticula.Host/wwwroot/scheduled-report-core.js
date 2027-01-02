/*
  What Studio's scheduled report pages know without a page — ADR-404 §5.2: the kinds of part and what is missing from one, a part in
  one sentence, and a dashboard's elements as parts. No document and no server, so that Node tests it.
*/
(function (root) {
  "use strict";

  const KINDS = [
    { kind: "numbers", name: "Numbers", about: "A count, a total or an average of a layer, in large figures.", layer: true },
    { kind: "chart", name: "Chart", about: "Bars, columns, a line or a pie, by a field or over time.", layer: true },
    { kind: "table", name: "Table", about: "The records of a layer, with the fields you choose.", layer: true },
    { kind: "map", name: "Map", about: "A web map as it opens, with its layers as they are that day." },
    { kind: "quality", name: "Data quality", about: "What a data quality check found when it last ran." },
    { kind: "text", name: "Text", about: "Words of your own, such as what the report is for." },
    { kind: "break", name: "New page", about: "What comes after it begins on a new page." },
  ];
  const CHARTS = { bar: "Bars", column: "Columns", line: "Line", pie: "Pie" };
  const STATISTICS = { count: "Number of records", sum: "Total", avg: "Average", min: "Smallest", max: "Largest" };
  const SPANS = { "": "All of them", day: "The last day", week: "The last 7 days", month: "The last 30 days", year: "The last year" };
  const PERIODS = { day: "Day by day", week: "Week by week", month: "Month by month", year: "Year by year" };
  const MOST_PARTS = 40;

  const of = kind => KINDS.find(k => k.kind === kind) || null;
  const list = v => (Array.isArray(v) ? v : []);
  const copy = v => JSON.parse(JSON.stringify(v));
  const idOf = () => Array.from({ length: 8 }, () => "abcdefghjkmnpqrstuvwxyz23456789"[Math.floor(Math.random() * 31)]).join("");
  const numeric = f => !!f && /^esriFieldType(SmallInteger|Integer|BigInteger|Single|Double)$/.test(f.type);
  const dated = f => !!f && /^esriFieldType(Date|TimestampOffset)$/.test(f.type);

  /** What keeps a part from being saved: `{ at, why }`, or null. */
  function problem(p) {
    if (!of(p.kind)) return { at: "kind", why: "Choose what it shows." };
    if (p.kind === "text" && !String(p.text || "").trim()) return { at: "text", why: "Write the text." };
    if (p.kind === "map" && !p.item) return { at: "item", why: "Choose a web map." };
    if (p.kind === "quality" && !p.item) return { at: "item", why: "Choose a data quality check." };
    if (!of(p.kind).layer) return null;
    if (!p.layer || !p.layer.service) return { at: "layer", why: "Choose a layer." };
    if (p.kind === "chart" && !p.by) return { at: "by", why: "Choose a field." };
    if (p.kind === "table" && !list(p.fields).length) return { at: "fields", why: "Choose at least one field." };
    if (p.kind !== "table") {
      if (!list(p.numbers).length) return { at: "numbers", why: "Add at least one number." };
      const bad = p.numbers.findIndex(n => n.statistic !== "count" && !n.field);
      if (bad >= 0) return { at: "number", index: bad, why: "Choose the field it is worked out from." };
    }
    return p.during && !p.dateField ? { at: "dateField", why: "Choose the date it goes by." } : null;
  }

  const KEEPS = {
    text: ["text"], numbers: ["layer", "where", "during", "dateField", "numbers"], chart: ["layer", "where", "during", "dateField", "numbers", "chart", "by", "period", "order", "most"],
    table: ["layer", "where", "during", "dateField", "fields", "order", "descending", "most"], map: ["item", "height", "noLegend"], quality: ["item"], break: [],
  };
  /** A part as it is kept: what its kind does not use, and what is empty, left out. */
  function written(p) {
    const out = { id: p.id, kind: p.kind };
    for (const k of ["title", ...(KEEPS[p.kind] || [])]) {
      const v = typeof p[k] === "string" ? p[k].trim() : p[k];
      if (v === undefined || v === null || v === "" || v === false || (Array.isArray(v) && !v.length)) continue;
      if (k === "dateField" && !p.during) continue;
      if (k === "title" && p.kind === "break") continue;
      out[k] = k === "numbers" ? v.slice(0, p.kind === "chart" ? 1 : 12).map(n => ({ statistic: n.statistic, ...(n.statistic !== "count" ? { field: n.field } : {}), ...(String(n.label || "").trim() ? { label: n.label.trim() } : {}) })) : copy(v);
    }
    return out;
  }

  /** What a part shows, in one sentence. `say` fills and translates; `names` knows layers, fields and items. */
  function sentence(p, say, names) {
    const layer = p.layer ? names.layer(p.layer) : "";
    if (p.kind === "text") { const t = String(p.text || "").replace(/\s+/g, " ").trim(); return t.length > 120 ? `${t.slice(0, 119)}…` : t; }
    if (p.kind === "numbers") return p.numbers.length === 1 ? say("1 number of {0}", layer) : say("{0} numbers of {1}", p.numbers.length, layer);
    if (p.kind === "chart") return say(p.period ? "{0}, over time by {1}" : "{0}, for each value of {1}", layer, names.field(p.layer, p.by));
    if (p.kind === "table") return say("Up to {0} records of {1}", p.most || 25, layer);
    if (p.kind === "map" || p.kind === "quality") return names.item(p.item);
    return say("What comes after it begins on a new page.");
  }

  // ------------------------------------------------------------------------------------------ from a dashboard

  const STATISTIC = { count: "count", sum: "sum", avg: "avg", average: "avg", min: "min", max: "max" };
  /** A text that is HTML, as plain words, its paragraphs kept apart. */
  const plain = html => String(html || "").replace(/<\s*(br|\/p|\/div|\/h\d|\/li)[^>]*>/gi, "\n").replace(/<[^>]*>/g, "").replace(/&nbsp;/g, " ").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, "\"").replace(/&#39;/g, "'").replace(/&amp;/g, "&")
    .replace(/[ \t]+/g, " ").replace(/ ?\n ?/g, "\n").replace(/\n{3,}/g, "\n\n").trim();

  /** A filter that says another thing tomorrow, or that is not understood: as a condition it would stay at the day it was copied. */
  function moves(D, filter) {
    try { const then = D.filterSql(filter, new Date(2026, 0, 15, 12)); return !then || then !== D.filterSql(filter, new Date(2026, 4, 20, 9)); } catch { return true; }
  }

  /**
   * The elements of a dashboard as parts of a report, in the order they are read in, and what was not taken and why.
   * `layerOf(source)` answers `{ ref, where, name, fields }` of a layer on this server, or null.
   */
  async function fromDashboard(D, model, layerOf) {
    const parts = [], left = [], seen = new Set();
    const order = [...D.layoutIds(model.layout), ...model.unplaced].map(id => model.widgets.get(id)).filter(w => w && !seen.has(w.id) && seen.add(w.id));
    let run = null;
    for (const w of order) {
      const title = plain(w.caption) || "", name = title || w.name || D.typeName(w.type), no = why => left.push({ name, why });
      if (parts.length >= MOST_PARTS) { no("A report has no room for more parts."); continue; }
      if (w.type !== "indicatorWidget") run = null;
      if (w.type === "richTextWidget") { const t = plain(w.raw.text || w.raw.content || w.description); if (t) parts.push({ id: idOf(), kind: "text", title, text: t.slice(0, 20000) }); continue; }
      if (w.type === "mapWidget") { if (/^[A-Za-z0-9_-]{1,64}$/.test(w.raw.itemId || "")) parts.push({ id: idOf(), kind: "map", title, item: w.raw.itemId }); else no("It names no web map."); continue; }
      if (!["indicatorWidget", "gaugeWidget", "serialChartWidget", "pieChartWidget", "listWidget", "tableWidget"].includes(w.type)) { if (!/SelectorWidget$|^header/i.test(w.type)) no("A report has nothing like it."); continue; }
      const d = w.datasets.find(x => x.name === "main") || w.datasets[0];
      if (!d || d.type === "static" || !d.source) { no("It reads no layer."); continue; }
      let l = null;
      try { l = await layerOf(d.source); } catch { /* said below */ }
      if (!l) { no("Its layer is not on this server, or you may not see it."); continue; }
      let where = l.where || "";
      if (d.filter) {
        if (moves(D, d.filter)) no("Its filter changes with the day and was left out. Choose the time in the part itself.");
        else { const own = D.filterSql(d.filter); if (own !== "1=1") where = where ? `(${where}) AND (${own})` : own; }
      }
      const base = { id: idOf(), title, layer: l.ref, ...(where ? { where } : {}) };
      const s = d.statistics[0], statistic = s ? STATISTIC[String(s.statisticType).toLowerCase()] : null, one = s && statistic && (statistic === "count" ? { statistic } : { statistic, field: s.onStatisticField });
      const field = n => list(l.fields).find(f => f.name.toLowerCase() === String(n || "").toLowerCase());
      if (w.type === "indicatorWidget" || w.type === "gaugeWidget") {
        if (!one) { no("Its number is not a count, total, average, smallest or largest."); continue; }
        const label = title || w.name, same = run && run.numbers.length < 4 && JSON.stringify([run.layer, run.where || ""]) === JSON.stringify([base.layer, where]);
        if (same) run.numbers.push({ ...one, label }); else parts.push(run = { ...base, title: "", kind: "numbers", numbers: [{ ...one, label }] });
      } else if (w.type === "listWidget" || w.type === "tableWidget") {
        if (d.groupBy.length) { no("It shows groups and not records."); continue; }
        const named = d.outFields.filter(f => f !== "*").map(field).filter(Boolean).map(f => f.name);
        const fields = (named.length ? named : list(l.fields).filter(f => !/^esriFieldType(OID|GlobalID|Geometry|Blob|Raster|XML)$/.test(f.type)).map(f => f.name)).slice(0, 6);
        const [by, way] = String(d.orderBy[0] || "").split(/\s+/);
        parts.push({ ...base, kind: "table", fields, most: Math.min(d.maxFeatures || 25, 500), ...(field(by) ? { order: field(by).name, ...(/^desc/i.test(way || "") ? { descending: true } : {}) } : {}) });
      } else {
        const by = field(d.groupBy[0]);
        if (!by || !one) { no("It is not drawn by a field's values."); continue; }
        if (d.groupBy.length > 1 || d.statistics.length > 1) no("Only the first of its series was taken.");
        const spec = w.type === "pieChartWidget" ? null : D.chartSpec(w), kind = !spec ? "pie" : spec.kind === "line" ? "line" : spec.rotate ? "bar" : "column";
        parts.push({ ...base, kind: "chart", chart: kind, by: by.name, numbers: [one], most: Math.min(d.maxFeatures || 10, 60), ...(dated(by) ? { period: "month" } : {}) });
      }
    }
    return { parts: parts.map(written), left };
  }

  const api = { KINDS, CHARTS, STATISTICS, SPANS, PERIODS, MOST_PARTS, of, list, copy, idOf, numeric, dated, problem, written, sentence, plain, fromDashboard };
  if (typeof module === "object" && module.exports) module.exports = api; else root.GraticulaReport = api;
})(typeof window === "undefined" ? globalThis : window);
