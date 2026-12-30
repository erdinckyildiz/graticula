"use strict";
// ADR-367: a layer's charts — written as the web map's `charts`, read back, asked of the layer and drawn.
const test = require("node:test");
const assert = require("node:assert");
const C = require("../../src/Graticula.Host/wwwroot/chart-core.js");

const info = { objectIdField: "oid", maxRecordCount: 3, fields: [
  { name: "oid", type: "esriFieldTypeOID" }, { name: "kind", alias: "Kind", type: "esriFieldTypeString" }, { name: "zone", type: "esriFieldTypeString" },
  { name: "a", type: "esriFieldTypeDouble" }, { name: "b", type: "esriFieldTypeInteger" }, { name: "day", type: "esriFieldTypeDate" }] };
const D = Date.UTC;
const ROWS = [
  { oid: 1, kind: "x", zone: "n", a: 1, b: 2, day: D(2026, 0, 5) }, { oid: 2, kind: "x", zone: "s", a: 2, b: 4, day: D(2026, 0, 20) },
  { oid: 3, kind: "y", zone: "n", a: 3, b: 6, day: D(2026, 2, 1) }, { oid: 4, kind: "z", zone: "n", a: 4, b: 8, day: D(2026, 2, 9) },
  { oid: 5, kind: null, zone: "s", a: 10, b: 20, day: null }, { oid: 6, kind: "it's", zone: "s", a: 100, b: 200, day: D(2026, 3, 1) }];

/** A `where` split at a word outside brackets and quotes. */
function parts(w, word) {
  const out = [];
  let depth = 0, quoted = false, from = 0;
  for (let i = 0; i < w.length; i++) {
    if (w[i] === "'") quoted = !quoted;
    if (quoted) continue;
    if (w[i] === "(") depth++;
    if (w[i] === ")") depth--;
    if (!depth && w.startsWith(word, i)) { out.push(w.slice(from, i)); from = i + word.length; }
  }
  return [...out, w.slice(from)];
}
/** A layer small enough to answer by hand: it reads only the `where` the charts write, so any other shape fails here. */
function holds(r, w) {
  w = w.trim();
  const or = parts(w, " OR ");
  if (or.length > 1) return or.some(p => holds(r, p));
  const and = parts(w, " AND ");
  if (and.length > 1) return and.every(p => holds(r, p));
  if (w.startsWith("NOT (")) return !holds(r, w.slice(4));
  if (w[0] === "(") return holds(r, w.slice(1, -1));
  if (w === "1=1") return true;
  let m = /^(\w+) IS (NOT )?NULL$/.exec(w);
  if (m) return (r[m[1]] === null) !== !!m[2];
  m = /^(\w+) (>=|<=|=|<|>) (.*)$/.exec(w);
  assert.ok(m, `unreadable where: ${w}`);
  const lit = m[3].startsWith("TIMESTAMP") ? Date.parse(`${m[3].slice(11, -1).replace(" ", "T")}Z`) : m[3][0] === "'" ? m[3].slice(1, -1).replace(/''/g, "'") : Number(m[3]);
  const v = r[m[1]];
  return v !== null && { ">=": v >= lit, "<=": v <= lit, "=": v === lit, "<": v < lit, ">": v > lit }[m[2]];
}
const pct = (vs, q) => { const s = vs.slice().sort((x, y) => x - y), at = (s.length - 1) * q, i = Math.floor(at); return s[i] + ((s[i + 1] ?? s[i]) - s[i]) * (at - i); };
function statistic(type, vs, at) {
  if (type === "count") return vs.length;
  if (!vs.length) return null;
  const sum = vs.reduce((t, v) => t + v, 0), mean = sum / vs.length;
  if (type === "percentile_cont") return pct(vs, at);
  return { sum, avg: mean, min: vs.reduce((a, b) => Math.min(a, b)), max: vs.reduce((a, b) => Math.max(a, b)), stddev: Math.sqrt(vs.reduce((t, v) => t + (v - mean) ** 2, 0) / Math.max(1, vs.length - 1)) }[type];
}
function layer(rows = ROWS) {
  return async p => {
    const held = rows.filter(r => holds(r, p.where || "1=1"));
    if (p.returnCountOnly) return { count: held.length };
    let out = held;
    if (p.outStatistics) {
      const by = p.groupByFieldsForStatistics ? p.groupByFieldsForStatistics.split(",") : [];
      const groups = new Map(by.length ? [] : [["[]", []]]);
      for (const r of held) { const k = JSON.stringify(by.map(f => r[f])); if (!groups.has(k)) groups.set(k, []); groups.get(k).push(r); }
      out = [...groups].map(([k, rs]) => ({ ...Object.fromEntries(by.map((f, i) => [f, JSON.parse(k)[i]])),
        ...Object.fromEntries(JSON.parse(p.outStatistics).map(s => [s.outStatisticFieldName, statistic(s.statisticType, rs.map(r => r[s.onStatisticField]).filter(v => v !== null), (s.statisticParameters || {}).value)])) }));
    }
    const at = p.resultOffset || 0, n = p.resultRecordCount || 2000;
    return { features: out.slice(at, at + n).map(attributes => ({ attributes })), exceededTransferLimit: out.length > at + n };
  };
}
const options = { fields: info.fields, objectIdField: "oid", id: "c1" };
const make = (choice, values = []) => C.apply(null, { ...C.first(choice.kind, info.fields), ...choice }, { ...options, values });
const get = (chart, more = {}) => C.read(chart, { ask: layer(), info, ...more });

