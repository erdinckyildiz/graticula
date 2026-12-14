// What a dashboard brought from ArcGIS needs to open as it was made (research/dashboards-corpus.md, 2026-12-14): a
// current dashboard's sidebar, a map's extent and its layers as sources, every series of a serial chart with its kind,
// stacking, guides and date axis, and a chart of fields. The shapes are written here by hand after the corpus; no
// customer's item is copied. Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const D = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "dashboard-core.js"));

const layerSource = (itemId, layerId) => ({ type: "layerDataSource", itemId, layerId });
const statDs = (stats, groupBy = []) => ({ type: "serviceDataset", name: "main", dataSource: layerSource("m1", "op1"),
  statisticDefinitions: stats.map(([on, type, out]) => ({ onStatisticField: on, statisticType: type, outStatisticFieldName: out })),
  groupByFields: groupBy, orderByFields: [] });

function current(widgets, extra = {}) {
  return { version: "5.2.0", desktopView: { widgets, layout: { rootElement: { type: "stackLayoutElement", elements: [] } }, ...extra } };
}

// ------------------------------------------------------------------------------------------------- sidebar

test("a current dashboard's sidebar selectors are read, not dropped", () => {
  const selector = { id: "sel1", type: "categorySelectorWidget", datasets: [], events: [] };
  const model = D.read(current([], { sidebar: { accessibleName: "Filters", selectors: [selector] } }));
  assert.ok(model.widgets.has("sel1"));
  assert.equal(model.widgets.get("sel1").place, "side");
  assert.deepEqual(model.side.selectors, ["sel1"]);
  assert.equal(model.side.title, "Filters");
});

// ------------------------------------------------------------------------------------------------- map extent

test("a map's extentChanged filter puts the map's visible area on its target, never a selection", () => {
  const map = { id: "map1", type: "mapWidget", itemId: "m1",
    events: [{ type: "extentChanged", actions: [{ type: "filter", targets: [{ targetId: "ind1#main", by: "geometry" }] }] }] };
  const ind = { id: "ind1", type: "indicatorWidget", datasets: [statDs([["OBJECTID", "count", "value"]])] };
  const model = D.read(current([map, ind]));
  const wiring = D.wiring(model);
  const before = D.datasetCondition(model, "ind1", "main", {}, { wiring, extents: {} });
  assert.equal(before.envelope, null);
  assert.equal(before.waiting, null);
  const box = { xmin: 26, ymin: 36, xmax: 45, ymax: 42 };
  const after = D.datasetCondition(model, "ind1", "main", {}, { wiring, extents: { map1: box } });
  assert.deepEqual(after.envelope, box);
  assert.deepEqual(D.activeFilters(model, "ind1", {}, { wiring }), []);
});

test("a map layer with selection events is a source of its own", () => {
  const map = { id: "map1", type: "mapWidget", itemId: "m1", layers: [{ type: "featureLayerDataSource", layerId: "op1",
    events: [{ type: "selectionChanged", actions: [{ type: "filter", by: "whereClause", targetId: "list1#main" }] }] }] };
  const list = { id: "list1", type: "listWidget", datasets: [{ type: "serviceDataset", name: "main", dataSource: layerSource("m1", "op1"), maxFeatures: 25 }] };
  const model = D.read(current([map, list]));
  assert.ok(model.layerSources.has("map1|op1"));
  assert.equal(D.sourceOf(model, "map1|op1").mapId, "map1");
  const sel = { objectIds: [7], idField: "OBJECTID" };
  const condition = D.datasetCondition(model, "list1", "main", { "map1|op1": sel }, { wiring: D.wiring(model) });
  assert.match(condition.where, /OBJECTID.*IN \(7\)/);
});

// ------------------------------------------------------------------------------------------------- serial charts

function chart(raw, rows, options) {
  const model = D.read(current([{ id: "c1", type: "serialChartWidget", ...raw }]));
  const spec = D.chartSpec(model.widgets.get("c1"));
  return { spec, table: D.chartTable(rows, spec, options) };
}

