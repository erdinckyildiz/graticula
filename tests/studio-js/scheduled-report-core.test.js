"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const R = require("../../src/Graticula.Host/wwwroot/scheduled-report-core.js");
const D = require("../../src/Graticula.Host/wwwroot/dashboard-core.js");

// ADR-404 §5.2 and §5.6: what the pages know of a report's part without a server, and a dashboard read as parts.
const say = (s, ...a) => s.replace(/\{(\d+)\}/g, (m, i) => a[i] ?? m);
const layer = { service: "hosted/parcels", layer: 0 };
const full = { title: " T ", text: "Words", layer, where: " A > 1 ", during: "week", dateField: "at", numbers: [{ statistic: "sum", field: "area", label: " " }], chart: "pie", by: "kind", fields: ["a", "b"], order: "a", descending: true, most: 5, item: "abc", height: "low" };

test("every kind says what it lacks, and is one sentence when it lacks nothing", () => {
  for (const k of R.KINDS) {
    assert.equal(!!R.problem({ id: "p", kind: k.kind }), k.kind !== "break", k.kind);
    const whole = { id: "p", kind: k.kind, ...full };
    assert.equal(R.problem(whole), null, k.kind);
    const kept = R.written(whole), words = R.sentence(kept, say, { layer: l => l.service, field: (l, f) => f, item: i => i });
    assert.ok(words && !/undefined|\{\d\}/.test(words), `${k.kind}: ${words}`);
    assert.equal("text" in kept, k.kind === "text"); assert.equal("item" in kept, ["map", "quality"].includes(k.kind)); assert.equal("layer" in kept, !!k.layer);
  }
});

test("what is empty or not its kind's is not kept", () => {
  const kept = R.written({ id: "p", kind: "numbers", ...full, during: "", title: "  " });
  assert.deepEqual(kept, { id: "p", kind: "numbers", layer, where: "A > 1", numbers: [{ statistic: "sum", field: "area" }] });
  assert.equal(R.problem({ id: "p", kind: "numbers", layer, numbers: [{ statistic: "count" }], during: "day" }).at, "dateField");
  assert.deepEqual(R.problem({ id: "p", kind: "numbers", layer, numbers: [{ statistic: "count" }, { statistic: "avg" }] }), { at: "number", index: 1, why: "Choose the field it is worked out from." });
});

const source = { type: "itemDataSource", itemId: "abc", layerId: 0 };
const data = (more = {}) => [{ type: "serviceDataset", name: "main", dataSource: source, outFields: ["*"], groupByFields: [], orderByFields: [], statisticDefinitions: [], ...more }];
const count = [{ onStatisticField: "OBJECTID", outStatisticFieldName: "value", statisticType: "count" }];
const element = i => ({ type: "itemLayoutElement", id: i, width: 1, height: 1 });
const board = widgets => ({ version: 50, layout: { rootElement: { type: "stackLayoutElement", orientation: "col", width: 1, height: 1, elements: widgets.map(w => element(w.id)) } }, widgets });
const fields = [{ name: "OBJECTID", type: "esriFieldTypeOID" }, { name: "kind", type: "esriFieldTypeString" }, { name: "at", type: "esriFieldTypeDate" }, { name: "area", type: "esriFieldTypeDouble" }];
const layerOf = async s => (s.itemId === "abc" ? { ref: layer, where: "ok = 1", fields } : null);

test("a dashboard's elements become parts in the order they are read in, and what does not fit is said", async () => {
  const rule = { type: "filterRule", field: { name: "kind", type: "esriFieldTypeString" }, operator: "equal", constraint: { type: "value", value: "road" } };
  const today = { type: "filterRule", field: { name: "at", type: "esriFieldTypeDate" }, operator: "is_on", constraint: { type: "period", value: "today" } };
  const got = await R.fromDashboard(D, D.read(board([
    { type: "headerPanel", id: "h" },
    { type: "indicatorWidget", id: "i1", name: "Open", caption: "<p>Open&nbsp;jobs</p>", datasets: data({ statisticDefinitions: count, filter: rule }) },
    { type: "indicatorWidget", id: "i2", name: "Area", datasets: data({ statisticDefinitions: [{ onStatisticField: "area", outStatisticFieldName: "value", statisticType: "avg" }], filter: rule }) },
    { type: "pieChartWidget", id: "p", name: "Kinds", datasets: data({ groupByFields: ["kind"], statisticDefinitions: count }) },
    { type: "listWidget", id: "l", name: "Rows", datasets: data({ orderByFields: ["at desc"], maxFeatures: 10 }) },
    { type: "richTextWidget", id: "r", name: "Note", text: "<p>One &amp; two</p><p>Three</p>" },
    { type: "mapWidget", id: "m", name: "Map", itemId: "0123456789abcdef0123456789abcdef" },
    { type: "embeddedContentWidget", id: "e", name: "Film" },
    { type: "indicatorWidget", id: "i3", name: "Today", datasets: data({ statisticDefinitions: count, filter: today }) },
    { type: "indicatorWidget", id: "i4", name: "Else", datasets: [{ ...data({ statisticDefinitions: count })[0], dataSource: { type: "itemDataSource", itemId: "zzz", layerId: 0 } }] },
  ])), layerOf);
  assert.deepEqual(got.parts.map(p => p.kind), ["numbers", "chart", "table", "text", "map", "numbers"]);
  for (const p of got.parts) assert.equal(R.problem(p), null, JSON.stringify(p));
  const [numbers, pie, table, text] = got.parts;
  assert.deepEqual(numbers.numbers.map(n => [n.statistic, n.field, n.label]), [["count", undefined, "Open jobs"], ["avg", "area", "Area"]]);
  assert.match(numbers.where, /^\(ok = 1\) AND \(.*kind.*road.*\)$/);
  assert.deepEqual([pie.chart, pie.by], ["pie", "kind"]);
  assert.deepEqual([table.fields, table.order, table.descending, table.most], [["kind", "at", "area"], "at", true, 10]);
  assert.equal(text.text, "One & two\nThree");
  assert.deepEqual(got.left.map(l => l.name), ["Film", "Today", "Else"]);
  assert.equal(got.parts[5].where, "ok = 1");
});
