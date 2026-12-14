// A chart's series and stacking, tabs, and layout groups, as the designer writes them and as dashboards brought from
// ArcGIS write them (ADR-320 §13, 2026-12-15). Shapes are written here by hand after the corpus; no customer's item is
// copied. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

const grouped = () => ({
  id: "c1", type: "serialChartWidget", name: "Chart", categoryType: "groupByValues",
  datasets: [{ type: "serviceDataset", name: "main", dataSource: { type: "itemDataSource", itemId: "abc", layerId: 0 },
    groupByFields: ["district"], orderByFields: ["COUNT_OBJECTID DESC"],
    statisticDefinitions: [{ statisticType: "count", onStatisticField: "OBJECTID", outStatisticFieldName: "COUNT_OBJECTID" }], outFields: ["*"] }],
  chartConfig: { version: "9.7.0", type: "chart", series: [{ type: "barSeries", id: "main", name: "main", x: "district", y: "COUNT_OBJECTID", stackedType: "sideBySide" }] },
});
const main = w => w.datasets.find(d => d.name === "main");

// ------------------------------------------------------------------------------------------------- split by a field

test("a split groups by the category and the field, keys a series by each value and keeps a template for the rest", () => {
  const w = D.splitChart(grouped(), "kind", ["A", "B", null, ""]);
  assert.equal(D.chartMode(w), "split");
  assert.deepEqual(main(w).groupByFields, ["district", "kind"]);
  assert.deepEqual(main(w).orderByFields, ["district asc"]);
  assert.deepEqual(w.chartConfig.series.map(x => [x.id, x.name, x.x, x.y]), [["A", "A", "district", "A"], ["B", "B", "district", "B"]]);
  assert.equal(w.splitBy.fieldName, "kind");
  assert.equal(w.splitBy.missingSeriesTemplate.id, "__split-by-template__");
  assert.equal(w.splitBy.missingSeriesTemplate.y, "COUNT_OBJECTID");
  assert.notDeepEqual(w.chartConfig.series[0].fillSymbol.color, w.chartConfig.series[1].fillSymbol.color);
  // The runtime reads what the designer wrote: one split series, coloured per value.
  const spec = D.chartSpec(D.read({ desktopView: { widgets: [w], layout: { rootElement: { type: "stackLayoutElement", elements: [{ type: "itemLayoutElement", id: "c1" }] } } } }).widgets.get("c1"));
  assert.equal(spec.splitField, "kind");
  assert.equal(spec.valueField, "COUNT_OBJECTID");
  assert.equal(spec.series[0].split, true);
  assert.equal(spec.series[0].colours.size, 2);
});

test("a split writes at most twelve series; no field makes the chart one series again", () => {
  const values = Array.from({ length: 20 }, (_, i) => `v${i}`);
  const w = D.splitChart(grouped(), "kind", values);
  assert.equal(w.chartConfig.series.length, D.MAX_SPLIT_SERIES);
  D.splitChart(w, "", []);
  assert.equal(D.chartMode(w), "grouped");
  assert.equal(w.splitBy, undefined);
  assert.deepEqual(main(w).groupByFields, ["district"]);
  assert.deepEqual(w.chartConfig.series.map(x => [x.id, x.y]), [["main", "COUNT_OBJECTID"]]);
});

test("changing the category or the statistic of a split chart keeps the split", () => {
  const w = D.splitChart(grouped(), "kind", ["A", "B"]);
  D.setChartCategory(w, "zone");
  assert.deepEqual(main(w).groupByFields, ["zone", "kind"]);
  assert.ok(w.chartConfig.series.every(x => x.x === "zone"));
  assert.equal(w.splitBy.missingSeriesTemplate.x, "zone");
  D.renameChartStatistic(w, "COUNT_OBJECTID", "SUM_AREA");
  assert.deepEqual(w.chartConfig.series.map(x => x.y), ["A", "B"], "a split series reads its value, not the statistic");
  assert.equal(w.splitBy.missingSeriesTemplate.y, "SUM_AREA");
  const g = D.renameChartStatistic(grouped(), "COUNT_OBJECTID", "SUM_AREA");
  assert.equal(g.chartConfig.series[0].y, "SUM_AREA");
  assert.deepEqual(main(g).orderByFields, ["SUM_AREA DESC"]);
});