test("every series of a chart is read with its kind, not the first as bars", () => {
  const { spec, table } = chart({ categoryType: "features", datasets: [statDs([])], chartConfig: { stackedType: "sideBySide", series: [
    { type: "barSeries", x: "day", y: "cases", name: "New cases", fillSymbol: { color: [190, 210, 255, 255] } },
    { type: "lineSeries", x: "day", y: "avg7", name: "7-day average", lineSymbol: { color: [0, 112, 255, 255] }, showArea: false },
  ], axes: [] } }, [{ day: "a", cases: 3, avg7: 2.5 }, { day: "b", cases: 5, avg7: 3 }]);
  assert.deepEqual(spec.series.map(x => x.kind), ["bar", "line"]);
  assert.deepEqual(table.series.map(x => x.name), ["New cases", "7-day average"]);
  assert.deepEqual(table.categories.map(c => c.values), [{ s0: 3, s1: 2.5 }, { s0: 5, s1: 3 }]);
});

test("smooth lines and areas are told apart, in both families", () => {
  assert.equal(D.seriesKind("smoothedLineSeries"), "smooth");
  assert.equal(D.seriesKind("line", 0.4), "area");
  assert.equal(D.seriesKind("smoothedLine", 0), "smooth");
  assert.equal(D.seriesKind("column"), "bar");
  assert.equal(D.seriesKind("areaSeries"), "area");
});

test("a split chart reads the statistic's column and makes a series of each split value", () => {
  const { spec, table } = chart({ categoryType: "groupByValues", splitBy: { fieldName: "Sex" },
    datasets: [statDs([["ObjectId", "count", "COUNT_OBJECTID"]], ["Age", "Sex"])],
    chartConfig: { stackedType: "stacked", series: [
      { type: "barSeries", x: "Age", y: "F", name: "Female", fillSymbol: { color: [170, 189, 109, 153] } },
      { type: "barSeries", x: "Age", y: "M", name: "Male", fillSymbol: { color: [48, 125, 153, 153] } }], axes: [] } },
    [{ Age: "0-17", Sex: "F", COUNT_OBJECTID: 4 }, { Age: "0-17", Sex: "M", COUNT_OBJECTID: 6 }, { Age: "18+", Sex: "F", COUNT_OBJECTID: 9 }]);
  assert.equal(spec.valueField, "COUNT_OBJECTID");
  assert.equal(spec.stacking, "stacked");
  assert.deepEqual(table.series.map(x => x.name), ["Female", "Male"]);
  assert.deepEqual(table.categories.map(c => c.values), [{ "v:F": 4, "v:M": 6 }, { "v:F": 9 }]);
  const spans = D.stackedSpans(table.categories[0], ["v:F", "v:M"], "stacked100");
  assert.deepEqual(spans["v:M"], { base: 40, top: 100 });
});

test("a chart of fields makes a category of each statistic, named by its label override", () => {
  const { table } = chart({ categoryType: "fields", category: { labelOverrides: [{ key: "under18", label: "<18" }] },
    datasets: [statDs([["under18", "max", "MAX_UNDER18"], ["adults", "max", "MAX_ADULTS"]])],
    chartConfig: { series: [{ type: "barSeries", x: "category", y: "value" }], axes: [] } },
    [{ MAX_UNDER18: 12, MAX_ADULTS: 30 }]);
  assert.deepEqual(table.categories.map(c => [c.label, c.values.s0]), [["<18", 12], ["adults", 30]]);
  const model = D.read(current([{ id: "p1", type: "pieChartWidget", categoryType: "fields",
    datasets: [statDs([["under18", "max", "MAX_UNDER18"], ["adults", "max", "MAX_ADULTS"]])], chartConfig: { series: [{ type: "pieSeries" }] } }]));
  assert.deepEqual(D.chartPoints([{ MAX_UNDER18: 12, MAX_ADULTS: 30 }], D.chartSpec(model.widgets.get("p1"))).map(p => p.value), [12, 30]);
});

test("a date axis bins moments into its period and names the periods", () => {
  const day = Date.UTC(2026, 2, 14, 10);
  const { table } = chart({ categoryType: "groupByValues", parseDates: true, minPeriod: "MM",
    datasets: [statDs([["OBJECTID", "count", "value"]], ["reported"])],
    chartConfig: { series: [{ type: "lineSeries", x: "reported", y: "value" }], axes: [] } },
    [{ reported: day, value: 2 }, { reported: day + 86400000, value: 3 }, { reported: Date.UTC(2026, 3, 2), value: 5 }],
    { statistic: "sum", timeZone: "UTC", locale: "en-US" });
  assert.deepEqual(table.categories.map(c => [c.category, c.values.s0]), [["2026-03", 5], ["2026-04", 5]]);
  assert.match(table.categories[0].label, /Mar/);
  const [from, to] = D.periodRange("2026-03", "MM", "UTC");
  assert.equal(from, Date.UTC(2026, 2, 1));
  assert.equal(to, Date.UTC(2026, 3, 1) - 1);
});