test("every kind survives being written and read back", () => {
  for (const kind of C.KINDS) {
    const want = { ...C.first(kind, info.fields), title: "T" };
    const chart = C.apply(null, want, options);
    assert.strictEqual(C.kindOf(chart), kind);
    assert.strictEqual(chart.type, "chart");
    assert.deepStrictEqual(C.choiceOf(chart), want, kind);
    assert.deepStrictEqual(C.apply(chart, C.choiceOf(chart), options), chart, `${kind}: saving with nothing changed changed it`);
  }
});

test("an edit keeps what another client wrote", () => {
  const chart = make({ kind: "bar", x: "kind" });
  chart.colorMatch = true;
  chart.series[0].fillSymbol = { type: "esriSFS", color: [1, 2, 3, 255] };
  chart.axes[1].guides = [{ type: "chartGuide", name: "g", start: 1 }];
  const next = C.apply(chart, { ...C.choiceOf(chart), title: "New", stat: "sum", y: ["a"] }, options);
  assert.strictEqual(next.colorMatch, true);
  assert.deepStrictEqual(next.series[0].fillSymbol.color, [1, 2, 3, 255]);
  assert.strictEqual(next.axes[1].guides.length, 1);
  assert.strictEqual(next.series[0].y, "SUM_a");
  assert.strictEqual(C.textOf(next.title), "New");
});

test("a combo chart another client made keeps its line and its bars", () => {
  const chart = make({ kind: "bar", x: "kind", stat: "sum", y: ["a", "b"] });
  chart.series[1].type = "lineSeries";
  assert.strictEqual(C.kindOf(chart), "combo");
  assert.deepStrictEqual(C.apply(chart, C.choiceOf(chart), options).series.map(s => s.type), ["barSeries", "lineSeries"]);
});

test("a bar chart counts every category over several pages, the nulls too, and names each one's features", async () => {
  const d = await get(make({ kind: "bar", x: "kind", sort: "value-desc" }));
  assert.deepStrictEqual([d.categories[0].raw, d.categories[0].values[0]], ["x", 2]);
  assert.strictEqual(d.categories.length, 5);
  assert.strictEqual(d.categories.find(c => c.raw === null).where, "kind IS NULL");
  assert.strictEqual(d.categories.find(c => c.raw === "it's").where, "kind = 'it''s'");
});

test("a split chart is a series for each value, and its where reads back as the split", async () => {
  const chart = make({ kind: "bar", x: "kind", split: "zone" }, ["n", "s"]);
  assert.strictEqual(C.choiceOf(chart).split, "zone");
  const d = await get(chart);
  assert.deepStrictEqual([...d.categories.find(c => c.raw === "x").values], [1, 1]);
  assert.strictEqual(d.series[1].name, "s");
  const joined = C.apply(chart, { ...C.choiceOf(chart), split: "" }, options);
  assert.strictEqual(joined.series.length, 1);
  assert.strictEqual(joined.series[0].query.where, undefined);
});

test("a date cut into months is averaged over its rows and shows the empty month", async () => {
  const d = await get(make({ kind: "line", x: "day", unit: "months", stat: "avg", y: ["a"] }));
  assert.deepStrictEqual(d.categories.map(c => [c.label, c.values[0]]), [["2026-01", 1.5], ["2026-02", null], ["2026-03", 3.5], ["2026-04", 100]]);
  assert.strictEqual(d.categories[0].where, "day >= TIMESTAMP '2026-01-01 00:00:00' AND day < TIMESTAMP '2026-02-01 00:00:00'");
  assert.deepStrictEqual((await get(make({ kind: "line", x: "day", unit: "months" }))).categories.map(c => c.values[0]), [2, 0, 2, 1]);
});