// ------------------------------------------------------------------------------------------------- features, several series

test("a chart of features has a series per numeric field, each drawn as bars or a line", () => {
  const w = D.featureSeries(grouped(), "day", [{ field: "cases", name: "Cases", kind: "bar" }, { field: "avg7", name: "", kind: "line" }, { field: "" }]);
  assert.equal(D.chartMode(w), "features");
  assert.deepEqual(main(w).groupByFields, []);
  assert.deepEqual(main(w).statisticDefinitions, []);
  assert.deepEqual(main(w).orderByFields, ["day asc"]);
  assert.deepEqual(w.chartConfig.series.map(x => [x.type, x.id, x.name, x.x, x.y]),
    [["barSeries", "cases", "Cases", "day", "cases"], ["lineSeries", "avg7", "avg7", "day", "avg7"]]);
  assert.deepEqual(D.featureSeriesOf(w), [{ field: "cases", name: "Cases", kind: "bar" }, { field: "avg7", name: "avg7", kind: "line" }]);
  const spec = D.chartSpec(D.read({ desktopView: { widgets: [w], layout: { rootElement: { type: "stackLayoutElement", elements: [{ type: "itemLayoutElement", id: "c1" }] } } } }).widgets.get("c1"));
  assert.deepEqual(spec.series.map(x => [x.field, x.kind]), [["cases", "bar"], ["avg7", "line"]]);
  const back = D.groupedChart(w, "district", { statisticType: "count", onStatisticField: "OBJECTID", outStatisticFieldName: "COUNT_OBJECTID" });
  assert.equal(D.chartMode(back), "grouped");
  assert.equal(back.chartConfig.series.length, 1);
});

test("a line the designer writes says it has no area, so ArcGIS does not fill under it", () => {
  const line = D.seriesJson("line", "a", "A", "x", "y", [1, 2, 3]);
  assert.equal(line.showArea, false);
  assert.equal(line.lineSmoothed, false);
  assert.equal(D.currentSeriesKind(line), "line");
  const w = D.setSeriesKind(D.splitChart(grouped(), "kind", ["A"]), "line");
  assert.ok([...w.chartConfig.series, w.splitBy.missingSeriesTemplate].every(x => x.type === "lineSeries" && x.showArea === false && !x.fillSymbol));
  D.setSeriesKind(w, "bar");
  assert.ok(w.chartConfig.series.every(x => x.type === "barSeries" && x.fillSymbol && x.showArea === undefined && !x.lineSymbol));
});

test("a line is drawn as ArcGIS draws it: an area when showArea is on or not written, smooth when lineSmoothed", () => {
  assert.equal(D.currentSeriesKind({ type: "lineSeries" }), "area");
  assert.equal(D.currentSeriesKind({ type: "lineSeries", showArea: true, areaColor: [0, 112, 255, 0] }), "line");
  assert.equal(D.currentSeriesKind({ type: "lineSeries", showArea: true, areaColor: [0, 112, 255, 80] }), "area");
  assert.equal(D.currentSeriesKind({ type: "lineSeries", showArea: false, lineSmoothed: true }), "smooth");
  assert.equal(D.currentSeriesKind({ type: "barSeries" }), "bar");
});

test("a split chart's stacking is on every series and the template, and survives a new split", () => {
  // ArcGIS Dashboards stacked a split chart only with stackedType on its series (measured 2026-12-15).
  const w = D.setStacking(D.splitChart(grouped(), "status", ["Open", "Closed"]), "stacked");
  assert.deepEqual(w.chartConfig.series.map(x => x.stackedType), ["stacked", "stacked"]);
  assert.equal(w.splitBy.missingSeriesTemplate.stackedType, "stacked");
  D.splitChart(w, "priority", ["High", "Low", "None"]);
  assert.deepEqual(w.chartConfig.series.map(x => x.stackedType), ["stacked", "stacked", "stacked"]);
  assert.equal(w.splitBy.missingSeriesTemplate.stackedType, "stacked");
});

