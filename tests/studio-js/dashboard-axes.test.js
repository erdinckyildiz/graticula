// A serial chart's axes and guides as ArcGIS Dashboards writes them (ADR-356, driven on Enterprise 2025.2 on 2026-12-16)
// and as the classic family keeps them (281 of 285 corpus charts). Shapes written by hand; no corpus value.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

const text = (t, angle = 0, size) => ({ type: "chartText", visible: true, content: { type: "esriTS", angle, text: t, font: { family: "inherit", ...(size ? { size } : {}) } } });

test("the current family's axes are read where ArcGIS wrote them: titles, turn, bounds and whole numbers", () => {
  const w = { chartConfig: { axes: [
    { type: "chartAxis", title: text("Station"), labels: { visible: false }, grid: { type: "esriSLS", width: 0 } },
    { type: "chartAxis", title: text("Reading", 270, 15), minimum: 5, maximum: 900, integerOnlyValues: true },
  ] } };
  const a = D.chartAxes(w);
  assert.equal(a.category.title, "Station");
  assert.equal(a.category.labels, false);
  assert.equal(a.category.grid, false, "a grid of no width draws none");
  assert.equal(a.value.title, "Reading");
  assert.equal(a.value.titleAngle, 270);
  assert.equal(a.value.titleSize, 15);
  assert.deepEqual([a.value.minimum, a.value.maximum, a.value.integers], [5, 900, true]);
  assert.equal(a.value.grid, true, "no grid written is ArcGIS's default, which draws one");
});

test("the classic family's axes are read from categoryAxis and valueAxis", () => {
  const a = D.chartAxes({ categoryAxis: { title: "Datum", gridAlpha: 0, labelsEnabled: true, fontSize: 9 }, valueAxis: { title: "Anzahl", titleRotation: 270, minimum: 0, integersOnly: true, gridAlpha: 0.15 } });
  assert.equal(a.category.title, "Datum");
  assert.equal(a.category.grid, false);
  assert.equal(a.category.labelSize, 9);
  assert.equal(a.value.minimum, 0);
  assert.equal(a.value.maximum, null);
  assert.equal(a.value.integers, true);
  assert.equal(a.value.grid, true);
});

test("a minimum at or above the maximum is no range, and the axis follows the data", () => {
  const a = D.chartAxes({ chartConfig: { axes: [{}, { minimum: 10, maximum: 10 }] } });
  assert.equal(a.value.minimum, null);
  assert.equal(a.value.maximum, null);
});

test("a bounded axis ticks over its own range, each bound a tick, in steps a reader reads", () => {
  assert.deepEqual(D.boundedTicks(10, 15, 4, false, { minimum: 8, maximum: 14 }).ticks, [8, 10, 12, 14]);
  const b = D.boundedTicks(0, 712, 4, false, { minimum: 5, maximum: 900, integers: true });
  assert.equal(b.lo, 5);
  assert.equal(b.hi, 900);
  assert.ok(b.ticks.every(Number.isInteger));
  assert.deepEqual(D.boundedTicks(0, 712, 4, false, { minimum: null, maximum: null }).ticks, D.ticks(0, 712, 4, false), "unbounded keeps the data's ticks");
});

test("a current-family guide keeps its width, its label's side and its hover text", () => {
  const w = { chartConfig: { axes: [{}, { guides: [{ type: "chartGuide", start: 300, above: true, name: "Hover", visible: true,
    style: { type: "esriSLS", color: [230, 0, 0, 255], width: 3 }, label: { type: "esriTS", text: "Target", horizontalAlignment: "right" } }] }] } };
  const [g] = D.chartSpec({ raw: w, datasets: [] }).guides;
  assert.equal(g.from, 300);
  assert.equal(g.label, "Target");
  assert.equal(g.width, 3);
  assert.equal(g.right, true);
  assert.equal(g.hover, "Hover");
  assert.equal(g.band, false);
});

test("a range guide is a fill with its author's opacity, in front or behind, and an unnamed one shows no name", () => {
  const guide = extra => ({ type: "chartGuide", start: 0, end: 50, visible: true, name: "default", style: { type: "esriSFS", color: [255, 0, 0, 25.5] }, ...extra });
  const w = { chartConfig: { axes: [{}, { guides: [guide({ above: true }), guide({ above: false, label: { text: "Good", color: [1, 2, 3, 255] } })] }] } };
  const [front, behind] = D.chartSpec({ raw: w, datasets: [] }).guides;
  assert.deepEqual([front.band, front.front, front.label, front.hover], [true, true, "", ""]);
  assert.match(front.colour, /0\.1\)/);
  assert.deepEqual([behind.front, behind.label], [false, "Good"]);
  assert.ok(behind.labelColour);
});