test("periods start where a calendar starts them", () => {
  const day = ms => new Date(ms).toISOString().slice(0, 10);
  assert.strictEqual(day(C.periodStart(D(2026, 11, 27), "weeks")), "2026-12-21");
  assert.strictEqual(day(C.periodStart(D(2026, 4, 9), "quarters")), "2026-04-01");
  assert.strictEqual(day(C.periodStart(D(1965, 4, 9), "months")), "1965-05-01");
  assert.strictEqual(C.periodNext(D(2026, 11, 1), "months"), D(2027, 0, 1));
});

test("a histogram is exact counted from the values or bin by bin", async () => {
  const chart = make({ kind: "histogram", x: "a", bins: 4 });
  const d = await get(chart);
  assert.deepStrictEqual(d.bins, [5, 0, 0, 1]);
  assert.deepStrictEqual([d.mean, d.median], [20, 3.5]);
  const many = Array.from({ length: 20500 }, (_, i) => ({ oid: i, a: i / 7 }));
  const big = await C.read(chart, { ask: layer(many), info });
  assert.deepStrictEqual(big.bins, [5125, 5125, 5125, 5125]);
});

test("a scatterplot fits its line and says how many points the layer holds", async () => {
  const d = await get(make({ kind: "scatter", x: "a", y: ["b"] }), { points: 4 });
  assert.deepStrictEqual([d.points.length, d.total], [4, 6]);
  assert.ok(Math.abs(d.fit.slope - 2) < 1e-9 && Math.abs(d.fit.r2 - 1) < 1e-9);
});

test("a box plot has the quartiles, and outliers past one and a half boxes when asked", async () => {
  const [b] = (await get(make({ kind: "box", y: ["a"], outliers: true }))).boxes;
  assert.deepStrictEqual([b.q1, b.q2, b.q3, b.to, b.far], [2.25, 3.5, 8.5, 10, [100]]);
  assert.strictEqual((await get(make({ kind: "box", y: ["a"], x: "zone" }))).boxes.length, 2);
});

test("a pie puts its small slices together and never hides a single one behind Other", async () => {
  const d = await get(make({ kind: "pie", x: "kind", stat: "sum", y: ["a"], group: 5 }));
  assert.strictEqual(d.categories.find(c => c.other).other, 3);
  assert.strictEqual(d.categories.reduce((t, c) => t + c.values[0], 0), 120);
  assert.ok(!(await get(make({ kind: "pie", x: "zone", stat: "sum", y: ["a"], group: 10 }))).categories.some(c => c.other));
});

test("a gauge and a heat chart read their numbers", async () => {
  assert.strictEqual((await get(make({ kind: "gauge", stat: "avg", y: ["a"] }))).value, 20);
  assert.strictEqual((await get(make({ kind: "heat", x: "kind", second: "zone" }))).cells.reduce((t, c) => t + c.v, 0), 6);
});

test("every kind draws without a broken number, and says each mark in words", async () => {
  for (const kind of C.KINDS) for (const [W, H] of [[640, 260], [280, 160]]) for (const rotated of [false, true]) for (const log of [false, true]) {
    const chart = make({ kind, rotated, log, labels: true, median: true, dev: true, normal: true, xTitle: "<q", yTitle: "y" });
    const data = await get(chart);
    const out = C.draw(chart, data, W, H);
    assert.doesNotMatch(out.svg, /NaN|Infinity|undefined|<q/, kind);
    assert.ok(out.marks.length && out.marks.every(m => m.label), kind);
    assert.ok(C.table(chart, data).rows.length, kind);
  }
});

test("stacked bars and stacked areas draw their parts on each other", async () => {
  for (const kind of ["bar", "line"]) for (const stacked of ["stacked", "stacked100"]) {
    const chart = make({ kind, x: "kind", stat: "sum", y: ["a"], split: "zone", stacked, area: true }, ["n", "s"]);
    assert.doesNotMatch(C.draw(chart, await get(chart), 400, 200).svg, /NaN|undefined/);
  }
});

test("a chart with a missing field says what is missing, and an unknown series is not a kind", async () => {
  assert.strictEqual((await get(make({ kind: "bar", x: "gone" }))).need, "category");
  assert.strictEqual((await get({ series: [{ type: "newSeries" }] })).kind, null);
});

test("nothing matching is empty, not an error", async () => {
  for (const kind of C.KINDS.filter(k => k !== "gauge")) assert.strictEqual((await get(make({ kind }), { where: "a > 1000" })).empty, true, kind);
});