test("stacking goes back to side by side when the chart can no longer be stacked", () => {
  const w = D.setStacking(D.splitChart(grouped(), "status", ["Open", "Closed"]), "stacked100");
  D.setSeriesKind(w, "line");
  assert.equal(D.stackingOf(w), "sideBySide");
  assert.equal(w.splitBy.missingSeriesTemplate.stackedType, "sideBySide");
  D.setSeriesKind(w, "bar");
  D.setStacking(w, "stacked");
  D.splitChart(w, "", []);
  assert.equal(D.stackingOf(w), "sideBySide");
  const f = D.featureSeries(grouped(), "name", [{ field: "a", kind: "bar" }, { field: "b", kind: "bar" }]);
  D.setStacking(f, "stacked");
  D.featureSeries(f, "name", [{ field: "a", kind: "bar" }]);
  assert.equal(D.stackingOf(f), "sideBySide");
});

test("stacking is written on the chart and on every series that carries its own", () => {
  const w = D.setStacking(grouped(), "stacked100");
  assert.equal(w.chartConfig.stackedType, "stacked100");
  assert.equal(w.chartConfig.series[0].stackedType, "stacked100");
  assert.equal(D.stackingOf(w), "stacked100");
  assert.equal(D.stackingOf(D.setStacking(w, "nonsense")), "sideBySide");
});

// ------------------------------------------------------------------------------------------------- tabs and groups

const item = id => ({ type: "itemLayoutElement", id, width: 1, height: 1 });
const dash = () => ({ desktopView: { widgets: ["a", "b", "c"].map(id => ({ id, type: "indicatorWidget", name: id.toUpperCase() })),
  layout: { type: "dockingLayout", rootElement: { type: "stackLayoutElement", orientation: "col", width: 1, height: 1,
    elements: [{ ...item("a"), width: 0.5 }, { type: "stackLayoutElement", orientation: "row", width: 0.5, height: 1, elements: [{ ...item("b"), height: 0.5 }, { ...item("c"), height: 0.5 }] }] } } } });
const root = raw => raw.desktopView.layout.rootElement;

test("a widget shown as a tab with another makes tabs at the first one's place, and the other leaves its own", () => {
  const raw = dash();
  assert.equal(D.tabWith(raw, "a", "b", { a: "First", b: "Second" }, () => 0.5), true);
  const tabs = root(raw).elements[0];
  assert.equal(tabs.type, "tabsLayoutElement");
  assert.equal(tabs.width, 0.5);
  assert.deepEqual(tabs.elements.map(e => [e.id, e.tabName]), [["a", "First"], ["b", "Second"]]);
  // b's stack had two children; with b gone it collapses to c, which takes the stack's size.
  assert.equal(root(raw).elements[1].id, "c");
  assert.equal(D.tabOf(raw, "b").index, 1);
  assert.deepEqual(D.layoutIds(D.read(raw).layout), ["a", "b", "c"]);
  // A third joins the same tabs; one already in them is refused.
  assert.equal(D.tabWith(raw, "b", "c", { c: "Third" }), true);
  assert.equal(root(raw).elements.length, 1);
  assert.equal(D.tabWith(raw, "a", "c"), false);
});