test("the value axis's guides are read from both families", () => {
  const cur = chart({ categoryType: "groupByValues", datasets: [statDs([])], chartConfig: { series: [{ type: "barSeries", x: "a", y: "b" }],
    axes: [{ guides: [] }, { guides: [{ type: "chartGuide", start: 0, end: 1000, style: { color: [211, 255, 190, 76.5] }, label: { text: "Low" }, visible: true }] }] } }, []);
  assert.deepEqual(cur.spec.guides.map(g => [g.from, g.to, g.band, g.label]), [[0, 1000, true, "Low"]]);
  const old = chart({ categoryType: "groupByValues", datasets: [statDs([])], graphs: [{ valueField: "v", type: "column" }],
    guides: [{ value: 100, label: "Target", lineColor: "#e60000" }] }, []);
  assert.deepEqual(old.spec.guides.map(g => [g.from, g.to, g.band, g.label, g.colour]), [[100, 100, false, "Target", "#e60000"]]);
});

// ------------------------------------------------------------------------------------------------- mobile view, header, theme

test("a phone reads the dashboard's own mobile view, its drawer as the side panel, the desktop's header", () => {
  const json = current([{ id: "d1", type: "indicatorWidget", datasets: [] }], {
    header: { title: "Desk title", selectors: [{ id: "hs", type: "categorySelectorWidget", datasets: [] }] },
  });
  json.mobileView = { widgets: [{ id: "m1", type: "indicatorWidget", datasets: [] }],
    drawer: { selectors: [{ id: "ms", type: "categorySelectorWidget", datasets: [] }] } };
  const desk = D.read(json);
  assert.equal(desk.mobile, false);
  assert.ok(desk.widgets.has("d1") && desk.widgets.has("hs") && !desk.widgets.has("m1"));
  const phone = D.read(json, { mobile: true });
  assert.equal(phone.mobile, true);
  assert.ok(phone.widgets.has("m1") && phone.widgets.has("ms") && !phone.widgets.has("d1") && !phone.widgets.has("hs"));
  assert.deepEqual(phone.side.selectors, ["ms"]);
  assert.equal(phone.header.title, "Desk title");
  // A dashboard with no mobile view is read as it is, on a phone too.
  assert.equal(D.read(current([]), { mobile: true }).mobile, false);
});

test("header links from both names are read, and only links a page may open survive", () => {
  const model = D.read(current([], { header: { title: "T",
    menuLinks: [{ key: "Docs", link: "https://example.com/docs" }, { key: "Bad", link: "javascript:alert(1)" }],
    menuContents: [{ key: "Mail", link: "mailto:gis@example.com" }, { key: "", link: "https://example.com" }],
    logoImageURL: "https://example.com/logo.png", logoURL: "javascript:void(0)" } }));
  // A link with no name is named by its address rather than dropped.
  assert.deepEqual(model.header.menuLinks.map(l => l.label), ["Docs", "Mail", "https://example.com"]);
  assert.equal(model.header.logo.src, "https://example.com/logo.png");
  assert.equal(model.header.logo.href, null);
});

test("theme overrides keep only known keys holding a colour", () => {
  const json = current([]);
  json.themeOverrides = { dashboardBackgroundColor: "#102030", textColor: "rgba(1,2,3,0.5)",
    elementOutlineColor: "red; background:url(x)", somethingElse: "#fff" };
  assert.deepEqual(D.read(json).themeOverrides, { dashboardBackgroundColor: "#102030", textColor: "rgba(1,2,3,0.5)" });
});

test("a splash screen is read with its button, and none without a title or content", () => {
  const json = current([], { splashScreen: { title: "Welcome", content: "<p>Hi</p>", dontShowAgainOption: true } });
  assert.deepEqual(D.read(json).splash, { title: "Welcome", content: "<p>Hi</p>", button: "OK", dontShowAgain: true });
  assert.equal(D.read(current([], { splashScreen: { title: "" } })).splash, null);
});