test("a tab is renamed, moved, and taken out; tabs left with one tab become that tab", () => {
  const raw = dash();
  D.tabWith(raw, "a", "b", { a: "First", b: "Second" });
  assert.equal(D.renameTab(raw, "b", "Trend"), true);
  assert.equal(D.moveTab(raw, "b", -1), true);
  assert.deepEqual(D.tabOf(raw, "a").tabs.elements.map(e => [e.id, e.tabName]), [["b", "Trend"], ["a", "First"]]);
  assert.equal(D.moveTab(raw, "b", -1), false);
  assert.equal(D.untab(raw, "b"), true);
  assert.equal(D.tabOf(raw, "a"), null);
  const kids = root(raw).elements;
  assert.deepEqual(kids.map(e => e.id), ["a", "b", "c"]);
  assert.equal(kids[0].tabName, undefined);
  assert.ok(Math.abs(kids.reduce((t, e) => t + e.width, 0) - 1) < 1e-9);
  assert.equal(D.untab(raw, "a"), false);
});

test("a group is read as a stack, names its tab, and its widgets are found", () => {
  const raw = { desktopView: { widgets: ["a", "b", "c"].map(id => ({ id, type: "indicatorWidget", name: id })),
    layout: { rootElement: { type: "tabsLayoutElement", width: 1, height: 1, elements: [
      { type: "groupLayoutElement", orientation: "row", tabName: "Overview", width: 1, height: 1, elements: [{ ...item("a"), height: 0.4 }, { ...item("b"), height: 0.6 }] },
      { ...item("c"), tabName: "Detail" }] } } } };
  const layout = D.read(raw).layout;
  assert.equal(layout.kind, "tabs");
  assert.equal(layout.children[0].kind, "stack");
  assert.equal(layout.children[0].dir, "row");
  assert.equal(layout.children[0].tabName, "Overview");
  assert.deepEqual(D.layoutIds(layout), ["a", "b", "c"]);
  // The tab a widget in a group is in is the group; renaming it names the group.
  D.renameTab(raw, "b", "Summary");
  assert.equal(raw.desktopView.layout.rootElement.elements[0].tabName, "Summary");
  // A group left with one widget gives that widget its tab's name.
  D.removeWidget(raw, "a");
  assert.deepEqual(raw.desktopView.layout.rootElement.elements.map(e => [e.type, e.id, e.tabName]), [["itemLayoutElement", "b", "Summary"], ["itemLayoutElement", "c", "Detail"]]);
});

test("a widget in a group can be resized among its neighbours", () => {
  const raw = { desktopView: { widgets: ["a", "b"].map(id => ({ id, type: "indicatorWidget" })),
    layout: { rootElement: { type: "stackLayoutElement", orientation: "col", elements: [{ type: "groupLayoutElement", orientation: "col", width: 1, height: 1, elements: [{ ...item("a"), width: 0.5 }, { ...item("b"), width: 0.5 }] }] } } } };
  assert.equal(D.resizeWidget(raw, "a", 0.1), true);
  const g = raw.desktopView.layout.rootElement.elements[0];
  assert.ok(Math.abs(g.elements[0].width - 0.6) < 1e-9);
});

test("two series of one field keep ids of their own, and a date category is read as dates", () => {
  const w = D.featureSeries(grouped(), "observed", [{ field: "reading", kind: "bar" }, { field: "reading", name: "Line", kind: "line" }], true);
  assert.deepEqual(w.chartConfig.series.map(x => x.id), ["reading", "reading_2"]);
  assert.equal(w.parseDates, true);
  assert.equal(w.minPeriod, "DD");
  D.setChartCategory(D.groupedChart(w, "district", { statisticType: "count", onStatisticField: "OBJECTID", outStatisticFieldName: "COUNT_OBJECTID" }), "district", false);
  assert.equal(w.parseDates, false);
});

test("stacking is offered for two bar series or more, and for a split drawn as bars", () => {
  assert.equal(D.stackable(grouped()), false);
  assert.equal(D.stackable(D.splitChart(grouped(), "kind", ["A", "B"])), true);
  assert.equal(D.stackable(D.setSeriesKind(D.splitChart(grouped(), "kind", ["A", "B"]), "line")), false);
  assert.equal(D.stackable(D.featureSeries(grouped(), "d", [{ field: "a" }, { field: "b", kind: "line" }])), false);
  assert.equal(D.stackable(D.featureSeries(grouped(), "d", [{ field: "a" }, { field: "b" }])), true);
});
